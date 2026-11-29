using System;
using System.Linq;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;
using WindowsDisplayAPI;
using WindowsDisplayAPI.DisplayConfig;

namespace LenovoLegionToolkit.Lib.Extensions;

public static class DisplayExtensions
{
    private const int DrrPreInitAttempts = 20;
    private const int DrrPreInitDelayMs = 50;

    public static async Task SetSettingsUsingPathInfoAsync(this Display display, DisplaySetting displaySetting, bool enableDrr = false, int physicalFrequency = 0)
    {
        var displaySource = display.DisplayScreen.ToPathDisplaySource();
        var pathInfos = PathInfo.GetActivePaths(virtualModeAware: true);

        var targetInfo = pathInfos
            .Where(p => p.DisplaySource == displaySource)
            .SelectMany(p => p.TargetsInfo)
            .FirstOrDefault();

        var maxFrequency = display.DisplayScreen.GetPossibleSettings()
            .Select(dps => dps.Frequency)
            .DefaultIfEmpty(0)
            .Max();
        var targetPhysicalFreq = physicalFrequency > 0 ? physicalFrequency : maxFrequency;

        var currentPhysicalFreq = targetInfo != null
            ? (targetInfo.IsSignalInformationAvailable
                ? (int)(targetInfo.SignalInfo.VerticalSyncFrequencyInMillihertz / 1000)
                : (int)(targetInfo.FrequencyInMillihertz / 1000))
            : 0;

        var needsPreInit = enableDrr && maxFrequency > 0 && (
            targetInfo == null ||
            !targetInfo.IsDesktopImageInformationAvailable ||
            (physicalFrequency > 0 && (!targetInfo.IsBoostRefreshRate || currentPhysicalFreq != physicalFrequency))
        );

        if (needsPreInit)
        {
            Log.Instance.Trace($"DRR pre-initialization required. Setting display to physical frequency {targetPhysicalFreq}Hz...");
            var physicalSetting = new DisplaySetting(
                displaySetting.Resolution,
                displaySetting.Position,
                displaySetting.ColorDepth,
                targetPhysicalFreq,
                displaySetting.IsInterlaced,
                displaySetting.Orientation,
                displaySetting.OutputScalingMode
            );
            display.DisplayScreen.SetSettings(physicalSetting, apply: true);

            var stabilized = false;
            for (var attempt = 0; attempt < DrrPreInitAttempts; attempt++)
            {
                await Task.Delay(DrrPreInitDelayMs).ConfigureAwait(false);
                pathInfos = PathInfo.GetActivePaths(virtualModeAware: true);
                targetInfo = pathInfos
                    .Where(p => p.DisplaySource == displaySource)
                    .SelectMany(p => p.TargetsInfo)
                    .FirstOrDefault();

                var isSignalAvailable = targetInfo?.IsSignalInformationAvailable == true;
                var loopPhysicalFreq = isSignalAvailable ? (int)(targetInfo!.SignalInfo!.VerticalSyncFrequencyInMillihertz / 1000) : 0;

                if (targetInfo != null && isSignalAvailable && loopPhysicalFreq == targetPhysicalFreq)
                {
                    Log.Instance.Trace($"DRR pre-initialization stabilized at {loopPhysicalFreq}Hz in {(attempt + 1) * DrrPreInitDelayMs}ms.");
                    stabilized = true;
                    break;
                }
            }

            if (!stabilized)
            {
                Log.Instance.Trace($"DRR pre-initialization stabilization timed out after 1 second.");
            }
        }

        try
        {
            for (var i = 0; i < pathInfos.Length; i++)
            {
                var pathInfo = pathInfos[i];

                if (pathInfo.DisplaySource == displaySource)
                {
                    var targetsInfo = pathInfo.TargetsInfo;
                    var pathTargetInfos = targetsInfo
                        .Select(target =>
                        {
                            if (enableDrr && target.IsVirtualModeSupportedByPath)
                            {
                                var virtualFreqMillihertz = (ulong)(displaySetting.Frequency * 1000);
                                var size = new global::System.Drawing.Size(displaySetting.Resolution.Width, displaySetting.Resolution.Height);
                                var rect = new global::System.Drawing.Rectangle(0, 0, displaySetting.Resolution.Width, displaySetting.Resolution.Height);
                                var desktopImage = new PathTargetDesktopImage(size, rect, rect);

                                return new PathTargetInfo(
                                    target.DisplayTarget,
                                    target.SignalInfo!,
                                    desktopImage,
                                    target.Rotation,
                                    target.Scaling,
                                    target.IsVirtualModeSupportedByPath,
                                    true,
                                    virtualFreqMillihertz
                                );
                            }
                            else
                            {
                                var staticSignalInfo = new PathTargetSignalInfo(displaySetting, displaySetting.Resolution);
                                return new PathTargetInfo(
                                    target.DisplayTarget,
                                    staticSignalInfo,
                                    target.Rotation,
                                    target.Scaling,
                                    target.IsVirtualModeSupportedByPath,
                                    false
                                );
                            }
                        })
                        .ToArray();

                    var pixelFormat = pathInfo.IsModeInformationAvailable
                        ? pathInfo.PixelFormat
                        : displaySetting.PixelFormat;

                    if (pathInfo.IsCloneMember)
                    {
                        pathInfos[i] = new PathInfo(
                            pathInfo.DisplaySource,
                            displaySetting.Position,
                            displaySetting.Resolution,
                            pixelFormat,
                            pathTargetInfos,
                            pathInfo.CloneGroupId
                        );
                    }
                    else
                    {
                        pathInfos[i] = new PathInfo(
                            pathInfo.DisplaySource,
                            displaySetting.Position,
                            displaySetting.Resolution,
                            pixelFormat,
                            pathTargetInfos
                        );
                    }
                }
            }

            PathInfo.ApplyPathInfos(pathInfos, saveToDatabase: true);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Applying display paths failed: {ex.Message}. Falling back to DisplayScreen.SetSettings.", ex);
            if (enableDrr && targetPhysicalFreq > 0)
            {
                var fallbackPhysicalSetting = new DisplaySetting(
                    displaySetting.Resolution,
                    displaySetting.Position,
                    displaySetting.ColorDepth,
                    targetPhysicalFreq,
                    displaySetting.IsInterlaced,
                    displaySetting.Orientation,
                    displaySetting.OutputScalingMode
                );
                display.DisplayScreen.SetSettings(fallbackPhysicalSetting, apply: true);
            }
            else
            {
                display.DisplayScreen.SetSettings(displaySetting, apply: true);
            }
        }
    }

