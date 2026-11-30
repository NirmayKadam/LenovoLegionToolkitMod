using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.ModeCompare;

/// <summary>One reading during the test; -1 means the value couldn't be read.</summary>
public sealed record ModeCompareReading(double CpuTemperature, double CpuWatts, double CpuMhz, double FanRpm);

/// <summary>Why a power mode's run ended.</summary>
public enum ModeCompareStop
{
    /// <summary>The full load time ran.</summary>
    Completed,

    /// <summary>The CPU reached <see cref="ModeCompareRunner.StopTemperature"/>.</summary>
    TooHot,

    /// <summary>The laptop went on battery.</summary>
    OnBattery,

    /// <summary>The user cancelled.</summary>
    Cancelled,

    /// <summary>The power mode couldn't be set.</summary>
    Failed
}

/// <summary>One power mode's numbers: the sustained values are averaged over the second half of the load.</summary>
public sealed record ModeCompareResult(
    PowerModeState Mode,
    double? SustainedWatts,
    double? MaxTemperature,
    double? SustainedMhz,
    double? MaxFanRpm,
    ModeCompareStop Stop);

/// <summary>What the test is doing now, for the progress line.</summary>
public sealed record ModeCompareProgress(PowerModeState Mode, int ModeNumber, int ModeCount, bool Loading, double Fraction);

/// <summary>The whole run: one result per power mode tried, and why it ended.</summary>
public sealed record ModeCompareRun(IReadOnlyList<ModeCompareResult> Results, ModeCompareStop Stop);

/// <summary>
/// What the test reads and switches (Round F7). The real one is <see cref="ModeCompareHardware"/>; tests script their own.
/// </summary>
public interface IModeCompareHardware
{
    Task<PowerModeState[]> GetModesAsync();
    Task<PowerModeState> GetModeAsync();
    Task SetModeAsync(PowerModeState mode);
    Task<bool> IsOnAcAsync();
    Task<ModeCompareReading> ReadAsync();

    /// <summary>Starts the CPU load; disposing it stops the load.</summary>
    IDisposable StartLoad();
}

/// <summary>
/// The mode compare test (Round F7): for each power mode, switch to it, let the laptop rest for <see cref="RestTime"/>,
/// then load every CPU core for <see cref="LoadTime"/> while reading the sensors. It stops at
/// <see cref="StopTemperature"/>, when the laptop goes on battery, or when cancelled, and always puts the power mode the
/// user had back. Started only by the user; the power mode is the only setting it changes.
/// </summary>
public sealed class ModeCompareRunner(IModeCompareHardware hardware)
{
    /// <summary>The CPU temperature (°C) at which the test stops.</summary>
    public const double StopTemperature = 95;

    private int _running;

