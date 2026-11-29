using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Resources;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.SoftwareDisabler;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.System.Management;
using LenovoLegionToolkit.Lib.Utils;
using NvAPIWrapper.GPU;
using NvAPIWrapper.Native.Exceptions;

namespace LenovoLegionToolkit.Lib.Controllers.GodMode;

/// <summary>
/// The firmware took the fan table write without an error, but the table it reports afterwards is a different
/// one. Distinct from a failed call, which says nothing about whether the firmware accepts the table.
/// </summary>
public class FanTableNotKeptException(string message) : Exception(message);

public class GodModeController : IGodModeController
{
    private readonly GodModeSettings settings;
    private readonly IGodModeFirmware firmware;

    public GodModeController(
        GodModeSettings settings,
        VantageDisabler vantageDisabler,
        LegionZoneDisabler legionZoneDisabler,
        LegionSpaceDisabler legionSpaceDisabler)
        : this(settings, new WmiGodModeFirmware(vantageDisabler, legionZoneDisabler, legionSpaceDisabler)) { }

    /// <summary>Takes the laptop side directly, so tests can script it and record what is sent.</summary>
    internal GodModeController(GodModeSettings settings, IGodModeFirmware firmware)
    {
        this.settings = settings;
        this.firmware = firmware;
    }

    private const uint CAPABILITY_ID_MASK = 0xFFFF00FF;
    private const int BIOS_OC_MODE_ENABLED = 3;

    // The fixed ranges of the AMD overclocking values (the same ones the God Mode window offers).
    private const int AMD_PBO_SCALER_MAX = 7;
    private const int AMD_PBO_BOOST_MAX = 200;
    private const int AMD_CURVE_OPTIMIZER_MAX = 20;

    public event EventHandler<Guid>? PresetChanged;

    private readonly SemaphoreSlim _applyLock = new(1, 1);
    private GodModePlatformConfiguration? _config;
    private MachineInformation? _mi;
    private bool _hasCapabilityErrors;
    private bool? _pcfAvailable;

    public bool HasCapabilityErrors() => _hasCapabilityErrors;

    #region Software Disablers

