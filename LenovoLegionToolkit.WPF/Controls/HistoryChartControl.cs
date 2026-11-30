using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Controls;

/// <summary>A small time chart for the History section (Round F5): up to two series, gaps left open.</summary>
public sealed class HistoryChartControl : FrameworkElement
{
    public sealed record Series(IReadOnlyList<(DateTime Utc, int Value)> Readings, string BrushKey, Brush Fallback);

    private IReadOnlyList<Series> _series = [];
    private DateTime _from;
    private DateTime _to;
    private double _min;
    private double _max = 100;
    private string _unit = string.Empty;

    public HistoryChartControl() => Height = 110;

    public void Show(IReadOnlyList<Series> series, DateTime fromUtc, DateTime toUtc, double min, double max, string unit)
    {
        (_series, _from, _to, _min, _max, _unit) = (series, fromUtc, toUtc, min, max, unit);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 0 || _to <= _from)
            return;

        var grid = new Pen(TryFindResource("CardStrokeColorDefaultBrush") as Brush ?? Brushes.Gray, 1);
        dc.DrawLine(grid, new Point(0, 0), new Point(ActualWidth, 0));
        dc.DrawLine(grid, new Point(0, ActualHeight), new Point(ActualWidth, ActualHeight));

        var gap = TimeSpan.FromTicks(Math.Max(Lib.History.SensorHistoryRecorder.Interval.Ticks * 3, (_to - _from).Ticks / 200));
        foreach (var series in _series)
        {
            var pen = new Pen(TryFindResource(series.BrushKey) as Brush ?? series.Fallback, 1.5) { LineJoin = PenLineJoin.Round };
            foreach (var line in HistoryChart.Lines(series.Readings, _from, _to, ActualWidth, ActualHeight, _min, _max, gap))
            {
                for (var i = 1; i < line.Count; i++)
                    dc.DrawLine(pen, line[i - 1], line[i]);
            }
        }

        var label = new FormattedText($"{_max:0}{_unit}", CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 10,
            TryFindResource("TextFillColorSecondaryBrush") as Brush ?? Brushes.Gray, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(label, new Point(2, 2));
    }
}