    public TimeSpan LoadTime { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan RestTime { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan SampleEvery { get; init; } = TimeSpan.FromSeconds(2);

    public bool IsRunning => Volatile.Read(ref _running) != 0;

    /// <summary>Whether to stop now: on battery first (the power modes change on battery), then too hot.</summary>
    public static ModeCompareStop? ShouldStop(double cpuTemperature, bool onAc) =>
        !onAc ? ModeCompareStop.OnBattery
        : cpuTemperature >= StopTemperature ? ModeCompareStop.TooHot
        : null;

    /// <summary>
    /// A mode's numbers from its readings. Watts and clocks are averaged over the second half (after the first boost has
    /// passed, so it's what the mode holds); temperature and fan are the highest seen. Values not read (-1) are left out.
    /// </summary>
    public static ModeCompareResult Summarize(PowerModeState mode, IReadOnlyList<ModeCompareReading> readings, ModeCompareStop stop)
    {
        var secondHalf = readings.Skip(readings.Count / 2).ToList();

        static double? Average(IEnumerable<double> values)
        {
            var list = values.Where(v => v > 0).ToList();
            return list.Count > 0 ? list.Average() : null;
        }

        static double? Max(IEnumerable<double> values)
        {
            var list = values.Where(v => v >= 0).ToList();
            return list.Count > 0 ? list.Max() : null;
        }

        return new ModeCompareResult(
            mode,
            Average(secondHalf.Select(r => r.CpuWatts)),
            Max(readings.Select(r => r.CpuTemperature)),
            Average(secondHalf.Select(r => r.CpuMhz)),
            Max(readings.Select(r => r.FanRpm)),
            stop);
    }

    /// <summary>
    /// Runs the test. Returns at once with <see cref="ModeCompareStop.OnBattery"/> on battery, and with no results when a
    /// test is already running.
    /// </summary>
    public async Task<ModeCompareRun> RunAsync(IProgress<ModeCompareProgress>? progress, CancellationToken token)
    {
        if (Interlocked.Exchange(ref _running, 1) != 0)
            return new ModeCompareRun([], ModeCompareStop.Failed);

        try
        {
            if (!await hardware.IsOnAcAsync().ConfigureAwait(false))
                return new ModeCompareRun([], ModeCompareStop.OnBattery);

            var original = await hardware.GetModeAsync().ConfigureAwait(false);
            var modes = await hardware.GetModesAsync().ConfigureAwait(false);
            var results = new List<ModeCompareResult>();
            var overall = ModeCompareStop.Completed;
            Log.Instance.Trace($"Mode compare test: starting ({string.Join(", ", modes)}); {original} is put back afterwards.");

            try
            {
                for (var i = 0; i < modes.Length; i++)
                {
                    var result = await RunModeAsync(modes[i], i + 1, modes.Length, progress, token).ConfigureAwait(false);
                    results.Add(result);
                    Log.Instance.Trace($"Mode compare test: {result}");
                    if (result.Stop != ModeCompareStop.Completed)
                    {
                        overall = result.Stop;
                        break;
                    }
                }
            }
            finally
            {
                await PutBackAsync(original).ConfigureAwait(false);
            }

            return new ModeCompareRun(results, overall);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }

    private async Task PutBackAsync(PowerModeState original)
    {
        try
        {
            await hardware.SetModeAsync(original).ConfigureAwait(false);
            Log.Instance.Trace($"Mode compare test: {original} set again.");
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Mode compare test: setting {original} again failed; set it with Fn+Q or the power mode card.", ex);
        }
    }

    private async Task<ModeCompareResult> RunModeAsync(PowerModeState mode, int number, int count, IProgress<ModeCompareProgress>? progress, CancellationToken token)
    {
        var readings = new List<ModeCompareReading>();

        try
        {
            progress?.Report(new ModeCompareProgress(mode, number, count, false, 0));
            await hardware.SetModeAsync(mode).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Mode compare test: setting {mode} failed.", ex);
            return Summarize(mode, readings, ModeCompareStop.Failed);
        }

        try
        {
            await Task.Delay(RestTime, token).ConfigureAwait(false);

            using var load = hardware.StartLoad();
            var watch = Stopwatch.StartNew();
            while (watch.Elapsed < LoadTime)
            {
                await Task.Delay(SampleEvery, token).ConfigureAwait(false);

                var onAc = await hardware.IsOnAcAsync().ConfigureAwait(false);
                ModeCompareReading reading;
                try
                {
                    reading = await hardware.ReadAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    // A missed reading isn't a reason to stop; the battery check above still ran.
                    Log.Instance.Trace($"Mode compare test: a reading failed.", ex);
                    reading = new ModeCompareReading(-1, -1, -1, -1);
                }

                readings.Add(reading);
                progress?.Report(new ModeCompareProgress(mode, number, count, true, Math.Min(1, watch.Elapsed / LoadTime)));

                // Cancel pressed during this reading: it was reported "Done" when the load time ran out at the same
                // moment, and the next mode started (seen in a test on a busy machine, 30 Nov).
                if (token.IsCancellationRequested)
                    return Summarize(mode, readings, ModeCompareStop.Cancelled);

                if (ShouldStop(reading.CpuTemperature, onAc) is { } stop)
                    return Summarize(mode, readings, stop);
            }

            return Summarize(mode, readings, ModeCompareStop.Completed);
        }
        catch (OperationCanceledException)
        {
            return Summarize(mode, readings, ModeCompareStop.Cancelled);
        }
    }
}

/// <summary>
/// The CPU load: one background thread per logical processor doing floating-point work until disposed. The threads run
/// below normal priority, so the rest of Windows (and Indra's window) stays responsive; they still keep every core busy.
/// </summary>
public sealed class CpuLoad : IDisposable
{
    private readonly Thread[] _threads;
    private volatile bool _stop;
    private long _rounds;

    public CpuLoad(int threadCount)
    {
        _threads = new Thread[Math.Max(1, threadCount)];
        for (var i = 0; i < _threads.Length; i++)
        {
            _threads[i] = new Thread(Work) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = $"Mode compare load {i + 1}" };
            _threads[i].Start();
        }
    }

    /// <summary>How many rounds of work were done (tests check the threads run and stop).</summary>
    public long Rounds => Interlocked.Read(ref _rounds);

    public int ThreadCount => _threads.Length;

    private void Work()
    {
        var x = 1.0;
        while (!_stop)
        {
            for (var i = 0; i < 100_000; i++)
                x = Math.Sqrt(x * 1.000001 + 1.0);

            Interlocked.Increment(ref _rounds);
        }

        GC.KeepAlive(x);
    }

    public void Dispose()
    {
        _stop = true;
        foreach (var thread in _threads)
            thread.Join(TimeSpan.FromSeconds(2));
    }
}