    public async Task<SoftwareStatuses> GetSoftwareStatusesAsync()
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);
        var needsSpace = config.Platform == GodModePlatform.Legion && mi.SmartFanVersion >= 8;
        var needsZone = config.Platform != GodModePlatform.NonGaming;

        var vantageStatus = await firmware.GetVantageStatusAsync().ConfigureAwait(false);
        var legionSpaceStatus = needsSpace ? await firmware.GetLegionSpaceStatusAsync().ConfigureAwait(false) : SoftwareStatus.NotFound;
        var legionZoneStatus = needsZone ? await firmware.GetLegionZoneStatusAsync().ConfigureAwait(false) : SoftwareStatus.NotFound;

        return new(
            Vantage: vantageStatus,
            LegionSpace: legionSpaceStatus,
            LegionZone: legionZoneStatus);
    }

    public Task<bool> NeedsVantageDisabledAsync() => Task.FromResult(true);

    public async Task<bool> NeedsLegionZoneDisabledAsync()
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        if (config.Platform == GodModePlatform.NonGaming)
            return false;
        return true;
    }

    public async Task<bool> NeedsLegionSpaceDisabledAsync()
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        if (config.Platform is GodModePlatform.LegacyLegion or GodModePlatform.NonGaming)
            return false;
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);
        return mi.SmartFanVersion >= 8;
    }

    #endregion

    #region Active Preset

    public Task<Guid> GetActivePresetIdAsync() => Task.FromResult(settings.Store.ActivePresetId);

    public Task<string?> GetActivePresetNameAsync()
    {
        var store = settings.Store;
        var name = store.Presets
            .Where(p => p.Key == store.ActivePresetId)
            .Select(p => p.Value.Name)
            .FirstOrDefault();
        return Task.FromResult(name);
    }

    public async Task<(Guid, GodModeSettings.GodModeSettingsStore.Preset)> GetActivePresetAsync()
    {
        if (!IsValidStore(settings.Store))
        {
            Log.Instance.Trace($"Invalid store, generating default one.");
            var state = await GetStateAsync().ConfigureAwait(false);
            await SetStateAsync(state).ConfigureAwait(false);
        }

        var activePresetId = settings.Store.ActivePresetId;
        var presets = settings.Store.Presets;

        if (presets.TryGetValue(activePresetId, out var activePreset))
        {
            return (activePresetId, activePreset);
        }

        throw new InvalidOperationException($"Preset with ID {activePresetId} not found");
    }

    public virtual async Task<Dictionary<Guid, GodModeSettings.GodModeSettingsStore.Preset>> GetGodModePresetsAsync()
    {
        return await Task.FromResult(settings.Store.Presets).ConfigureAwait(false);
    }

    #endregion

    #region State Get/Set

    public async Task<GodModeState> GetStateAsync()
    {
        Log.Instance.Trace($"Getting state...");

        var store = settings.Store;
        var config = await GetConfigAsync().ConfigureAwait(false);
        var defaultState = await GetDefaultStateAsync(config).ConfigureAwait(false);

        if (!IsValidStore(store))
        {
            Log.Instance.Trace($"Loading default state...");

            var id = Guid.NewGuid();
            return new GodModeState
            {
                ActivePresetId = id,
                Presets = new Dictionary<Guid, GodModePreset> { { id, defaultState } }.AsReadOnlyDictionary()
            };
        }

        Log.Instance.Trace($"Loading state from store...");
        return await LoadStateFromStoreAsync(store, defaultState).ConfigureAwait(false);
    }

    public Task SetStateAsync(GodModeState state)
    {
        Log.Instance.Trace($"Setting state...");

        var activePresetId = state.ActivePresetId;
        var presets = new Dictionary<Guid, GodModeSettings.GodModeSettingsStore.Preset>();
        var stored = settings.Store.Presets;

        foreach (var (id, preset) in state.Presets)
        {
            // A state is built by reading the firmware. A value that read couldn't give back (the fan table read
            // failing after a wake, a range the firmware didn't report) comes back empty; saving it as empty erased
            // the saved fan curve or limit of every preset. What couldn't be read keeps its saved value.
            var old = stored.GetValueOrDefault(id);

            presets.Add(id, new()
            {
                Name = preset.Name,
                CPULongTermPowerLimit = preset.CPULongTermPowerLimit ?? old?.CPULongTermPowerLimit,
                CPUShortTermPowerLimit = preset.CPUShortTermPowerLimit ?? old?.CPUShortTermPowerLimit,
                CPUPeakPowerLimit = preset.CPUPeakPowerLimit ?? old?.CPUPeakPowerLimit,
                CPUCrossLoadingPowerLimit = preset.CPUCrossLoadingPowerLimit ?? old?.CPUCrossLoadingPowerLimit,
                CPUPL2Tau = preset.CPUPL2Tau ?? old?.CPUPL2Tau,
                APUsPPTPowerLimit = preset.APUsPPTPowerLimit ?? old?.APUsPPTPowerLimit,
                CPUTemperatureLimit = preset.CPUTemperatureLimit ?? old?.CPUTemperatureLimit,
                GPUPowerBoost = preset.GPUPowerBoost ?? old?.GPUPowerBoost,
                GPUConfigurableTGP = preset.GPUConfigurableTGP ?? old?.GPUConfigurableTGP,
                GPUTemperatureLimit = preset.GPUTemperatureLimit ?? old?.GPUTemperatureLimit,
                GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline = preset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline ?? old?.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline,
                GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI = preset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI ?? old?.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI,
                GPUToCPUDynamicBoost = preset.GPUToCPUDynamicBoost ?? old?.GPUToCPUDynamicBoost,
                FanTable = preset.FanTableInfo?.Table ?? old?.FanTable,
                FanFullSpeed = preset.FanFullSpeed ?? old?.FanFullSpeed,
                MinValueOffset = preset.MinValueOffset,
                MaxValueOffset = preset.MaxValueOffset,
                PrecisionBoostOverdriveScaler = preset.PrecisionBoostOverdriveScaler ?? old?.PrecisionBoostOverdriveScaler,
                PrecisionBoostOverdriveBoostFrequency = preset.PrecisionBoostOverdriveBoostFrequency ?? old?.PrecisionBoostOverdriveBoostFrequency,
                AllCoreCurveOptimizer = preset.AllCoreCurveOptimizer ?? old?.AllCoreCurveOptimizer,
                EnableAllCoreCurveOptimizer = preset.EnableAllCoreCurveOptimizer,
                EnableOverclocking = preset.EnableOverclocking,
                Overrides = new Dictionary<PowerOverrideKey, string>(preset.Overrides ?? []),
            });
        }

        settings.Store.ActivePresetId = activePresetId;
        settings.Store.Presets = presets;
        settings.SynchronizeStore();

        Log.Instance.Trace($"State saved.");
        return Task.CompletedTask;
    }

    #endregion

    #region Apply State

    public async Task ApplyStateAsync()
        => await ApplyStateWithResultAsync().ConfigureAwait(false);

    public async Task<(bool Applied, SoftwareStatuses Software)> ApplyStateWithResultAsync(GodModeState? state = null)
    {
        await _applyLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (state.HasValue)
                await SetStateAsync(state.Value).ConfigureAwait(false);

            var config = await GetConfigAsync().ConfigureAwait(false);
            var statuses = await GetSoftwareStatusesAsync().ConfigureAwait(false);
            var applied = config.Platform == GodModePlatform.LegacyLegion
                ? await ApplyStateLegacyAsync(statuses).ConfigureAwait(false)
                : await ApplyStateDataDrivenAsync(config, statuses).ConfigureAwait(false);

            return (applied, statuses);
        }
        finally
        {
            _applyLock.Release();
        }
    }

    private async Task<bool> ApplyStateLegacyAsync(SoftwareStatuses statuses)
    {
        if (statuses.LegionZone == SoftwareStatus.Enabled)
        {
            Log.Instance.Trace($"Can't correctly apply state when Legion Zone is running.");
            return false;
        }

        Log.Instance.Trace($"Applying state...");

        var (presetId, preset) = await GetActivePresetAsync().ConfigureAwait(false);
        var fanTable = preset.FanTable ?? await GetDefaultFanTableAsync().ConfigureAwait(false);
        var fanFullSpeed = preset.FanFullSpeed ?? false;

        // The values that are sent come from here, not straight from the settings file: each one has been
        // put through the firmware's own range (see GetRangeCheckedPresetAsync).
        var checkedPreset = await GetRangeCheckedPresetAsync(presetId).ConfigureAwait(false);

        var cpuSettings = new (string Name, StepperValue? Value, Func<int, Task> Set)[]
        {
            ("cpuLongTermPowerLimit", OnlyIfSaved(preset.CPULongTermPowerLimit, checkedPreset?.CPULongTermPowerLimit), WMI.LenovoCpuMethod.CPUSetLongTermPowerLimitAsync),
            ("cpuShortTermPowerLimit", OnlyIfSaved(preset.CPUShortTermPowerLimit, checkedPreset?.CPUShortTermPowerLimit), WMI.LenovoCpuMethod.CPUSetShortTermPowerLimitAsync),
            ("cpuPeakPowerLimit", OnlyIfSaved(preset.CPUPeakPowerLimit, checkedPreset?.CPUPeakPowerLimit), v => WMI.LenovoCpuMethod.CPUSetPeakPowerLimitAsync(v)),
            ("cpuCrossLoadingPowerLimit", OnlyIfSaved(preset.CPUCrossLoadingPowerLimit, checkedPreset?.CPUCrossLoadingPowerLimit), v => WMI.LenovoCpuMethod.CPUSetCrossLoadingPowerLimitAsync(v)),
            ("apuSPPTPowerLimit", OnlyIfSaved(preset.APUsPPTPowerLimit, checkedPreset?.APUsPPTPowerLimit), v => WMI.LenovoCpuMethod.SetAPUSPPTPowerLimitAsync(v)),
            ("cpuTemperatureLimit", OnlyIfSaved(preset.CPUTemperatureLimit, checkedPreset?.CPUTemperatureLimit), v => WMI.LenovoCpuMethod.CPUSetTemperatureControlAsync(v)),
        };

        var gpuSettings = new (string Name, StepperValue? Value, Func<int, Task> Set)[]
        {
            ("gpuPowerBoost", OnlyIfSaved(preset.GPUPowerBoost, checkedPreset?.GPUPowerBoost), v => WMI.LenovoGpuMethod.GPUSetPPABPowerLimitAsync(v)),
            ("gpuConfigurableTgp", OnlyIfSaved(preset.GPUConfigurableTGP, checkedPreset?.GPUConfigurableTGP), v => WMI.LenovoGpuMethod.GPUSetCTGPPowerLimitAsync(v)),
            ("gpuTemperatureLimit", OnlyIfSaved(preset.GPUTemperatureLimit, checkedPreset?.GPUTemperatureLimit), v => WMI.LenovoGpuMethod.GPUSetTemperatureLimitAsync(v)),
        };

        // If a limit can't be set, no further limits are written (as before), but the fan step below still
        // runs, so raised limits are never left without the preset's fan settings. The error is raised after it.
        ExceptionDispatchInfo? limitFailure = null;
        try
        {
            foreach (var (name, value, set) in cpuSettings)
            {
                await TryApplyAsync(name, value, set, rethrow: true).ConfigureAwait(false);
            }

            foreach (var (name, value, set) in gpuSettings)
            {
                await TryApplyAsync(name, value, set, rethrow: false).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            limitFailure = ExceptionDispatchInfo.Capture(ex);
        }

        await ApplyFanLegacyAsync(fanTable, fanFullSpeed).ConfigureAwait(false);

        limitFailure?.Throw();

        await RaisePresetChanged(presetId, statuses.Vantage).ConfigureAwait(false);
        Log.Instance.Trace($"State applied. [name={preset.Name}, id={presetId}]");
        return true;
    }

    private static async Task TryApplyAsync(string name, StepperValue? value, Func<int, Task> set, bool rethrow)
    {
        if (value == null)
            return;
        try
        {
            Log.Instance.Trace($"Applying {name}: {value}");
            await set(value.Value.Value).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Apply failed. [setting={name}]", ex);
            if (rethrow)
            {
                throw;
            }
        }
    }

    private async Task ApplyFanLegacyAsync(FanTable fanTable, bool fanFullSpeed)
    {
        if (fanFullSpeed)
        {
            try
            {
                Log.Instance.Trace($"Applying Fan Full Speed...");
                await WMI.LenovoFanMethod.FanSetFullSpeedAsync(1).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Apply failed. [setting=fanFullSpeed]", ex);
                throw;
            }
        }
        else
        {
            try
            {
                Log.Instance.Trace($"Making sure Fan Full Speed is false...");
                await WMI.LenovoFanMethod.FanSetFullSpeedAsync(0).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Apply failed. [setting=fanFullSpeed]", ex);
                throw;
            }

            try
            {
                Log.Instance.Trace($"Applying Fan Table {fanTable}...");
                if (!await IsValidFanTableAsync(fanTable).ConfigureAwait(false))
                {
                    Log.Instance.Trace($"Fan table invalid, replacing with default...");
                    fanTable = await GetDefaultFanTableAsync().ConfigureAwait(false);
                }
                await WMI.LenovoFanMethod.FanSetTableAsync(fanTable.GetBytes()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Apply failed. [setting=fanTable]", ex);
                throw;
            }
        }
    }

    private async Task<bool> ApplyStateDataDrivenAsync(GodModePlatformConfiguration config, SoftwareStatuses statuses)
    {
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);

        var (vantageStatus, legionSpaceStatus, legionZoneStatus) = statuses;

        if (vantageStatus == SoftwareStatus.Enabled)
        {
            Log.Instance.Trace($"Can't correctly apply state when Vantage is running.");
            return false;
        }

        if (config.Platform == GodModePlatform.Legion)
        {
            if (mi.SmartFanVersion >= 8)
            {
                if (legionSpaceStatus == SoftwareStatus.Enabled)
                {
                    Log.Instance.Trace($"Can't correctly apply state when Legion Space is running.");
                    return false;
                }
            }

            if (legionZoneStatus == SoftwareStatus.Enabled)
            {
                Log.Instance.Trace($"Can't correctly apply state when Legion Zone is running.");
                return false;
            }
        }

        Log.Instance.Trace($"Applying state...");

        var (presetId, preset) = await GetActivePresetAsync().ConfigureAwait(false);

        var defaultPresets = await GetDefaultsInOtherPowerModesAsync().ConfigureAwait(false);
        var defaultPerformancePreset = mi.Properties.SupportsExtremeMode
            ? defaultPresets.GetValueOrNull(PowerModeState.Extreme)
            : defaultPresets.GetValueOrNull(PowerModeState.Performance);

        var failAllowedIds = config.Capabilities
            .Where(c => c.FailAllowed)
            .Select(c => c.RawId)
            .ToHashSet();

        var fanTable = preset.FanTable ?? await GetDefaultFanTableAsync().ConfigureAwait(false);
        var fanFullSpeed = preset.FanFullSpeed ?? false;

        // The values that are sent come from here, not straight from the settings file: each one has been
        // put through the firmware's own range (see GetRangeCheckedPresetAsync).
        var checkedPreset = await GetRangeCheckedPresetAsync(presetId).ConfigureAwait(false);

        // If a limit can't be set, no further limits are written (as before), but the fan step below still
        // runs, so raised limits are never left without the preset's fan settings. The error is raised after it.
        ExceptionDispatchInfo? limitFailure = null;

        foreach (var cap in config.Capabilities)
        {
            // Fan full speed is an on/off switch with no range; everything else is range-checked. A setting the
            // preset doesn't save goes the "default" way below, as before, instead of resending a read-back value.
            var stepperValue = cap.PropertyName == nameof(GodModePreset.FanFullSpeed)
                ? GetStepperValueForStorePreset(preset, cap.PropertyName)
                : OnlyIfSaved(GetStepperValueForStorePreset(preset, cap.PropertyName), GetStepperValueForPreset(checkedPreset, cap.PropertyName));

            if (stepperValue is null && GetStepperValueForStorePreset(preset, cap.PropertyName) is { } saved)
                Log.Instance.Trace($"Not applying saved {cap.PropertyName}={saved.Value}: its allowed range couldn't be read from the firmware.");

            var value = stepperValue?.Value;
            var defaultValue = GetDefaultValueFromDefaults(defaultPerformancePreset, cap.PropertyName);

            if (value.HasValue)
            {
                try
                {
                    Log.Instance.Trace($"Applying {cap.PropertyName} (0x{cap.RawId:X}): {value}...");

                    if (cap.CapabilityId.Equals(NonGamingCapabilityID.GPUConfigurableTGP) && config.Platform == GodModePlatform.NonGaming)
                    {
                        // NonGaming cTGP is written as an offset from the lowest step (55 W, see
                        // GodModePlatformConfiguration). Same value as the previous literal 55.
                        // Note: reads are not converted back the same way; unconfirmed on hardware.
                        value -= cap.Steps[0];
                    }

                    await SetCapabilityValueAsync(cap, value.Value, config.CapabilityIdMask).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Failed to apply {cap.PropertyName} ({cap.RawId:X}). [value={value}]", ex);
                    if (!failAllowedIds.Contains(cap.RawId))
                    {
                        limitFailure = ExceptionDispatchInfo.Capture(ex);
                        break;
                    }
                }
            }
            else if (defaultValue.HasValue)
            {
                try
                {
                    Log.Instance.Trace($"Applying default {cap.PropertyName} ({cap.RawId:X}): {defaultValue}...");
                    await SetCapabilityValueAsync(cap, defaultValue.Value, config.CapabilityIdMask).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Failed to apply default {cap.PropertyName} ({cap.RawId:X}). [value={defaultValue}]", ex);
                    if (!failAllowedIds.Contains(cap.RawId))
                    {
                        limitFailure = ExceptionDispatchInfo.Capture(ex);
                        break;
                    }
                }
            }
        }

        if (limitFailure is not null)
            Log.Instance.Trace($"A limit couldn't be set; applying the fan settings before reporting it.");

        if (preset.FanTable != null && config.Platform != GodModePlatform.NonGaming)
        {
            await ApplyFanSettingsAsync(config, fanTable, fanFullSpeed).ConfigureAwait(false);
        }

        limitFailure?.Throw();

        if (config.Platform == GodModePlatform.Legion)
        {
            await ApplyOcIfNeededAsync(preset).ConfigureAwait(false);
        }

        await RaisePresetChanged(presetId, vantageStatus).ConfigureAwait(false);
        Log.Instance.Trace($"State applied. [name={preset.Name}, id={presetId}]");
        return true;
    }

    private async Task ApplyFanSettingsAsync(GodModePlatformConfiguration config, FanTable fanTable, bool fanFullSpeed)
    {
        if (fanFullSpeed)
        {
            try
            {
                Log.Instance.Trace($"Applying Fan Full Speed...");
                await SetFanFullSpeedAsync(config, true).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Apply failed. [setting=fanFullSpeed]", ex);
                throw;
            }
        }
        else
        {
            try
            {
                Log.Instance.Trace($"Making sure Fan Full Speed is false...");
                await SetFanFullSpeedAsync(config, false).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Apply failed. [setting=fanFullSpeed]", ex);
                throw;
            }

            try
            {
                Log.Instance.Trace($"Waiting for power mode set successfully...");
                await firmware.DelayAsync(TimeSpan.FromMilliseconds(10)).ConfigureAwait(false);

                Log.Instance.Trace($"Applying Fan Table {fanTable}...");
                if (!await IsValidFanTableAsync(fanTable).ConfigureAwait(false))
                {
                    Log.Instance.Trace($"Fan table invalid, replacing with default...");
                    fanTable = await GetDefaultFanTableAsync().ConfigureAwait(false);
                }

                await SetFanTableWithVerifyAsync(fanTable).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Apply failed. [setting=fanTable]", ex);
                throw;
            }
        }
    }

    private async Task ApplyOcIfNeededAsync(GodModeSettings.GodModeSettingsStore.Preset preset)
    {
        var isOcEnabled = await IsBiosOcEnabledAsync().ConfigureAwait(false);

        if (isOcEnabled && preset.EnableOverclocking == true)
        {
            await firmware.SetFeatureValueAsync((uint)CapabilityID.CPUOverclockingEnable, 1).ConfigureAwait(false);

            // Each value is held to its fixed range here too, not only in the window, so a hand-edited settings
            // file can't send something outside it.
            if (preset.PrecisionBoostOverdriveScaler is { } pboScaler)
            {
                Log.Instance.Trace($"Applying PrecisionBoostOverdriveScaler: {pboScaler}...");
                await firmware.SetCpuOcDataAsync(17, (uint)CPUOverclockingID.PrecisionBoostOverdriveScaler, Math.Clamp(pboScaler.Value, 1, AMD_PBO_SCALER_MAX)).ConfigureAwait(false);
            }
            if (preset.PrecisionBoostOverdriveBoostFrequency is { } pboFreq)
            {
                Log.Instance.Trace($"Applying PrecisionBoostOverdriveBoostFrequency: {pboFreq}...");
                await firmware.SetCpuOcDataAsync(17, (uint)CPUOverclockingID.PrecisionBoostOverdriveBoostFrequency, Math.Clamp(pboFreq.Value, 0, AMD_PBO_BOOST_MAX)).ConfigureAwait(false);
            }
            if (preset.AllCoreCurveOptimizer is { } coreCurve && preset.EnableAllCoreCurveOptimizer == true)
            {
                Log.Instance.Trace($"Applying AllCoreCurveOptimizer: {coreCurve}...");
                await firmware.SetCpuOcDataAsync(17, (uint)CPUOverclockingID.AllCoreCurveOptimizer, Math.Clamp(coreCurve.Value, 0, AMD_CURVE_OPTIMIZER_MAX)).ConfigureAwait(false);
            }
        }
        else if (isOcEnabled && preset.EnableOverclocking == false)
        {
            await firmware.SetFeatureValueAsync((uint)CapabilityID.CPUOverclockingEnable, 0).ConfigureAwait(false);
            Log.Instance.Trace($"Overclocking is disabled.");
        }
    }

    #endregion

    #region Get Default State

    private async Task<GodModePreset> GetDefaultStateAsync(GodModePlatformConfiguration config)
    {
        return config.Platform switch
        {
            GodModePlatform.LegacyLegion => await GetDefaultStateLegacyAsync().ConfigureAwait(false),
            _ => await GetDefaultStateDataDrivenAsync(config).ConfigureAwait(false),
        };
    }

    private async Task<GodModePreset> GetDefaultStateLegacyAsync()
    {
        var fanTableData = await GetFanTableDataLegacyAsync().ConfigureAwait(false);

        var preset = new GodModePreset
        {
            Name = "Default",
            CPULongTermPowerLimit = await GetCPULongTermPowerLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            CPUShortTermPowerLimit = await GetCPUShortTermPowerLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            CPUPeakPowerLimit = await GetCPUPeakPowerLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            CPUCrossLoadingPowerLimit = await GetCPUCrossLoadingPowerLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            APUsPPTPowerLimit = await GetAPUSPPTPowerLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            CPUTemperatureLimit = await GetCPUTemperatureLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            GPUPowerBoost = await GetGPUPowerBoostLegacyAsync().OrNullIfException().ConfigureAwait(false),
            GPUConfigurableTGP = await GetGPUConfigurableTGPLegacyAsync().OrNullIfException().ConfigureAwait(false),
            GPUTemperatureLimit = await GetGPUTemperatureLimitLegacyAsync().OrNullIfException().ConfigureAwait(false),
            FanTableInfo = fanTableData == null ? null : new FanTableInfo(fanTableData, await GetDefaultFanTableAsync().ConfigureAwait(false)),
            FanFullSpeed = await WMI.LenovoFanMethod.FanGetFullSpeedAsync().ConfigureAwait(false),
            MinValueOffset = 0,
            MaxValueOffset = 0
        };

        Log.Instance.Trace($"Default state retrieved (legacy): {preset}");
        return preset;
    }

    private async Task<GodModePreset> GetDefaultStateDataDrivenAsync(GodModePlatformConfiguration config)
    {
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);
        var isAmdDevice = mi.Properties.IsAmdDevice;
        var stepperValues = new Dictionary<uint, StepperValue>();

        // Reflects this read only, so a transient failure doesn't keep the warning bar open all session.
        _hasCapabilityErrors = false;

        if (config.UseCapabilityDataForDefaults)
        {
            var allCapabilityData = await firmware.ReadCapabilityDataAsync().ConfigureAwait(false);
            allCapabilityData = allCapabilityData.ToArray();

            var knownIds = config.Capabilities
                .Where(c => !IsNvApiCapability(c))
                .Select(c => c.RawId)
                .ToHashSet();
            var capabilityData = allCapabilityData
                .Where(d => knownIds.Contains((uint)d.Id))
                .ToArray();

            var allDiscreteData = await firmware.ReadDiscreteDataAsync().ConfigureAwait(false);
            allDiscreteData = allDiscreteData.ToArray();

            var discreteData = allDiscreteData
                .Where(d => knownIds.Contains((uint)d.Id))
                .GroupBy(d => d.Id, d => d.Value, (id, values) => (id, values))
                .ToDictionary(d => (uint)d.id, d => d.values.ToArray());

            foreach (var c in capabilityData)
            {
                var rawId = (uint)c.Id;
                var value = await GetValueAsync(rawId, config.CapabilityIdMask).OrNullIfException().ConfigureAwait(false) ?? c.DefaultValue;
                var steps = discreteData.GetValueOrDefault(rawId) ?? [];

                if (c.Step == 0 && steps.Length < 1)
                {
                    Log.Instance.Trace($"Skipping {rawId:X}... [defaultValue={c.DefaultValue}, min={c.Min}, max={c.Max}, step={c.Step}]");
                    continue;
                }

                Log.Instance.Trace($"Creating StepperValue {rawId:X}... [defaultValue={c.DefaultValue}, min={c.Min}, max={c.Max}, step={c.Step}, steps={string.Join(", ", steps)}]");
                stepperValues[rawId] = new StepperValue(value, c.Min, c.Max, c.Step, steps, c.DefaultValue);
            }

            foreach (var cap in config.Capabilities.Where(IsNvApiCapability))
            {
                try
                {
                    var value = await GetCapabilityValueAsync(cap, config.CapabilityIdMask).ConfigureAwait(false);
                    stepperValues[cap.RawId] = CreateCapabilityStepperValue(cap, value);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Failed to read {cap.PropertyName} via NVAPI, skipping.", ex);
                }
            }
        }
        else
        {
            foreach (var cap in config.Capabilities)
            {
                if (config.Platform == GodModePlatform.NonGaming && IsNvApiCapability(cap))
                {
                    var nativeCapability = config.Capabilities.FirstOrDefault(c =>
                        !IsNvApiCapability(c) &&
                        c.PropertyName == nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline));

                    if (nativeCapability != null && stepperValues.ContainsKey(nativeCapability.RawId))
                    {
                        Log.Instance.Trace($"Skipping {cap.PropertyName}; native capability is available.");
                        continue;
                    }
                }

                try
                {
                    var rawValue = await GetCapabilityValueAsync(cap, config.CapabilityIdMask).ConfigureAwait(false);

                    stepperValues[cap.RawId] = CreateCapabilityStepperValue(cap, rawValue);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Failed to read {cap.PropertyName} ({cap.RawId:X}), skipping.", ex);
                    if (!cap.FailAllowed)
                    {
                        _hasCapabilityErrors = true;
                    }
                }
            }
        }

        var fanTableData = await TryGetFanTableDataAsync(config).ConfigureAwait(false);

        var (pboScaler, pboFreq, coreCurve) = CreateAmdOcDefaults(isAmdDevice);
        FanTableInfo? fanTableInfo = null;
        if (fanTableData != null)
        {
            fanTableInfo = new FanTableInfo(fanTableData, await GetDefaultFanTableAsync().ConfigureAwait(false));
        }
        var fanFullSpeed = await GetFanFullSpeedAsync(config).ConfigureAwait(false);

        var enableOverclocking = false;
        var enableAllCoreCurve = false;

        if (config.Platform == GodModePlatform.Legion && isAmdDevice)
        {
            try
            {
                var ocMode = await firmware.GetFeatureValueAsync((uint)CapabilityID.CPUOverclockingEnable).ConfigureAwait(false);
                enableOverclocking = ocMode == 1;
            }
            catch { /* Ignore */ }
        }

        var preset = PopulatePreset(config, stepperValues, fanTableInfo, fanFullSpeed, 0, 0, pboScaler, pboFreq, coreCurve, enableAllCoreCurve, enableOverclocking);

        Log.Instance.Trace($"Default state retrieved: {preset}");
        return preset;
    }

    private static GodModePreset PopulatePreset(
        GodModePlatformConfiguration config,
        Dictionary<uint, StepperValue> stepperValues,
        FanTableInfo? fanTableInfo,
        bool? fanFullSpeed,
        int minValueOffset,
        int maxValueOffset,
        StepperValue? pboScaler,
        StepperValue? pboFreq,
        StepperValue? coreCurve,
        bool enableAllCoreCurve,
        bool enableOverclocking)
    {
        StepperValue? sv(uint id) => stepperValues.GetValueOrNull(id);

        return new GodModePreset
        {
            Name = "Default",
            CPULongTermPowerLimit = Sv(config, sv, nameof(GodModePreset.CPULongTermPowerLimit)),
            CPUShortTermPowerLimit = Sv(config, sv, nameof(GodModePreset.CPUShortTermPowerLimit)),
            CPUPeakPowerLimit = Sv(config, sv, nameof(GodModePreset.CPUPeakPowerLimit)),
            CPUCrossLoadingPowerLimit = Sv(config, sv, nameof(GodModePreset.CPUCrossLoadingPowerLimit)),
            CPUPL2Tau = Sv(config, sv, nameof(GodModePreset.CPUPL2Tau)),
            APUsPPTPowerLimit = Sv(config, sv, nameof(GodModePreset.APUsPPTPowerLimit)),
            CPUTemperatureLimit = Sv(config, sv, nameof(GodModePreset.CPUTemperatureLimit)),
            GPUPowerBoost = Sv(config, sv, nameof(GodModePreset.GPUPowerBoost)),
            GPUConfigurableTGP = Sv(config, sv, nameof(GodModePreset.GPUConfigurableTGP)),
            GPUTemperatureLimit = Sv(config, sv, nameof(GodModePreset.GPUTemperatureLimit)),
            GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline = Sv(config, sv, nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline)),
            GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI = Sv(config, sv, nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI)),
            GPUToCPUDynamicBoost = Sv(config, sv, nameof(GodModePreset.GPUToCPUDynamicBoost)),
            FanTableInfo = fanTableInfo,
            FanFullSpeed = fanFullSpeed,
            MinValueOffset = minValueOffset,
            MaxValueOffset = maxValueOffset,
            PrecisionBoostOverdriveScaler = pboScaler,
            PrecisionBoostOverdriveBoostFrequency = pboFreq,
            AllCoreCurveOptimizer = coreCurve,
            EnableAllCoreCurveOptimizer = enableAllCoreCurve,
            EnableOverclocking = enableOverclocking,
        };
    }

    private static StepperValue? Sv(GodModePlatformConfiguration config, Func<uint, StepperValue?> sv, string propertyName)
    {
        var cap = config.Capabilities.FirstOrDefault(c => c.PropertyName == propertyName);
        if (cap == null)
            return null;
        return sv(cap.RawId);
    }

    private static (StepperValue?, StepperValue?, StepperValue?) CreateAmdOcDefaults(bool isAmdDevice)
    {
        if (!isAmdDevice)
            return (null, null, null);
        return AmdOcRanges();
    }

    /// <summary>
    /// The ranges the God Mode window offers for the AMD values: the same fixed ranges every apply holds them to, so
    /// a value picked in the window is the value sent (the window used to offer a scaler up to 10, sent as 7).
    /// </summary>
    internal static (StepperValue PboScaler, StepperValue PboBoost, StepperValue CurveOptimizer) AmdOcRanges() => (
        new StepperValue(1, 1, AMD_PBO_SCALER_MAX, 1, [], 1),
        new StepperValue(0, 0, AMD_PBO_BOOST_MAX, 1, [], 0),
        new StepperValue(0, 0, AMD_CURVE_OPTIMIZER_MAX, 1, [], 0)
    );

    #endregion

    #region Property Access Helpers

    private static StepperValue? GetStepperValueForStorePreset(GodModeSettings.GodModeSettingsStore.Preset preset, string propertyName)
    {
        return propertyName switch
        {
            nameof(GodModePreset.CPULongTermPowerLimit) => preset.CPULongTermPowerLimit,
            nameof(GodModePreset.CPUShortTermPowerLimit) => preset.CPUShortTermPowerLimit,
            nameof(GodModePreset.CPUPeakPowerLimit) => preset.CPUPeakPowerLimit,
            nameof(GodModePreset.CPUCrossLoadingPowerLimit) => preset.CPUCrossLoadingPowerLimit,
            nameof(GodModePreset.CPUPL2Tau) => preset.CPUPL2Tau,
            nameof(GodModePreset.APUsPPTPowerLimit) => preset.APUsPPTPowerLimit,
            nameof(GodModePreset.CPUTemperatureLimit) => preset.CPUTemperatureLimit,
            nameof(GodModePreset.GPUPowerBoost) => preset.GPUPowerBoost,
            nameof(GodModePreset.GPUConfigurableTGP) => preset.GPUConfigurableTGP,
            nameof(GodModePreset.GPUTemperatureLimit) => preset.GPUTemperatureLimit,
            nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline) => preset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline,
            nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI) => preset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI,
            nameof(GodModePreset.GPUToCPUDynamicBoost) => preset.GPUToCPUDynamicBoost,
            nameof(GodModePreset.FanFullSpeed) when preset.FanFullSpeed != null => new StepperValue(preset.FanFullSpeed.Value ? 1 : 0, 0, 1, 1, [], 0),
            _ => null,
        };
    }

    /// <summary>
    /// The active preset with every value put through the firmware's own range, steps and default: the same rule
    /// the God Mode window shows (<see cref="CreateStepperValue"/>). This is what gets sent to the firmware, so a
    /// hand-edited settings file, a backup from another model or a range changed by a BIOS update can't push a
    /// value past what the firmware allows. A value whose range can't be read comes back empty: the saved value
    /// isn't sent, and the apply sends the firmware's own Performance (or Extreme) default for it instead.
    /// </summary>
    private async Task<GodModePreset?> GetRangeCheckedPresetAsync(Guid presetId)
    {
        try
        {
            var store = settings.Store;
            if (IsValidStore(store))
            {
                var ranges = await _firmwareRanges.GetAsync(ReadFirmwareRangesAsync).ConfigureAwait(false);
                var state = await LoadStateFromStoreAsync(store, ranges).ConfigureAwait(false);
                if (state.Presets.TryGetValue(presetId, out var preset))
                    return preset;
            }
        }
        catch (Exception ex)
        {
            // The saved values aren't sent unchecked. The apply sends the firmware's own Performance (or Extreme)
            // default for each setting instead, which is in range by definition; the fan step still runs.
            Log.Instance.Trace($"Couldn't read the firmware's ranges; the firmware's own mode defaults are sent instead of the saved values.", ex);
            return null;
        }

        Log.Instance.Trace($"Preset {presetId} couldn't be range-checked; the firmware's own mode defaults are sent instead of the saved values.");
        return null;
    }

    /// <summary>
    /// The firmware's ranges, steps and defaults for each setting, read once and reused for every apply (they don't
    /// change while running). Forgotten on resume from sleep (<see cref="ForgetFirmwareRanges"/>), so a change made
    /// in BIOS setup in between is picked up. The God Mode window still reads live, since it shows current values.
    /// </summary>
    private readonly ReadOnceCache<GodModePreset> _firmwareRanges = new();

    private async Task<GodModePreset> ReadFirmwareRangesAsync()
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        return await GetDefaultStateAsync(config).ConfigureAwait(false);
    }

    public Task<GodModePreset?> GetRangeCheckedActivePresetAsync() => GetRangeCheckedPresetAsync(settings.Store.ActivePresetId);

    /// <summary>Makes the next apply read the firmware's ranges, and each mode's own values, again.</summary>
    public void ForgetFirmwareRanges()
    {
        _firmwareRanges.Clear();
        _modeDefaults.Clear();
    }

    /// <summary>
    /// The range-checked value, but only for a setting the preset actually saves. A setting it leaves empty is not
    /// sent as a value (the checked preset would otherwise carry the firmware's read-back value for it).
    /// </summary>
    internal static StepperValue? OnlyIfSaved(StepperValue? saved, StepperValue? rangeChecked) => saved is null ? null : rangeChecked;

    private static StepperValue? GetStepperValueForPreset(GodModePreset? preset, string propertyName)
    {
        if (preset is not { } p)
            return null;

        return propertyName switch
        {
            nameof(GodModePreset.CPULongTermPowerLimit) => p.CPULongTermPowerLimit,
            nameof(GodModePreset.CPUShortTermPowerLimit) => p.CPUShortTermPowerLimit,
            nameof(GodModePreset.CPUPeakPowerLimit) => p.CPUPeakPowerLimit,
            nameof(GodModePreset.CPUCrossLoadingPowerLimit) => p.CPUCrossLoadingPowerLimit,
            nameof(GodModePreset.CPUPL2Tau) => p.CPUPL2Tau,
            nameof(GodModePreset.APUsPPTPowerLimit) => p.APUsPPTPowerLimit,
            nameof(GodModePreset.CPUTemperatureLimit) => p.CPUTemperatureLimit,
            nameof(GodModePreset.GPUPowerBoost) => p.GPUPowerBoost,
            nameof(GodModePreset.GPUConfigurableTGP) => p.GPUConfigurableTGP,
            nameof(GodModePreset.GPUTemperatureLimit) => p.GPUTemperatureLimit,
            nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline) => p.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline,
            nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI) => p.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI,
            nameof(GodModePreset.GPUToCPUDynamicBoost) => p.GPUToCPUDynamicBoost,
            _ => null,
        };
    }

    private static int? GetDefaultValueFromDefaults(GodModeDefaults? defaults, string propertyName)
    {
        if (defaults is not { } d)
            return null;
        return propertyName switch
        {
            nameof(GodModeDefaults.CPULongTermPowerLimit) => d.CPULongTermPowerLimit,
            nameof(GodModeDefaults.CPUShortTermPowerLimit) => d.CPUShortTermPowerLimit,
            nameof(GodModeDefaults.CPUPeakPowerLimit) => d.CPUPeakPowerLimit,
            nameof(GodModeDefaults.CPUCrossLoadingPowerLimit) => d.CPUCrossLoadingPowerLimit,
            nameof(GodModeDefaults.CPUPL2Tau) => d.CPUPL2Tau,
            nameof(GodModeDefaults.APUsPPTPowerLimit) => d.APUsPPTPowerLimit,
            nameof(GodModeDefaults.CPUTemperatureLimit) => d.CPUTemperatureLimit,
            nameof(GodModeDefaults.GPUPowerBoost) => d.GPUPowerBoost,
            nameof(GodModeDefaults.GPUConfigurableTGP) => d.GPUConfigurableTGP,
            nameof(GodModeDefaults.GPUTemperatureLimit) => d.GPUTemperatureLimit,
            nameof(GodModeDefaults.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline) => d.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline,
            nameof(GodModeDefaults.GPUToCPUDynamicBoost) => d.GPUToCPUDynamicBoost,
            _ => null,
        };
    }

    #endregion

    #region Get Defaults in Other Power Modes

    /// <summary>
    /// The firmware's own values for each built-in power mode. Read once and shared (opening Custom mode used to read
    /// them twice at the same moment, and every apply read them again); forgotten with the ranges on resume from sleep
    /// (<see cref="ForgetFirmwareRanges"/>). A read that fails is not kept: the caller gets an empty list and the next
    /// call reads again.
    /// </summary>
    private readonly ReadOnceCache<Dictionary<PowerModeState, GodModeDefaults>> _modeDefaults = new();

    public async Task<Dictionary<PowerModeState, GodModeDefaults>> GetDefaultsInOtherPowerModesAsync()
    {
        try
        {
            var defaults = await _modeDefaults.GetAsync(ReadDefaultsInOtherPowerModesAsync).ConfigureAwait(false);
            return new Dictionary<PowerModeState, GodModeDefaults>(defaults);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to get defaults.", ex);
            return [];
        }
    }

    private async Task<Dictionary<PowerModeState, GodModeDefaults>> ReadDefaultsInOtherPowerModesAsync()
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);

        return config.Platform switch
        {
            GodModePlatform.LegacyLegion => await GetDefaultsLegacyAsync().ConfigureAwait(false),
            GodModePlatform.Legion => await GetDefaultsLegionAsync(mi).ConfigureAwait(false),
            GodModePlatform.NonGaming => [],
            _ => []
        };
    }

    public async Task<CurrentValues?> ReadCurrentValuesAsync(IReadOnlyCollection<string> propertyNames)
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        if (config.Platform == GodModePlatform.LegacyLegion)
            return null;

        var values = new Dictionary<string, int>();
        var failures = new Dictionary<string, Exception>();

        // The NVIDIA power target is read through the GPU driver, not the firmware; it isn't one of these values.
        foreach (var cap in config.Capabilities.Where(c => propertyNames.Contains(c.PropertyName) && !IsNvApiCapability(c)))
        {
            try
            {
                values[cap.PropertyName] = await GetValueAsync(cap.RawId, config.CapabilityIdMask).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failures[cap.PropertyName] = ex;
            }
        }

        return new CurrentValues(values, failures);
    }

    public async Task RestoreDefaultsInOtherPowerModeAsync(PowerModeState state)
    {
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);

        if (!mi.Properties.SupportsGodMode)
        {
            Log.Instance.Trace($"God Mode not supported. Skipping restoring defaults for {state}...");
            return;
        }

        var config = await GetConfigAsync().ConfigureAwait(false);

        if (config.Platform == GodModePlatform.LegacyLegion)
        {
            await RestoreDefaultsLegacyAsync(state).ConfigureAwait(false);
            return;
        }

        if (config.Capabilities.Any(IsNvApiCapability) || GetNativePowerTarget(config) is not null)
        {
            try
            {
                Log.Instance.Trace($"Resetting PCF power target offset for power mode {state}...");
                await firmware.ResetGpuPowerTargetOffsetAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Failed to reset PCF power target offset for {state}.", ex);
            }
        }
    }

    private async Task RestoreDefaultsLegacyAsync(PowerModeState state)
    {
        try
        {
            Log.Instance.Trace($"Restoring defaults for {state}...");
            var result = await GetDefaultsLegacyAsync().ConfigureAwait(false);

            if (!result.TryGetValue(state, out var defaults))
            {
                Log.Instance.Trace($"Defaults for {state} not found. Skipping...");
                return;
            }

            if (defaults.CPULongTermPowerLimit is { } longTermPowerLimit)
            {
                await WMI.LenovoCpuMethod.CPUSetLongTermPowerLimitAsync(longTermPowerLimit).ConfigureAwait(false);
            }
            if (defaults.CPUShortTermPowerLimit is { } shortTermPowerLimit)
            {
                await WMI.LenovoCpuMethod.CPUSetShortTermPowerLimitAsync(shortTermPowerLimit).ConfigureAwait(false);
            }
            if (defaults.CPUPeakPowerLimit is { } peakPowerLimit)
            {
                await WMI.LenovoCpuMethod.CPUSetPeakPowerLimitAsync(peakPowerLimit).ConfigureAwait(false);
            }
            if (defaults.CPUCrossLoadingPowerLimit is { } crossLoadingPowerLimit)
            {
                await WMI.LenovoCpuMethod.CPUSetCrossLoadingPowerLimitAsync(crossLoadingPowerLimit).ConfigureAwait(false);
            }
            if (defaults.APUsPPTPowerLimit is { } spptPowerLimit)
            {
                await WMI.LenovoCpuMethod.SetAPUSPPTPowerLimitAsync(spptPowerLimit).ConfigureAwait(false);
            }
            if (defaults.CPUTemperatureLimit is { } cpuTemperatureLimit)
            {
                await WMI.LenovoCpuMethod.CPUSetTemperatureControlAsync(cpuTemperatureLimit).ConfigureAwait(false);
            }
            if (defaults.GPUPowerBoost is { } gpuPowerBoost)
            {
                await WMI.LenovoGpuMethod.GPUSetPPABPowerLimitAsync(gpuPowerBoost).ConfigureAwait(false);
            }
            if (defaults.GPUConfigurableTGP is { } configurableTgp)
            {
                await WMI.LenovoGpuMethod.GPUSetCTGPPowerLimitAsync(configurableTgp).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to restore defaults for {state}.", ex);
        }
    }

    /// <summary>Throws when the firmware can't be read, so a failed read is never kept (see <see cref="_modeDefaults"/>).</summary>
    private async Task<Dictionary<PowerModeState, GodModeDefaults>> GetDefaultsLegacyAsync()
    {
        Log.Instance.Trace($"Getting defaults in other power modes...");
        var defaultFanTable = await GetDefaultFanTableAsync().ConfigureAwait(false);
        var result = await WMI.LenovoDefaultValueInDifferentModeData.ReadAsync().ConfigureAwait(false);

        return result.Select(d =>
            {
                var powerMode = (PowerModeState)(d.Mode - 1);
                var defaults = new GodModeDefaults
                {
                    CPULongTermPowerLimit = d.CPULongTermPowerLimit,
                    CPUShortTermPowerLimit = d.CPUShortTermPowerLimit,
                    CPUPeakPowerLimit = d.CPUPeakPowerLimit,
                    CPUCrossLoadingPowerLimit = d.CPUCrossLoadingPowerLimit,
                    APUsPPTPowerLimit = d.APUsPPTPowerLimit,
                    CPUTemperatureLimit = d.CPUTemperatureLimit,
                    GPUPowerBoost = d.GPUPowerBoost,
                    GPUConfigurableTGP = d.GPUConfigurableTGP,
                    GPUTemperatureLimit = d.GPUTemperatureLimit,
                    FanTable = defaultFanTable,
                    FanFullSpeed = false
                };
                return (powerMode, defaults);
            })
            .Where(d => d.powerMode is PowerModeState.Quiet or PowerModeState.Balance or PowerModeState.Performance)
            .DistinctBy(d => d.powerMode)
            .ToDictionary(d => d.powerMode, d => d.defaults);
    }

    /// <summary>Throws when the firmware can't be read, so a failed read is never kept (see <see cref="_modeDefaults"/>).</summary>
    private async Task<Dictionary<PowerModeState, GodModeDefaults>> GetDefaultsLegionAsync(MachineInformation mi)
    {
        Log.Instance.Trace($"Getting defaults in other power modes...");
        var result = new Dictionary<PowerModeState, GodModeDefaults>();
        var allCapabilityData = await firmware.ReadCapabilityDataAsync().ConfigureAwait(false);
        allCapabilityData = allCapabilityData.ToArray();

        var powerModes = new List<PowerModeState> { PowerModeState.Quiet, PowerModeState.Balance, PowerModeState.Performance };
        if (mi.Properties.SupportsExtremeMode)
        {
            powerModes.Add(PowerModeState.Extreme);
        }

        foreach (var powerMode in powerModes)
        {
            var defaults = new GodModeDefaults
            {
                CPULongTermPowerLimit = GetDefVal(allCapabilityData, CapabilityID.CPULongTermPowerLimit, powerMode),
                CPUShortTermPowerLimit = GetDefVal(allCapabilityData, CapabilityID.CPUShortTermPowerLimit, powerMode),
                CPUPeakPowerLimit = GetDefVal(allCapabilityData, CapabilityID.CPUPeakPowerLimit, powerMode),
                CPUCrossLoadingPowerLimit = GetDefVal(allCapabilityData, CapabilityID.CPUCrossLoadingPowerLimit, powerMode),
                CPUPL2Tau = GetDefVal(allCapabilityData, CapabilityID.CPUPL2Tau, powerMode),
                APUsPPTPowerLimit = GetDefVal(allCapabilityData, CapabilityID.APUsPPTPowerLimit, powerMode),
                CPUTemperatureLimit = GetDefVal(allCapabilityData, CapabilityID.CPUTemperatureLimit, powerMode),
                GPUPowerBoost = GetDefVal(allCapabilityData, CapabilityID.GPUPowerBoost, powerMode),
                GPUConfigurableTGP = GetDefVal(allCapabilityData, CapabilityID.GPUConfigurableTGP, powerMode),
                GPUTemperatureLimit = GetDefVal(allCapabilityData, CapabilityID.GPUTemperatureLimit, powerMode),
                GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline = GetDefVal(allCapabilityData, CapabilityID.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline, powerMode),
                GPUToCPUDynamicBoost = GetDefVal(allCapabilityData, CapabilityID.GPUToCPUDynamicBoost, powerMode),
                FanTable = await GetDefaultFanTableAsync().ConfigureAwait(false),
                FanFullSpeed = false,
                PrecisionBoostOverdriveScaler = 1,
                PrecisionBoostOverdriveBoostFrequency = 0,
                AllCoreCurveOptimizer = 0,
                EnableAllCoreCurveOptimizer = false,
                EnableOverclocking = false,
            };
            result[powerMode] = defaults;
        }

        Log.Instance.Trace($"Defaults in other power modes retrieved.");
        return result;
    }

    #endregion

    #region Fan Tables

    public async Task<bool> SetFanTableWithVerifyAsync(FanTable fanTable)
    {
        var expected = fanTable.GetTable();
        int maxAttempts = 3;
        int delayMs = 100;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            try
            {
                var fanTableBytes = fanTable.GetBytes();
                await firmware.SetFanTableAsync(fanTableBytes).ConfigureAwait(false);
                await firmware.DelayAsync(TimeSpan.FromMilliseconds(delayMs)).ConfigureAwait(false);

                var readBack1 = await firmware.GetFanTableAsync(1, 1).ConfigureAwait(false);
                bool firstMatch = readBack1.Length == 10 && readBack1.Select(b => (ushort)b).SequenceEqual(expected);
                Log.Instance.Trace($"Fan table verify attempt {attempt}, read 1: {(firstMatch ? "OK" : "Mismatch")}");

                await firmware.DelayAsync(TimeSpan.FromMilliseconds(delayMs)).ConfigureAwait(false);
                var readBack2 = await firmware.GetFanTableAsync(1, 1).ConfigureAwait(false);
                bool secondMatch = readBack2.Length == 10 && readBack2.Select(b => (ushort)b).SequenceEqual(expected);
                Log.Instance.Trace($"Fan table verify attempt {attempt}, read 2: {(secondMatch ? "OK" : "Mismatch")}");

                if (firstMatch && secondMatch)
                {
                    Log.Instance.Trace($"Fan table verification succeeded on attempt {attempt}.");
                    return true;
                }

                Log.Instance.Trace($"Fan table verification attempt {attempt} failed (mismatch), retrying write...");
            }
            catch (Exception ex) when (ex is TimeoutException || ex is COMException)
            {
                Log.Instance.Trace($"Fan table verify attempt {attempt} transient error: {ex.Message}. Retrying...");
                if (attempt == maxAttempts)
                {
                    throw new Exception(Resource.GodModeController_FanSetTableError_Message, ex);
                }
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Fan table verify attempt {attempt} fatal error: {ex.Message}.");
                throw new Exception(Resource.GodModeController_FanSetTableError_Message, ex);
            }
        }

        Log.Instance.Trace($"Fan table verification failed after {maxAttempts} attempts.");
        throw new FanTableNotKeptException(Resource.GodModeController_FanSetTableError_Message);
    }

    public Task<FanTable> GetDefaultFanTableAsync()
    {
        var fanTable = new FanTable([1, 2, 3, 4, 5, 6, 7, 8, 9, 10]);
        return Task.FromResult(fanTable);
    }

    public async Task<FanTable> GetMinimumFanTableAsync()
    {
        var config = await GetConfigAsync().ConfigureAwait(false);
        return config.Platform switch
        {
            GodModePlatform.LegacyLegion => new FanTable([0, 0, 0, 0, 0, 0, 0, 1, 3, 5]),
            _ => config.MinimumFanTable,
        };
    }

    private async Task<FanTableData[]?> TryGetFanTableDataAsync(GodModePlatformConfiguration config)
    {
        if (config.Platform is not (GodModePlatform.Legion or GodModePlatform.NonGaming))
        {
            return null;
        }

        try
        {
            return await GetFanTableDataLegionAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to read fan table data.", ex);
            return null;
        }
    }

    private static async Task<FanTableData[]?> GetFanTableDataLegacyAsync()
    {
        Log.Instance.Trace($"Reading fan table data...");
        var data = await WMI.LenovoFanTableData.ReadAsync().ConfigureAwait(false);

        var fanTableData = data
            .Select(d =>
            {
                var type = (d.fanId, d.sensorId) switch
                {
                    (0, 3) => FanTableType.CPU,
                    (1, 4) => FanTableType.GPU,
                    (0, 0) => FanTableType.CPUSensor,
                    _ => FanTableType.Unknown,
                };
                return new FanTableData(type, d.fanId, d.sensorId, d.fanTableData, d.sensorTableData);
            })
            .ToArray();

        if (fanTableData.Length != 3) { Log.Instance.Trace($"Bad fan table length"); return null; }
        if (fanTableData.Count(ftd => ftd.FanSpeeds.Length == 10) != 3) { Log.Instance.Trace($"Bad fan table speeds length"); return null; }
        if (fanTableData.Count(ftd => ftd.Temps.Length == 10) != 3) { Log.Instance.Trace($"Bad fan table temps length"); return null; }

        Log.Instance.Trace($"Fan table data retrieved.");
        return fanTableData;
    }

    private async Task<FanTableData[]?> GetFanTableDataLegionAsync(PowerModeState powerModeState = PowerModeState.GodMode)
    {
        Log.Instance.Trace($"Reading fan table data...");
        var data = await firmware.ReadFanTableDataAsync().ConfigureAwait(false);
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);

        var fanTableData = data
            .Where(d => d.mode == (int)powerModeState + 1)
            .Select(d =>
            {
                var type = FanTableTypeResolver.Resolve(d.fanId, d.sensorId, mi.SmartFanVersion, mi);
                return new FanTableData(type, d.fanId, d.sensorId, d.fanTableData, d.sensorTableData);
            })
            .ToArray();

        if (!IsValidFanTableData(fanTableData))
        {
            Log.Instance.Trace($"Bad fan table: {string.Join(", ", fanTableData)}");
            return null;
        }

        Log.Instance.Trace($"Fan table data retrieved.");
        return fanTableData;
    }

    private static bool IsValidFanTableData(FanTableData[]? fanTableData)
    {
        return fanTableData?.All(ftd =>
            ftd.Type != FanTableType.Unknown &&
            ftd.FanSpeeds?.Length == 10 &&
            ftd.Temps?.Length == 10) ?? false;
    }

    #endregion

    #region Fan Full Speed

    private async Task<bool?> GetFanFullSpeedAsync(GodModePlatformConfiguration config)
    {
        try
        {
            var fanFullSpeedCap = config.Capabilities.FirstOrDefault(c => c.PropertyName == nameof(GodModePreset.FanFullSpeed));
            if (fanFullSpeedCap == null)
                return await firmware.GetFanFullSpeedAsync().ConfigureAwait(false);
            var value = await GetValueAsync(fanFullSpeedCap.RawId, config.CapabilityIdMask).ConfigureAwait(false);
            return value != 0;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to read FanFullSpeed.", ex);
            return null;
        }
    }

    private async Task SetFanFullSpeedAsync(GodModePlatformConfiguration config, bool enabled)
    {
        try
        {
            var fanFullSpeedCap = config.Capabilities.FirstOrDefault(c => c.PropertyName == nameof(GodModePreset.FanFullSpeed));
            if (fanFullSpeedCap == null)
            {
                await firmware.SetFanFullSpeedAsync(enabled ? 1 : 0).ConfigureAwait(false);
            }
            else
            {
                await SetValueAsync(fanFullSpeedCap.RawId, enabled ? 1 : 0, config.CapabilityIdMask).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to set FanFullSpeed.", ex);
        }
    }

    #endregion

    #region Capability R/W Helpers

    private Task<int> GetValueAsync(uint rawId, uint mask)
    {
        var idRaw = rawId & mask;
        return firmware.GetFeatureValueAsync(idRaw);
    }

    private Task SetValueAsync(uint rawId, int value, uint mask)
    {
        var idRaw = rawId & mask;
        return firmware.SetFeatureValueAsync(idRaw, value);
    }

    private static bool IsNvApiCapability(GodModeCapabilityEntry capability)
    {
        return capability.CapabilityId.GetType() == typeof(NvApiCapabilityID);
    }

    private Task<int> GetCapabilityValueAsync(GodModeCapabilityEntry capability, uint mask) =>
        IsNvApiCapability(capability)
            ? firmware.GetGpuPowerTargetOffsetAsync()
            : GetValueAsync(capability.RawId, mask);

    private async Task SetCapabilityValueAsync(GodModeCapabilityEntry capability, int value, uint mask)
    {
        if (capability.PropertyName == nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline))
        {
            // The firmware takes offsets up to 255 W; above that only NVIDIA's own power control (PCF) can set them.
            if (value > byte.MaxValue)
            {
                if (!IsPcfAvailable())
                {
                    Log.Instance.Trace($"Cannot apply {capability.PropertyName} above {byte.MaxValue} without NVIDIA PCF support. [value={value}]");
                    _hasCapabilityErrors = true;
                    return;
                }

                try
                {
                    await firmware.SetGpuPowerTargetOffsetAsync(value).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is NVIDIAApiException || ex is NVIDIANotSupportedException)
                {
                    Log.Instance.Trace($"Failed to apply {capability.PropertyName} through NVIDIA PCF. [value={value}]", ex);
                    _hasCapabilityErrors = true;
                }

                return;
            }

            // Back at or below 255 W: an offset left in PCF by an earlier, higher value would otherwise stay on top.
            if (IsPcfAvailable())
                await ResetPcfPowerTargetOffsetIfNeededAsync(value).ConfigureAwait(false);
        }

        if (IsNvApiCapability(capability))
            await firmware.SetGpuPowerTargetOffsetAsync(value).ConfigureAwait(false);
        else
            await SetValueAsync(capability.RawId, value, mask).ConfigureAwait(false);
    }

    private async Task ResetPcfPowerTargetOffsetIfNeededAsync(int value)
    {
        try
        {
            if (await firmware.GetGpuPowerTargetOffsetAsync().ConfigureAwait(false) != value)
                await firmware.ResetGpuPowerTargetOffsetAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is NVIDIAApiException || ex is NVIDIANotSupportedException)
        {
            Log.Instance.Trace($"Failed to release the NVIDIA PCF power target offset.", ex);
        }
    }

    /// <summary>Whether NVIDIA's own power control (PCF) answers on this laptop; checked once per run.</summary>
    public bool IsPcfAvailable()
    {
        if (_pcfAvailable is { } available)
            return available;

        available = firmware.IsGpuPowerTargetOffsetAvailable();
        _pcfAvailable = available;
        return available;
    }

    private static StepperValue CreateCapabilityStepperValue(GodModeCapabilityEntry capability, int value)
    {
        if (capability.Steps.Length == 0)
            return new StepperValue(value, capability.Min, capability.Max, capability.Step, [], capability.DefaultValue);

        var closestValue = capability.Steps.Contains(value)
            ? value
            : capability.Steps.MinBy(step => Math.Abs((long)step - value));
        return new StepperValue(closestValue, 0, 0, 0, capability.Steps, capability.DefaultValue);
    }

    internal static int CalculatePcfTotalProcessingPowerTargetOffsetInWatts(PcfPowerValues values)
    {
        var targetInMilliwatts = values.ACTargetTPPLimitInMilliwatts;
        var baselineInMilliwatts = values.ACDefaultGPULimitInMilliwatts;

        if (targetInMilliwatts == uint.MaxValue || targetInMilliwatts <= baselineInMilliwatts)
        {
            return 0;
        }

        return checked((int)(((long)targetInMilliwatts - baselineInMilliwatts) / 1000));
    }

    private static CapabilityID AdjustCapabilityIdForPowerMode(CapabilityID id, PowerModeState powerMode)
    {
        var idRaw = (uint)id & CAPABILITY_ID_MASK;
        var powerModeRaw = ((uint)powerMode + 1) << 8;
        return (CapabilityID)(idRaw + powerModeRaw);
    }

    private static int? GetDefVal(IEnumerable<RangeCapability> capabilities, CapabilityID id, PowerModeState powerMode)
    {
        var adjustedId = AdjustCapabilityIdForPowerMode(id, powerMode);
        var value = capabilities
            .Where(c => c.Id == adjustedId)
            .Select(c => c.DefaultValue)
            .DefaultIfEmpty(-1)
            .First();
        return value < 0 ? null : value;
    }

    #endregion

    #region State Store Helpers

    private static bool IsValidStore(GodModeSettings.GodModeSettingsStore store) => store.Presets.Count != 0 && store.Presets.ContainsKey(store.ActivePresetId);

    private async Task<GodModeState> LoadStateFromStoreAsync(GodModeSettings.GodModeSettingsStore store, GodModePreset defaultState)
    {
        var states = new Dictionary<Guid, GodModePreset>();
        var mi = await GetMachineInformationAsync().ConfigureAwait(false);
        var isAmdDevice = mi.Properties.IsAmdDevice;

        foreach (var (id, preset) in store.Presets)
        {
            StepperValue? pboScaler = null, pboFreq = null, coreCurve = null;

            var pboSettings = new StepperValue?[]
            {
                preset.PrecisionBoostOverdriveScaler,
                preset.PrecisionBoostOverdriveBoostFrequency,
                preset.AllCoreCurveOptimizer
            };

            if (pboSettings.Any(s => s == null) && isAmdDevice)
            {
                (pboScaler, pboFreq, coreCurve) = AmdOcRanges();
            }

            states.Add(id, new GodModePreset
            {
                Name = preset.Name,
                CPULongTermPowerLimit = CreateStepperValue(defaultState.CPULongTermPowerLimit, preset.CPULongTermPowerLimit, preset.MinValueOffset, preset.MaxValueOffset),
                CPUShortTermPowerLimit = CreateStepperValue(defaultState.CPUShortTermPowerLimit, preset.CPUShortTermPowerLimit, preset.MinValueOffset, preset.MaxValueOffset),
                CPUPeakPowerLimit = CreateStepperValue(defaultState.CPUPeakPowerLimit, preset.CPUPeakPowerLimit, preset.MinValueOffset, preset.MaxValueOffset),
                CPUCrossLoadingPowerLimit = CreateStepperValue(defaultState.CPUCrossLoadingPowerLimit, preset.CPUCrossLoadingPowerLimit, preset.MinValueOffset, preset.MaxValueOffset),
                CPUPL2Tau = CreateStepperValue(defaultState.CPUPL2Tau, preset.CPUPL2Tau, preset.MinValueOffset, preset.MaxValueOffset),
                APUsPPTPowerLimit = CreateStepperValue(defaultState.APUsPPTPowerLimit, preset.APUsPPTPowerLimit, preset.MinValueOffset, preset.MaxValueOffset),
                CPUTemperatureLimit = CreateStepperValue(defaultState.CPUTemperatureLimit, preset.CPUTemperatureLimit, preset.MinValueOffset, preset.MaxValueOffset),
                GPUPowerBoost = CreateStepperValue(defaultState.GPUPowerBoost, preset.GPUPowerBoost, preset.MinValueOffset, preset.MaxValueOffset),
                GPUConfigurableTGP = CreateStepperValue(defaultState.GPUConfigurableTGP, preset.GPUConfigurableTGP, preset.MinValueOffset, preset.MaxValueOffset),
                GPUTemperatureLimit = CreateStepperValue(defaultState.GPUTemperatureLimit, preset.GPUTemperatureLimit, preset.MinValueOffset, preset.MaxValueOffset),
                GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline = CreateStepperValue(defaultState.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline, preset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline, preset.MinValueOffset, preset.MaxValueOffset),
                GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI = CreateStepperValue(defaultState.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI, preset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaselineNVAPI, preset.MinValueOffset, preset.MaxValueOffset),
                GPUToCPUDynamicBoost = CreateStepperValue(defaultState.GPUToCPUDynamicBoost, preset.GPUToCPUDynamicBoost),
                FanTableInfo = await GetFanTableInfoAsync(preset, defaultState.FanTableInfo?.Data).ConfigureAwait(false),
                FanFullSpeed = preset.FanFullSpeed,
                MinValueOffset = preset.MinValueOffset ?? defaultState.MinValueOffset,
                MaxValueOffset = preset.MaxValueOffset ?? defaultState.MaxValueOffset,
                PrecisionBoostOverdriveScaler = isAmdDevice
                    ? CreateStepperValue(defaultState.PrecisionBoostOverdriveScaler, pboScaler ?? preset.PrecisionBoostOverdriveScaler)
                    : preset.PrecisionBoostOverdriveScaler,
                PrecisionBoostOverdriveBoostFrequency = (isAmdDevice && pboFreq != null) ? pboFreq : preset.PrecisionBoostOverdriveBoostFrequency,
                AllCoreCurveOptimizer = (isAmdDevice && coreCurve != null) ? coreCurve : preset.AllCoreCurveOptimizer,
                EnableAllCoreCurveOptimizer = (isAmdDevice && preset.EnableAllCoreCurveOptimizer == null) ? false : preset.EnableAllCoreCurveOptimizer,
                EnableOverclocking = (isAmdDevice && preset.EnableOverclocking == null) ? false : preset.EnableOverclocking,
                Overrides = new Dictionary<PowerOverrideKey, string>(preset.Overrides ?? []),
            });
        }

        return new GodModeState
        {
            ActivePresetId = store.ActivePresetId,
            Presets = states.AsReadOnlyDictionary()
        };
    }

    /// <summary>
    /// A saved value fitted to what the firmware allows: <paramref name="state"/> carries the firmware's range (or
    /// its list of steps) and default, <paramref name="store"/> the saved value. A value off the step grid moves
    /// to the nearest step; a value outside the range becomes the firmware's default (or the nearest end).
    /// <para>
    /// The two offsets can only narrow the range (raise the minimum, lower the maximum). They can never widen it:
    /// nothing above the firmware's maximum or below its minimum comes out of here.
    /// </para>
    /// Returns nothing when the firmware reported no range and no steps for the setting.
    /// </summary>
    internal static StepperValue? CreateStepperValue(StepperValue? state, StepperValue? store = null, int? minValueOffset = 0, int? maxValueOffset = 0)
    {
        if (state is not { } stateValue)
            return null;

        if (stateValue.Steps.Length > 0)
        {
            var value = store?.Value ?? stateValue.Value;
            var steps = stateValue.Steps;
            var defaultValue = stateValue.DefaultValue;

            if (!steps.Contains(value))
            {
                var valueTemp = value;
                value = steps.MinBy(v => Math.Abs((long)v - valueTemp));
            }

            return new(value, 0, 0, 0, steps, defaultValue);
        }

        if (stateValue.Step > 0)
        {
            var value = store?.Value ?? stateValue.Value;
            var min = Math.Max(0, stateValue.Min + Math.Max(0, minValueOffset ?? 0));
            var max = stateValue.Max + Math.Min(0, maxValueOffset ?? 0);
            if (max < min)
            {
                // Offsets that leave no room are ignored rather than obeyed.
                min = Math.Max(0, stateValue.Min);
                max = stateValue.Max;
            }
            var step = stateValue.Step;
            var defaultValue = stateValue.DefaultValue;

            value = MathExtensions.RoundNearest(value, step);

            if (value < min || value > max)
                value = defaultValue ?? Math.Clamp(value, min, max);

            return new(value, min, max, step, [], defaultValue);
        }

        return null;
    }

    /// <summary>Whether a fan table stays within this laptop's minimum and the firmware's maximum level (10).</summary>
    public async Task<bool> IsValidFanTableAsync(FanTable fanTable)
    {
        var minimumFanTable = await GetMinimumFanTableAsync().ConfigureAwait(false);
        var minimum = minimumFanTable.GetTable();
        return fanTable.GetTable().Where((t, i) => t < minimum[i] || t > 10u).IsEmpty();
    }

    private async Task<FanTableInfo?> GetFanTableInfoAsync(GodModeSettings.GodModeSettingsStore.Preset preset, FanTableData[]? fanTableData)
    {
        Log.Instance.Trace($"Getting fan table info...");
        if (fanTableData == null) { Log.Instance.Trace($"Fan table data == null"); return null; }
        Log.Instance.Trace($"Fan table data retrieved.");

        var fanTable = preset.FanTable ?? await GetDefaultFanTableAsync().ConfigureAwait(false);
        if (!await IsValidFanTableAsync(fanTable).ConfigureAwait(false))
        {
            Log.Instance.Trace($"Fan table invalid, replacing with default...");
            fanTable = await GetDefaultFanTableAsync().ConfigureAwait(false);
        }
        return new FanTableInfo(fanTableData, fanTable);
    }

    #endregion

    #region Event

    protected async Task RaisePresetChanged(Guid presetId, SoftwareStatus? vantageStatus = null)
    {
        var (_, preset) = await GetActivePresetAsync().ConfigureAwait(false);
        await firmware.EnsureWindowsPowerSettingsAsync(preset, vantageStatus).ConfigureAwait(false);
        PresetChanged?.Invoke(this, presetId);
    }

    #endregion

    #region Init

    private async Task<GodModePlatformConfiguration> GetConfigAsync()
    {
        if (_config is null)
        {
            var mi = await GetMachineInformationAsync().ConfigureAwait(false);
            _config = mi.Properties.GodModePlatform switch
            {
                GodModePlatform.LegacyLegion => GodModePlatformConfiguration.LegacyLegion,
                GodModePlatform.Legion => GodModePlatformConfiguration.Legion,
                GodModePlatform.NonGaming => GodModePlatformConfiguration.NonGaming,
                _ => throw new InvalidOperationException("Unsupported GodMode platform"),
            };

            if (await HasNativePowerTargetAsync(_config).ConfigureAwait(false))
            {
                Log.Instance.Trace($"Native power target capability is available, removing the NVAPI one...");
                _config = _config with { Capabilities = _config.Capabilities.Where(c => !IsNvApiCapability(c)).ToList() };
            }
        }

        var config = _config;
        var useNvApiCapabilities = !config.Capabilities.Any(IsNvApiCapability) || NVAPI.IsAvailable();

        if (useNvApiCapabilities)
            return config;

        Log.Instance.Trace($"NVAPI is not available, removing NVAPI capabilities...");

        return config with { Capabilities = config.Capabilities.Where(c => !IsNvApiCapability(c)).ToList() };
    }

    private static GodModeCapabilityEntry? GetNativePowerTarget(GodModePlatformConfiguration config) =>
        config.Capabilities.FirstOrDefault(c =>
            !IsNvApiCapability(c) &&
            c.PropertyName == nameof(GodModePreset.GPUTotalProcessingPowerTargetOnAcOffsetFromBaseline));

    private async Task<bool> HasNativePowerTargetAsync(GodModePlatformConfiguration config)
    {
        var capability = GetNativePowerTarget(config);

        if (capability is null)
            return false;

        return await GetValueAsync(capability.RawId, config.CapabilityIdMask).OrNullIfException().ConfigureAwait(false) is not null;
    }

    private async Task<MachineInformation> GetMachineInformationAsync()
    {
        if (_mi.HasValue)
            return _mi.Value;
        _mi = await firmware.GetMachineInformationAsync().ConfigureAwait(false);
        return _mi.Value;
    }

    #endregion

    #region Legacy V1 WMI Helpers

    private static async Task<StepperValue> GetCPULongTermPowerLimitLegacyAsync()
    {
        var defaultValue = await WMI.LenovoCpuMethod.CPUGetDefaultPowerLimitAsync().OrNullIfException().ConfigureAwait(false);
        var (value, min, max, step) = await WMI.LenovoCpuMethod.CPUGetLongTermPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue?.longTerm);
    }

    private static async Task<StepperValue> GetCPUShortTermPowerLimitLegacyAsync()
    {
        var defaultValue = await WMI.LenovoCpuMethod.CPUGetDefaultPowerLimitAsync().OrNullIfException().ConfigureAwait(false);
        var (value, min, max, step) = await WMI.LenovoCpuMethod.CPUGetShortTermPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue?.shortTerm);
    }

    private static async Task<StepperValue> GetCPUPeakPowerLimitLegacyAsync()
    {
        var (value, min, max, step, defaultValue) = await WMI.LenovoCpuMethod.CPUGetPeakPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue);
    }

    private static async Task<StepperValue> GetCPUCrossLoadingPowerLimitLegacyAsync()
    {
        var (value, min, max, step, defaultValue) = await WMI.LenovoCpuMethod.CPUGetCrossLoadingPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue);
    }

    private static async Task<StepperValue> GetAPUSPPTPowerLimitLegacyAsync()
    {
        var (value, min, max, step, defaultValue) = await WMI.LenovoCpuMethod.GetAPUSPPTPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue);
    }

    private static async Task<StepperValue> GetCPUTemperatureLimitLegacyAsync()
    {
        var (value, min, max, step, defaultValue) = await WMI.LenovoCpuMethod.CPUGetTemperatureControlAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue);
    }

    private static async Task<StepperValue> GetGPUConfigurableTGPLegacyAsync()
    {
        var defaultValue = await WMI.LenovoGpuMethod.GPUGetDefaultPPABcTGPPowerLimit().OrNullIfException().ConfigureAwait(false);
        var (value, min, max, step) = await WMI.LenovoGpuMethod.GPUGetCTGPPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue?.ctgp);
    }

    private static async Task<StepperValue> GetGPUPowerBoostLegacyAsync()
    {
        var defaultValue = await WMI.LenovoGpuMethod.GPUGetDefaultPPABcTGPPowerLimit().OrNullIfException().ConfigureAwait(false);
        var (value, min, max, step) = await WMI.LenovoGpuMethod.GPUGetPPABPowerLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue?.ppab);
    }

    private static async Task<StepperValue> GetGPUTemperatureLimitLegacyAsync()
    {
        var (value, min, max, step, defaultValue) = await WMI.LenovoGpuMethod.GPUGetTemperatureLimitAsync().ConfigureAwait(false);
        return new(value, min, max, step, [], defaultValue);
    }

    #endregion

    #region OC Helpers

    private async Task<bool> IsBiosOcEnabledAsync()
    {
        try
        {
            var result = await firmware.GetBiosOcModeAsync().ConfigureAwait(false);
            return result == BIOS_OC_MODE_ENABLED;
        }
        catch (ManagementException)
        {
            return false;
        }
    }

    #endregion
}
