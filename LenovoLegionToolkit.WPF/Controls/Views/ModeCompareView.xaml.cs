using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.ModeCompare;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Extensions;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Controls.Views;

/// <summary>
/// The mode compare test on the Performance page (Round F7): Start runs <see cref="ModeCompareRunner"/>, the same button
/// cancels it, and the results are shown as a table (one row per power mode). The runner puts the user's power mode back.
/// </summary>
public partial class ModeCompareView
{
    private readonly ModeCompareRunner _runner = IoCContainer.Resolve<ModeCompareRunner>();
    private readonly ApplicationSettings _settings = IoCContainer.Resolve<ApplicationSettings>();
    private CancellationTokenSource? _cts;

    public ModeCompareView()
    {
        // Leaving the page or hiding the window doesn't stop the test; the button cancels it.
        InitializeComponent();
    }

    private async void Button_Click(object sender, RoutedEventArgs e)
    {
        if (_cts is not null)
        {
            _cts.Cancel();
            _button.IsEnabled = false;
            return;
        }

        _cts = new CancellationTokenSource();
        _button.Content = Resource.ModeCompare_Cancel;
        _status.Visibility = Visibility.Visible;
        _progress.Visibility = Visibility.Visible;
        _progress.Value = 0;
        _table.Children.Clear();

        try
        {
            var progress = new Progress<ModeCompareProgress>(p =>
            {
                _status.Text = ModeCompareText.Progress(p, p.Mode.GetDisplayName());
                _progress.Value = ((p.ModeNumber - 1) + (p.Loading ? p.Fraction : 0)) / Math.Max(1, p.ModeCount);
            });

            var run = await _runner.RunAsync(progress, _cts.Token);
            _status.Text = ModeCompareText.Summary(run);
            ShowTable(run.Results);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Mode compare test failed.", ex);
            _status.Text = ModeCompareText.StopText(ModeCompareStop.Failed);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _progress.Visibility = Visibility.Collapsed;
            _button.Content = Resource.ModeCompare_Start;
            _button.IsEnabled = true;
        }
    }

    private void ShowTable(IReadOnlyList<ModeCompareResult> results)
    {
        _table.Children.Clear();
        _table.ColumnDefinitions.Clear();
        _table.RowDefinitions.Clear();
        if (results.Count == 0)
            return;

        var header = ModeCompareText.Header();
        for (var c = 0; c < header.Length; c++)
            _table.ColumnDefinitions.Add(new ColumnDefinition { Width = c == 0 ? new GridLength(1.2, GridUnitType.Star) : new GridLength(1, GridUnitType.Star) });

        var rows = new List<string[]> { header };
        foreach (var result in results)
            rows.Add(ModeCompareText.Row(result, result.Mode.GetDisplayName(), _settings.Store.TemperatureUnit));

        for (var r = 0; r < rows.Count; r++)
        {
            _table.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < rows[r].Length; c++)
            {
                var cell = new TextBlock
                {
                    Text = rows[r][c],
                    Margin = new Thickness(0, 2, 8, 2),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    FontWeight = r == 0 ? FontWeights.Medium : FontWeights.Normal,
                };
                cell.SetResourceReference(TextBlock.ForegroundProperty, r == 0 ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");
                Grid.SetRow(cell, r);
                Grid.SetColumn(cell, c);
                _table.Children.Add(cell);
            }
        }
    }
}

/// <summary>The words and numbers the mode compare test shows (kept apart from the view so tests can check them).</summary>
public static class ModeCompareText
{
    public const string NotRead = "—";

    public static string[] Header() =>
    [
        Resource.ModeCompare_Column_Mode,
        Resource.ModeCompare_Column_Watts,
        Resource.ModeCompare_Column_Temperature,
        Resource.ModeCompare_Column_Clock,
        Resource.ModeCompare_Column_Fan,
        Resource.ModeCompare_Column_Result,
    ];

    public static string[] Row(ModeCompareResult result, string modeName, TemperatureUnit unit) =>
    [
        modeName,
        result.SustainedWatts is { } w ? string.Create(CultureInfo.CurrentCulture, $"{w:0.0} W") : NotRead,
        result.MaxTemperature is { } t ? GameSessionText.Temperature((int)Math.Round(t), unit) : NotRead,
        result.SustainedMhz is { } mhz ? string.Create(CultureInfo.CurrentCulture, $"{mhz:0} MHz") : NotRead,
        result.MaxFanRpm is { } rpm ? string.Create(CultureInfo.CurrentCulture, $"{rpm:0} RPM") : NotRead,
        StopText(result.Stop),
    ];

    public static string StopText(ModeCompareStop stop) => stop switch
    {
        ModeCompareStop.Completed => Resource.ModeCompare_Stop_Completed,
        ModeCompareStop.TooHot => Resource.ModeCompare_Stop_TooHot,
        ModeCompareStop.OnBattery => Resource.ModeCompare_Stop_OnBattery,
        ModeCompareStop.Cancelled => Resource.ModeCompare_Stop_Cancelled,
        _ => Resource.ModeCompare_Stop_Failed,
    };

    public static string Progress(ModeCompareProgress progress, string modeName) => progress.Loading
        ? string.Format(CultureInfo.CurrentCulture, Resource.ModeCompare_Loading, modeName, progress.ModeNumber, progress.ModeCount, progress.Fraction * 100)
        : string.Format(CultureInfo.CurrentCulture, Resource.ModeCompare_Resting, modeName, progress.ModeNumber, progress.ModeCount);

    /// <summary>The line under the button when the test ends: on battery before it started, or how the run ended.</summary>
    public static string Summary(ModeCompareRun run) => run.Results.Count == 0
        ? run.Stop == ModeCompareStop.OnBattery ? Resource.ModeCompare_NeedsCharger : Resource.ModeCompare_AlreadyRunning
        : run.Stop == ModeCompareStop.Completed ? Resource.ModeCompare_Done : StopText(run.Stop) + " " + Resource.ModeCompare_ModePutBack;
}
