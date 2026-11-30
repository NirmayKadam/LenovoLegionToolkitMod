using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using LenovoLegionToolkit.WPF.Resources;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>One place the search box can take you: a page, or a section of Settings.</summary>
/// <param name="Title">What is shown and searched first.</param>
/// <param name="PageTag">The page (its tag in the left menu).</param>
/// <param name="SettingsTab">For Settings: the section to open.</param>
/// <param name="Words">More words it is found by (English, lower case).</param>
public sealed record SearchEntry(string Title, string PageTag, string? SettingsTab, params string[] Words);

/// <summary>
/// The search box (Ctrl+K, Round F1): finds pages, Settings sections and the main features by name, so nothing has to be
/// hunted for in Settings. Titles come from the app's own texts; the extra words are the names people use for them.
/// </summary>
public static class SearchIndex
{
    public static IReadOnlyList<SearchEntry> All { get; } =
    [
        // Pages
        new(Resource.MainWindow_NavigationItem_Dashboard, "dashboard", null, "home", "overview", "sensors", "temperature", "usage"),
        new(Resource.MainWindow_NavigationItem_Health, "health", null, "check", "problems", "warnings"),
        new(Resource.MainWindow_NavigationItem_Games, "games", null, "game", "gaming", "play"),
        new(Resource.MainWindow_NavigationItem_Performance, "performance", null, "power", "speed", "cpu", "gpu"),
        new(Resource.MainWindow_NavigationItem_Display, "display", null, "screen", "monitor"),
        new(Resource.MainWindow_NavigationItem_Keyboard, "keyboardBacklight", null, "rgb", "lighting", "backlight", "spectrum"),
        new(Resource.MainWindow_NavigationItem_Keyboard, "lampArrayKeyboardBacklight", null, "rgb", "lighting", "backlight", "lamparray"),
        new(Resource.MainWindow_NavigationItem_Battery, "battery", null, "charge", "charging", "charge limit", "conservation", "rapid charge"),
        new(Resource.MainWindow_NavigationItem_Actions, "automation", null, "automation", "quick action", "trigger", "schedule"),
        new(Resource.MainWindow_NavigationItem_Macro, "macro", null, "macros", "keys", "record"),
        new(Resource.MainWindow_NavigationItem_Packages, "packages", null, "drivers", "bios", "downloads", "updates"),
        new(Resource.MainWindow_NavigationItem_Settings, "settings", null, "options", "preferences"),
        new(Resource.MainWindow_NavigationItem_About, "about", null, "version", "license"),

        // Settings sections
        new(Resource.SettingsPage_Category_AppBehavior, "settings", "AppBehavior", "start", "autorun", "tray", "minimize", "sensors", "notifications", "backup"),
        new(Resource.SettingsPage_Category_Appearance, "settings", "Appearance", "theme", "dark", "light", "skin", "accent", "language", "background"),
        new(Resource.SettingsPage_Category_SmartKeys, "settings", "SmartKeys", "fn", "special keys", "star key"),
        new(Resource.SettingsPage_Category_SoftwareControl, "settings", "SoftwareControl", "vantage", "legion zone", "legion space", "lenovo software"),
        new(Resource.SettingsPage_Category_Updates, "settings", "Updates", "update", "new version"),
        new(Resource.SettingsPage_Category_Integrations, "settings", "Integrations", "hwinfo", "ipc", "cli"),
        new(Resource.SettingsPage_Notifications_Title, "settings", "AppBehavior", "popup", "notification"),
        new(Resource.SettingsPage_HardwareSensors_Title, "settings", "AppBehavior", "pawnio", "sensors"),
        new(Resource.SettingsPage_BackupSettings_Title, "settings", "AppBehavior", "restore", "export"),
        new(Resource.SettingsPage_Theme_Title, "settings", "Appearance", "dark mode", "neon", "retro", "fluent"),
        new(Resource.SettingsPage_Language_Title, "settings", "Appearance", "language"),
        new(Resource.SettingsPage_TrayQuickPanel_Title, "settings", "AppBehavior", "quick panel", "tray", "notification area"),

        // Features
        new(Resource.GodModeSettingsWindow_Title, "performance", null, "custom mode", "god mode", "power limit", "tdp", "pl1", "pl2", "temperature limit"),
        new(Resource.FanCurvesWindow_Title, "performance", null, "fan", "fans", "fan curve", "cooling", "noise"),
        new(Resource.PowerModeProfiles_Title, "performance", null, "profile", "per mode"),
        new(Resource.SettingsPage_WindowsPowerModes_Title, "performance", null, "windows power mode", "best performance", "best power efficiency"),
        new(Resource.SettingsPage_WindowsPowerPlans_Title, "performance", null, "power plan", "power scheme"),
        new(Resource.ComboBoxHybridModeControl_Title, "performance", null, "hybrid", "gpu mode", "dgpu", "igpu", "advanced optimus", "mux"),
        new(Resource.DiscreteGPUControl_Title, "performance", null, "nvidia", "dgpu", "gpu"),
        new(Resource.OverclockDiscreteGPUControl_Title, "performance", null, "overclock", "oc", "undervolt", "core clock", "memory clock"),
        new(Resource.ModeCompare_Title, "performance", null, "stress test", "benchmark", "compare", "watts", "sustained"),
        new(Resource.ResolutionControl_Title, "display", null, "resolution"),
        new(Resource.RefreshRateControl_Title, "display", null, "refresh rate", "hz", "144", "60"),
        new(Resource.DpiScaleControl_Title, "display", null, "dpi", "scale", "scaling", "zoom"),
        new(Resource.HDRControl_Title, "display", null, "hdr"),
        new(Resource.OverDriveControl_Title, "display", null, "overdrive", "response time", "ghosting"),
        new(Resource.SettingsPage_BootLogo_Title, "display", null, "boot logo", "startup logo"),
        new(Resource.GameProfiles_Title, "games", null, "game profile", "per game"),
        new(Resource.GameSessions_Title, "games", null, "session", "fps", "history", "report"),
        new(Resource.BackgroundServices_Title, "games", null, "services", "pause"),
        new(Resource.SettingsPage_Osd_Title, "games", null, "osd", "overlay", "fps counter", "on screen display"),
        new(Resource.BatteryModeControl_Title, "battery", null, "battery mode", "conservation", "rapid charge", "normal charge"),
    ];

