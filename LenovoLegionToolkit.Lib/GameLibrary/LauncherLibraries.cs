using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib.Utils;
using Newtonsoft.Json.Linq;

namespace LenovoLegionToolkit.Lib.GameLibrary;

/// <summary>Where a game in the Game Center was found.</summary>
public enum GameSource
{
    Steam,
    Epic,
    Gog,

    /// <summary>Xbox app / Microsoft Store games (packages with a <c>MicrosoftGame.config</c>).</summary>
    Xbox,

    /// <summary>Windows' own list of games (Game Bar's), the one game detection already uses.</summary>
    Windows,

    /// <summary>Only Indra knows it: a game profile or a past game session.</summary>
    Indra
}

/// <summary>A game a launcher has installed, as read from the launcher's own files.</summary>
/// <param name="LaunchTarget">What starts it: the launcher's link, or the game's .exe.</param>
/// <param name="ArtPath">A cover picture the launcher keeps on this laptop, when there is one.</param>
public sealed record InstalledGame(string Name, GameSource Source, string? InstallPath, string? ExePath, string? LaunchTarget, string? ArtPath = null);

/// <summary>
/// Reads the games Steam, Epic and GOG have installed, from their local files and registry keys only. Nothing is sent
/// anywhere, no launcher is started, and a launcher that isn't installed (or a file that can't be read) simply gives
/// no games.
/// </summary>
public static class LauncherLibraries
{
    // ---- Steam ----

    /// <summary>Steam's tools that show up as installed "games".</summary>
    private static readonly string[] SteamToolPrefixes = ["Proton", "Steam Linux Runtime", "Steamworks Common Redistributables", "SteamVR"];

    private const int SteamFullyInstalled = 4;   // StateFlags bit

    /// <summary>Steam's installed games, from <c>steamapps\libraryfolders.vdf</c> and each library's <c>appmanifest_*.acf</c>.</summary>
    public static IReadOnlyList<InstalledGame> ReadSteam(string? steamRoot)
    {
        if (string.IsNullOrWhiteSpace(steamRoot) || !Directory.Exists(steamRoot))
            return [];

        var libraries = new List<string> { steamRoot };
        var libraryFile = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (File.Exists(libraryFile))
        {
            var folders = Vdf.Parse(SafeRead(libraryFile)).Block("libraryfolders");
            foreach (var value in folders?.Values ?? Enumerable.Empty<object>())
            {
                // New format: a block with "path"; old format: the path itself.
                var path = value switch
                {
                    Vdf.Node node => node.Text("path"),
                    string text => text,
                    _ => null
                };
                if (!string.IsNullOrWhiteSpace(path))
                    libraries.Add(path);
            }
        }

        var games = new List<InstalledGame>();
        foreach (var library in libraries.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var steamapps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(steamapps))
                continue;

            foreach (var manifest in SafeFiles(steamapps, "appmanifest_*.acf"))
            {
                var app = Vdf.Parse(SafeRead(manifest)).Block("AppState");
                var id = app?.Text("appid");
                var name = app?.Text("name");
                var folder = app?.Text("installdir");
                if (id is null || string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(folder))
                    continue;
                if (int.TryParse(app!.Text("StateFlags"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var flags) && (flags & SteamFullyInstalled) == 0)
                    continue;
                if (SteamToolPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    continue;

                games.Add(new InstalledGame(name, GameSource.Steam, Path.Combine(steamapps, "common", folder), null, $"steam://rungameid/{id}", SteamArt(steamRoot, id)));
            }
        }

        return games;
    }

    /// <summary>
    /// The cover Steam keeps for an app in <c>appcache\librarycache</c>: the tall picture, else the wide header. Steam
    /// has used <c>&lt;id&gt;_library_600x900.jpg</c> and, newer, <c>&lt;id&gt;\library_600x900.jpg</c> (sometimes one folder
    /// deeper). Null when there's none.
    /// </summary>
    internal static string? SteamArt(string steamRoot, string appId)
    {
        var cache = Path.Combine(steamRoot, "appcache", "librarycache");
        if (!Directory.Exists(cache))
            return null;

        foreach (var picture in new[] { "library_600x900.jpg", "header.jpg" })
        {
            var flat = Path.Combine(cache, $"{appId}_{picture}");
            if (File.Exists(flat))
                return flat;

            var folder = Path.Combine(cache, appId);
            if (!Directory.Exists(folder))
                continue;

            var inFolder = Path.Combine(folder, picture);
            if (File.Exists(inFolder))
                return inFolder;

            var deeper = SafeDirectories(folder).Select(d => Path.Combine(d, picture)).FirstOrDefault(File.Exists);
            if (deeper is not null)
                return deeper;
        }

        return null;
    }

    // ---- Xbox / Microsoft Store ----

    /// <summary>An installed app package: its name, folder and the id Explorer starts it by.</summary>
    public sealed record StorePackage(string DisplayName, string? InstallPath, string? AppUserModelId);

    /// <summary>
    /// The packages that are games: the ones with a <c>MicrosoftGame.config</c> (the file every Xbox PC game has). The
    /// name comes from that file when it names the game plainly, else from the package. Started through
    /// <c>shell:AppsFolder\&lt;app id&gt;</c>, as the Start menu does.
    /// </summary>
    public static IReadOnlyList<InstalledGame> ReadStore(IEnumerable<StorePackage> packages)
    {
        var games = new List<InstalledGame>();
        foreach (var package in packages)
        {
            if (string.IsNullOrWhiteSpace(package.InstallPath) || string.IsNullOrWhiteSpace(package.AppUserModelId))
                continue;

            var config = Path.Combine(package.InstallPath, "MicrosoftGame.config");
            if (!File.Exists(config))
                continue;

            var name = StoreGameName(SafeRead(config)) ?? package.DisplayName;
            if (string.IsNullOrWhiteSpace(name))
                continue;

            games.Add(new InstalledGame(name, GameSource.Xbox, package.InstallPath, null, $@"shell:AppsFolder\{package.AppUserModelId}"));
        }

        return games;
    }

    /// <summary>The game's name in a <c>MicrosoftGame.config</c> (<c>ShellVisuals DefaultDisplayName</c>), unless it's a resource reference.</summary>
    internal static string? StoreGameName(string configXml)
    {
        try
        {
            var visuals = global::System.Xml.Linq.XDocument.Parse(configXml).Descendants().FirstOrDefault(e => e.Name.LocalName == "ShellVisuals");
            var name = visuals?.Attribute("DefaultDisplayName")?.Value;
            return string.IsNullOrWhiteSpace(name) || name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase) ? null : name.Trim();
        }
        catch (global::System.Xml.XmlException)
        {
            return null;
        }
    }

