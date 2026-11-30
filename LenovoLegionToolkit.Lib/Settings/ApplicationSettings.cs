using System;
using System.Collections.Generic;
using LenovoLegionToolkit.Lib.Controllers;
using Newtonsoft.Json;
using static LenovoLegionToolkit.Lib.Settings.ApplicationSettings;

namespace LenovoLegionToolkit.Lib.Settings;

public class ApplicationSettings : AbstractSettings<ApplicationSettingsStore>
{
    public class ApplicationSettingsStore
    {
        public Theme Theme { get; set; }
        public RGBColor? AccentColor { get; set; }
        public AccentColorSource AccentColorSource { get; set; }
        public PowerModeMappingMode PowerModeMappingMode { get; set; } = PowerModeMappingMode.Disabled;
        public Dictionary<PowerModeState, Guid> PowerPlans { get; set; } = [];
        public Dictionary<PowerModeState, WindowsPowerMode> PowerModes { get; set; } = [];
        public Dictionary<PowerModeState, Dictionary<PowerOverrideKey, string>> Overrides { get; set; } = [];

        public Dictionary<ITSMode, Guid> ITSPowerPlans { get; set; } = [];
        public Dictionary<ITSMode, WindowsPowerMode> ITSPowerModes { get; set; } = [];
        public Dictionary<ITSMode, Dictionary<PowerOverrideKey, string>> ITSOverrides { get; set; } = [];

        public bool MinimizeToTray { get; set; } = true;

    /// <summary>A click on the tray icon opens the quick panel (Round F4); off: it opens Indra as before. A double click always opens Indra.</summary>
    public bool TrayClickOpensQuickPanel { get; set; } = true;

    /// <summary>Keep a history of temperatures and fans (Round F5): a reading every 30 s, 30 days, on this laptop only. Off by default.</summary>
    public bool KeepSensorHistory { get; set; }

    /// <summary>Travel charge is on (Round F6): the battery mode to set again once the battery is full; null when off.</summary>
    public BatteryState? TravelChargeRestoreTo { get; set; }

    /// <summary>While a game runs, the HWiNFO integration stops and starts again after (30 Nov). On by default.</summary>
    public bool PauseHWiNFOWhileGaming { get; set; } = true;

    /// <summary>While a game runs, the sensor history isn't recorded (30 Nov). On by default.</summary>
    public bool PauseSensorHistoryWhileGaming { get; set; } = true;

    /// <summary>The one-time notice "Indra paused … while you play" was shown.</summary>
    public bool GamingPauseNoticeShown { get; set; }
        public bool MinimizeOnClose { get; set; }
        public bool LegacyPluginNoticeShown { get; set; }
        public WindowSize? WindowSize { get; set; }
        public TemperatureUnit TemperatureUnit { get; set; }
        public List<RefreshRate> ExcludedRefreshRates { get; set; } = [];
        public WarrantyInfo? WarrantyInfo { get; set; }
        public bool SynchronizeBrightnessToAllPowerPlans { get; set; }
        public ModifierKey SmartFnLockFlags { get; set; }
        public bool ResetBatteryOnSinceTimerOnReboot { get; set; }
        public bool UseNewSensorDashboard { get; set; }
        public bool EnableHardwareSensors { get; set; }
        public bool LockWindowSize { get; set; }
        public bool AlwaysOnTop { get; set; }
        public bool CompactMode { get; set; }
        public WindowPosition? WindowPosition { get; set; }
        public bool RememberWindowPosition { get; set; } = true;
        public bool EnableLogging { get; set; }
        public string BackGroundImageFilePath { get; set; } = string.Empty;
        public double Opacity { get; set; } = 0.3;
        public int BackgroundImageBlur { get; set; } = 0;
        public BackgroundImageStretchMode BackgroundImageStretch { get; set; } = BackgroundImageStretchMode.Crop;
        public List<string> ExcludedProcesses { get; set; } = [];
        public List<string> IncludedProcesses { get; set; } = [];
        public GameDetectionSettings GameDetection { get; set; } = new();
        public bool DynamicLightingWarningDontShowAgain { get; set; }
        public int PowerButtonLedBrightness { get; set; } = PowerButtonLedController.MaxBrightness;
        public bool CustomModeWarningDontShowAgain { get; set; }
        public bool EnableHardwareAcceleration { get; set; }
        public int GPUMonitoringInterval { get; set; } = 5000;
        public int GPUMonitoringStartupDelay { get; set; } = 1000;
        public int GPUKillProcessDelay { get; set; } = 500;
        public WindowBackdropType BackdropType { get; set; } = WindowBackdropType.Mica;
        public bool KeepDgpuAwake { get; set; }
        public int LockedPStateId { get; set; } = GPUController.AutoPStateId;
        public PStatePinMode PStatePinMode { get; set; } = PStatePinMode.Max;
        public UiSkin Skin { get; set; } = UiSkin.Fluent;
        public int NeonGlow { get; set; } = 60;
        public RetroPhosphor RetroPhosphor { get; set; } = RetroPhosphor.Green;
        public int RetroScanlines { get; set; } = 50;
        public bool RetroGlow { get; set; } = true;
        public AnimationLevel Animations { get; set; } = AnimationLevel.Full;
        public bool ShowStatusStrip { get; set; } = true;
        public bool ShowHelpTooltips { get; set; } = true;
        public int HelpTooltipDelayMs { get; set; } = 400;
        public bool GameSafeMode { get; set; } = true;

        /// <summary>A summary after each game (FPS, temperatures, GPU driver errors). Keeps game detection running.</summary>
        public bool GameSessionReport { get; set; } = true;
        public bool PowerModeDetailsExpanded { get; set; } = true;

        /// <summary>The first-run tour has been shown (false for new installs and for settings from before it existed).</summary>
        public bool TourShown { get; set; }

        /// <summary>Writes a detailed log of what LLT does (in the local log folder only). Off unless turned on.</summary>
        public bool DetailedLog { get; set; }
    }
    public class GameDetectionSettings
    {
        public bool UseDiscreteGPU { get; set; } = true;
        public bool UseGameConfigStore { get; set; } = true;
        public bool UseEffectiveGameMode { get; set; } = true;
    }

    public ApplicationSettings() : base("settings.json")
    {
    }
}
