using System;
using System.Collections.Generic;
using System.Linq;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.Settings;

namespace LenovoLegionToolkit.Lib.GameLibrary;

/// <summary>
/// The quick profile changes the Game Center makes on its page (Round F2, part 2): create a profile for a game, and set
/// its power mode, game-safe mode and on/off. The full editor (apps and services) stays in the game profiles window;
/// both save the same store, so either sees the other's changes.
/// </summary>
public static class GameProfileEdits
{
    /// <summary>
    /// The game's profile, created (on, changing nothing yet) when it has none. Null when the game's program can't have
    /// one: Indra itself or a protected Windows program.
    /// </summary>
    public static GameProfile? EnsureProfile(GameProfileSettings.GameProfileSettingsStore store, string exeName, string? exePath, string name)
    {
        if (string.IsNullOrWhiteSpace(exeName) || string.Equals(exeName, AppRules.LltProcessName, StringComparison.OrdinalIgnoreCase) || AppRules.IsProtectedName(exeName))
            return null;

        var existing = store.Profiles.FirstOrDefault(p => string.Equals(p.ExeName, exeName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
            return existing;

        var profile = new GameProfile { Name = string.IsNullOrWhiteSpace(name) ? exeName : name, ExeName = exeName, ExePath = exePath };
        store.Profiles.Add(profile);
        return profile;
    }

    /// <summary>
    /// Whether turning <paramref name="profile"/> on must ask first: it changes other apps or services and the user
    /// hasn't confirmed that yet (the same rule as the profiles window).
    /// </summary>
    public static bool NeedsConfirmationToEnable(GameProfile profile) =>
        !profile.ChangesConfirmed && (profile.EfficiencyApps.Count + profile.CloseApps.Count + profile.PauseServices.Count + profile.LimitNetworkApps.Count) > 0;

    /// <summary>
    /// Round F9: the programs typed in the "limit upload" box (commas or semicolons between them), kept as the profile
    /// lists keep apps: file names without ".exe", each once. Names that aren't plain file names are dropped.
    /// </summary>
    public static List<string> ParseAppList(string? text) =>
        (text ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(NetworkPriority.ToAppName)
            .OfType<string>()
            .Select(name => name[..^4])
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The apps as shown in the box.</summary>
    public static string FormatAppList(IEnumerable<string> apps) => string.Join(", ", apps);

    /// <summary>The upload limit typed (Mbit/s), kept between 1 and 1000; <paramref name="current"/> when it isn't a number.</summary>
    public static int ParseMbps(string? text, int current) =>
        int.TryParse(text?.Trim(), out var mbps) ? Math.Clamp(mbps, NetworkPriority.MinLimitMbps, NetworkPriority.MaxLimitMbps) : current;
}
