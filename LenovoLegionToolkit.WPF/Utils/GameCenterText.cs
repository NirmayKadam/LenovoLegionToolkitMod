using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.WPF.Resources;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>The Game Center's texts (Round F2), kept apart from the page so they can be checked.</summary>
public static class GameCenterText
{
    public static string Source(GameSource source) => source switch
    {
        GameSource.Steam => Resource.GameSource_Steam,
        GameSource.Epic => Resource.GameSource_Epic,
        GameSource.Gog => Resource.GameSource_Gog,
        GameSource.Xbox => Resource.GameSource_Xbox,
        GameSource.Windows => Resource.GameSource_Windows,
        _ => Resource.GameSource_Indra
    };

    public static string Sources(GameCenterGame game) => string.Join(" · ", game.Sources.Select(Source));

    /// <summary>Whether a game is listed: all of them, or (the default) only installed ones (30 Nov).</summary>
    public static bool Shown(GameCenterGame game, bool installedOnly) => !installedOnly || game.IsInstalled;

    /// <summary>The list's second line: where it's from, when it was last played, and whether it has a profile.</summary>
    public static string Info(GameCenterGame game, DateTime nowUtc)
    {
        var parts = new List<string> { Source(game.Sources.FirstOrDefault()) };
        if (!game.IsInstalled)
            parts.Add(Resource.GameCenter_NotInstalled);
        if (game.LastPlayedUtc is { } last)
            parts.Add(string.Format(Resource.GameCenter_LastPlayed, Ago(nowUtc - last)));
        if (game.Profile is not null)
            parts.Add(Resource.GameCenter_HasProfile);
        return string.Join(" · ", parts);
    }

    /// <summary>"today", "yesterday", "3 days ago", "5 weeks ago".</summary>
    public static string Ago(TimeSpan span) => span.TotalDays switch
    {
        < 1 => Resource.GameCenter_Today,
        < 2 => Resource.GameCenter_Yesterday,
        < 14 => string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_DaysAgo, (int)span.TotalDays),
        _ => string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_WeeksAgo, (int)(span.TotalDays / 7))
    };

    /// <summary>What the game's profile does, in a few words; null without a profile.</summary>
    public static string? Profile(GameProfile? profile, Func<PowerModeState, string> powerModeName)
    {
        if (profile is null)
            return null;
        if (!profile.Enabled)
            return Resource.GameCenter_ProfileOff;

        var parts = new List<string>();
        if (profile.PowerMode is { } mode)
            parts.Add(string.Format(Resource.GameCenter_ProfilePowerMode, powerModeName(mode)));
        if (profile.ForceGameSafe)
            parts.Add(Resource.GameCenter_ProfileGameSafe);
        if (profile.CloseApps.Count > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_ProfileCloses, profile.CloseApps.Count));
        if (profile.EfficiencyApps.Count > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_ProfileEases, profile.EfficiencyApps.Count));
        if (profile.PauseServices.Count > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_ProfilePauses, profile.PauseServices.Count));
        if (profile.PrioritizeNetwork)
            parts.Add(Resource.GameCenter_ProfileNetworkPriority);
        if (profile.LimitNetworkApps.Count > 0)
            parts.Add(string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_ProfileLimitsUpload, profile.LimitNetworkApps.Count));

        return parts.Count == 0 ? Resource.GameCenter_ProfileNothing : string.Join(" · ", parts);
    }

    /// <summary>"4 sessions, 6 h 20 min in total"; null without sessions.</summary>
    public static string? SessionsSummary(GameCenterGame game) =>
        game.Sessions.Count == 0 ? null : string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_SessionsSummary, game.Sessions.Count, GameSessionText.Duration(game.TimePlayed));

    // ---- Comparing two sessions (part 2) ----

    public static string Measure(SessionMeasure measure) => measure switch
    {
        SessionMeasure.Duration => Resource.GameCenter_Measure_Duration,
        SessionMeasure.AverageFps => Resource.GameCenter_Measure_AverageFps,
        SessionMeasure.LowFps => Resource.GameCenter_Measure_LowFps,
        SessionMeasure.MaxCpuTemperature => Resource.GameCenter_Measure_MaxCpuTemperature,
        SessionMeasure.MaxGpuTemperature => Resource.GameCenter_Measure_MaxGpuTemperature,
        SessionMeasure.AverageGpuClock => Resource.GameCenter_Measure_AverageGpuClock,
        _ => Resource.GameCenter_Measure_MaxGpuPower
    };

    /// <summary>A measured value as shown ("–" when it wasn't measured).</summary>
    public static string Value(SessionMeasure measure, double? value, TemperatureUnit unit) => value is not { } v ? "–" : measure switch
    {
        SessionMeasure.Duration => GameSessionText.Duration(TimeSpan.FromMinutes(v)),
        SessionMeasure.MaxCpuTemperature or SessionMeasure.MaxGpuTemperature => GameSessionText.Temperature((int)Math.Round(v), unit),
        SessionMeasure.AverageGpuClock => string.Format(CultureInfo.CurrentCulture, "{0:0} MHz", v),
        SessionMeasure.MaxGpuPower => string.Format(CultureInfo.CurrentCulture, "{0:0} W", v),
        _ => v.ToString("0", CultureInfo.CurrentCulture)
    };

    /// <summary>B − A with its sign and whether that's better or worse ("+6 · better"); empty when either wasn't measured or nothing changed.</summary>
    public static string Delta(SessionComparisonRow row, TemperatureUnit unit)
    {
        if (row.Delta is not { } d || Math.Abs(d) < 0.5)
            return string.Empty;

        var magnitude = row.Measure switch
        {
            SessionMeasure.Duration => GameSessionText.Duration(TimeSpan.FromMinutes(Math.Abs(d))),
            // A temperature difference: in °F it's 9/5 of the °C difference (no +32).
            SessionMeasure.MaxCpuTemperature or SessionMeasure.MaxGpuTemperature => unit == TemperatureUnit.F
                ? string.Format(CultureInfo.CurrentCulture, "{0:0} °F", Math.Abs(d) * 9 / 5)
                : string.Format(CultureInfo.CurrentCulture, "{0:0} °C", Math.Abs(d)),
            _ => Value(row.Measure, Math.Abs(d), unit)
        };

        var better = d > 0 == row.HigherIsBetter;
        return $"{(d > 0 ? "+" : "−")}{magnitude} · {(better ? Resource.GameCenter_Better : Resource.GameCenter_Worse)}";
    }

    /// <summary>One problem line: when, and the GPU readings just before it when there were any.</summary>
    public static string Problem(GameProblem problem) =>
        string.Format(Resource.GameCenter_Problem, problem.Utc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture),
            problem.Readings is null ? string.Empty : $" ({problem.Readings})");

    /// <summary>Whether <paramref name="game"/> matches the filter text (name, .exe name or source).</summary>
    public static bool Matches(GameCenterGame game, string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
            return true;

        var f = SearchIndex.Normalize(filter);
        return SearchIndex.Normalize(game.Name).Contains(f, StringComparison.Ordinal)
               || (game.ExeName is { } exe && SearchIndex.Normalize(exe).Contains(f, StringComparison.Ordinal))
               || game.Sources.Any(s => SearchIndex.Normalize(Source(s)).Contains(f, StringComparison.Ordinal));
    }
}
