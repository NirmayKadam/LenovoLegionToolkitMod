using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.Integrations;

/// <summary>
/// Shows the fans and the battery temperature in HWiNFO, through HWiNFO's custom sensors (registry values it reads).
/// Since 30 Nov it works only while HWiNFO is running (it used to read the fans through the firmware and write the
/// registry every 2 s for the whole session, HWiNFO open or not), writes a value only when it changed, and keeps going
/// after a failed read (one failure used to end it silently until Indra restarted).
/// </summary>
public class HWiNFOIntegration
{
    private const string CUSTOM_SENSOR_HIVE = "HKEY_CURRENT_USER";
    private const string CUSTOM_SENSOR_PATH = @"Software\HWiNFO64\Sensors\Custom";
    private const string CUSTOM_SENSOR_GROUP_NAME = "Lenovo Legion Toolkit";
    private const string SENSOR_TYPE_FAN = "Fan";
    private const string SENSOR_TYPE_TEMP = "Temp";
    private const string CPU_FAN_SENSOR_NAME = "CPU Fan";
    private const string GPU_FAN_SENSOR_NAME = "GPU Fan";
    private const string BATTERY_TEMP_SENSOR_NAME = "Battery Temperature";

    /// <summary>HWiNFO's own process names (64-bit, 32-bit, and the plain name of newer builds).</summary>
    internal static readonly IReadOnlyList<string> ProcessNames = ["HWiNFO64", "HWiNFO32", "HWiNFO"];

    private readonly IntegrationsSettings _settings;
    private readonly Func<Task<FanSpeedTable>> _readFans;
    private readonly Func<double?> _readBatteryTemperature;
    private readonly Func<bool> _isHWiNFORunning;
    private readonly Action<string, string, object> _write;
    private readonly Action _clear;
    private readonly RepeatedErrorFilter _errors = new();

    /// <summary>The value last written per registry key, so an unchanged value isn't written again.</summary>
    private readonly Dictionary<string, string> _written = [];

    private CancellationTokenSource? _cts;
    private Task? _refreshTask;

    /// <summary>How often values are written while HWiNFO runs (HWiNFO reads its custom sensors every 2 s by default).</summary>
    internal TimeSpan RefreshInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How often Indra looks for HWiNFO while it isn't running.</summary>
    internal TimeSpan WaitInterval { get; init; } = TimeSpan.FromSeconds(10);

    public HWiNFOIntegration(SensorsController sensorController, IntegrationsSettings settings)
        : this(settings,
            async () =>
            {
                _ = await sensorController.GetControllerAsync().ConfigureAwait(false);
                return await sensorController.GetFanSpeedsAsync().ConfigureAwait(false);
            },
            Battery.GetBatteryTemperatureC,
            IsAnyProcessRunning,
            (key, valueName, value) => Registry.SetValue(CUSTOM_SENSOR_HIVE, key, valueName, value),
            ClearRegistry)
    {
    }

    /// <summary>For tests: where the readings come from, whether HWiNFO runs, and where values go.</summary>
    internal HWiNFOIntegration(IntegrationsSettings settings, Func<Task<FanSpeedTable>> readFans, Func<double?> readBatteryTemperature,
        Func<bool> isHWiNFORunning, Action<string, string, object> write, Action clear)
    {
        _settings = settings;
        _readFans = readFans;
        _readBatteryTemperature = readBatteryTemperature;
        _isHWiNFORunning = isHWiNFORunning;
        _write = write;
        _clear = clear;
    }

    public async Task StartStopIfNeededAsync()
    {
        await StopAsync().ConfigureAwait(false);

        if (!_settings.Store.HWiNFO)
            return;

        Log.Instance.Trace($"Starting...");

        _cts = new();
        _refreshTask = RefreshLoopAsync(_cts.Token);

        Log.Instance.Trace($"Started.");
    }

