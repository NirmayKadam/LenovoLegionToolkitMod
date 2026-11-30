using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Automation;
using LenovoLegionToolkit.Lib.Controllers;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Features.Hybrid;
using LenovoLegionToolkit.Lib.Features.Hybrid.Notify;
using LenovoLegionToolkit.Lib.Features.PanelLogo;
using LenovoLegionToolkit.Lib.Features.WhiteKeyboardBacklight;
using LenovoLegionToolkit.Lib.Integrations;
using LenovoLegionToolkit.Lib.Listeners;
using LenovoLegionToolkit.Lib.Macro;
using LenovoLegionToolkit.Lib.Messaging;
using LenovoLegionToolkit.Lib.Messaging.Messages;
using LenovoLegionToolkit.Lib.Overclocking.Amd;
using LenovoLegionToolkit.Lib.Services;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.SoftwareDisabler;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.CLI;
using LenovoLegionToolkit.WPF.Controls.Custom;
using LenovoLegionToolkit.WPF.Extensions;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Station.Core;
using LenovoLegionToolkit.WPF.Utils;
using LenovoLegionToolkit.WPF.Windows;
using LenovoLegionToolkit.WPF.Windows.Osd;
using LenovoLegionToolkit.WPF.Windows.Utils;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;
using WinFormsApp = System.Windows.Forms.Application;
using WinFormsHighDpiMode = System.Windows.Forms.HighDpiMode;

namespace LenovoLegionToolkit.WPF;

