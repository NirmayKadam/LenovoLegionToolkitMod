using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using LenovoLegionToolkit.WPF.Extensions;
using Microsoft.Win32;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.WPF.Utils;
using LenovoLegionToolkit.Lib.Listeners;
using LenovoLegionToolkit.Lib.Messaging;
using LenovoLegionToolkit.Lib.Messaging.Messages;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Settings;
using WpfScreenHelper;

namespace LenovoLegionToolkit.WPF.Windows.Osd;

public abstract class OsdWindowBase : Window
{
    public static readonly uint TaskbarCreatedMsg = WindowExtensions.RegisterWindowMessage("TaskbarCreated");

    #region Threshold Constants

    protected int _uiUpdateThrottleMs = 0;
    protected const double MAX_FRAME_TIME_MS = 10.0;
    protected const long FRAMETIME_TIMEOUT_TICKS = 2 * 10_000_000;

    protected Brush _categoryBrush = Brushes.White;
    protected Brush _labelBrush = Brushes.White;
    protected Brush _valueBrush = Brushes.White;
    protected Brush _warningBrush = Brushes.Goldenrod;
    protected Brush _criticalBrush = Brushes.Red;

    #endregion

    #region Services

    protected readonly OsdSettings _OsdSettings = IoCContainer.Resolve<OsdSettings>();
    protected readonly SensorsController _controller = IoCContainer.Resolve<SensorsController>();
    protected readonly SensorsGroupController _sensorsGroupControllers = IoCContainer.Resolve<SensorsGroupController>();
    protected readonly FpsSensorController _fpsController = IoCContainer.Resolve<FpsSensorController>();
    private readonly GameSafeMode _gameSafeMode = IoCContainer.Resolve<GameSafeMode>();
    protected readonly HardwareSensorSettings _hardwareSensorSettings = IoCContainer.Resolve<HardwareSensorSettings>();
    protected readonly ApplicationSettings _applicationSettings = IoCContainer.Resolve<ApplicationSettings>();
    protected readonly SessionLockUnlockListener _sessionListener = IoCContainer.Resolve<SessionLockUnlockListener>();

    #endregion

    #region State

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    protected readonly StringBuilder _stringBuilder = new(64);

    protected DateTime _lastUpdate = DateTime.MinValue;
    private long _lastValidFpsTick;
    private long _lastFpsUiUpdateTick;

    private CancellationTokenSource? _cts;
    private IDisposable? _sensorSubscription;
    protected bool _positionSet;
    private bool _isDragging;
    private bool _fpsMonitoringStarted;
    private bool _hasLenovoController;
    private bool _wasVisibleBeforeLock;

    private int VisibleSystemFanCount { get; set; }
    protected HashSet<OsdItem> _activeItems = [];
    protected Dictionary<OsdItem, FrameworkElement> _itemsMap = [];
    protected Dictionary<FrameworkElement, (List<OsdItem> Items, FrameworkElement? Separator)> _measurementGroups = [];

    private FrameTimeGraph? FrameTimeGraphElement => _itemsMap.GetValueOrDefault(OsdItem.FrameTimeGraph) as FrameTimeGraph;

    #endregion

    #region Initialization

