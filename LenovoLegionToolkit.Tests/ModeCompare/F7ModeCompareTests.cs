using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.ModeCompare;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Controls.Views;
using LenovoLegionToolkit.WPF.Resources;
using Xunit;

namespace LenovoLegionToolkit.Tests.ModeCompare;

/// <summary>
/// Round F7: the mode compare test's rules (when to stop, how a mode's numbers are worked out), the runner against a
/// scripted laptop (the injected <see cref="IModeCompareHardware"/>, as the other hardware tests do), the real CPU load,
/// and the table texts.
/// </summary>
public sealed class F7ModeCompareTests
{
    /// <summary>A scripted laptop: what each reading returns, whether the charger is connected, and what was set.</summary>
    private sealed class ScriptedLaptop : IModeCompareHardware
    {
        private readonly object _lock = new();

        public PowerModeState[] Modes { get; init; } = [PowerModeState.Quiet, PowerModeState.Balance, PowerModeState.Performance];
        public PowerModeState Current { get; private set; } = PowerModeState.Balance;
        public List<PowerModeState> Set { get; } = [];
        public Func<PowerModeState, int, ModeCompareReading> Reading { get; init; } = (_, _) => new ModeCompareReading(70, 45, 4000, 4500);
        public Func<int, bool> OnAc { get; init; } = _ => true;
        public PowerModeState? FailsToSet { get; init; }
        public bool ReadThrows { get; init; }
        public int LoadsStarted { get; private set; }
        public int LoadsRunning { get; private set; }
        public int Reads { get; private set; }
        private int _acChecks;

        public Task<PowerModeState[]> GetModesAsync() => Task.FromResult(Modes);
        public Task<PowerModeState> GetModeAsync() => Task.FromResult(Current);

        public Task SetModeAsync(PowerModeState mode)
        {
            lock (_lock)
                Set.Add(mode);
            if (mode == FailsToSet)
                throw new InvalidOperationException("The firmware refused.");
            Current = mode;
            return Task.CompletedTask;
        }

        public Task<bool> IsOnAcAsync() => Task.FromResult(OnAc(_acChecks++));

        public Task<ModeCompareReading> ReadAsync()
        {
            if (ReadThrows)
                throw new InvalidOperationException("Sensor busy.");
            return Task.FromResult(Reading(Current, Reads++));
        }

        public IDisposable StartLoad()
        {
            LoadsStarted++;
            LoadsRunning++;
            return new LambdaDisposable(() => LoadsRunning--);
        }
    }

    private static ModeCompareRunner Runner(IModeCompareHardware laptop) => new(laptop)
    {
        LoadTime = TimeSpan.FromMilliseconds(150),
        RestTime = TimeSpan.Zero,
        SampleEvery = TimeSpan.FromMilliseconds(10),
    };

    // ---- Rules ----

    [Theory]
    [InlineData(94.9, true, null)]
    [InlineData(95.0, true, ModeCompareStop.TooHot)]
    [InlineData(60.0, false, ModeCompareStop.OnBattery)]
    [InlineData(99.0, false, ModeCompareStop.OnBattery)]   // on battery is named first: the modes change on battery
    [InlineData(-1.0, true, null)]                         // a temperature not read doesn't stop it
    public void ItStops_At95Degrees_OrOnBattery(double temperature, bool onAc, ModeCompareStop? stop) =>
        Assert.Equal(stop, ModeCompareRunner.ShouldStop(temperature, onAc));

    [Fact]
    public void SustainedValues_AreTheSecondHalf_AndPeaksAreTheHighest()
    {
        // The first boost (65 W) is left out; the mode holds 40 W. Values not read (-1) are skipped.
        var readings = new List<ModeCompareReading>
        {
            new(80, 65, 4800, 3000),
            new(88, 60, 4600, 4000),
            new(91, 40, 3900, -1),
            new(90, -1, 4100, 5200),
        };

        var result = ModeCompareRunner.Summarize(PowerModeState.Performance, readings, ModeCompareStop.Completed);

        Assert.Equal(40, result.SustainedWatts);
        Assert.Equal(4000, result.SustainedMhz);
        Assert.Equal(91, result.MaxTemperature);
        Assert.Equal(5200, result.MaxFanRpm);
    }

    [Fact]
    public void ValuesNeverRead_AreShownAsMissing_NotZero()
    {
        var result = ModeCompareRunner.Summarize(PowerModeState.Quiet, [new(-1, -1, -1, -1), new(-1, 0, 0, -1)], ModeCompareStop.Completed);

        Assert.Null(result.SustainedWatts);
        Assert.Null(result.SustainedMhz);
        Assert.Null(result.MaxTemperature);
        Assert.Null(result.MaxFanRpm);
        Assert.Null(ModeCompareRunner.Summarize(PowerModeState.Quiet, [], ModeCompareStop.Cancelled).MaxTemperature);
    }

