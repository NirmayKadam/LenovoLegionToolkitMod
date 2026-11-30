using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.Messaging;
using LenovoLegionToolkit.Lib.Messaging.Messages;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Pages;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Windows.Utils;

/// <summary>
/// The tray quick panel (Round F4): power mode, GPU mode, refresh rate and charge limit (the same cards as the
/// Dashboard), the on-screen display, CPU/GPU temperature, and "Open Indra". Opened by a click on the tray icon, closed by
/// a click elsewhere, Escape, or the same click again. Its temperatures are read every 2 s only while it's open.
/// </summary>
public partial class QuickPanelWindow
{
    private static readonly DashboardItem[] Cards = [DashboardItem.HybridMode, DashboardItem.RefreshRate, DashboardItem.ChargeThreshold];
    private static readonly TimeSpan ReopenGuard = TimeSpan.FromMilliseconds(400);

    private static QuickPanelWindow? _open;
    private static long _closedByDeactivationAt;

    private readonly SensorsController _sensors = IoCContainer.Resolve<SensorsController>();
    private readonly ApplicationSettings _settings = IoCContainer.Resolve<ApplicationSettings>();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Action _openIndra;
    private bool _closing;

    /// <summary>Whether the panel is on screen (it counts as Indra being shown: no power saving meanwhile).</summary>
    public static bool IsOpen => _open is not null;

    private QuickPanelWindow(Action openIndra)
    {
        _openIndra = openIndra;
        InitializeComponent();
        PlaceNearTray();

        Loaded += QuickPanelWindow_Loaded;

        // Placed again whenever its size changes: cards hide themselves after they're added (not supported here, the
        // screen not ready yet), the window then shrank and kept its top edge, so it ended up near the top of the screen.
        SizeChanged += (_, _) => PlaceNearTray();
        Deactivated += (_, _) =>
        {
            _closedByDeactivationAt = Environment.TickCount64;
            CloseOnce();
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
                CloseOnce();
        };
        Closed += (_, _) =>
        {
            _timer.Stop();
            _open = null;
            EfficiencyMode.Update();
        };
        _timer.Tick += async (_, _) => await ShowTemperaturesAsync();
    }

    /// <summary>
    /// Opens the panel, or closes it when it's open. A click on the tray icon first takes the focus from an open panel,
    /// which closes it; that same click then must not open it again.
    /// </summary>
    public static void Toggle(Action openIndra)
    {
        if (_open is not null)
        {
            _open.CloseOnce();
            return;
        }

        if (Environment.TickCount64 - _closedByDeactivationAt < ReopenGuard.TotalMilliseconds)   // all on the UI thread
            return;

        _open = new QuickPanelWindow(openIndra);
        _open.Show();
        _open.Activate();
        EfficiencyMode.Update();
    }

    /// <summary>Closes the panel if it's open (a double click on the tray icon opens Indra instead).</summary>
    public static void CloseIfOpen() => _open?.CloseOnce();

    private void CloseOnce()
    {
        if (_closing)
            return;
        _closing = true;
        Close();
    }

    private async void QuickPanelWindow_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await HubPageContent.AddCardsAsync(_cards, Cards);
            UpdateLayout();
            QuickPanel.MakeHeadersCompact(_cards);
            PlaceNearTray();
            await ShowTemperaturesAsync();
            _timer.Start();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Quick panel: setting up failed.", ex);
        }
    }

    private void PlaceNearTray()
    {
        var screen = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
        // Before the first layout there's no size yet: a guess keeps it from showing in Windows' default spot first.
        var size = new Size(ActualWidth > 0 ? ActualWidth : Width, ActualHeight > 0 ? ActualHeight : 320);
        var place = QuickPanel.Place(SystemParameters.WorkArea, screen, size);
        Left = place.X;
        Top = place.Y;
    }

    private async Task ShowTemperaturesAsync()
    {
        try
        {
            if (!await _sensors.IsSupportedAsync())
                return;

            var data = await _sensors.GetDataAsync();
            var unit = _settings.Store.TemperatureUnit;
            _temperatures.Text = QuickPanel.Temperatures(data.CPU.Temperature, data.GPU.Temperature, c => GameSessionText.Temperature(c, unit), Resource.QuickPanel_GpuAsleep);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Quick panel: temperatures not read.", ex);
        }
    }

    private void OsdButton_Click(object sender, RoutedEventArgs e) => MessagingCenter.Publish(new OsdChangedMessage(ToggleState.Toggle));

    private void OpenButton_Click(object sender, RoutedEventArgs e)
    {
        CloseOnce();
        _openIndra();
    }
}
