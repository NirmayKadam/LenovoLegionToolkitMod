using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.GameSessions;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.GameLibrary;

/// <summary>
/// Round F2 (Game Center): reading the launchers' own files (real files in a temporary folder), merging the sources
/// into one entry per game, starting a game safely, and the texts.
/// </summary>
public sealed class GameCenterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-game-center-" + Guid.NewGuid().ToString("N"));

    public GameCenterTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static string Acf(string id, string name, string folder, int flags = 4) =>
        $"\"AppState\"\n{{\n\t\"appid\"\t\t\"{id}\"\n\t\"name\"\t\t\"{name}\"\n\t\"StateFlags\"\t\t\"{flags}\"\n\t\"installdir\"\t\t\"{folder}\"\n}}\n";

    // ---- Steam's file format ----

    [Fact]
    public void Vdf_ReadsBlocksStringsAndEscapes_IgnoringCase()
    {
        var root = Vdf.Parse("// comment\n\"LibraryFolders\" { \"0\" { \"path\" \"C:\\\\Steam\" \"label\" \"say \\\"hi\\\"\" } \"1\" \"D:\\\\Old\" }");

        var folders = root.Block("libraryfolders")!;
        Assert.Equal(@"C:\Steam", folders.Block("0")!.Text("PATH"));
        Assert.Equal("say \"hi\"", folders.Block("0")!.Text("label"));
        Assert.Equal(@"D:\Old", folders.Text("1"));
    }

    [Fact]
    public void Vdf_ACutOffFile_GivesWhatWasRead_WithoutThrowing()
    {
        var root = Vdf.Parse("\"AppState\" { \"appid\" \"10\" \"name\" \"Half");

        Assert.Equal("10", root.Block("AppState")?.Text("appid"));
        Assert.Empty(Vdf.Parse("}{ nonsense"));
    }

    // ---- Steam ----

    [Fact]
    public void Steam_InstalledGamesInEveryLibrary_WithoutToolsOrUnfinishedOnes()
    {
        var steam = Path.Combine(_dir, "Steam");
        var second = Path.Combine(_dir, "SteamLibrary");
        Write(@"Steam\steamapps\libraryfolders.vdf", $"\"libraryfolders\"\n{{\n\"0\" {{ \"path\" \"{steam.Replace(@"\", @"\\")}\" }}\n\"1\" {{ \"path\" \"{second.Replace(@"\", @"\\")}\" }}\n}}");
        Write(@"Steam\steamapps\appmanifest_292030.acf", Acf("292030", "The Witcher 3: Wild Hunt", "The Witcher 3"));
        Write(@"Steam\steamapps\appmanifest_228980.acf", Acf("228980", "Steamworks Common Redistributables", "Steamworks Shared"));
        Write(@"Steam\steamapps\appmanifest_1493710.acf", Acf("1493710", "Proton Experimental", "Proton - Experimental"));
        Write(@"Steam\steamapps\appmanifest_570.acf", Acf("570", "Dota 2", "dota 2 beta", flags: 2));   // still downloading
        Write(@"SteamLibrary\steamapps\appmanifest_1172470.acf", Acf("1172470", "Apex Legends", "Apex Legends"));

        var games = LauncherLibraries.ReadSteam(steam);

        Assert.Equal(["Apex Legends", "The Witcher 3: Wild Hunt"], games.Select(g => g.Name).Order());
        var witcher = games.Single(g => g.Name.StartsWith("The Witcher"));
        Assert.Equal("steam://rungameid/292030", witcher.LaunchTarget);
        Assert.Equal(Path.Combine(steam, "steamapps", "common", "The Witcher 3"), witcher.InstallPath);
        Assert.Equal(GameSource.Steam, witcher.Source);
    }

    [Fact]
    public void Steam_NotInstalled_GivesNoGames()
    {
        Assert.Empty(LauncherLibraries.ReadSteam(null));
        Assert.Empty(LauncherLibraries.ReadSteam(Path.Combine(_dir, "nothing here")));
    }

    // ---- Epic ----

    [Fact]
    public void Epic_GamesOnly_NotPluginsOrUnfinishedInstalls_AndABadFileIsSkipped()
    {
        var folder = Path.Combine(_dir, "Manifests");
        Write(@"Manifests\a.item", """{ "DisplayName": "Fortnite", "InstallLocation": "C:\\Epic\\Fortnite", "LaunchExecutable": "FortniteGame\\Binaries\\Win64\\FortniteLauncher.exe", "AppName": "Fortnite", "CatalogNamespace": "fn", "CatalogItemId": "4fe75bbc", "AppCategories": ["public", "games", "applications"] }""");
        Write(@"Manifests\b.item", """{ "DisplayName": "Unreal Engine", "InstallLocation": "C:\\Epic\\UE", "AppName": "UE_5", "CatalogNamespace": "ue", "CatalogItemId": "x", "AppCategories": ["engines"] }""");
        Write(@"Manifests\c.item", """{ "DisplayName": "Half Downloaded", "AppName": "Half", "bIsIncompleteInstall": true, "AppCategories": ["games"] }""");
        Write(@"Manifests\d.item", "{ this is not json");

        var games = LauncherLibraries.ReadEpic(folder);

        var fortnite = Assert.Single(games);
        Assert.Equal("Fortnite", fortnite.Name);
        Assert.Equal("com.epicgames.launcher://apps/fn%3A4fe75bbc%3AFortnite?action=launch&silent=true", fortnite.LaunchTarget);
        Assert.Equal(@"C:\Epic\Fortnite\FortniteGame\Binaries\Win64\FortniteLauncher.exe", fortnite.ExePath);
    }

    [Fact]
    public void Gog_EntriesWithoutAnExe_AreLeftOut()
    {
        var games = LauncherLibraries.ReadGog(
        [
            new("Cyberpunk 2077", @"C:\GOG\Cyberpunk 2077", @"C:\GOG\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe"),
            new("DLC entry", @"C:\GOG\DLC", null),
        ]);

        var cyberpunk = Assert.Single(games);
        Assert.Equal(@"C:\GOG\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", cyberpunk.LaunchTarget);
    }

    // ---- Merging ----

    private static GameSessionReport Session(string game, DateTime end, int minutes = 60) =>
        new([game], end.AddMinutes(-minutes), end, 90, 60, 80, 70, 1800, 80, []);

    [Fact]
    public void AKnownExeInsideALaunchersFolder_JoinsThatGame()
    {
        var installed = new[] { new InstalledGame("The Witcher 3: Wild Hunt", GameSource.Steam, @"D:\Steam\steamapps\common\The Witcher 3", null, "steam://rungameid/292030") };
        var known = new[] { ProcessInfo.FromPath(@"D:\Steam\steamapps\common\The Witcher 3\bin\x64\witcher3.exe") };

        var game = Assert.Single(GameCenterLibrary.Build(installed, known, [], [], _ => null, fileExists: _ => true));

        Assert.Equal("witcher3", game.ExeName);
        Assert.Equal([GameSource.Steam, GameSource.Windows], game.Sources);
        Assert.Equal("steam://rungameid/292030", game.LaunchTarget);   // the launcher's link still starts it
    }

    [Fact]
    public void WindowsProgramsAndNeverGames_AreNotListed()
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var known = new[]
        {
            ProcessInfo.FromPath(Path.Combine(windows, "System32", "Taskmgr.exe")),
            ProcessInfo.FromPath(@"C:\Program Files\Mozilla Firefox\firefox.exe"),
            ProcessInfo.FromPath(@"E:\Games\Heaven\Heaven.exe"),
        };

        var games = GameCenterLibrary.Build([], known, [], [], path => path.EndsWith("Heaven.exe") ? "Heaven Benchmark" : null, fileExists: _ => true);

        var heaven = Assert.Single(games);
        Assert.Equal("Heaven Benchmark", heaven.Name);
        Assert.Equal(@"E:\Games\Heaven\Heaven.exe", heaven.LaunchTarget);
    }

    [Fact]
    public void ProfilesAndSessions_AttachByExeName_AndOthersAreListedToo()
    {
        var now = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        var installed = new[] { new InstalledGame("Valorant", GameSource.Epic, @"C:\Riot Games\VALORANT", @"C:\Riot Games\VALORANT\live\VALORANT.exe", "x") };
        var profile = new GameProfile { Name = "Valorant", ExeName = "VALORANT", PowerMode = PowerModeState.Performance };
        var sessions = new[]
        {
            Session("valorant", now.AddDays(-1)),
            Session("valorant", now.AddDays(-3)),
            Session("eldenring", now.AddDays(-2)),
        };

        var games = GameCenterLibrary.Build(installed, [], [profile, GameProfile.NewGameMode()], sessions, _ => null);

        Assert.Equal(["Valorant", "eldenring"], games.Select(g => g.Name));   // most recently played first
        var valorant = games[0];
        Assert.Same(profile, valorant.Profile);
        Assert.Equal(2, valorant.Sessions.Count);
        Assert.Equal(now.AddDays(-1), valorant.LastPlayedUtc);
        Assert.Equal(TimeSpan.FromHours(2), valorant.TimePlayed);
        Assert.Equal([GameSource.Indra], games[1].Sources);
    }

    [Theory]
    [InlineData(@"D:\Games\Game\game.exe", @"D:\Games\Game", true)]
    [InlineData(@"D:\Games\Game2\game.exe", @"D:\Games\Game", false)]   // a folder with a longer name isn't inside
    [InlineData(@"d:\games\game\bin\game.exe", @"D:\Games\Game\", true)]
    [InlineData(@"D:\Games\Game\game.exe", null, false)]
    public void InsideAFolder_MeansReallyInside(string path, string? folder, bool inside) =>
        Assert.Equal(inside, GameCenterLibrary.IsInside(path, folder));

    // ---- Starting a game ----

    [Theory]
    [InlineData("steam://rungameid/292030", true)]
    [InlineData("com.epicgames.launcher://apps/fn%3Ax%3AFortnite?action=launch", true)]
    [InlineData(@"E:\Games\Heaven\Heaven.exe", true)]
    [InlineData(@"E:\Games\Gone\Gone.exe", false)]          // not there any more
    [InlineData("https://example.com/game", false)]          // links other than the launchers' aren't opened
    [InlineData(@"E:\Games\setup.bat", false)]
    [InlineData(null, false)]
    public void OnlyLauncherLinksAndExistingExes_AreStarted(string? target, bool launchable) =>
        Assert.Equal(launchable, GameLauncher.IsLaunchable(target, path => path.Contains("Heaven")));

    [Fact]
    public void AGame_IsStartedThroughExplorer_Quoted()
    {
        var (program, arguments) = GameLauncher.Command("\"steam://rungameid/292030\"");

        Assert.Equal("explorer.exe", Path.GetFileName(program), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("\"steam://rungameid/292030\"", arguments);
    }

    // ---- Texts ----

    [Theory]
    [InlineData(0.5, "today")]
    [InlineData(1.5, "yesterday")]
    [InlineData(5.2, "5 days ago")]
    [InlineData(30, "4 weeks ago")]
    public void LastPlayed_IsSaidSimply(double days, string text) =>
        Assert.Equal(text, GameCenterText.Ago(TimeSpan.FromDays(days)));

    [Fact]
    public void TheProfile_IsSummed_UpInAFewWords()
    {
        Assert.Null(GameCenterText.Profile(null, m => m.ToString()));
        Assert.Equal("Its profile is turned off.", GameCenterText.Profile(new GameProfile { Enabled = false }, m => m.ToString()));
        Assert.Equal("Its profile changes nothing yet.", GameCenterText.Profile(new GameProfile(), m => m.ToString()));

        var full = new GameProfile { PowerMode = PowerModeState.Performance, ForceGameSafe = true, CloseApps = ["discord"], PauseServices = ["wuauserv", "bits"] };
        Assert.Equal("Power mode: Performance · Game-safe mode always · Closes 1 apps · Pauses 2 services", GameCenterText.Profile(full, m => m.ToString()));
    }

    [Fact]
    public void TheFilter_FindsByNameExeOrSource()
    {
        var game = new GameCenterGame { Name = "The Witcher 3: Wild Hunt", ExeName = "witcher3" };
        game.Sources.Add(GameSource.Steam);

        Assert.True(GameCenterText.Matches(game, "witch"));
        Assert.True(GameCenterText.Matches(game, "WITCHER3"));
        Assert.True(GameCenterText.Matches(game, "steam"));
        Assert.True(GameCenterText.Matches(game, " "));
        Assert.False(GameCenterText.Matches(game, "elden"));
    }
}
