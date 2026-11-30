using System;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.ModeCompare;

/// <summary>
/// The real hardware for the mode compare test (Round F7): the power mode through the same switch as Fn+Q, the CPU
/// temperature and fan speed from Lenovo's WMI (as the Dashboard), and CPU watts and clocks from the detailed sensors when
/// they're available (not while game-safe mode has paused them; those columns then show "—").
/// </summary>
public sealed class ModeCompareHardware(PowerModeFeature powerMode, SensorsController sensors, SensorsGroupController detailed) : IModeCompareHardware
{
    private bool _detailedAvailable;

    /// <summary>The power modes this laptop offers. Also sets up the detailed sensors (called first by the runner).</summary>
    public async Task<PowerModeState[]> GetModesAsync()
    {
        try
        {
            var state = await detailed.IsSupportedAsync().ConfigureAwait(false);
            _detailedAvailable = state is LibreHardwareMonitorInitialState.Initialized or LibreHardwareMonitorInitialState.Success;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Mode compare test: detailed sensors aren't available; watts and clocks won't be shown.", ex);
            _detailedAvailable = false;
        }

        return await powerMode.GetAllStatesAsync().ConfigureAwait(false);
    }

    public Task<PowerModeState> GetModeAsync() => powerMode.GetStateAsync();

    public Task SetModeAsync(PowerModeState mode) => powerMode.SetStateAsync(mode);

    public async Task<bool> IsOnAcAsync() => await Power.IsPowerAdapterConnectedAsync().ConfigureAwait(false) != PowerAdapterStatus.Disconnected;

    public async Task<ModeCompareReading> ReadAsync()
    {
        var data = await sensors.GetDataAsync().ConfigureAwait(false);
        double watts = -1, mhz = -1;
        if (_detailedAvailable && !detailed.IsPaused)
        {
            var snapshot = detailed.Snapshot;
            watts = snapshot[SensorItem.CpuPower];
            mhz = detailed.GetCpuFrequency(snapshot);
        }

        return new ModeCompareReading(data.CPU.Temperature, watts, mhz, data.CPU.FanSpeed);
    }

    public IDisposable StartLoad()
    {
        var subscription = _detailedAvailable ? detailed.Subscribe(TimeSpan.FromSeconds(1), HardwareUpdateScope.Cpu) : null;
        var load = new CpuLoad(Environment.ProcessorCount);
        return new LambdaDisposable(() =>
        {
            load.Dispose();
            subscription?.Dispose();
        });
    }
}
