using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using LenovoLegionToolkit.Lib.GameLibrary;

namespace LenovoLegionToolkit.WPF.Controls;

/// <summary>
/// The Game Center's small chart of a game's last sessions: average FPS (accent colour) and 1% low (caution colour), one
/// point per session, oldest on the left. A session without FPS (the OSD wasn't measuring it) leaves a gap. Draws
/// nothing for fewer than two sessions with FPS.
/// </summary>
public sealed class SessionTrendControl : FrameworkElement
{
    private IReadOnlyList<SessionTrendPoint> _points = [];

    public SessionTrendControl()
    {
        Height = 90;
        SnapsToDevicePixels = true;
    }

    public IReadOnlyList<SessionTrendPoint> Points
    {
        get => _points;
        set
        {
            _points = value;
            InvalidateVisual();
        }
    }

    /// <summary>The value at the top of the chart: a little above the highest FPS, rounded up to 10.</summary>
    internal static double Top(IReadOnlyList<SessionTrendPoint> points)
    {
        var max = points.SelectMany(p => new[] { p.AverageFps, p.LowFps }).Where(v => v is > 0).Select(v => v!.Value).DefaultIfEmpty(0).Max();
        return max <= 0 ? 0 : Math.Ceiling(max * 1.1 / 10) * 10;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var top = Top(_points);
        if (top <= 0 || _points.Count(p => p.AverageFps is > 0) < 2 || ActualWidth <= 0)
            return;

        var gridPen = new Pen(Brush("CardStrokeColorDefaultBrush", Brushes.Gray), 1);
        dc.DrawLine(gridPen, new Point(0, ActualHeight), new Point(ActualWidth, ActualHeight));
        dc.DrawLine(gridPen, new Point(0, 0), new Point(ActualWidth, 0));

        DrawLine(dc, _points.Select(p => p.AverageFps is > 0 ? p.AverageFps : null).ToList(), top, Brush("SystemAccentColorSecondaryBrush", Brushes.DodgerBlue));
        DrawLine(dc, _points.Select(p => p.LowFps is > 0 ? p.LowFps : null).ToList(), top, Brush("SystemFillColorCautionBrush", Brushes.Goldenrod));

        var label = new FormattedText(top.ToString("0", CultureInfo.CurrentCulture) + " FPS", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 10, Brush("TextFillColorSecondaryBrush", Brushes.Gray), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(label, new Point(2, 2));
    }

    private void DrawLine(DrawingContext dc, IReadOnlyList<int?> values, double top, Brush brush)
    {
        var pen = new Pen(brush, 2) { LineJoin = PenLineJoin.Round };
        var points = SessionInsights.Line(values, ActualWidth, ActualHeight, top);
        for (var i = 0; i < points.Count; i++)
        {
            if (points[i] is not { } p)
                continue;

            dc.DrawEllipse(brush, null, new Point(p.X, p.Y), 2.5, 2.5);
            if (i + 1 < points.Count && points[i + 1] is { } next)
                dc.DrawLine(pen, new Point(p.X, p.Y), new Point(next.X, next.Y));
        }
    }

    private Brush Brush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;
}
