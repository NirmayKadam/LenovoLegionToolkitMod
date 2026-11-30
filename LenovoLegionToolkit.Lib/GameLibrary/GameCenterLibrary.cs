using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.AutoListeners;
using LenovoLegionToolkit.Lib.GameDetection;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.GameSessions;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.GameLibrary;

/// <summary>One game in the Game Center, with everything Indra knows about it.</summary>
public sealed class GameCenterGame
{
    public required string Name { get; init; }

    /// <summary>Where it was found; the first is the main one.</summary>
    public List<GameSource> Sources { get; } = [];

    public string? InstallPath { get; set; }

    public string? ExePath { get; set; }

    /// <summary>The .exe's name without ".exe": how game detection, profiles and sessions name the game.</summary>
    public string? ExeName { get; set; }

    /// <summary>What starts it (a launcher link or the .exe); null when it can't be started from here.</summary>
    public string? LaunchTarget { get; set; }

    /// <summary>A cover picture on this laptop (Steam's cache), else null: the page then shows the .exe's icon.</summary>
    public string? ArtPath { get; set; }

    public GameProfile? Profile { get; set; }

    /// <summary>Past sessions of this game, newest first.</summary>
    public List<GameSessionReport> Sessions { get; } = [];

    public DateTime? LastPlayedUtc => Sessions.Count == 0 ? null : Sessions.Max(s => s.EndUtc);

    public TimeSpan TimePlayed => Sessions.Aggregate(TimeSpan.Zero, (sum, s) => sum + s.Duration);

    /// <summary>
    /// Installed on this laptop (30 Nov): a launcher lists it, or its .exe exists. A game that isn't installed is still
    /// listed when it has a profile or sessions (its profile applies once it's installed again).
    /// </summary>
    public bool IsInstalled { get; set; }
}

/// <summary>
/// The Game Center's list (Round F2): every installed game from Steam, Epic and GOG, the games Windows knows, and the
/// games Indra has a profile or a session for, merged into one entry per game.
/// </summary>
public static class GameCenterLibrary
{
    /// <summary>
    /// Merges the sources. A launcher's game takes the .exe of a known game installed inside its folder; profiles and
    /// sessions attach by .exe name (or a profile's .exe path inside the folder). Windows-list entries that are in the
    /// Windows folder or on the never-a-game list are left out, as game detection does.
    /// </summary>
    public static IReadOnlyList<GameCenterGame> Build(
        IEnumerable<InstalledGame> installed,
        IEnumerable<ProcessInfo> windowsKnown,
        IEnumerable<GameProfile> profiles,
        IEnumerable<GameSessionReport> sessions,
        Func<string, string?> displayNameOf,
        Func<string, bool>? fileExists = null)
    {
        fileExists ??= File.Exists;
        var games = new List<GameCenterGame>();

        // 30 Nov: Windows keeps games in its list after they're uninstalled (41 there, 2 on disk, on the LOQ). Those are
        // no longer listed by themselves; their paths only help place a profile or a session of the same game.
        var knownPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in installed)
        {
            var entry = new GameCenterGame
            {
                Name = game.Name,
                InstallPath = game.InstallPath,
                ExePath = game.ExePath,
                ExeName = game.ExePath is null ? null : Path.GetFileNameWithoutExtension(game.ExePath),
                LaunchTarget = game.LaunchTarget,
                ArtPath = game.ArtPath
            };
            entry.Sources.Add(game.Source);
            games.Add(entry);
        }