public partial class App
{
    #region P/Invoke

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllocConsole();

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);

    private const int ATTACH_PARENT_PROCESS = -1;

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int SetCurrentProcessExplicitAppUserModelID([MarshalAs(UnmanagedType.LPWStr)] string appId);

    #endregion

    #region Constants & Fields

    private const string MUTEX_NAME = "LenovoLegionToolkit_Mutex_6efcc882-924c-4cbc-8fec-f45c25696f98";
    private const string EVENT_NAME = "LenovoLegionToolkit_Event_6efcc882-924c-4cbc-8fec-f45c25696f98";

    public Window? OsdWindow;

    private static readonly ConcurrentDictionary<string, string> TitleCache = new();

    /// <summary>How long after start-up has finished the start counts as having gone well.</summary>
    private static readonly TimeSpan StartupSettleTime = TimeSpan.FromSeconds(30);

    private readonly StartupGuard _startupGuard = new(Folders.AppData);

    /// <summary>Notices a window that stops answering; started once start-up has finished.</summary>
    private UiFreezeWatchdog? _freezeWatchdog;

    private Mutex? _singleInstanceMutex;
    private EventWaitHandle? _singleInstanceWaitHandle;
    private bool _showPawnIONotify;

    private readonly List<Task> _deferredInitTasks = [];
    private readonly SecondLaunch _secondLaunch = new();

    public new static App Current => (App)Application.Current;
    public static MainWindow? MainWindowInstance;

    public static bool IsRestoringSettings { get; set; }

    #endregion

    #region Startup & Exit Logic

    private async void Application_Startup(object sender, StartupEventArgs e)
    {
        // Before any window or animation exists: every animation runs at 30 fps instead of the display's rate.
        Motion.CapAnimationFrameRate();

        try
        {
            if (!await InitializeCoreEnvironmentAsync(e))
            {
                return;
            }

            // Stops here when the laptop isn't supported and the user chose not to continue (the app is closing).
            if (!await InitializeSettingsAndCompatibilityAsync())
                return;
            await InitializeHardwareAndFeaturesAsync();
            IoCContainer.Resolve<ExtensionManager>().Load();
            var deferredInitTask = StartBackgroundServicesAsync();
            await InitializeUIAsync();

            // Started again before the window existed: show it now (even after a start to the tray).
            if (_secondLaunch.TakePending())
                MainWindowInstance?.BringToForeground();

            await deferredInitTask;

            await Dispatcher.InvokeAsync(() =>
            {
                if (Log.Instance.IsTraceEnabled)
                {
                    Log.Instance.Trace($"Lenovo Legion Toolkit Version {Assembly.GetEntryAssembly()?.GetName().Version}");
                }

                // Each on its own, so one that fails can't stop the others. Game-safe mode first: the hooks and
                // listeners started after it must know whether an anti-cheat game runs.
                StartupSteps.RunAll(
                [
                    ("game-safe mode", () => IoCContainer.Resolve<GameSafeMode>().Start()),
                    ("freeze watchdog", () =>
                    {
                        _freezeWatchdog = new UiFreezeWatchdog(Dispatcher);
                        _freezeWatchdog.Start();
                    }),
                    ("OSD", InitOsd),
                    ("global hotkeys", () => IoCContainer.Resolve<GlobalHotkeyService>().Start()),
                    ("extra Fn keys", StartExtraKeyListeners),
                    ("fan profiles", StartFanProfiles),
                    ("game profiles", StartGameProfiles),
                    ("battery center", () => IoCContainer.Resolve<Lib.BatteryCenter.BatteryCenterRecorder>().Start()),
                    ("sensor history", () => IoCContainer.Resolve<Lib.History.SensorHistoryRecorder>().Apply(IoCContainer.Resolve<ApplicationSettings>().Store.KeepSensorHistory)),
                    ("gaming pause", StartGamingPause),
                    ("app messages", InitAppMessages),
                    ("identity status", LogIdentityStatus),
                    ("safe start notice", () =>
                    {
                        if (SafeStart.IsActive)
                            MessagingCenter.Publish(new NotificationMessage(NotificationType.SafeStart, Resource.SafeStart_Notification));
                    }),
                ]);

                if (AppFlags.Instance.Debug)
                {
                    Console.WriteLine(@"[Startup] Startup Complete.");
                }
            });

            _ = CompleteStartupLaterAsync();
        }
        catch (Exception ex)
        {
            if (AppFlags.Instance?.Debug == true)
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine(@$"CRITICAL EXCEPTION: {ex}");
                Console.ResetColor();
            }

            HandleCriticalStartupError(ex);
        }
    }

    /// <summary>The start went well once everything has run for <see cref="StartupSettleTime"/>; the next start is normal.</summary>
    private async Task CompleteStartupLaterAsync()
    {
        try
        {
            await Task.Delay(StartupSettleTime);
            _startupGuard.Complete();
            Log.Instance.Trace($"Start-up finished and settled.");
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't note the finished start.", ex);
        }
    }

    private async Task<bool> InitializeCoreEnvironmentAsync(StartupEventArgs e)
    {
#if DEBUG
        if (Debugger.IsAttached)
        {
            Process.GetProcessesByName(Process.GetCurrentProcess().ProcessName)
                .Where(p => p.Id != Environment.ProcessId)
                .ToList()
                .ForEach(p =>
                {
                    p.Kill();
                    p.WaitForExit();
                });
        }
#endif

        AppFlags.Initialize(e.Args);
        Log.Instance.IsTraceEnabled = AppFlags.Instance.IsTraceEnabled;

        // First, so that anything failing from here on is caught and reported.
        SetupExceptionHandling();

        if (AppFlags.Instance.Debug)
        {
            InitializeDebugConsole();
            Console.WriteLine(@"[Startup] Ensuring Single Instance...");
        }

        // Started by a settings restore or reset: the copy being replaced may still be shutting down.
        if (RestartHelper.ParseAfterRestartPid(e.Args) is { } previous)
        {
            using var current = Process.GetCurrentProcess();
            if (!RestartHelper.WaitForExit(previous, current.ProcessName, RestartHelper.WaitLimit))
                Log.Instance.Trace($"The copy being replaced is still running after {RestartHelper.WaitLimit.TotalMinutes:0} minutes. [pid={previous}]");
        }

        if (!EnsureSingleInstance())
        {
            return false;
        }

        // The previous start didn't finish (it crashed, froze and was ended, or the laptop went down): apply no hardware
        // settings this time, so a setting that brought the start down can't do it again and again.
        if (_startupGuard.Begin(Assembly.GetEntryAssembly()?.GetName().Version?.ToString() ?? string.Empty))
        {
            SafeStart.Activate(_startupGuard.UnfinishedStartedAt);
            Log.Instance.Trace($"Safe start: the previous start didn't finish. [startedAt={_startupGuard.UnfinishedStartedAt?.ToString("s") ?? "unknown"}]");
        }

        // Stays on the UI thread. With Detailed log on, this used to move the rest of start-up (the IoC container and
        // the singletons it starts) to a pool thread, so start-up ran differently with and without the log.
        await Compatibility.PrintMachineInfoAsync();

        if (AppFlags.Instance.Debug)
        {
            Console.WriteLine(@$"[Startup] Parsing Flags complete. TraceEnabled: {AppFlags.Instance.IsTraceEnabled}");
            Console.WriteLine(@"[Startup] Initializing IoC Container...");
        }

        IoCContainer.Initialize(
            new Lib.IoCModule(),
            new Lib.Automation.IoCModule(),
            new Lib.Macro.IoCModule(),
            new IoCModule()
        );

        return true;
    }

    /// <summary>False when the app is closing because the compatibility check said so: nothing else may start then.</summary>
    private async Task<bool> InitializeSettingsAndCompatibilityAsync()
    {
        if (AppFlags.Instance.Debug)
        {
            Console.WriteLine(@"[Startup] Setting Language and Checking Compatibility...");
        }

        var language = LocalizationHelper.SetLanguageAsync(true);
        var compatible = CheckCompatibilityAsyncWrapper(AppFlags.Instance);
        await Task.WhenAll(language, compatible);

        // Shutdown only queues the exit; start-up used to carry on and begin hardware set-up on an unsupported laptop.
        if (!compatible.Result)
            return false;

        await Compatibility.GetMachineInformationAsync();

        if (AppFlags.Instance.Debug)
        {
            Console.WriteLine(@"[Startup] Configuring Render Options...");
        }

        WinFormsApp.SetHighDpiMode(WinFormsHighDpiMode.PerMonitorV2);

        var settings = IoCContainer.Resolve<ApplicationSettings>();

        // Settings → App behaviour → Detailed log (the --trace flag also turns it on).
        if (settings.Store.DetailedLog)
            Log.Instance.IsTraceEnabled = true;
        Log.Instance.RemoveOldLogs();

        Controls.Help.HelpPresenter.Configure(settings.Store.ShowHelpTooltips, settings.Store.HelpTooltipDelayMs);

        if (!settings.Store.EnableHardwareAcceleration)
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
        }

        CardControl.IsCompact = settings.Store.CompactMode;

        ConfigureFeatureFlags();
        return true;
    }

    private async Task InitializeHardwareAndFeaturesAsync()
    {
        if (AppFlags.Instance.Debug)
        {
            Console.WriteLine(@"[Startup] Initializing Features...");
        }

        Log.Instance.Trace($"Starting... [version={Assembly.GetEntryAssembly()?.GetName().Version}, build={Assembly.GetEntryAssembly()?.GetBuildDateTimeString()}, os={Environment.OSVersion}, dotnet={Environment.Version}]");

        var totalSw = Stopwatch.StartNew();

        var initTasks = new List<Task>
        {
            SafeInitAsync(LogSoftwareStatusAsync, "Software Status"),
            SafeInitAsync(InitPowerModeFeatureAsync, "Power Mode"),
            SafeInitAsync(InitITSModeFeatureAsync, "ITS Mode"),
            SafeInitAsync(InitBatteryFeatureAsync, "Battery Feature"),
            SafeInitAsync(InitRgbKeyboardControllerAsync, "RGB Keyboard"),
            SafeInitAsync(InitSpectrumKeyboardControllerAsync, "Spectrum Keyboard"),
            SafeInitAsync(InitGpuOverclockControllerAsync, "GPU Overclock"),
            SafeInitAsync(InitHybridModeAsync, "Hybrid Mode"),
            SafeInitAsync(InitAutomationProcessorAsync, "Automation Processor"),
            SafeInitAsync(InitLampArrayControllerAsync, "LampArray"),
            SafeInitAsync(InitAMDOverclocking, "AMD Overclocking"),
        };

        foreach (var task in initTasks)
        {
            await task;
        }

        var postTasks = new List<Task>
        {
            SafeInitAsync(InitAutomationLocalization, "Automation Localization"),
            SafeInitAsync(PostApplyAmdOverclockingProfileAsync, "AMD Overclocking Profile"),
        };

        await Task.WhenAll(postTasks);

        Log.Instance.Trace($"InitializeHardwareAndFeatures completed [elapsed={totalSw.ElapsedMilliseconds}ms]");
    }

    private async Task StartBackgroundServicesAsync()
    {
        if (AppFlags.Instance.Debug)
        {
            Console.WriteLine(@"[Startup] Starting background services...");
        }

        IoCContainer.Resolve<MacroController>().Start();

        await Task.Run(async () =>
        {
            if (AppFlags.Instance.Debug)
            {
                Console.WriteLine(@"[AsyncWorker] Starting background services...");
            }

            await SafeInitAsync(InitAIControllerAsync, "AI Controller");
            await SafeInitAsync(InitHWiNFOAsync, "HWiNFO Integration");
            await SafeInitAsync(InitIpcServerAsync, "IPC Server");

            // Detailed sensors (LibreHardwareMonitor, PawnIO) take about 5 s to set up. The window used to wait for them;
            // now it opens first and the sensor cards fill in when they are ready.
            await SafeInitAsync(InitSensorsGroupControllerFeatureAsync, "Sensors Group");
            await Dispatcher.InvokeAsync(ShowPawnIONotifyIfNeeded);
        });

        await Task.WhenAll(_deferredInitTasks);
    }

    /// <summary>
    /// The PawnIO notice, once, when the sensor set-up found a problem: called when the window has opened and when the
    /// set-up has finished, whichever is later. Not on a start to the tray.
    /// </summary>
    private void ShowPawnIONotifyIfNeeded()
    {
        if (!_showPawnIONotify || AppFlags.Instance.Minimized || MainWindowInstance is null)
            return;

        _showPawnIONotify = false;
        PawnIOHelper.ShowPawnIONotify();
    }

    private async Task InitializeUIAsync()
    {
#if !DEBUG
        Autorun.Validate();
#endif
        if (AppFlags.Instance.Debug)
        {
            Console.WriteLine(@"[Startup] Creating MainWindow...");
        }

        var mainWindow = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            TrayTooltipEnabled = !AppFlags.Instance.DisableTrayTooltip,
            DisableConflictingSoftwareWarning = AppFlags.Instance.DisableConflictingSoftwareWarning
        };

        MainWindow = mainWindow;
        MainWindowInstance = mainWindow;

        Motion.Initialize();
        IoCContainer.Resolve<ThemeManager>().Apply();
        InitSetLogIndicator();

        PawnIOHelper.RequestShowDialogAsync = state => state switch
        {
            PawnIOState.UpdateRequired => MessageBoxHelper.ShowAsync(Current.MainWindow!, Resource.Notify_PawnIO_Update_Title, string.Format(Resource.Notify_PawnIO_Update_Message, PawnIOHelper.GetInstalledVersion(), PawnIOHelper.RequiredPawnIOVersion), Resource.Yes, Resource.No),
            PawnIOState.ServiceNotRunning => MessageBoxHelper.ShowAsync(Current.MainWindow!, Resource.Notify_PawnIO_ServiceNotRunning_Title, Resource.Notify_PawnIO_ServiceNotRunning_Message, Resource.Yes, Resource.No),
            _ => MessageBoxHelper.ShowAsync(Current.MainWindow!, Resource.Warning, Resource.Notify_PawnIO_Warning_Message, Resource.Yes, Resource.No),
        };

        if (AppFlags.Instance.Minimized)
        {
            var minimizeToTray = IoCContainer.Resolve<ApplicationSettings>().Store.MinimizeToTray;

            mainWindow.WindowState = WindowState.Minimized;
            mainWindow.Show();

            if (minimizeToTray)
                mainWindow.Hide();
        }
        else
        {
            mainWindow.Show();
            ShowPawnIONotifyIfNeeded();

            await ShowLegacyPluginNoticeIfNeededAsync();
            ShowTourIfNeeded();
        }

        DebugUIManager.Start();
        await Task.CompletedTask;
    }

    /// <summary>
    /// The first-run tour, once (for new installs and after the update that added it). Marked as shown before it
    /// opens, so a crash while it's open can't bring it back at every start.
    /// </summary>
    private static void ShowTourIfNeeded()
    {
        try
        {
            var settings = IoCContainer.Resolve<ApplicationSettings>();
            if (!TourSteps.ShouldShowAtStart(settings.Store.TourShown, AppFlags.Instance.Minimized))
                return;

            settings.Store.TourShown = true;
            settings.SynchronizeStore();
            TourWindow.Open(Current.MainWindow!);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to show the tour.", ex);
        }
    }

    private static async Task ShowLegacyPluginNoticeIfNeededAsync()
    {
        try
        {
            var extensionManager = IoCContainer.Resolve<ExtensionManager>();
            if (extensionManager.LegacyPluginFiles.Count == 0)
                return;

            var settings = IoCContainer.Resolve<ApplicationSettings>();
            if (settings.Store.LegacyPluginNoticeShown)
                return;

            await MessageBoxHelper.ShowAsync(Current.MainWindow!,
                Resource.Notify_LegacyPlugins_Title,
                string.Format(Resource.Notify_LegacyPlugins_Message, extensionManager.LegacyPluginFiles.Count, extensionManager.PluginRoot),
                Resource.OK,
                string.Empty);

            settings.Store.LegacyPluginNoticeShown = true;
            settings.SynchronizeStore();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to show legacy plugin notice.", ex);
        }
    }

    private void InitializeDebugConsole()
    {
        if (!AttachConsole(ATTACH_PARENT_PROCESS))
        {
            AllocConsole();
        }
    }

    private void ConfigureFeatureFlags()
    {
        if (AppFlags.Instance.IgnoredProxyAllowAllCerts)
            Log.Instance.Trace($"Ignoring removed flag --proxy-allow-all-certs; certificates are always validated.");

        IoCContainer.Resolve<HttpClientFactory>().SetProxy(AppFlags.Instance.ProxyUrl, AppFlags.Instance.ProxyUsername, AppFlags.Instance.ProxyPassword);
        IoCContainer.Resolve<PowerModeFeature>().AllowAllPowerModesOnBattery = AppFlags.Instance.AllowAllPowerModesOnBattery;
        IoCContainer.Resolve<RGBKeyboardBacklightController>().ForceDisable = AppFlags.Instance.ForceDisableRgbKeyboardSupport;
        IoCContainer.Resolve<SpectrumKeyboardBacklightController>().ForceDisable = AppFlags.Instance.ForceDisableSpectrumKeyboardSupport;
        IoCContainer.Resolve<WhiteKeyboardLenovoLightingBacklightFeature>().ForceDisable = AppFlags.Instance.ForceDisableLenovoLighting;
        IoCContainer.Resolve<PanelLogoLenovoLightingBacklightFeature>().ForceDisable = AppFlags.Instance.ForceDisableLenovoLighting;
        IoCContainer.Resolve<PortsBacklightFeature>().ForceDisable = AppFlags.Instance.ForceDisableLenovoLighting;
        IoCContainer.Resolve<IGPUModeFeature>().ExperimentalGPUWorkingMode = AppFlags.Instance.ExperimentalGPUWorkingMode;
        IoCContainer.Resolve<DGPUNotify>().ExperimentalGPUWorkingMode = AppFlags.Instance.ExperimentalGPUWorkingMode;
        IoCContainer.Resolve<UpdateChecker>().Disable = AppFlags.Instance.DisableUpdateChecker;
    }

    private void HandleCriticalStartupError(Exception ex)
    {
        var errorMsg = $"CRITICAL STARTUP ERROR:\n{ex}";

        if (AppFlags.Instance is { Debug: true })
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine(@$"\n{new string('=', 30)}\n{errorMsg}\n{new string('=', 30)}");
            Console.ResetColor();
            Console.WriteLine(@"\nPress ENTER to exit...");
            try
            {
                Console.ReadLine();
            }
            catch { /* Ignore */ }
        }
        else
        {
            try
            {
                MessageBox.Show(errorMsg, Resource.App_StartupError_Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch (Exception messageBoxError)
            {
                Log.Instance.Trace($"Couldn't show the start-up error.", messageBoxError);
            }
        }

        Environment.Exit(-1);
    }

    private void Application_Exit(object sender, ExitEventArgs e)
    {
        NoteCleanExitForGpuOverclock();
        // A normal exit, even one soon after starting, is not a start that failed.
        _startupGuard.Complete();
        _singleInstanceMutex?.Close();
    }

    /// <summary>
    /// A normal exit or Windows shutdown is not a crash: a GPU overclock still waiting to be confirmed stable is
    /// not held against its values at the next start.
    /// </summary>
    private static void NoteCleanExitForGpuOverclock()
    {
        try
        {
            IoCContainer.Resolve<GPUOverclockController>().OnCleanExit();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't note the clean exit for GPU overclock.", ex);
        }
    }

    /// <summary>
    /// After a settings restore or reset (the caller has frozen settings writes and changed the files): starts a new
    /// copy, which waits for this one to end, then shuts this one down the normal way (game profiles and services put
    /// back, devices released). Nothing writes the settings files on the way out.
    /// <para>
    /// False when the new copy couldn't be started: this copy keeps running with settings writes still frozen (the
    /// files on disk are the ones that count) and tells the user to close and reopen Indra.
    /// </para>
    /// </summary>
    public async Task<bool> RestartAfterSettingsChangeAsync()
    {
        IsRestoringSettings = true;
        SettingsWrites.Freeze(Folders.Settings);

        if (Environment.ProcessPath is not { } exePath || !RestartHelper.TryStartNewCopy(exePath, Environment.ProcessId))
        {
            await MessageBoxHelper.ShowAsync(Current.MainWindow!,
                Resource.App_RestartFailed_Title,
                Resource.App_RestartFailed_Message,
                Resource.OK,
                string.Empty);
            return false;
        }

        await ShutdownAsync();
        return true;
    }

    private int _shutdownStarted;

    /// <summary>
    /// Puts things back and exits. Runs once: closing the main window during shutdown calls this again, which used to
    /// run the whole teardown a second time.
    /// </summary>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdownStarted, 1) != 0)
        {
            Log.Instance.Trace($"Shutdown already in progress.");
            return;
        }

        // Shutting down keeps the window busy on purpose; that isn't a freeze.
        _freezeWatchdog?.Stop();

        try
        {
            await ShutdownCoreAsync();
        }
        finally
        {
            // Synchronous on purpose: shutdown must have started before this method returns. In finally, so the app
            // always exits even if saving something above failed.
            Dispatcher.Invoke(Shutdown);
        }
    }

    private async Task ShutdownCoreAsync()
    {
        // Puts back what a running game's profile changed; if it takes too long, the next start does it.
        await SafeExecuteAsync<Lib.GameProfiles.GameProfileController>(c => c.EndSessionAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        // Services kept stopped while LLT runs start again; if this takes too long, the next start sorts it out.
        await SafeExecuteAsync<Lib.GameProfiles.BackgroundServicesController>(c => c.RestoreAllAsync().WaitAsync(TimeSpan.FromSeconds(30)));
        await SafeExecuteAsync<GpuDriverErrorMonitor>(c =>
        {
            c.Dispose();
            return Task.CompletedTask;
        });
        await SafeExecuteAsync<HealthMonitor>(c =>
        {
            c.Dispose();
            return Task.CompletedTask;
        });
        await SafeExecuteAsync<AIController>(c => c.StopAsync());

        await SafeExecuteAsync<RGBKeyboardBacklightController>(async c =>
        {
            if (await c.IsSupportedAsync()) await c.SetLightControlOwnerAsync(false);
        });

        await SafeExecuteAsync<SpectrumKeyboardBacklightController>(async c =>
        {
            if (await c.IsSupportedAsync()) await c.StopAuroraIfNeededAsync();
        });

        await SafeExecuteAsync<NativeWindowsMessageListener>(c => c.StopAsync());
        await SafeExecuteAsync<SessionLockUnlockListener>(c => c.StopAsync());
        await SafeExecuteAsync<HWiNFOIntegration>(c => c.StopAsync());
        await SafeExecuteAsync<IpcServer>(c => c.StopAsync());
        await SafeExecuteAsync<BatteryDischargeRateMonitorService>(c => c.StopAsync());
        await SafeExecuteAsync<ExtensionManager>(c => c.StopAsync());

        // Nothing is sent to the firmware here: every mode change already set that mode's limits, so quitting leaves
        // the laptop as it is. (Balance defaults used to be sent whatever the mode, replacing Performance or Custom
        // limits on older Legions and Custom mode's GPU power target on other models.)

        // Things started at start-up that hold Windows or driver resources: let them go in order (the OSD first, as it
        // reads the sensors).
        try
        {
            OsdWindow?.Close();
            OsdWindow = null;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Closing the OSD at shutdown failed.", ex);
        }

        await SafeExecuteAsync<GlobalHotkeyService>(c =>
        {
            c.Dispose();
            return Task.CompletedTask;
        });
        await SafeExecuteAsync<LampArrayController>(c => c.StopAsync());
        await SafeExecuteAsync<SensorsGroupController>(c =>
        {
            c.Dispose();
            return Task.CompletedTask;
        });

        await SafeExecuteAsync<AmdOverclockingController>(c =>
        {
            c.SaveShutdownInfo(new ShutdownInfo
            {
                Status = "Normal",
                AbnormalCount = 0
            });
            return Task.CompletedTask;
        });
    }

    private static async Task SafeExecuteAsync<T>(Func<T, Task> action) where T : class
    {
        try
        {
            if (IoCContainer.TryResolve<T>() is { } service)
            {
                await action(service);
            }
        }
        catch (Exception ex)
        {
            // Shutdown carries on with the next step either way; this says which one didn't finish.
            Log.Instance.Trace($"Shutdown step for {typeof(T).Name} failed.", ex);
        }
    }

    private static async Task LogFailureAsync(Task work, string what)
    {
        try
        {
            await work;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"{what} failed.", ex);
        }
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        try
        {
            var reason = e.ReasonSessionEnding == ReasonSessionEnding.Logoff ? "Logoff" : "Shutdown";
            Log.Instance.Trace($"System SessionEnding triggered. Reason: {reason}");

            ExecuteShutdownLogic();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"CRITICAL ERROR during SessionEnding: {ex}");
        }

        base.OnSessionEnding(e);
    }

    private void ExecuteShutdownLogic()
    {
        _freezeWatchdog?.Stop();
        NoteCleanExitForGpuOverclock();
        _startupGuard.Complete();

        var overclockController = IoCContainer.Resolve<AmdOverclockingController>();

        var cleanInfo = new ShutdownInfo
        {
            Status = "Normal",
            AbnormalCount = 0
        };

        overclockController.SaveShutdownInfo(cleanInfo);

        Log.Instance.Trace($"Shutdown info saved successfully.");
    }

    #endregion

    #region Compatibility Check

    /// <summary>True to carry on starting; false when the app is shutting down (unsupported laptop, or the check failed).</summary>
    private async Task<bool> CheckCompatibilityAsyncWrapper(AppFlags flags)
    {
        if (flags.SkipCompatibilityCheck)
        {
            return true;
        }

        try
        {
            var basicTask = Compatibility.CheckBasicCompatibilityAsync();
            var fullTask = Compatibility.IsCompatibleAsync();

            await Task.WhenAll(basicTask, fullTask);

            bool isBasicCompatible = basicTask.Result;
            var (isFullCompatible, mi) = fullTask.Result;

            if (isBasicCompatible || isFullCompatible)
            {
                Log.Instance.Trace($"Compatibility check passed. (Basic={isBasicCompatible}, Full={isFullCompatible}) [Vendor={mi.Vendor}, Model={mi.Model}, MachineType={mi.MachineType}, BIOS={mi.BiosVersion}]");
                return true;
            }

            Log.Instance.Trace($"Incompatible system detected. [Vendor={mi.Vendor}, Model={mi.Model}, MachineType={mi.MachineType}, BIOS={mi.BiosVersion}]");

            var unsupportedWindow = new UnsupportedWindow(mi);
            unsupportedWindow.Show();

            if (await unsupportedWindow.ShouldContinue)
            {
                Log.Instance.IsTraceEnabled = true;
                Log.Instance.Trace($"Compatibility check OVERRIDE. [Vendor={mi.Vendor}, Model={mi.Model}, MachineType={mi.MachineType}]");
                return true;
            }

            Shutdown(202);
            return false;
        }
        catch (Exception ex)
        {
            if (flags.Debug)
            {
                Console.WriteLine(@$"[Compatibility] Check failed: {ex.Message}");
            }

            Log.Instance.Trace($"Failed to check device compatibility", ex);
            MessageBox.Show(Resource.CompatibilityCheckError_Message, Resource.AppName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(200);
            return false;
        }
    }

    #endregion

    #region Instance Management

    public void RestartMainWindow()
    {
        if (MainWindow is MainWindow mw)
        {
            mw.SuppressClosingEventHandler = true;
            mw.Close();
        }

        // Same start-up choices as the first window (a language change used to bring back the tray tooltip and the
        // conflicting-software warnings that --disable-tray-tooltip and friends had turned off).
        MainWindow = MainWindowInstance = new MainWindow
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            TrayTooltipEnabled = !AppFlags.Instance.DisableTrayTooltip,
            DisableConflictingSoftwareWarning = AppFlags.Instance.DisableConflictingSoftwareWarning
        };

        MainWindow.Show();

        if (OsdWindow != null)
        {
            OsdWindow.Hide();
            OsdWindow.Close();
            OsdWindow = null;
        }

        var settingsStore = IoCContainer.Resolve<OsdSettings>().Store;

        if (!settingsStore.ShowOsd || !IoCContainer.Resolve<ApplicationSettings>().Store.EnableHardwareSensors)
        {
            return;
        }

        // The same guarded way as every other time the OSD opens (a failure is reported, not left to the general handler).
        HandleOsdCommand(ToggleState.On, notify: false, setPreference: false);
    }

    private bool EnsureSingleInstance()
    {
        _singleInstanceMutex = new Mutex(true, MUTEX_NAME, out var isOwned);
        _singleInstanceWaitHandle = new EventWaitHandle(false, EventResetMode.AutoReset, EVENT_NAME);

        if (!isOwned)
        {
            _singleInstanceWaitHandle.Set();
            Shutdown();
            return false;
        }

        Task.Factory.StartNew(() =>
        {
            while (_singleInstanceWaitHandle.WaitOne())
            {
                Dispatcher.Post(() =>
                {
                    switch (_secondLaunch.OnStartedAgain(MainWindow is not null, Volatile.Read(ref _shutdownStarted) != 0))
                    {
                        case SecondLaunch.Response.BringToFront:
                            MainWindow?.BringToForeground();
                            break;
                        case SecondLaunch.Response.ShowWhenReady:
                            // This used to shut the starting copy down (Round 30G).
                            Log.Instance.Trace($"Started again while still starting: the window opens when ready.");
                            break;
                        default:
                            Log.Instance.Trace($"Started again while closing: ignored.");
                            break;
                    }
                });
            }
        }, TaskCreationOptions.LongRunning);

        return true;
    }


    #endregion

    #region Exception Handling

    /// <summary>
    /// Writes an error report to the local log folder (even with trace logging off), so a crash leaves more than
    /// a one-line Windows event. Nothing is sent anywhere.
    /// </summary>
    private static void WriteErrorReport(Exception exception, string kind, bool closing)
    {
        var version = Assembly.GetEntryAssembly()?.GetName().Version;
        Log.Instance.ErrorReport($"Unhandled {kind} error{(closing ? " (LLT closed)" : string.Empty)} [version={version}]", exception);
    }

    private void LogUnhandledException(Exception exception, string kind)
    {
        if (exception == null)
        {
            return;
        }

        if (AppFlags.Instance is { Debug: true })
        {
            Console.WriteLine(@$"[UnhandledException] {exception}");
        }

        WriteErrorReport(exception, kind, closing: false);
        Log.Instance.Trace($"Exception in LogUnhandledException {exception.Message}", exception);
        var userMessage = GetFriendlyErrorMessage(exception);

        if (Application.Current == null)
        {
            return;
        }

        var showSnackbarAction = () =>
        {
            SnackbarHelper.Show(Resource.UnexpectedException, userMessage, SnackbarType.Error);
        };

        if (Dispatcher.CheckAccess())
        {
            showSnackbarAction();
        }
        else
        {
            Dispatcher.BeginInvoke(showSnackbarAction);
        }
    }

    private Exception GetInnermostException(Exception ex)
    {
        if (ex is AggregateException { InnerExceptions.Count: > 0 } aggEx)
        {
            return GetInnermostException(aggEx.InnerExceptions[0]);
        }

        if (ex.InnerException != null)
        {
            return GetInnermostException(ex.InnerException);
        }

        return ex;
    }

    private string GetFriendlyErrorMessage(Exception ex)
    {
        if (ex == null)
        {
            return "An unknown error occurred.";
        }

        var inner = GetInnermostException(ex);

        if (string.IsNullOrWhiteSpace(inner.Message))
        {
            return "An unexpected error occurred, please try again.";
        }
        else
        {
            return inner.Message;
        }
    }

    private bool ShouldIgnoreException(Exception ex)
    {
        return ex switch
        {
            ManagementException or OperationCanceledException or TaskCanceledException => true,
            AggregateException aggregateException => aggregateException.InnerExceptions.Any(ShouldIgnoreException),
            _ => ex.InnerException != null && ShouldIgnoreException(ex.InnerException)
        };
    }

    private void SetupExceptionHandling()
    {
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
        {
            if (e.ExceptionObject is not Exception exception)
                return;

            // The app is about to end: always leave a report, whatever kind of error it is.
            if (e.IsTerminating)
            {
                WriteErrorReport(exception, "background", closing: true);
                return;
            }

            if (!ShouldIgnoreException(exception))
            {
                LogUnhandledException(exception, "background");
            }
        };

        DispatcherUnhandledException += (s, e) =>
        {
            if (!ShouldIgnoreException(e.Exception))
            {
                LogUnhandledException(e.Exception, "UI");
            }

            e.Handled = true;
        };

        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            if (!ShouldIgnoreException(e.Exception))
            {
                LogUnhandledException(e.Exception, "task");
            }

            e.SetObserved();
        };
    }

    #endregion

    #region Feature Initialization

    private static Task<bool> InitITSModeFeatureAsync()
    {
        if (SafeStart.Skips("the ITS mode"))
            return Task.FromResult(false);

        return IoCContainer.Resolve<ITSModeFeature>().RestoreStateAsync();
    }

    private static async Task<bool> InitPowerModeFeatureAsync()
    {
        if (SafeStart.Skips("God Mode and the Windows power settings"))
            return false;

        try
        {
            var feature = IoCContainer.Resolve<PowerModeFeature>();

            if (await feature.IsSupportedAsync())
            {
                await feature.EnsureGodModeStateIsAppliedAsync(skipThrottle: true);
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"InitPowerModeFeatureAsync failed.", ex);
            return false;
        }
    }

    private static async Task<bool> InitAIControllerAsync()
    {
        try
        {
            await IoCContainer.Resolve<AIController>().StartIfNeededAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"InitAIControllerAsync failed.", ex);
            return false;
        }
    }

    private static async Task<bool> LogSoftwareStatusAsync()
    {
        if (!Log.Instance.IsTraceEnabled)
        {
            return false;
        }

        Log.Instance.Trace($"Vantage status: {await IoCContainer.Resolve<VantageDisabler>().GetStatusAsync()}");
        Log.Instance.Trace($"LegionSpace status: {await IoCContainer.Resolve<LegionSpaceDisabler>().GetStatusAsync()}");
        Log.Instance.Trace($"LegionZone status: {await IoCContainer.Resolve<LegionZoneDisabler>().GetStatusAsync()}");
        Log.Instance.Trace($"FnKeys status: {await IoCContainer.Resolve<FnKeysDisabler>().GetStatusAsync()}");
        return true;
    }

    private static async Task<bool> InitHybridModeAsync()
    {
        try
        {
            await IoCContainer.Resolve<HybridModeFeature>().EnsureDGPUEjectedIfNeededAsync();
            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't initialize hybrid mode.", ex);
            return false;
        }
    }

    private static async Task<bool> InitAutomationProcessorAsync()
    {
        try
        {
            var ap = IoCContainer.Resolve<AutomationProcessor>();
            await ap.InitializeAsync();
            if (!SafeStart.Skips("automations that run at start-up"))
                ap.RunOnStartup();
            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't initialize automation processor.", ex);
            return false;
        }
    }

    private static Task<bool> InitAutomationLocalization()
    {
        AutomationTranslator.GetTitleFunc = typeName =>
        {
            return TitleCache.GetOrAdd(typeName, name =>
            {
                return Resource.ResourceManager.GetString($"{name}Control_Title") ?? name.Replace("AutomationStep", string.Empty);
            });
        };

        return Task.FromResult(true);
    }

    private static void InitSetLogIndicator()
    {
        try
        {
            var settings = IoCContainer.Resolve<ApplicationSettings>();

            if (!settings.Store.EnableLogging || Current.MainWindow is not MainWindow mainWindow)
            {
                return;
            }

            Log.Instance.IsTraceEnabled = true;
            mainWindow._openLogIndicator.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't reapply parameters.", ex);
        }
    }

    private static async Task<bool> InitBatteryFeatureAsync()
    {
        try
        {
            var feature = IoCContainer.Resolve<BatteryFeature>();

            if (await feature.IsSupportedAsync())
            {
                await feature.EnsureCorrectBatteryModeIsSetAsync();
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't ensure correct battery mode.", ex);
            return false;
        }
    }

    private Task<bool> InitSensorsGroupControllerFeatureAsync()
    {
        if (IoCContainer.Resolve<ApplicationSettings>().Store is { EnableHardwareSensors: false })
        {
            return Task.FromResult(false);
        }

        _showPawnIONotify = PawnIOHelper.GetPawnIOState() is not PawnIOState.Installed;

        _deferredInitTasks.Add(SafeInitAsync(InitSensorsHardwareAsync, "Sensors Hardware"));
        _deferredInitTasks.Add(SafeInitAsync(InitSensorsControllerAsync, "Sensors Controller"));

        return Task.FromResult(true);
    }

    private static async Task<bool> InitSensorsHardwareAsync()
    {
        await IoCContainer.Resolve<SensorsGroupController>().IsSupportedAsync().ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> InitSensorsControllerAsync()
    {
        await IoCContainer.Resolve<SensorsController>().IsSupportedAsync().ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> InitRgbKeyboardControllerAsync()
    {
        try
        {
            var controller = IoCContainer.Resolve<RGBKeyboardBacklightController>();

            if (await controller.IsSupportedAsync())
            {
                await controller.SetLightControlOwnerAsync(true, true);
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't set light control owner or current preset.", ex);
            return false;
        }
    }

    private static async Task<bool> InitSpectrumKeyboardControllerAsync()
    {
        try
        {
            var controller = IoCContainer.Resolve<SpectrumKeyboardBacklightController>();

            if (await controller.IsSupportedAsync())
            {
                await controller.StartAuroraIfNeededAsync();
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't start Aurora if needed.", ex);
            return false;
        }
    }

    private static async Task<bool> InitGpuOverclockControllerAsync()
    {
        if (SafeStart.Skips("the GPU overclock"))
            return false;

        try
        {
            var controller = IoCContainer.Resolve<GPUOverclockController>();

            if (await controller.IsSupportedAsync())
            {
                await controller.EnsureOverclockIsAppliedAsync();
            }

            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't overclock GPU.", ex);
            return false;
        }
    }

    private static async Task<bool> InitAMDOverclocking()
    {
        if (SafeStart.Skips("AMD overclocking"))
            return false;

        try
        {
            var feature = IoCContainer.Resolve<AmdOverclockingController>();

            if (feature.IsActive())
            {
                await feature.InitializeAsync().ConfigureAwait(false);
                Log.Instance.Trace($"AMD Overclocking Controller initialized.");

                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to initialize AMD Overclocking Controller.", ex);
            return false;
        }
    }

    private static async Task<bool> PostApplyAmdOverclockingProfileAsync()
    {
        if (SafeStart.Skips("the AMD overclocking profile"))
            return false;

        var feature = IoCContainer.Resolve<AmdOverclockingController>();

        if (feature.IsActive() && !feature.DoNotApply && feature.IsSupported())
        {
            await feature.ApplyInternalProfileAsync().ConfigureAwait(false);
        }

        return true;
    }

    private static async Task<bool> InitHWiNFOAsync()
    {
        await IoCContainer.Resolve<HWiNFOIntegration>().StartStopIfNeededAsync().ConfigureAwait(false);
        return true;
    }

    private static async Task<bool> InitIpcServerAsync()
    {
        await IoCContainer.Resolve<IpcServer>().StartStopIfNeededAsync().ConfigureAwait(false);
        return true;
    }

    #endregion
    #region UI Helpers

    public void InitOsd()
    {
        MessagingCenter.Subscribe<OsdChangedMessage>(this, message =>
        {
            Dispatcher.Post(() =>
            {
                HandleOsdCommand(message.State, notify: true, setPreference: message.SetPreference);
            });
        });

        var OsdSettings = IoCContainer.Resolve<OsdSettings>();
        var settings = IoCContainer.Resolve<ApplicationSettings>();

        if (OsdSettings.Store.ShowOsd && settings.Store.EnableHardwareSensors)
        {
            HandleOsdCommand(ToggleState.On);
        }
    }

    private void InitAppMessages()
    {
        MessagingCenter.Subscribe<ShowAppMessage>(this, _ =>
        {
            Dispatcher.Post(() =>
            {
                if (MainWindowInstance is { } window)
                {
                    window.BringToForeground();
                }
            });
        });
    }

/// <summary>
    /// Per-mode fan curves: applied after every power-mode change, and shown on the dashboard's details card.
    /// </summary>
    private static void StartFanProfiles()
    {
        var controller = IoCContainer.Resolve<Lib.Controllers.FanProfileController>();
        controller.Start(IoCContainer.Resolve<Lib.Listeners.PowerModeListener>(), IoCContainer.Resolve<Lib.Listeners.PowerStateListener>());
        IoCContainer.Resolve<Lib.Controllers.PowerModeProfileReader>().UserFanCurve = controller.CurveInUse;

        // The firmware starts with its own curve, so the current mode's curve is applied once now (not in a safe start;
        // a mode change by the user still applies it).
        if (!SafeStart.Skips("the fan curve"))
            Task.Run(controller.ApplyForCurrentModeAsync).Forget("Applying the fan curve");
    }

    /// <summary>
    /// The keyboard hook and media-key listener for the extra Fn keys start only after game-safe mode has checked
    /// for an anti-cheat game once, so they are never installed while one already runs.
    /// </summary>
    private static void StartExtraKeyListeners() => Task.Run(async () =>
    {
        var gameSafeMode = IoCContainer.Resolve<GameSafeMode>();
        if (IoCContainer.Resolve<ApplicationSettings>().Store.GameSafeMode)
            IoCContainer.Resolve<AntiCheatMonitor>().Poll();
        await gameSafeMode.RefreshAsync().ConfigureAwait(false);

        await IoCContainer.Resolve<ExtraKeyListeners>().UpdateAsync().ConfigureAwait(false);
    }).Forget("Starting the extra Fn key listeners");

    /// <summary>
    /// 30 Nov: Indra's optional parts pause while a game runs (Settings on the Games page). The first time, a notice that
    /// doesn't take the focus says what was paused; after that, only the setting.
    /// </summary>
    private static void StartGamingPause()
    {
        var controller = IoCContainer.Resolve<Lib.GameProfiles.GamingPauseController>();
        var settings = IoCContainer.Resolve<ApplicationSettings>();

        controller.Paused += (_, items) =>
        {
            if (settings.Store.GamingPauseNoticeShown)
                return;

            settings.Store.GamingPauseNoticeShown = true;
            settings.SynchronizeStore();
            MessagingCenter.Publish(new NotificationMessage(NotificationType.GamingPaused, GamingPauseText.Notice(items)));
        };

        Task.Run(controller.ApplyAsync).Forget("Starting the gaming pause");
    }

    /// <summary>
    /// Puts back what a game profile left behind if LLT was ended mid-game, then watches for profiled games; each
    /// apply and put-back is shown as a notification.
    /// </summary>
    private static void StartGameProfiles()
    {
        var controller = IoCContainer.Resolve<Lib.GameProfiles.GameProfileController>();
        var backgroundServices = IoCContainer.Resolve<Lib.GameProfiles.BackgroundServicesController>();

        controller.Reported += (_, report) =>
        {
            MessagingCenter.Publish(new NotificationMessage(
                report.Started ? NotificationType.GameProfileOn : NotificationType.GameProfileOff,
                GameProfileText.Summary(report)));

            // A game session starts the services it paused again; the ones kept stopped for normal use stop again.
            if (!report.Started)
                Task.Run(backgroundServices.ApplyAsync).Forget("Stopping the chosen background services");
        };

        Task.Run(controller.StartAsync).Forget("Starting game profiles");
        Task.Run(backgroundServices.ApplyAsync).Forget("Stopping the chosen background services");

        // GPU driver errors are reported with what had just changed (power mode, Afterburner profile, game).
        IoCContainer.Resolve<GpuDriverErrorMonitor>().Start();

        // Read-only Health check: two minutes from now, then once a day.
        IoCContainer.Resolve<HealthMonitor>().Start();

        // Read-only game session report: a summary after each game.
        var gameSessions = IoCContainer.Resolve<Lib.GameSessions.GameSessionRecorder>();
        gameSessions.SessionEnded += (_, report) => MessagingCenter.Publish(new NotificationMessage(
            NotificationType.GameSessionReport,
            GameSessionText.Summary(report, IoCContainer.Resolve<ApplicationSettings>().Store.TemperatureUnit)));
        _ = LogFailureAsync(Task.Run(gameSessions.ApplySettingAsync), "Starting the game session report");
    }

    private void HandleOsdCommand(ToggleState command, bool notify = false, bool setPreference = true)
    {
        var wasVisible = OsdWindow?.IsVisible ?? false;
        var OsdSettings = IoCContainer.Resolve<OsdSettings>();
        bool shouldBeBar = OsdSettings.Store.SelectedStyleIndex == 1;

        bool show = command switch
        {
            ToggleState.On => true,
            ToggleState.Off => false,
            ToggleState.Toggle => !(OsdWindow?.IsVisible ?? false),
            _ => throw new ArgumentOutOfRangeException(nameof(command), command, null)
        };

        if (show)
        {
            try
            {
                EnsureCorrectOsdStyle(shouldBeBar);
                OsdWindow?.Show();
            }
            catch (Exception ex)
            {
                // Round 30G: the OSD failed to open once (from the tray) and the error went to the general handler. Now
                // the half-made window is let go, the user's choice to show the OSD stays as it was, and they're told.
                OsdWindow = null;
                Log.Instance.ErrorReport("The OSD couldn't open.", ex);
                Log.Instance.Trace($"The OSD couldn't open.", ex);
                if (notify)
                    MessagingCenter.Publish(new NotificationMessage(NotificationType.OsdFailed));
                return;
            }
        }
        else
        {
            OsdWindow?.Hide();
        }

        var isVisible = OsdWindow?.IsVisible ?? false;

        // Hidden because hardware sensors were switched off: the user's choice stays, so it comes back with them.
        if (setPreference)
        {
            OsdSettings.Store.ShowOsd = isVisible;
            OsdSettings.SynchronizeStore();
        }

        // A short confirmation when the user toggles it (hotkey, Fn key, quick action), not when restoring at startup.
        if (notify && isVisible != wasVisible)
            MessagingCenter.Publish(new NotificationMessage(isVisible ? NotificationType.OsdShown : NotificationType.OsdHidden));
    }

    private void EnsureCorrectOsdStyle(bool shouldBeBar)
    {
        if (OsdWindow != null && (OsdWindow is OsdBarWindow) != shouldBeBar)
        {
            OsdWindow.Close();
            OsdWindow = null;
        }

        EnsureOsdWindowCreated(shouldBeBar);
    }

    private void EnsureOsdWindowCreated(bool isBar)
    {
        if (OsdWindow != null)
        {
            return;
        }

        OsdWindow = isBar ? new OsdBarWindow() : new OsdPanelWindow();
        OsdWindow.Closed += (s, e) =>
        {
            OsdWindow = null;
        };
    }

    private static async Task<bool> InitLampArrayControllerAsync()
    {
        try
        {
            if (!AppFlags.Instance.EnableLampArray)
            {
                return false;
            }

            var controller = IoCContainer.Resolve<LampArrayController>();
            var settings = IoCContainer.Resolve<LampArraySettings>();
            controller.SetScreenCaptureProvider(new SpectrumScreenCapture());
            await controller.InitializeAsync(settings).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"InitLampArrayControllerAsync failed.", ex);
            return false;
        }
    }

    private async Task SafeInitAsync(Func<Task<bool>> action, string taskName)
    {
        try
        {
            var sw = Stopwatch.StartNew();
            if (await action())
            {
                Log.Instance.Trace($"{taskName} initialized successfully. [elapsed={sw.ElapsedMilliseconds}ms]");
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"{taskName} failed.", ex);
        }
    }

    private void LogIdentityStatus()
    {
        try
        {
            var package = global::Windows.ApplicationModel.Package.Current;
            var aumid = $"{package.Id.FamilyName}!App";
            SetCurrentProcessExplicitAppUserModelID(aumid);
            Log.Instance.Trace($"Package Identity found and AUMID set: {aumid}");
        }
        catch (InvalidOperationException)
        {
            Log.Instance.Trace($"Package Identity not found (Running as standard Win32).");
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to check Package Identity: {ex.Message}");
        }
    }

    #endregion
}