    /// <summary>The title of a Settings section, by its key (as <see cref="Pages.SettingsPage"/> lists them); null for an unknown key.</summary>
    public static string? SettingsSectionTitle(string key) => key switch
    {
        "AppBehavior" => Resource.SettingsPage_Category_AppBehavior,
        "Appearance" => Resource.SettingsPage_Category_Appearance,
        "SmartKeys" => Resource.SettingsPage_Category_SmartKeys,
        "SoftwareControl" => Resource.SettingsPage_Category_SoftwareControl,
        "Updates" => Resource.SettingsPage_Category_Updates,
        "Integrations" => Resource.SettingsPage_Category_Integrations,
        _ => null
    };

    /// <summary>Lower case, without accents, for comparing.</summary>
    internal static string Normalize(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark))
            builder.Append(c);
        return builder.ToString().Normalize(NormalizationForm.FormC).Trim();
    }

    /// <summary>
    /// How well <paramref name="entry"/> matches: the title counts more than the extra words, a whole match more than a
    /// start, a start more than a part. Every word of the query must match somewhere; 0 means no match.
    /// </summary>
    internal static int Score(SearchEntry entry, string query)
    {
        var terms = Normalize(query).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (terms.Length == 0)
            return 0;

        var title = Normalize(entry.Title);
        var titleWords = title.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var words = entry.Words.Select(Normalize).ToArray();
        var whole = Normalize(query);

        var score = 0;
        if (title == whole)
            score += 100;
        else if (title.StartsWith(whole, StringComparison.Ordinal))
            score += 60;
        if (words.Contains(whole))
            score += 10;   // a little: a word of the title still counts more than an exact extra word

        foreach (var term in terms)
        {
            var best = 0;
            if (titleWords.Any(w => w.StartsWith(term, StringComparison.Ordinal)))
                best = 30;
            else if (title.Contains(term, StringComparison.Ordinal))
                best = 20;
            else if (words.Any(w => w.StartsWith(term, StringComparison.Ordinal) || w.Contains(' ' + term, StringComparison.Ordinal)))
                best = 15;
            else if (words.Any(w => w.Contains(term, StringComparison.Ordinal)))
                best = 5;

            if (best == 0)
                return 0;
            score += best;
        }

        return score;
    }

    /// <summary>The best matches for <paramref name="query"/> among the places this laptop has, best first.</summary>
    public static IReadOnlyList<SearchEntry> Find(string query, Func<SearchEntry, bool> available, int max = 8) =>
        All.Where(available)
            .Select(entry => (Entry: entry, Score: Score(entry, query)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.Entry)
            .Take(max)
            .ToList();
}
