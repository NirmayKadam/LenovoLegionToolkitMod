using System;
using System.Collections.Generic;
using System.Linq;
using LenovoLegionToolkit.Lib.GameSessions;

namespace LenovoLegionToolkit.Lib.GameLibrary;

/// <summary>What is compared between two sessions.</summary>
public enum SessionMeasure
{
    Duration,
    AverageFps,
    LowFps,
    MaxCpuTemperature,
    MaxGpuTemperature,
    AverageGpuClock,
    MaxGpuPower
}

/// <summary>One line of a comparison: both values (null when not read) and B − A.</summary>
public sealed record SessionComparisonRow(SessionMeasure Measure, double? A, double? B, double? Delta, bool HigherIsBetter);

/// <summary>One session on the trend chart.</summary>
public sealed record SessionTrendPoint(DateTime StartUtc, int? AverageFps, int? LowFps, int? MaxCpuTemperature, int? MaxGpuTemperature);

/// <summary>A GPU driver error during one of the game's sessions.</summary>
public sealed record GameProblem(DateTime Utc, string? Readings);

/// <summary>
/// The Game Center's look at a game's past sessions (Round F2, part 2): a trend over the last sessions, two sessions
/// side by side, and the GPU driver errors recorded while it ran. Only values that were measured are shown; nothing
/// is estimated.
/// </summary>
public static class SessionInsights
{
    public static IReadOnlyList<SessionComparisonRow> Compare(GameSessionReport a, GameSessionReport b) =>
    [
        Row(SessionMeasure.Duration, a.Duration.TotalMinutes, b.Duration.TotalMinutes, higherIsBetter: true),
        Row(SessionMeasure.AverageFps, a.AverageFps, b.AverageFps, higherIsBetter: true),
        Row(SessionMeasure.LowFps, a.AverageLowFps, b.AverageLowFps, higherIsBetter: true),
        Row(SessionMeasure.MaxCpuTemperature, a.MaxCpuTemperature, b.MaxCpuTemperature, higherIsBetter: false),
        Row(SessionMeasure.MaxGpuTemperature, a.MaxGpuTemperature, b.MaxGpuTemperature, higherIsBetter: false),
        Row(SessionMeasure.AverageGpuClock, a.AverageGpuClock, b.AverageGpuClock, higherIsBetter: true),
        Row(SessionMeasure.MaxGpuPower, a.MaxGpuPower, b.MaxGpuPower, higherIsBetter: false),
    ];

    private static SessionComparisonRow Row(SessionMeasure measure, double? a, double? b, bool higherIsBetter) =>
        new(measure, a, b, a is { } x && b is { } y ? y - x : null, higherIsBetter);

    /// <summary>The last <paramref name="count"/> sessions, oldest first, for the trend chart.</summary>
    public static IReadOnlyList<SessionTrendPoint> Trend(GameCenterGame game, int count = 12) =>
        game.Sessions.OrderByDescending(s => s.StartUtc).Take(count).OrderBy(s => s.StartUtc)
            .Select(s => new SessionTrendPoint(s.StartUtc, s.AverageFps, s.AverageLowFps, s.MaxCpuTemperature, s.MaxGpuTemperature))
            .ToList();

    /// <summary>GPU driver errors during the game's sessions, newest first.</summary>
    public static IReadOnlyList<GameProblem> Problems(GameCenterGame game) =>
        game.Sessions.SelectMany(s => s.DriverErrors).OrderByDescending(e => e.Utc).Select(e => new GameProblem(e.Utc, e.Readings)).ToList();

    /// <summary>
    /// Points for a line through <paramref name="values"/> in a <paramref name="width"/> × <paramref name="height"/> box:
    /// evenly spread left to right, 0 at the bottom and <paramref name="top"/> at the top. A missing value breaks the
    /// line (null point); fewer than two values give none.
    /// </summary>
    public static IReadOnlyList<(double X, double Y)?> Line(IReadOnlyList<int?> values, double width, double height, double top)
    {
        if (values.Count < 2 || width <= 0 || height <= 0 || top <= 0)
            return [];

        var step = width / (values.Count - 1);
        return values.Select((v, i) => v is { } value
                ? ((double X, double Y)?)(i * step, height - Math.Clamp(value / top, 0, 1) * height)
                : null)
            .ToList();
    }
}