    // ---- The runner ----

    [Fact]
    public async Task EachModeIsTried_ThenTheUsersModeIsSetAgain()
    {
        var laptop = new ScriptedLaptop { Reading = (mode, _) => new ModeCompareReading(70, mode == PowerModeState.Performance ? 55 : 30, 4000, 4000) };

        var run = await Runner(laptop).RunAsync(null, CancellationToken.None);

        Assert.Equal(ModeCompareStop.Completed, run.Stop);
        Assert.Equal([PowerModeState.Quiet, PowerModeState.Balance, PowerModeState.Performance], run.Results.Select(r => r.Mode));
        Assert.All(run.Results, r => Assert.Equal(ModeCompareStop.Completed, r.Stop));
        Assert.Equal(55, run.Results[2].SustainedWatts);
        Assert.Equal([PowerModeState.Quiet, PowerModeState.Balance, PowerModeState.Performance, PowerModeState.Balance], laptop.Set);
        Assert.Equal(3, laptop.LoadsStarted);
        Assert.Equal(0, laptop.LoadsRunning);
    }

    [Fact]
    public async Task TooHot_StopsTheWholeTest_AndStillSetsTheModeAgain()
    {
        var laptop = new ScriptedLaptop { Reading = (mode, _) => new ModeCompareReading(mode == PowerModeState.Balance ? 96 : 80, 40, 4000, 4000) };

        var run = await Runner(laptop).RunAsync(null, CancellationToken.None);

        Assert.Equal(ModeCompareStop.TooHot, run.Stop);
        Assert.Equal(2, run.Results.Count);                       // Performance isn't tried
        Assert.Equal(ModeCompareStop.TooHot, run.Results[1].Stop);
        Assert.Equal(PowerModeState.Balance, laptop.Set[^1]);
        Assert.DoesNotContain(PowerModeState.Performance, laptop.Set);
        Assert.Equal(0, laptop.LoadsRunning);
    }

    [Fact]
    public async Task GoingOnBattery_StopsTheTest()
    {
        // The first check is before the start; the load's first check sees the charger gone. (It used to be the fourth
        // check, which a busy machine could push past the first mode's load time into the second mode.)
        var laptop = new ScriptedLaptop { OnAc = check => check < 1 };

        var run = await Runner(laptop).RunAsync(null, CancellationToken.None);

        Assert.Equal(ModeCompareStop.OnBattery, run.Stop);
        Assert.Single(run.Results);
        Assert.Equal(PowerModeState.Balance, laptop.Set[^1]);
    }

    [Fact]
    public async Task OnBatteryAtTheStart_NothingIsChanged()
    {
        var laptop = new ScriptedLaptop { OnAc = _ => false };

        var run = await Runner(laptop).RunAsync(null, CancellationToken.None);

        Assert.Equal(ModeCompareStop.OnBattery, run.Stop);
        Assert.Empty(run.Results);
        Assert.Empty(laptop.Set);
        Assert.Equal(0, laptop.LoadsStarted);
    }

    [Fact]
    public async Task Cancel_StopsTheLoad_AndSetsTheModeAgain()
    {
        var laptop = new ScriptedLaptop();
        using var cts = new CancellationTokenSource();
        var progress = new SynchronousProgress(p =>
        {
            if (p.Loading)
                cts.Cancel();
        });

        var run = await Runner(laptop).RunAsync(progress, cts.Token);

        Assert.Equal(ModeCompareStop.Cancelled, run.Stop);
        Assert.Single(run.Results);
        Assert.Equal([PowerModeState.Quiet, PowerModeState.Balance], laptop.Set);
        Assert.Equal(0, laptop.LoadsRunning);
    }

    [Fact]
    public async Task CancelDuringTheLastReading_IsCancelled_NotDone()
    {
        // The load time runs out during the first reading; Cancel arrives in that same reading. It used to be reported
        // "Done" and the next mode started (30 Nov).
        var laptop = new ScriptedLaptop();
        using var cts = new CancellationTokenSource();
        var runner = new ModeCompareRunner(laptop) { LoadTime = TimeSpan.FromMilliseconds(1), RestTime = TimeSpan.Zero, SampleEvery = TimeSpan.FromMilliseconds(20) };

        var run = await runner.RunAsync(new SynchronousProgress(p => { if (p.Loading) cts.Cancel(); }), cts.Token);

        Assert.Equal(ModeCompareStop.Cancelled, run.Stop);
        Assert.Equal(ModeCompareStop.Cancelled, Assert.Single(run.Results).Stop);
        Assert.Equal([PowerModeState.Quiet, PowerModeState.Balance], laptop.Set);
    }