    /// <summary>
    /// Sets the window up. A failure (Round 30G: a NullReferenceException from here once kept the OSD from opening,
    /// and the report couldn't say where) is logged with the step it happened in, everything already hooked up is
    /// removed again, and the error goes to the caller.
    /// </summary>
    protected void InitOsd()
    {
        var step = "items";
        try
        {
            _activeItems = new HashSet<OsdItem>(_OsdSettings.Store.Items ?? []);
            ShowInTaskbar = false;

            step = "window events";
            IsVisibleChanged += OnVisibilityChanged;
            SourceInitialized += OnSourceInitialized;
            Closed += OnWindowClosed;
            Loaded += OnLoaded;
            MouseLeftButtonDown += OnMouseLeftButtonDown;
            SizeChanged += OnSizeChanged;
            DpiChanged += OnDpiChanged;

            step = "display and session events";
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
            _sessionListener.Changed += OnSessionLockStateChanged;

            step = "sensors";
            InitializeComponentSpecifics();

            step = "messages";
            SubscribeEvents();

            step = "FPS and game-safe events";
            _fpsController.FpsDataUpdated += OnFpsDataUpdated;
            _gameSafeMode.ActiveChanged += OnGameSafeModeChanged;

            step = "frame-time graph";
            if (FrameTimeGraphElement is { } graph)
                graph.History = _fpsController.FrameTimes;

            step = "appearance";
            ApplyAppearanceSettings();

            step = "visible items";
            UpdateMeasurementControlsVisibility();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"OSD set-up failed. [step={step}, window={GetType().Name}]", ex);
            UnhookServices();
            throw new InvalidOperationException($"The OSD couldn't be set up (step: {step}).", ex);
        }
    }

    /// <summary>Removes what the window hooked up on the app's services and Windows. Safe to call more than once.</summary>
    private void UnhookServices()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _sessionListener.Changed -= OnSessionLockStateChanged;
        _gameSafeMode.ActiveChanged -= OnGameSafeModeChanged;
        _fpsController.FpsDataUpdated -= OnFpsDataUpdated;
        MessagingCenter.Unsubscribe(this);
    }

    private async void InitializeComponentSpecifics()
    {
        try
        {
            _hasLenovoController = await _controller.IsSupportedAsync();
        }
        catch
        {
            _hasLenovoController = false;
        }

        if (IsLoaded)
            UpdateMeasurementControlsVisibility();

        var mi = await Compatibility.GetMachineInformationAsync();
        if (!IsLoaded)
            return;
    }

    private void SubscribeEvents()
    {
        MessagingCenter.Subscribe<OsdElementChangedMessage>(this, (message) =>
        {
            Dispatcher.Post(() =>
            {
                if (App.Current.OsdWindow == null) return;

                var newItemsSet = new HashSet<OsdItem>(message.Items);
                _activeItems = newItemsSet;
                UpdateSystemFans(_controller.SystemFans);
                UpdateMeasurementControlsVisibility();
                if (IsVisible && _applicationSettings.Store.EnableHardwareSensors)
                    StartHardwareSensorUpdates();
            });
        });

        MessagingCenter.Subscribe<OsdAppearanceChangedMessage>(this, _ =>
        {
            Dispatcher.Post(ApplyAppearanceSettings);
        });

        MessagingCenter.Subscribe<SensorDashboardSwappedMessage>(this, _ =>
        {
            Dispatcher.Invoke(() =>
            {
                if (IsVisible)
                    StartHardwareSensorUpdates();
            });
        });
    }

    #endregion

    #region Window Events

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        this.SetClickThrough(_OsdSettings.Store.IsLocked);

        if (PresentationSource.FromVisual(this) is HwndSource source)
        {
            source.RemoveHook(WindowExtensions.WndProcHook);
            source.AddHook(WindowExtensions.WndProcHook);
        }
    }

    private void OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_OsdSettings.Store.IsLocked && e.ChangedButton == MouseButton.Left)
        {
            _isDragging = true;
            try
            {
                DragMove();
            }
            finally
            {
                _isDragging = false;
            }

            var screen = Screen.FromWindow(this);
            if (screen is not null)
            {
                var workArea = screen.WpfWorkingArea;

                double snapThreshold = _OsdSettings.Store.SnapThreshold;

                double left = this.Left;
                double top = this.Top;
                double width = WindowWidth;
                double height = WindowHeight;

                if (Math.Abs(left - workArea.Left) < snapThreshold)
                {
                    left = workArea.Left;
                }
                else if (Math.Abs(workArea.Right - (left + width)) < snapThreshold)
                {
                    left = workArea.Right - width;
                }

                if (Math.Abs(top - workArea.Top) < snapThreshold)
                {
                    top = workArea.Top;
                }
                else if (Math.Abs(workArea.Bottom - (top + height)) < snapThreshold)
                {
                    top = workArea.Bottom - height;
                }

                if (left < workArea.Left) left = workArea.Left;
                if (left + width > workArea.Right) left = workArea.Right - width;

                if (top < workArea.Top) top = workArea.Top;
                if (top + height > workArea.Bottom) top = workArea.Bottom - height;

                this.Left = left;
                this.Top = top;

                SavePosition();
                SetWindowPosition();
                _OsdSettings.SynchronizeStore();
            }
        }
    }

    private async void OnLoaded(object? sender, RoutedEventArgs e)
    {
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

        ShowGameSafeBadge();
        UpdateMeasurementControlsVisibility();
        UpdateLayout();
        SetWindowPosition();
    }

    private void OnGameSafeModeChanged(object? sender, bool active) => Dispatcher.BeginInvoke(ShowGameSafeBadge);

    /// <summary>
    /// Shows the layout's "game-safe" label (an element named _gameSafeBadge) while game-safe mode limits the OSD to
    /// driver-free readings, so a missing value reads as deliberate rather than broken.
    /// </summary>
    private void ShowGameSafeBadge()
    {
        if (FindName("_gameSafeBadge") is FrameworkElement badge)
            badge.Visibility = _gameSafeMode.IsActive ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_isDragging)
            return;

        if (SavedPosition is not null)
            return;

        if (!_positionSet)
            return;

        SetDefaultWindowPosition();
    }

    public virtual void SetWindowPosition()
    {
        if (_isDragging)
            return;

        var savedPosition = SavedPosition;
        var workArea = ScreenWorkArea(savedPosition?.MonitorName);

        MaxWidth = workArea.Width;
        MaxHeight = workArea.Height;

        if (savedPosition is null)
        {
            SetDefaultWindowPosition();
            return;
        }

        UpdateLayout();

        var freeWidth = Math.Max(workArea.Width - WindowWidth, 0);
        var freeHeight = Math.Max(workArea.Height - WindowHeight, 0);

        Left = Math.Clamp(workArea.Left + savedPosition.XRatio * freeWidth, workArea.Left, workArea.Left + freeWidth);
        Top = Math.Clamp(workArea.Top + savedPosition.YRatio * freeHeight, workArea.Top, workArea.Top + freeHeight);
        _positionSet = true;
    }

    protected abstract void SetDefaultWindowPosition();
    protected abstract OsdPosition? SavedPosition { get; set; }

    private double WindowWidth => ActualWidth > 0 ? ActualWidth : 0;
    private double WindowHeight => ActualHeight > 0 ? ActualHeight : 0;

    protected Rect CurrentWorkArea => Screen.FromWindow(this).WpfWorkingArea;

    private Rect ScreenWorkArea(string? deviceName)
    {
        if (!string.IsNullOrEmpty(deviceName))
        {
            foreach (var screen in Screen.AllScreens)
            {
                if (string.Equals(screen.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    return screen.WpfWorkingArea;
            }
        }

        return CurrentWorkArea;
    }

    private void SavePosition()
    {
        try
        {
            var screen = Screen.FromWindow(this);
            if (screen is null)
                return;

            var workArea = screen.WpfWorkingArea;
            if (workArea.Width <= 0 || workArea.Height <= 0)
                return;

            var freeWidth = Math.Max(workArea.Width - WindowWidth, 0);
            var freeHeight = Math.Max(workArea.Height - WindowHeight, 0);

            SavedPosition = new OsdPosition
            {
                XRatio = freeWidth > 0 ? Math.Clamp((Left - workArea.Left) / freeWidth, 0, 1) : 0,
                YRatio = freeHeight > 0 ? Math.Clamp((Top - workArea.Top) / freeHeight, 0, 1) : 0,
                MonitorName = screen.DeviceName
            };
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to save the OSD position.", ex);
        }
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e)
    {
        Dispatcher.BeginInvoke(SetWindowPosition);
    }

    private void OnDpiChanged(object sender, DpiChangedEventArgs e)
    {
        SetWindowPosition();
    }

    private void OnSessionLockStateChanged(object? sender, SessionLockUnlockListener.ChangedEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (e.Locked)
            {
                if (IsVisible)
                {
                    _wasVisibleBeforeLock = true;
                    Hide();
                }
            }
            else
            {
                if (_wasVisibleBeforeLock)
                {
                    _wasVisibleBeforeLock = false;
                    Show();
                }
            }
        });
    }

    private async void OnVisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e)
    {
        // The OSD on screen counts as Indra being shown: no power saving that would make it lag in a game.
        EfficiencyMode.Update();

        try
        {
            if (IsVisible)
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = new CancellationTokenSource();

                CheckAndUpdateFpsMonitoring();
                UpdateMeasurementControlsVisibility();

                StartHardwareSensorUpdates();

                await TheRing(_cts.Token);
            }
            else
            {
                _cts?.Cancel();
                _sensorSubscription?.Dispose();
                CheckAndUpdateFpsMonitoring();
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Showing or hiding the OSD failed. [visible={IsVisible}]", ex);
        }
    }

    private void StartHardwareSensorUpdates()
    {
        _sensorSubscription?.Dispose();

        if (!_applicationSettings.Store.EnableHardwareSensors)
            return;

        if (_activeItems.Count == 0)
            return;

        _sensorSubscription = _sensorsGroupControllers.Subscribe(TimeSpan.FromSeconds(_OsdSettings.Store.OsdRefreshInterval), _activeItems);
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        _OsdSettings.SynchronizeStore();

        UnhookServices();

        _cts?.Cancel();
        _cts?.Dispose();
        _refreshLock.Dispose();

        // The FPS counter is shared (the next OSD window, e.g. after a style change, uses the same one), so it is
        // stopped here, not disposed.
        try { _fpsController.StopMonitoring(); }
        catch (Exception ex) { Log.Instance.Trace($"Failed to stop FPS monitoring", ex); }

        App.Current.OsdWindow = null;
    }

    protected virtual void ApplyAppearanceSettings()
    {
        var store = _OsdSettings.Store;
        var defaults = new OsdSettings.OsdSettingsStore();

        _categoryBrush = OsdBrush(store.CategoryColor, defaults.CategoryColor);
        _labelBrush = OsdBrush(store.LabelColor, defaults.LabelColor);
        _valueBrush = OsdBrush(store.ValueColor, defaults.ValueColor);
        _warningBrush = OsdBrush(store.WarningColor, defaults.WarningColor);
        _criticalBrush = OsdBrush(store.CriticalColor, defaults.CriticalColor);

        FrameTimeGraphElement?.SetBrushes(_valueBrush, _criticalBrush);

        this.SetClickThrough(_OsdSettings.Store.IsLocked);

        if (SavedPosition is null)
        {
            SetDefaultWindowPosition();
        }
    }

    /// <summary>
    /// A colour from the OSD settings. One that can't be read (an edited or damaged <c>osd.json</c>) used to stop the
    /// app from starting; now the default colour is used and the bad value is logged.
    /// </summary>
    internal static Brush OsdBrush(string? value, string fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(value) && new BrushConverter().ConvertFromString(value) is Brush brush)
                return brush;
        }
        catch (Exception ex) when (ex is FormatException or NotSupportedException)
        {
            Log.Instance.Trace($"OSD colour can't be read, using the default. [value={value}, default={fallback}]", ex);
        }

        return (Brush)new BrushConverter().ConvertFromString(fallback)!;
    }

    protected void ApplyCornerRadius(Border border)
    {
        if (border != null)
        {
            border.CornerRadius = new CornerRadius(
                _OsdSettings.Store.CornerRadiusTop,
                _OsdSettings.Store.CornerRadiusTop,
                _OsdSettings.Store.CornerRadiusBottom,
                _OsdSettings.Store.CornerRadiusBottom);
        }
    }

    #endregion

    #region Visibility

    private bool IsMeasurementAvailable(OsdItem item) => item switch
    {
        OsdItem.SystemFans => _controller.SystemFans.Any(fan => _OsdSettings.Store.VisibleSystemFanIds is not { } ids || ids.Contains(fan.FanId)),
        _ => true
    };

    protected void UpdateMeasurementControlsVisibility()
    {
        bool isHybrid = _sensorsGroupControllers.IsHybrid;

        foreach (var (item, element) in _itemsMap)
        {
            bool shouldShow = _activeItems.Contains(item) && IsMeasurementAvailable(item);

            if (isHybrid)
            {
                if (item == OsdItem.CpuFrequency) shouldShow = false;
            }
            else
            {
                if (item is OsdItem.CpuPCoreFrequency or OsdItem.CpuECoreFrequency)
                    shouldShow = false;
            }

            element.Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
            OnItemVisibilityChanged(element, shouldShow);
        }

        var visibleGroups = new List<FrameworkElement>();

        foreach (var (groupPanel, (items, _)) in _measurementGroups)
        {
            bool isGroupActive = items.Any(item =>
            {
                if (!_activeItems.Contains(item) || !IsMeasurementAvailable(item)) return false;
                if (isHybrid && item == OsdItem.CpuFrequency) return false;
                if (!isHybrid && item is OsdItem.CpuPCoreFrequency or OsdItem.CpuECoreFrequency) return false;
                return true;
            });

            groupPanel.Visibility = isGroupActive ? Visibility.Visible : Visibility.Collapsed;
            if (isGroupActive) visibleGroups.Add(groupPanel);
        }

        foreach (var (groupPanel, (_, separator)) in _measurementGroups)
        {
            if (separator == null) continue;

            int index = visibleGroups.IndexOf(groupPanel);
            separator.Visibility = (index >= 0 && index < visibleGroups.Count - 1)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        CheckAndUpdateFpsMonitoring();
        this.EscalateZBand();
    }

    protected void UpdateSystemFans(IReadOnlyList<FanData> fans)
    {
        var visibleIds = _OsdSettings.Store.VisibleSystemFanIds;
        var visible = visibleIds is null
            ? fans
            : fans.Where(fan => visibleIds.Contains(fan.FanId)).ToArray();

        UpdateSystemFansCore(visible);

        if (VisibleSystemFanCount != visible.Count)
        {
            VisibleSystemFanCount = visible.Count;
            UpdateMeasurementControlsVisibility();
        }
    }

    protected abstract void UpdateSystemFansCore(IReadOnlyList<FanData> fans);

    protected virtual void OnItemVisibilityChanged(FrameworkElement element, bool visible) { }

    #endregion

    #region UI Helpers

    protected void UpdateTextBlock(TextBlock tb, double value, string format,
        double warningThreshold = double.MaxValue, double criticalThreshold = double.MaxValue)
    {
        if (tb.Visibility != Visibility.Visible) return;

        string text;
        Brush foreground = _valueBrush;

        if (double.IsNaN(value) || value < 0)
        {
            text = "-";
        }
        else
        {
            _stringBuilder.Clear();
            _stringBuilder.AppendFormat(format, value);
            text = _stringBuilder.ToString();

            if (warningThreshold != double.MaxValue)
                foreground = SeverityBrush(value, warningThreshold, criticalThreshold);
        }

        SetTextIfChanged(tb, text);
        SetForegroundIfChanged(tb, foreground);
    }

    protected void UpdateTextBlock(TextBlock tb, int value, string? suffix = null)
    {
        if (suffix == null)
            suffix = $" {Resource.RPM}";
        if (tb.Visibility != Visibility.Visible) return;
        SetTextIfChanged(tb, value < 0 ? "-" : $"{value}{suffix}");
        SetForegroundIfChanged(tb, _valueBrush);
    }

    protected Brush SeverityBrush(double value, double warningThreshold, double criticalThreshold)
    {
        if (value >= criticalThreshold) return _criticalBrush;
        return value >= warningThreshold ? _warningBrush : _valueBrush;
    }

    protected string GetMemoryDisplayText(double usage, double used, double total)
    {
        if (_hardwareSensorSettings.Store.DisplayMemoryInGigabytes)
        {
            if (used >= 0 && total > 0) return $"{used:F1}/{total:F1} {Resource.GB}";
            if (used >= 0) return $"{used:F1} {Resource.GB}";
            return "-";
        }

        return usage >= 0 ? $"{usage:F0}{Resource.Percent}" : "-";
    }

    protected string GetMemoryDisplayText(SensorSnapshot data) => GetMemoryDisplayText(data.MemUsage, data.MemUsed, data.MemTotal);

    protected string GetGpuVramDisplayText(SensorSnapshot data) => GetMemoryDisplayText(data.GpuVramUsage, data.GpuVramUsed, data.GpuVramTotal);

    protected string GetTemperatureFormat(double rawCelsius)
    {
        if (double.IsNaN(rawCelsius) || rawCelsius < 0) return "-";

        if (_applicationSettings.Store.TemperatureUnit == TemperatureUnit.F)
        {
            var fahrenheit = rawCelsius * 9.0 / 5.0 + 32.0;
            return $"{fahrenheit:F0}{Resource.Fahrenheit}";
        }

        return $"{rawCelsius:F0}{Resource.Celsius}";
    }

    protected void UpdateTemperatureTextBlock(TextBlock tb, double rawCelsius,
        double warningThreshold = double.MaxValue, double criticalThreshold = double.MaxValue)
    {
        if (tb.Visibility != Visibility.Visible) return;

        var text = GetTemperatureFormat(rawCelsius);
        var foreground = _valueBrush;

        if (warningThreshold != double.MaxValue && !double.IsNaN(rawCelsius) && rawCelsius >= 0)
            foreground = SeverityBrush(rawCelsius, warningThreshold, criticalThreshold);

        SetTextIfChanged(tb, text);
        SetForegroundIfChanged(tb, foreground);
    }

    protected static void SetTextIfChanged(TextBlock tb, string text)
    {
        if (!string.Equals(tb.Text, text, StringComparison.Ordinal))
            tb.Text = text;
    }

    protected static void SetForegroundIfChanged(TextBlock tb, Brush brush)
    {
        if (!ReferenceEquals(tb.Foreground, brush))
            tb.Foreground = brush;
    }

    #endregion

    #region FPS Monitoring

    private async void CheckAndUpdateFpsMonitoring()
    {
        bool shouldMonitor = IsVisible && ShouldMonitorFps();

        switch (shouldMonitor)
        {
            case true when !_fpsMonitoringStarted:
                _fpsMonitoringStarted = true;
                await StartFpsMonitoringAsync();
                break;
            case false when _fpsMonitoringStarted:
                _fpsMonitoringStarted = false;
                StopFpsMonitoring();
                break;
        }
    }

    private bool ShouldMonitorFps() =>
        _activeItems.Contains(OsdItem.Fps) ||
        _activeItems.Contains(OsdItem.LowFps) ||
        _activeItems.Contains(OsdItem.FrameTime) ||
        _activeItems.Contains(OsdItem.FrameTimeGraph);

    private async Task StartFpsMonitoringAsync()
    {
        try { await _fpsController.StartMonitoringAsync(); }
        catch (Exception ex) { Log.Instance.Trace($"Failed to start FPS monitoring", ex); }
    }

    private void StopFpsMonitoring()
    {
        try { _fpsController.StopMonitoring(); }
        catch (Exception ex) { Log.Instance.Trace($"Failed to stop FPS monitoring", ex); }
    }

    private void OnFpsDataUpdated(object? sender, FpsSensorController.FpsData fpsData)
    {
        if (!_fpsMonitoringStarted) return;
        if (string.IsNullOrWhiteSpace(fpsData.Fps)) return;

        long currentTick = DateTime.Now.Ticks;

        int.TryParse(fpsData.Fps?.Trim(), out var fpsVal);
        int.TryParse(fpsData.LowFps?.Trim(), out var lowVal);
        double.TryParse(fpsData.FrameTime?.Trim(), out var ftVal);

        bool isSampleValid = fpsVal > 0;

        string? fpsText = null, lowText = null, ftText = null;
        Brush? fpsBrush = null, lowBrush = null, ftBrush = null;

        if (isSampleValid)
        {
            long elapsedTicks = currentTick - _lastFpsUiUpdateTick;
            var intervalTicks = TimeSpan.FromSeconds(_OsdSettings.Store.OsdRefreshInterval).Ticks;
            if (elapsedTicks < intervalTicks) return;

            _lastFpsUiUpdateTick = currentTick;
            _lastValidFpsTick = currentTick;

            const string dash = "-";

            fpsText = fpsVal.ToString();
            fpsBrush = (fpsVal < _OsdSettings.Store.FpsThresholdCritical) ? _criticalBrush : _valueBrush;

            lowText = (lowVal > 0) ? lowVal.ToString() : dash;
            lowBrush = (lowVal > 0 && (fpsVal - lowVal) >= _OsdSettings.Store.LowFpsDeltaThreshold) ? _criticalBrush : _valueBrush;

            if (ftVal > 0.1)
            {
                ftText = $"{ftVal,5:F1}ms";
                ftBrush = (ftVal > MAX_FRAME_TIME_MS) ? _criticalBrush : _valueBrush;
            }
            else
            {
                ftText = dash;
                ftBrush = _valueBrush;
            }
        }
        else
        {
            if (currentTick - _lastValidFpsTick > FRAMETIME_TIMEOUT_TICKS)
            {
                const string dash = "-";
                fpsText = dash; fpsBrush = _valueBrush;
                lowText = dash; lowBrush = _valueBrush;
                ftText = dash; ftBrush = _valueBrush;
                _lastFpsUiUpdateTick = currentTick;
            }
            else
            {
                return;
            }
        }

        var displayData = new FpsDisplayData
        {
            FpsText = fpsText,
            FpsBrush = fpsBrush,
            LowFpsText = lowText,
            LowFpsBrush = lowBrush,
            FrameTimeText = ftText,
            FrameTimeBrush = ftBrush
        };

        Dispatcher.BeginInvoke(() => UpdateFpsDisplay(displayData), DispatcherPriority.Normal);
    }

    protected abstract void UpdateFpsDisplay(FpsDisplayData data);

    #endregion

    #region Main Loop & Data Refresh

    /// <summary>Waits; false when the OSD was hidden meanwhile. Hiding used to throw out of the loop on every hide.</summary>
    private static async Task<bool> DelayUnlessCancelledAsync(TimeSpan delay, CancellationToken token)
    {
        try
        {
            await Task.Delay(delay, token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task TheRing(CancellationToken token)
    {
        try
        {
            await _refreshLock.WaitAsync(-1, token);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            while (!token.IsCancellationRequested)
            {
                var loopStart = DateTime.Now;
                try
                {
                    await RefreshSensorsDataAsync(token);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Exception occurred when executing TheRing()", ex);
                    if (!await DelayUnlessCancelledAsync(TimeSpan.FromSeconds(1), token))
                        break;
                }

                var elapsed = DateTime.Now - loopStart;
                var delay = TimeSpan.FromSeconds(_OsdSettings.Store.OsdRefreshInterval) - elapsed;
                if (delay > TimeSpan.Zero && !await DelayUnlessCancelledAsync(delay, token))
                    break;
            }
        }
        finally
        {
            try { _refreshLock.Release(); } catch (ObjectDisposedException) { }
        }
    }

    private static GpuLimit? ReadGpuLimit()
    {
        try
        {
            return GpuLimitReading.Read();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"GPU limit not readable.", ex);
            return null;
        }
    }

    private async Task RefreshSensorsDataAsync(CancellationToken token)
    {
        var groupSnapshot = _sensorsGroupControllers.Snapshot;

        SensorsData? mainData = null;
        if (_hasLenovoController)
        {
            mainData = await _controller.GetDataAsync();
        }

        if (token.IsCancellationRequested) return;

        if (_uiUpdateThrottleMs > 0 && (DateTime.Now - _lastUpdate).TotalMilliseconds < _uiUpdateThrottleMs) return;

        _lastUpdate = DateTime.Now;

        // Detailed readings need hardware sensors (PawnIO). Without them, or in game-safe mode, use only
        // driver-free sources; anything else shows as missing instead of a stale value.
        var useDetailed = _applicationSettings.Store.EnableHardwareSensors && !_sensorsGroupControllers.IsPaused && !_gameSafeMode.IsActive;
        var snapshot = OsdSnapshotBuilder.Build(
            useDetailed ? groupSnapshot : null,
            mainData,
            useDetailed ? null : SystemMemory.GetStatus(),
            _hardwareSensorSettings.Store.ShowCpuAverageFrequency);

        // Read only while shown, and like the other NVIDIA readings only with hardware sensors on and outside game-safe mode.
        // The NVIDIA call runs on a worker thread: on the UI thread it held up the overlay's drawing each refresh.
        if (useDetailed && _activeItems.Contains(OsdItem.GpuLimit) && await Task.Run(ReadGpuLimit) is { } limit)
            snapshot = snapshot with { GpuLimit = GpuLimitReading.Label(limit) };

        await Dispatcher.BeginInvoke(() => UpdateSensorData(snapshot), DispatcherPriority.Normal);
    }

    protected abstract void UpdateSensorData(SensorSnapshot data);

    #endregion
}