    /// <summary>
    /// The screen's current mode, or null while Windows has none to give yet. Just after start-up or a display change
    /// it can report the display as invalid, no mode, or 0×0 at 0 Hz, and its list of modes isn't ready either;
    /// reading on from there failed.
    /// The cards ask again on their next refresh.
    /// </summary>
    public static DisplaySetting? GetCurrentSettingIfReady(this Display display)
    {
        // A game switching to full screen made Windows report the display as "Invalid" for a moment (the refresh rate
        // card failed on it): nothing else is read from it then.
        if (!display.IsValid)
            return null;

        var setting = display.DisplayScreen?.CurrentSetting;
        return setting is not null && IsReadyMode(setting.Resolution.Width, setting.Resolution.Height, setting.Frequency)
            ? setting
            : null;
    }

    /// <summary>Whether a reported mode is a real one: a size and a refresh rate, not the 0×0 at 0 Hz of a screen still coming up.</summary>
    internal static bool IsReadyMode(int width, int height, int frequency) => width > 0 && height > 0 && frequency > 0;

    public static DisplayAdvancedColorInfo GetAdvancedColorInfo(this Display display)
    {
        var pathDisplayTarget = display.ToPathDisplayTarget();
        if (pathDisplayTarget is null)
            return default;

        return pathDisplayTarget.GetAdvancedColorInfo();
    }

    public static void SetAdvancedColorState(this Display display, bool state)
    {
        var pathDisplayTarget = display.ToPathDisplayTarget();
        pathDisplayTarget?.SetAdvancedColorState(state);
    }

    public static void SetHdrState(this Display display, bool state)
    {
        var pathDisplayTarget = display.ToPathDisplayTarget();
        pathDisplayTarget?.SetHdrState(state);
    }

    public static void SetWcgState(this Display display, bool state)
    {
        var pathDisplayTarget = display.ToPathDisplayTarget();
        pathDisplayTarget?.SetWcgState(state);
    }
}