    public async Task StopAsync()
    {
        Log.Instance.Trace($"Stopping...");

        if (_cts is not null)
            await _cts.CancelAsync().ConfigureAwait(false);

        if (_refreshTask is not null)
            await _refreshTask.ConfigureAwait(false);

        _cts = null;
        _refreshTask = null;
        lock (_written)
            _written.Clear();

        _clear();

        Log.Instance.Trace($"Stopped.");
    }

    /// <summary>True between the start of the loop and its end (tests).</summary>
    internal bool IsLoopRunning => _refreshTask is { IsCompleted: false };

    /// <summary>How many times values were read and written (tests).</summary>
    internal int Rounds { get; private set; }

    private async Task RefreshLoopAsync(CancellationToken token)
    {
        var wasRunning = false;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var running = SafeIsRunning();
                if (running != wasRunning)
                {
                    Log.Instance.Trace($"HWiNFO {(running ? "is running: showing values in it" : "isn't running: waiting for it")}.");
                    wasRunning = running;
                    if (running)
                        lock (_written)
                            _written.Clear();   // HWiNFO may have been restarted: names and values are written again
                }

                if (running)
                    await RoundAsync().ConfigureAwait(false);

                await Task.Delay(running ? RefreshInterval : WaitInterval, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
    }

    private bool SafeIsRunning()
    {
        try
        {
            return _isHWiNFORunning();
        }
        catch (Exception ex)
        {
            if (_errors.ShouldLog("running " + ex.GetType().Name))
                Log.Instance.Trace($"Couldn't tell whether HWiNFO is running; assuming it is.", ex);
            return true;
        }
    }

    /// <summary>One read and write. A failure is logged once (not every 2 s) and the next round tries again.</summary>
    internal async Task RoundAsync()
    {
        try
        {
            var fans = await _readFans().ConfigureAwait(false);

            foreach (var fan in fans.SystemFans)
            {
                if (fan.Speed < 0)
                    continue;

                SetValue(SENSOR_TYPE_FAN, fan.DisplayNumber + 1, $"System Fan {fan.DisplayNumber}", fan.Speed);
            }

            SetValue(SENSOR_TYPE_FAN, 0, CPU_FAN_SENSOR_NAME, fans.CpuFanSpeed);
            SetValue(SENSOR_TYPE_FAN, 1, GPU_FAN_SENSOR_NAME, fans.GpuFanSpeed);

            var batteryTemp = _readBatteryTemperature();
            var batteryTempString = batteryTemp.HasValue
                ? batteryTemp.Value.ToString(new NumberFormatInfo { NumberDecimalSeparator = "." })
                : string.Empty;
            SetValue(SENSOR_TYPE_TEMP, 0, BATTERY_TEMP_SENSOR_NAME, batteryTempString);

            Rounds++;
            _errors.Reset();
        }
        catch (Exception ex)
        {
            if (_errors.ShouldLog(ex.GetType().Name + ex.Message))
                Log.Instance.Trace($"Failed to set values; trying again next round.", ex);
        }
    }

    private void SetValue<T>(string type, int index, string name, T value) where T : notnull
    {
        var key = $@"{CUSTOM_SENSOR_PATH}\{CUSTOM_SENSOR_GROUP_NAME}\{type}{index}";
        var text = Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

        bool first, changed;
        lock (_written)
        {
            first = !_written.TryGetValue(key, out var last);
            changed = first || last != text;
            if (changed)
                _written[key] = text;
        }

        if (changed)
            _write(key, "Value", value);
        if (first)
            _write(key, "Name", name);
    }

    private static bool IsAnyProcessRunning()
    {
        foreach (var name in ProcessNames)
        {
            var processes = Process.GetProcessesByName(name);
            try
            {
                if (processes.Length > 0)
                    return true;
            }
            finally
            {
                foreach (var process in processes)
                    process.Dispose();
            }
        }

        return false;
    }

    private static void ClearRegistry()
    {
        try
        {
            Registry.Delete(CUSTOM_SENSOR_HIVE, $@"{CUSTOM_SENSOR_PATH}\{CUSTOM_SENSOR_GROUP_NAME}");
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to clear values.", ex);
        }
    }
}