        foreach (var known in windowsKnown)
        {
            if (known.ExecutablePath is not { } path || GameAutoListener.IsInWindowsFolder(path) || GameAutoListener.IsNeverAGame(known.Name))
                continue;

            knownPaths.TryAdd(known.Name, path);
            if (!SafeExists(fileExists, path))
                continue;

            var owner = games.FirstOrDefault(g => IsInside(path, g.InstallPath)) ?? games.FirstOrDefault(g => SameExe(g, known.Name));
            if (owner is not null)
            {
                owner.ExePath ??= path;
                owner.ExeName ??= known.Name;
                if (!owner.Sources.Contains(GameSource.Windows))
                    owner.Sources.Add(GameSource.Windows);
                continue;
            }

            var entry = new GameCenterGame
            {
                Name = displayNameOf(path) ?? known.Name,
                InstallPath = Path.GetDirectoryName(path),
                ExePath = path,
                ExeName = known.Name,
                LaunchTarget = path
            };
            entry.Sources.Add(GameSource.Windows);
            games.Add(entry);
        }

        foreach (var profile in profiles.Where(p => !p.IsGameMode && !string.IsNullOrWhiteSpace(p.ExeName)))
        {
            var owner = games.FirstOrDefault(g => SameExe(g, profile.ExeName))
                        ?? (profile.ExePath is { } exePath ? games.FirstOrDefault(g => IsInside(exePath, g.InstallPath)) : null);
            if (owner is null)
            {
                var profileExe = profile.ExePath ?? knownPaths.GetValueOrDefault(profile.ExeName);
                owner = new GameCenterGame
                {
                    Name = string.IsNullOrWhiteSpace(profile.Name) ? profile.ExeName : profile.Name,
                    ExePath = profileExe,
                    ExeName = profile.ExeName,
                    InstallPath = profileExe is null ? null : Path.GetDirectoryName(profileExe),
                    LaunchTarget = profileExe
                };
                owner.Sources.Add(GameSource.Indra);
                games.Add(owner);
            }

            owner.ExeName ??= profile.ExeName;
            owner.Profile ??= profile;
        }

        foreach (var session in sessions.OrderByDescending(s => s.EndUtc))
        {
            foreach (var name in session.Games.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // Sessions from before Round 30C's filters named Windows programs and overlays as games (svchost,
                // RuntimeBroker, EOSOverlayRenderer on 24 Nov). The same rules as game detection leave them out here.
                if (IsNotAGame(name))
                    continue;

                var knownPath = knownPaths.GetValueOrDefault(name);
                var owner = games.FirstOrDefault(g => SameExe(g, name))
                            ?? (knownPath is null ? null : games.FirstOrDefault(g => IsInside(knownPath, g.InstallPath)));
                if (owner is null)
                {
                    owner = new GameCenterGame
                    {
                        Name = knownPath is null ? name : displayNameOf(knownPath) ?? name,
                        ExeName = name,
                        ExePath = knownPath,
                        InstallPath = knownPath is null ? null : Path.GetDirectoryName(knownPath),
                    };
                    owner.Sources.Add(GameSource.Indra);
                    games.Add(owner);
                }

                if (!owner.Sessions.Contains(session))
                    owner.Sessions.Add(session);
            }
        }

        foreach (var game in games)
            game.IsInstalled = game.Sources.Any(s => s is GameSource.Steam or GameSource.Epic or GameSource.Gog or GameSource.Xbox)
                               || (game.ExePath is { } exe && SafeExists(fileExists, exe));

        return games
            .OrderByDescending(g => g.LastPlayedUtc ?? DateTime.MinValue)
            .ThenBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>A Windows program, Indra, a launcher helper or an overlay: never listed as a game.</summary>
    internal static bool IsNotAGame(string name) => GameAutoListener.IsNeverAGame(name) || AppRules.IsProtectedName(name);

    private static bool SafeExists(Func<string, bool> fileExists, string path)
    {
        try
        {
            return fileExists(path);
        }
        catch
        {
            return false;
        }
    }

    private static bool SameExe(GameCenterGame game, string exeName) =>
        game.ExeName is not null && string.Equals(game.ExeName, exeName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="path"/> is inside <paramref name="folder"/> (not just a folder with a longer name).</summary>
    internal static bool IsInside(string path, string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder))
            return false;

        var root = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    // ---- Reading this laptop ----

    private const string GogKey = @"SOFTWARE\WOW6432Node\GOG.com\Games";

