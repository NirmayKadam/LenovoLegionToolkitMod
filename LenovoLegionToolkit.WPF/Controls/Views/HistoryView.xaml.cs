using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.History;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Controls.Views;

/// <summary>
/// The History section of the Performance page (Round F5): the on/off switch for keeping the history, the last hour, day
/// or week of CPU/GPU temperature and fan speed, what may be slowing the laptop now, and the fan drift. Reads the files
/// each time it's shown or the range changes.
/// </summary>
public partial class HistoryView
{
    private readonly ApplicationSettings _settings = IoCContainer.Resolve<ApplicationSettings>();
    private readonly SensorHistoryRecorder _recorder = IoCContainer.Resolve<SensorHistoryRecorder>();

    public HistoryView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private TimeSpan Range => _week.IsChecked == true ? TimeSpan.FromDays(7) : _day.IsChecked == true ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1);

    private async Task RefreshAsync()
    {
        try
        {
            _keepToggle.IsChecked = _settings.Store.KeepSensorHistory;
            _charts.Visibility = _settings.Store.KeepSensorHistory ? Visibility.Visible : Visibility.Collapsed;
            if (!_settings.Store.KeepSensorHistory)
                return;

            var now = DateTime.UtcNow;
            var from = now - Range;
            var store = SensorHistoryStore.Default;
            var all = await Task.Run(() => store.Read(now - SensorHistoryStore.Retention));
            var shown = all.Where(s => s.Utc >= from).ToList();

            _temperatureChart.Show(
            [
                new HistoryChartControl.Series(shown.Select(s => (s.Utc, s.CpuTemperature)).ToList(), "SystemAccentColorSecondaryBrush", Brushes.DodgerBlue),
                new HistoryChartControl.Series(shown.Select(s => (s.Utc, s.GpuTemperature)).ToList(), "SystemFillColorCautionBrush", Brushes.Goldenrod),
            ], from, now, 30, 100, " °C");

            var maxFan = Math.Max(1000, shown.Select(s => Math.Max(s.CpuFan, s.GpuFan)).DefaultIfEmpty(0).Max());
            _fanChart.Show(
            [
                new HistoryChartControl.Series(shown.Select(s => (s.Utc, s.CpuFan)).ToList(), "SystemAccentColorSecondaryBrush", Brushes.DodgerBlue),
                new HistoryChartControl.Series(shown.Select(s => (s.Utc, s.GpuFan)).ToList(), "SystemFillColorCautionBrush", Brushes.Goldenrod),
            ], from, now, 0, Math.Ceiling(maxFan / 500.0) * 500, " RPM");

            var unit = _settings.Store.TemperatureUnit;
            _slowdown.ItemsSource = HistoryChart.Slowdown(all.LastOrDefault(s => now - s.Utc < TimeSpan.FromMinutes(2)), c => GameSessionText.Temperature(c, unit));
            _drift.Text = HistoryChart.Drift(FanDrift.Compute(all, now));
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"History: showing it failed.", ex);
        }
    }

    private async void Range_Checked(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
            await RefreshAsync();
    }

    private async void KeepToggle_Click(object sender, RoutedEventArgs e)
    {
        var on = _keepToggle.IsChecked == true;
        _settings.Store.KeepSensorHistory = on;
        _settings.SynchronizeStore();
        _recorder.Apply(on);
        // The gaming pause watches for games only while something could be paused (30 Nov).
        await Task.Run(IoCContainer.Resolve<Lib.GameProfiles.GamingPauseController>().ApplyAsync);
        await RefreshAsync();
    }
}