    // ---- Epic ----

    /// <summary>The Epic Games Launcher's installed games, from its <c>*.item</c> manifests.</summary>
    public static IReadOnlyList<InstalledGame> ReadEpic(string? manifestsFolder)
    {
        if (string.IsNullOrWhiteSpace(manifestsFolder) || !Directory.Exists(manifestsFolder))
            return [];

        var games = new List<InstalledGame>();
        foreach (var file in SafeFiles(manifestsFolder, "*.item"))
        {
            try
            {
                var item = JObject.Parse(SafeRead(file));
                if (item.Value<bool?>("bIsIncompleteInstall") == true)
                    continue;

                // Plug-ins and the Unreal Engine are listed too; only items in the "games" category are games.
                if (item["AppCategories"] is JArray categories && !categories.Values<string>().Contains("games", StringComparer.OrdinalIgnoreCase))
                    continue;

                var name = item.Value<string>("DisplayName");
                var location = item.Value<string>("InstallLocation");
                var appName = item.Value<string>("AppName");
                var ns = item.Value<string>("CatalogNamespace");
                var catalogId = item.Value<string>("CatalogItemId");
                var exe = item.Value<string>("LaunchExecutable");
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(appName))
                    continue;

                var exePath = !string.IsNullOrWhiteSpace(location) && !string.IsNullOrWhiteSpace(exe) ? Path.Combine(location, exe) : null;
                var link = ns is not null && catalogId is not null
                    ? $"com.epicgames.launcher://apps/{Uri.EscapeDataString(ns)}%3A{Uri.EscapeDataString(catalogId)}%3A{Uri.EscapeDataString(appName)}?action=launch&silent=true"
                    : exePath;
                games.Add(new InstalledGame(name, GameSource.Epic, location, exePath, link));
            }
            catch (Exception ex) when (ex is Newtonsoft.Json.JsonException or InvalidCastException or FormatException)
            {
                Log.Instance.Trace($"Epic manifest can't be read: {Path.GetFileName(file)}", ex);
            }
        }

        return games;
    }

    // ---- GOG ----

    /// <summary>One game from GOG's registry keys (<c>HKLM\SOFTWARE\WOW6432Node\GOG.com\Games\&lt;id&gt;</c>).</summary>
    public sealed record GogEntry(string? Name, string? Path, string? Exe);

    /// <summary>GOG's installed games: its registry entries that name a game and its .exe.</summary>
    public static IReadOnlyList<InstalledGame> ReadGog(IEnumerable<GogEntry> entries) =>
        entries.Where(e => !string.IsNullOrWhiteSpace(e.Name) && !string.IsNullOrWhiteSpace(e.Exe))
            .Select(e => new InstalledGame(e.Name!, GameSource.Gog, e.Path, e.Exe, e.Exe))
            .ToList();

    // ---- Helpers ----

    private static string SafeRead(string file)
    {
        try
        {
            return File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Instance.Trace($"Can't read {file}.", ex);
            return string.Empty;
        }
    }

    private static IEnumerable<string> SafeDirectories(string folder)
    {
        try
        {
            return Directory.GetDirectories(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFiles(string folder, string pattern)
    {
        try
        {
            return Directory.GetFiles(folder, pattern);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Instance.Trace($"Can't list {folder}.", ex);
            return [];
        }
    }
}