    /// <summary>
    /// Reads every source on this laptop and merges them. Runs off the UI thread; a source that fails gives no games
    /// (logged). Reads files and registry keys only.
    /// </summary>
    public static Task<IReadOnlyList<GameCenterGame>> LoadAsync(GameProfileSettings profiles, GameSessionSettings sessions, CancellationToken token = default) =>
        Task.Run(() =>
        {
            var installed = new List<InstalledGame>();
            installed.AddRange(Safely("Steam", () => LauncherLibraries.ReadSteam(SteamRoot())));
            installed.AddRange(Safely("Epic", () => LauncherLibraries.ReadEpic(EpicManifests())));
            installed.AddRange(Safely("GOG", () => LauncherLibraries.ReadGog(GogEntries())));
            installed.AddRange(Safely("Xbox / Microsoft Store", () => LauncherLibraries.ReadStore(StorePackages())));
            token.ThrowIfCancellationRequested();

            var known = Safely<ProcessInfo>("Windows game list", () => GameConfigStoreDetector.GetDetectedGamePaths().ToList());

            var games = Build(installed, known, profiles.Store.Profiles, sessions.Store.Sessions, DisplayName);
            Log.Instance.Trace($"Game Center: {games.Count} games [steam/epic/gog={installed.Count}, windows={known.Count}].");
            return games;
        }, token);

    private static List<T> Safely<T>(string what, Func<IReadOnlyCollection<T>> read)
    {
        try
        {
            return read().ToList();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Game Center: couldn't read {what}.", ex);
            return [];
        }
    }

    private static string? SteamRoot()
    {
        var path = Registry.GetValue("HKEY_CURRENT_USER", @"Software\Valve\Steam", "SteamPath", string.Empty);
        return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path.Replace('/', '\\'));
    }

    private static string EpicManifests() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Epic", "EpicGamesLauncher", "Data", "Manifests");

    private static IReadOnlyCollection<LauncherLibraries.GogEntry> GogEntries()
    {
        if (!Registry.KeyExists("HKEY_LOCAL_MACHINE", GogKey))
            return [];

        return Registry.GetSubKeys("HKEY_LOCAL_MACHINE", GogKey)
            .Select(key => new LauncherLibraries.GogEntry(
                Registry.GetValue<string?>("HKEY_LOCAL_MACHINE", key, "gameName", null),
                Registry.GetValue<string?>("HKEY_LOCAL_MACHINE", key, "path", null),
                Registry.GetValue<string?>("HKEY_LOCAL_MACHINE", key, "exe", null)))
            .ToList();
    }

    /// <summary>
    /// The signed-in user's installed app packages that are games (with a <c>MicrosoftGame.config</c>). A package whose
    /// folder or app list can't be read is skipped.
    /// </summary>
    private static IReadOnlyCollection<LauncherLibraries.StorePackage> StorePackages()
    {
        var result = new List<LauncherLibraries.StorePackage>();
        var manager = new global::Windows.Management.Deployment.PackageManager();
        foreach (var package in manager.FindPackagesForUser(string.Empty))
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage)
                    continue;

                var folder = package.InstalledLocation?.Path;
                if (folder is null || !File.Exists(Path.Combine(folder, "MicrosoftGame.config")))
                    continue;

                var app = package.GetAppListEntries().FirstOrDefault();
                result.Add(new LauncherLibraries.StorePackage(package.DisplayName, folder, app?.AppUserModelId));
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Game Center: package skipped. [package={package.Id.FamilyName}]", ex);
            }
        }

        return result;
    }

    /// <summary>The game's name from its .exe's version information (the file is read; nothing is started).</summary>
    private static string? DisplayName(string exePath)
    {
        try
        {
            var info = global::System.Diagnostics.FileVersionInfo.GetVersionInfo(exePath);
            var name = string.IsNullOrWhiteSpace(info.ProductName) ? info.FileDescription : info.ProductName;
            return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        }
        catch (Exception ex) when (ex is FileNotFoundException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
