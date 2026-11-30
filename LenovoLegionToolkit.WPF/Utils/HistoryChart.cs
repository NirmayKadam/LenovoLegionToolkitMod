using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using LenovoLegionToolkit.Lib.History;
using LenovoLegionToolkit.WPF.Resources;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>The History section's drawing and wording (Round F5), kept apart from the controls so they can be checked.</summary>
public static class HistoryChart
{
    /// <summary>
    /// The lines for one series in a <paramref name="width"/> × <paramref name="height"/> box, time left to right from
    /// <paramref name="fromUtc"/> to <paramref name="toUtc"/>, <paramref name="min"/> at the bottom and <paramref name="max"/>
    /// at the top. A reading that wasn't taken (below 0) or a gap longer than <paramref name="maxGap"/> (Indra wasn't
    /// running, the laptop slept) starts a new line, so nothing is drawn across it.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<Point>> Lines(IEnumerable<(DateTime Utc, int Value)> readings, DateTime fromUtc, DateTime toUtc,
        double width, double height, double min, double max, TimeSpan maxGap)
    {
        var lines = new List<IReadOnlyList<Point>>();
        if (width <= 0 || height <= 0 || toUtc <= fromUtc || max <= min)
            return lines;

        var span = (toUtc - fromUtc).TotalSeconds;
        List<Point>? current = null;
        DateTime? last = null;

        foreach (var (utc, value) in readings.Where(r => r.Utc >= fromUtc && r.Utc <= toUtc).OrderBy(r => r.Utc))
        {
            if (value < 0 || (last is { } l && utc - l > maxGap))
            {
                if (current is { Count: > 1 })
                    lines.Add(current);
                current = null;
            }

            last = utc;
            if (value < 0)
                continue;

            current ??= [];
            var x = (utc - fromUtc).TotalSeconds / span * width;
            var y = height - Math.Clamp((value - min) / (max - min), 0, 1) * height;
            current.Add(new Point(x, y));
        }

        if (current is { Count: > 1 })
            lines.Add(current);
        return lines;
    }

    /// <summary>
    /// Why the laptop may be slower right now, from the latest reading: temperatures at the point where the CPU or GPU
    /// slows down, or a CPU or GPU fully used. Plain words; only what the readings show.
    /// </summary>
    public static IReadOnlyList<string> Slowdown(HistorySample? latest, Func<int, string> temperature)
    {
        if (latest is null)
            return [Resource.History_Slowdown_NoReading];

        var reasons = new List<string>();
        if (latest.CpuTemperature >= 95)
            reasons.Add(string.Format(Resource.History_Slowdown_CpuHot, temperature(latest.CpuTemperature)));
        if (latest.GpuTemperature >= 87)
            reasons.Add(string.Format(Resource.History_Slowdown_GpuHot, temperature(latest.GpuTemperature)));
        if (latest.CpuLoad >= 95)
            reasons.Add(Resource.History_Slowdown_CpuBusy);
        if (latest.GpuLoad >= 95)
            reasons.Add(Resource.History_Slowdown_GpuBusy);

        return reasons.Count == 0 ? [Resource.History_Slowdown_None] : reasons;
    }

    /// <summary>The fan drift in words.</summary>
    public static string Drift(FanDrift drift) => drift switch
    {
        { IsReady: false } => string.Format(CultureInfo.CurrentCulture, Resource.History_Drift_NotReady, Math.Max(0, Math.Ceiling(21 - drift.DaysOfHistory))),
        { ShouldReport: true } => string.Format(CultureInfo.CurrentCulture, Resource.History_Drift_Higher, drift.Percent),
        _ => Resource.History_Drift_Normal
    };
}