    [Fact]
    public async Task AModeThatCantBeSet_StopsTheTest_AndTheUsersModeIsSetAgain()
    {
        var laptop = new ScriptedLaptop { FailsToSet = PowerModeState.Balance };

        var run = await Runner(laptop).RunAsync(null, CancellationToken.None);

        Assert.Equal(ModeCompareStop.Failed, run.Stop);
        Assert.Equal(2, run.Results.Count);
        Assert.Equal(1, laptop.LoadsStarted);                    // no load for the mode that wasn't set
        Assert.Equal([PowerModeState.Quiet, PowerModeState.Balance, PowerModeState.Balance], laptop.Set);
    }

    [Fact]
    public async Task FailedReadings_DontStopTheTest()
    {
        var laptop = new ScriptedLaptop { ReadThrows = true, Modes = [PowerModeState.Quiet] };

        var run = await Runner(laptop).RunAsync(null, CancellationToken.None);

        Assert.Equal(ModeCompareStop.Completed, run.Stop);
        Assert.Null(run.Results[0].MaxTemperature);
    }

    [Fact]
    public async Task OnlyOneTestRunsAtATime()
    {
        var laptop = new ScriptedLaptop { Modes = [PowerModeState.Quiet] };
        var runner = new ModeCompareRunner(laptop) { RestTime = TimeSpan.FromSeconds(30), LoadTime = TimeSpan.FromSeconds(1) };
        using var cts = new CancellationTokenSource();

        var first = runner.RunAsync(null, cts.Token);
        Assert.True(runner.IsRunning);
        var second = await runner.RunAsync(null, CancellationToken.None);
        cts.Cancel();
        await first;

        Assert.Empty(second.Results);
        Assert.Equal(ModeCompareStop.Failed, second.Stop);
        Assert.False(runner.IsRunning);
        Assert.Equal([PowerModeState.Quiet, PowerModeState.Balance], laptop.Set);   // only the first test switched
    }

    // ---- The real CPU load ----

    [Fact]
    public void TheLoad_KeepsItsThreadsBusy_AndStopsWhenDisposed()
    {
        var load = new CpuLoad(2);
        Assert.Equal(2, load.ThreadCount);

        var waited = SpinWait.SpinUntil(() => load.Rounds > 4, TimeSpan.FromSeconds(10));
        load.Dispose();
        var afterStop = load.Rounds;
        Thread.Sleep(100);

        Assert.True(waited);
        Assert.Equal(afterStop, load.Rounds);
    }

    // ---- The table ----

    [Fact]
    public void TheTable_ShowsValues_AndMissingOnesAsADash()
    {
        var row = ModeCompareText.Row(new ModeCompareResult(PowerModeState.Performance, 54.25, 92.4, null, 5100, ModeCompareStop.TooHot), "Performance", TemperatureUnit.C);

        Assert.Equal(ModeCompareText.Header().Length, row.Length);
        Assert.Equal("Performance", row[0]);
        Assert.Contains("W", row[1]);
        Assert.Contains("92", row[2]);
        Assert.Equal(ModeCompareText.NotRead, row[3]);
        Assert.Contains("5100", row[4]);
        Assert.Equal(Resource.ModeCompare_Stop_TooHot, row[5]);
    }

    [Fact]
    public void TheLineAfterTheTest_SaysWhatHappened()
    {
        var done = new ModeCompareResult(PowerModeState.Quiet, 20, 70, 3000, 3000, ModeCompareStop.Completed);

        Assert.Equal(Resource.ModeCompare_NeedsCharger, ModeCompareText.Summary(new ModeCompareRun([], ModeCompareStop.OnBattery)));
        Assert.Equal(Resource.ModeCompare_AlreadyRunning, ModeCompareText.Summary(new ModeCompareRun([], ModeCompareStop.Failed)));
        Assert.Equal(Resource.ModeCompare_Done, ModeCompareText.Summary(new ModeCompareRun([done], ModeCompareStop.Completed)));
        Assert.Contains(Resource.ModeCompare_ModePutBack, ModeCompareText.Summary(new ModeCompareRun([done], ModeCompareStop.Cancelled)));
    }

    /// <summary>Reports on the caller's thread (Progress&lt;T&gt; posts later, which would let the load run on).</summary>
    private sealed class SynchronousProgress(Action<ModeCompareProgress> report) : IProgress<ModeCompareProgress>
    {
        public void Report(ModeCompareProgress value) => report(value);
    }
}
