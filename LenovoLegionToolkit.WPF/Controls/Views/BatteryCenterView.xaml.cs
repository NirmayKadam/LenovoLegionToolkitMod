using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.BatteryCenter;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Controls.Views;

/// <summary>
/// The battery center on the Battery page (Round F6): health over time (from Indra's daily record), how long the battery
/// would last now in each power mode (from what each mode drained while on battery), and travel charge.
/// </summary>
public partial class BatteryCenterView
{
    private readonly TravelChargeController _travelCharge = IoCContainer.Resolve<TravelChargeController>();

    public BatteryCenterView()
    {
        InitializeComponent();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            var store = BatteryCenterStore.Default;
            var (health, drain) = await Task.Run(() => (store.ReadHealth(), store.ReadDrain()));
            Battery.TryGetBatteryInformation(out var info);

            var latest = health.LastOrDefault();
            _healthText.Text = BatteryCenterText.Health(latest, health.FirstOrDefault());
            var points = health.Where(h => h.HealthPercent is not null).Select(h => (h.Date.ToUniversalTime(), (int)Math.Round(h.HealthPercent!.Value))).ToList();
            _healthChart.Visibility = points.Count >= 2 ? Visibility.Visible : Visibility.Collapsed;
            if (points.Count >= 2)
            {
                _healthChart.Show([new HistoryChartControl.Series(points, "SystemAccentColorSecondaryBrush", Brushes.DodgerBlue)],
                    points[0].Item1, points[^1].Item1, Math.Max(0, points.Min(p => p.Item2) - 10), 100, "%");
            }

            _runtimes.ItemsSource = BatteryCenterText.Runtimes(drain, info.EstimateChargeRemaining, mode => ((PowerModeState)mode).GetDisplayName());
            ShowTravelCharge();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Battery center: showing it failed.", ex);
        }
    }

    private void ShowTravelCharge()
    {
        _travelButton.Content = _travelCharge.IsActive ? Resource.BatteryCenter_Travel_Cancel : Resource.BatteryCenter_Travel_Start;
        _travelHeader.Success = _travelCharge.IsActive ? Resource.BatteryCenter_Travel_Active : string.Empty;
    }

    private async void TravelButton_Click(object sender, RoutedEventArgs e)
    {
        _travelButton.IsEnabled = false;
        try
        {
            if (_travelCharge.IsActive)
            {
                await Task.Run(() => _travelCharge.RestoreAsync("cancelled"));
                _travelHeader.Warning = string.Empty;
            }
            else
            {
                var result = await Task.Run(_travelCharge.StartAsync);
                _travelHeader.Warning = result switch
                {
                    TravelChargeStart.AlreadyCharges => Resource.BatteryCenter_Travel_AlreadyFull,
                    TravelChargeStart.NotSupported => Resource.BatteryCenter_Travel_NotSupported,
                    _ => string.Empty
                };
            }
        }
        catch (Exception ex)
        {
            UiErrors.Report("Travel charge", ex);
        }
        finally
        {
            _travelButton.IsEnabled = true;
            ShowTravelCharge();
        }
    }
}

/// <summary>The battery center's wording (Round F6), kept apart so it can be checked.</summary>
public static class BatteryCenterText
{
    public static string Health(BatteryHealthEntry? latest, BatteryHealthEntry? first)
    {
        if (latest?.HealthPercent is not { } percent)
            return Resource.BatteryCenter_Health_Unknown;

        var text = string.Format(CultureInfo.CurrentCulture, Resource.BatteryCenter_Health_Now, percent, latest.CycleCount);
        if (first?.HealthPercent is { } before && first.Date < latest.Date)
            text += " " + string.Format(CultureInfo.CurrentCulture, Resource.BatteryCenter_Health_Since, before, first.Date.ToString("d", CultureInfo.CurrentCulture));
        return text;
    }

    public static System.Collections.Generic.IReadOnlyList<string> Runtimes(System.Collections.Generic.IReadOnlyDictionary<int, BatteryCenterStore.Drain> drain,
        int remainingMilliwattHours, Func<int, string> modeName)
    {
        if (drain.Count == 0)
            return [Resource.BatteryCenter_Runtime_None];

        return drain.OrderBy(d => d.Key).Select(d =>
        {
            var runtime = BatteryCenterStore.Runtime(remainingMilliwattHours, d.Value.AverageMilliwatts, d.Value.Count);
            return runtime is { } r
                ? string.Format(CultureInfo.CurrentCulture, Resource.BatteryCenter_Runtime_Mode, modeName(d.Key), GameSessionText.Duration(r), d.Value.AverageMilliwatts!.Value / 1000)
                : string.Format(CultureInfo.CurrentCulture, Resource.BatteryCenter_Runtime_NotYet, modeName(d.Key));
        }).ToList();
    }
}
