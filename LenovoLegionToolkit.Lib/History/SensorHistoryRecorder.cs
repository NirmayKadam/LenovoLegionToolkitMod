using System;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.History;

/// <summary>
/// Writes a reading to the history every <see cref="Interval"/> while the user has the history on (Round F5; off by
/// default). It reads the same sensors as the Dashboard (Lenovo's WMI, which never wakes a sleeping GPU: the GPU then
/// reads -1) and the power mode. Nothing is sent anywhere.
/// </summary>
public sealed class SensorHistoryRecorder(SensorsController sensors, PowerModeFeature powerMode)
{
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    private readonly object _lock = new();
    private readonly RepeatedErrorFilter _errors = new();
    private CancellationTokenSource? _cts;

    /// <summary>Where the readings go (tests use a temporary folder).</summary>
    internal SensorHistoryStore Store { get; set; } = SensorHistoryStore.Default;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
                return _cts is not null;
        }
    }

    /// <summary>Starts or stops recording to match the setting. Safe to call again with the same value.</summary>
    public void Apply(bool on)
    {
        CancellationTokenSource? stop = null;
        lock (_lock)
        {
            if (on && _cts is null)
            {
                _cts = new CancellationTokenSource();
                var token = _cts.Token;
                _ = Task.Run(() => LoopAsync(token), token);
                Log.Instance.Trace($"Sensor history: recording every {Interval.TotalSeconds:0} s.");
            }
            else if (!on && _cts is not null)
            {
                stop = _cts;
                _cts = null;
                Log.Instance.Trace($"Sensor history: stopped.");
            }
        }

        stop?.Cancel();
    }

    private async Task LoopAsync(CancellationToken token)
    {
        try
        {
            Store.Prune();
            if (!await sensors.IsSupportedAsync().ConfigureAwait(false))
            {
                Log.Instance.Trace($"Sensor history: the sensors aren't supported here; nothing is recorded.");
                return;
            }

            while (!token.IsCancellationRequested)
            {
                await RecordOnceAsync().ConfigureAwait(false);
                await Task.Delay(Interval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Turned off.
        }
    }

    /// <summary>One reading; a failure is logged once (the same failure isn't repeated) and the loop carries on.</summary>
    internal async Task RecordOnceAsync()
    {
        try
        {
            var data = await sensors.GetDataAsync().ConfigureAwait(false);
            var mode = -1;
            try
            {
                mode = (int)await powerMode.GetStateAsync().ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Recorded without the power mode.
            }

            Store.Append(new HistorySample(DateTime.UtcNow, data.CPU.Temperature, data.GPU.Temperature, data.CPU.FanSpeed, data.GPU.FanSpeed,
                data.CPU.Utilization, data.GPU.Utilization, mode));
            _errors.Reset();
        }
        catch (Exception ex)
        {
            if (_errors.ShouldLog(ex.GetType().Name + ex.Message))
                Log.Instance.Trace($"Sensor history: a reading failed.", ex);
        }
    }
}
