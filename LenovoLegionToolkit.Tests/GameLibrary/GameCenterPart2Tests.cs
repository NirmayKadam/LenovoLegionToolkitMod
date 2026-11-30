using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.GameSessions;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.WPF.Controls;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.GameLibrary;

/// <summary>
/// Round F2, part 2: cover pictures from Steam's cache, Xbox / Microsoft Store games, the sessions' trend, comparison
/// and problems, and the quick profile changes on the page. Real files in a temporary folder.
/// </summary>
public sealed class GameCenterPart2Tests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-game-center2-" + Guid.NewGuid().ToString("N"));

    public GameCenterPart2Tests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private string Touch(string relative, string text = "x")
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    // ---- Cover pictures ----

    [Fact]
    public void SteamArt_IsFoundInEachLayoutSteamHasUsed_TallPictureFirst()
    {
        var steam = Path.Combine(_dir, "Steam");
        var flat = Touch(@"Steam\appcache\librarycache\292030_library_600x900.jpg");
        var inFolder = Touch(@"Steam\appcache\librarycache\1172470\library_600x900.jpg");
        var deeper = Touch(@"Steam\appcache\librarycache\570\9f2c1a\library_600x900.jpg");
        var headerOnly = Touch(@"Steam\appcache\librarycache\440\header.jpg");
        Touch(@"Steam\appcache\librarycache\292030_header.jpg");

        Assert.Equal(flat, LauncherLibraries.SteamArt(steam, "292030"));
        Assert.Equal(inFolder, LauncherLibraries.SteamArt(steam, "1172470"));
        Assert.Equal(deeper, LauncherLibraries.SteamArt(steam, "570"));
        Assert.Equal(headerOnly, LauncherLibraries.SteamArt(steam, "440"));
        Assert.Null(LauncherLibraries.SteamArt(steam, "999"));
        Assert.Null(LauncherLibraries.SteamArt(Path.Combine(_dir, "NoSteam"), "292030"));
    }

    [Fact]
    public void TheCoverPicture_ReachesTheGameCenterEntry()
    {
        var game = Assert.Single(GameCenterLibrary.Build([new InstalledGame("Witcher", GameSource.Steam, @"C:\S\W", null, "steam://rungameid/1", @"C:\art.jpg")], [], [], [], _ => null));
        Assert.Equal(@"C:\art.jpg", game.ArtPath);
    }

    // ---- Xbox / Microsoft Store ----

    private const string Config = """<?xml version="1.0" encoding="utf-8"?><Game configVersion="1"><Identity Name="Microsoft.ForzaHorizon5"/><ShellVisuals DefaultDisplayName="Forza Horizon 5" /></Game>""";

    [Fact]
    public void StoreGames_AreThePackagesWithAGameConfig_StartedThroughTheAppsFolder()
    {
        var forza = Path.Combine(_dir, "XboxGames", "Forza Horizon 5", "Content");
        Touch(@"XboxGames\Forza Horizon 5\Content\MicrosoftGame.config", Config);
        var resourceNamed = Path.Combine(_dir, "XboxGames", "Halo", "Content");
        Touch(@"XboxGames\Halo\Content\MicrosoftGame.config", Config.Replace("Forza Horizon 5", "ms-resource:AppName"));
        var calculator = Path.Combine(_dir, "Calculator");
        Directory.CreateDirectory(calculator);

        var games = LauncherLibraries.ReadStore(
        [
            new("Forza Horizon 5 (package)", forza, "Microsoft.ForzaHorizon5_8wekyb3d8bbwe!Game"),
            new("Halo Infinite", resourceNamed, "Microsoft.Halo_8wekyb3d8bbwe!Game"),
            new("Calculator", calculator, "Microsoft.WindowsCalculator_8wekyb3d8bbwe!App"),
            new("No app id", forza, null),
        ]);

        Assert.Equal(["Forza Horizon 5", "Halo Infinite"], games.Select(g => g.Name));
        Assert.Equal(@"shell:AppsFolder\Microsoft.ForzaHorizon5_8wekyb3d8bbwe!Game", games[0].LaunchTarget);
        Assert.All(games, g => Assert.Equal(GameSource.Xbox, g.Source));
    }

    [Fact]
    public void ABrokenGameConfig_GivesNoName_WithoutThrowing() =>
        Assert.Null(LauncherLibraries.StoreGameName("<Game><ShellVisuals"));

    [Fact]
    public void AppsFolderLinks_CanBeStarted() =>
        Assert.True(GameLauncher.IsLaunchable(@"shell:AppsFolder\Microsoft.ForzaHorizon5_8wekyb3d8bbwe!Game", _ => false));

    // ---- Sessions ----

    private static GameSessionReport Session(DateTime start, int minutes, int? fps, int? low, int? cpu, int? gpu, params GameSessionDriverError[] errors) =>
        new(["game"], start, start.AddMinutes(minutes), fps, low, cpu, gpu, 1800, 90, [.. errors]);

    private static GameCenterGame GameWith(params GameSessionReport[] sessions)
    {
        var game = new GameCenterGame { Name = "Game", ExeName = "game" };
        game.Sessions.AddRange(sessions.OrderByDescending(s => s.EndUtc));
        return game;
    }

    private static readonly DateTime T0 = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TwoSessions_AreComparedMeasureByMeasure()
    {
        var rows = SessionInsights.Compare(Session(T0, 60, 80, 55, 85, 75), Session(T0.AddDays(1), 90, 86, null, 80, 79));

        var fps = rows.Single(r => r.Measure == SessionMeasure.AverageFps);
        Assert.Equal(6, fps.Delta);
        Assert.True(fps.HigherIsBetter);
        Assert.Null(rows.Single(r => r.Measure == SessionMeasure.LowFps).Delta);   // not measured in B
        Assert.Equal(-5, rows.Single(r => r.Measure == SessionMeasure.MaxCpuTemperature).Delta);
        Assert.False(rows.Single(r => r.Measure == SessionMeasure.MaxCpuTemperature).HigherIsBetter);
        Assert.Equal(30, rows.Single(r => r.Measure == SessionMeasure.Duration).Delta);
        Assert.Equal(Enum.GetValues<SessionMeasure>(), rows.Select(r => r.Measure));
    }

    [Fact]
    public void TheTrend_IsTheLastSessions_OldestFirst()
    {
        var sessions = Enumerable.Range(0, 15).Select(i => Session(T0.AddDays(i), 60, 60 + i, 40, 80, 70)).ToArray();

        var trend = SessionInsights.Trend(GameWith(sessions), count: 12);

        Assert.Equal(12, trend.Count);
        Assert.Equal(63, trend[0].AverageFps);
        Assert.Equal(74, trend[^1].AverageFps);
    }

    [Fact]
    public void Problems_AreTheDriverErrors_NewestFirst()
    {
        var game = GameWith(
            Session(T0, 60, 80, 50, 80, 70, new GameSessionDriverError(T0.AddMinutes(10), "GPU 1900 MHz")),
            Session(T0.AddDays(1), 60, 80, 50, 80, 70, new GameSessionDriverError(T0.AddDays(1).AddMinutes(5), null)));

        var problems = SessionInsights.Problems(game);

        Assert.Equal([T0.AddDays(1).AddMinutes(5), T0.AddMinutes(10)], problems.Select(p => p.Utc));
        Assert.Contains("GPU 1900 MHz", GameCenterText.Problem(problems[1]));
    }

    [Fact]
    public void TheTrendLine_SpreadsPointsAndBreaksAtGaps()
    {
        var points = SessionInsights.Line([0, 50, null, 100], width: 90, height: 50, top: 100);

        Assert.Equal((0d, 50d), points[0]);
        Assert.Equal((30d, 25d), points[1]);
        Assert.Null(points[2]);
        Assert.Equal((90d, 0d), points[3]);
        Assert.Empty(SessionInsights.Line([60], 90, 50, 100));
    }

    [Fact]
    public void TheChartsTop_IsAbitAboveTheHighestFps_RoundedToTen()
    {
        Assert.Equal(110, SessionTrendControl.Top([new(T0, 92, 60, null, null), new(T0, 88, 50, null, null)]));
        Assert.Equal(0, SessionTrendControl.Top([new(T0, null, null, null, null)]));
    }

    [Fact]
    public void ComparisonTexts_SayHowMuchAndWhetherBetter()
    {
        var rows = SessionInsights.Compare(Session(T0, 60, 80, 55, 85, 75), Session(T0, 60, 86, 55, 90, 75));

        Assert.Equal("+6 · better", GameCenterText.Delta(rows.Single(r => r.Measure == SessionMeasure.AverageFps), TemperatureUnit.C));
        Assert.Equal("+5 °C · worse", GameCenterText.Delta(rows.Single(r => r.Measure == SessionMeasure.MaxCpuTemperature), TemperatureUnit.C));
        Assert.Equal("+9 °F · worse", GameCenterText.Delta(rows.Single(r => r.Measure == SessionMeasure.MaxCpuTemperature), TemperatureUnit.F));
        Assert.Equal(string.Empty, GameCenterText.Delta(rows.Single(r => r.Measure == SessionMeasure.LowFps), TemperatureUnit.C));   // no change
        Assert.Equal("–", GameCenterText.Value(SessionMeasure.AverageFps, null, TemperatureUnit.C));
        Assert.All(Enum.GetValues<SessionMeasure>(), m => Assert.False(string.IsNullOrWhiteSpace(GameCenterText.Measure(m))));
    }

    // ---- Quick profile changes ----

    [Fact]
    public void AProfile_IsCreatedOnce_ForAGamesProgram()
    {
        var store = new GameProfileSettings.GameProfileSettingsStore();

        var created = GameProfileEdits.EnsureProfile(store, "witcher3", @"D:\W\witcher3.exe", "The Witcher 3");
        var again = GameProfileEdits.EnsureProfile(store, "WITCHER3", null, "x");

        Assert.NotNull(created);
        Assert.Same(created, again);
        Assert.Single(store.Profiles);
        Assert.Equal("The Witcher 3", created!.Name);
        Assert.True(created.Enabled);
        Assert.Null(created.PowerMode);   // changes nothing until the user says so
    }

    [Theory]
    [InlineData("Lenovo Legion Toolkit")]
    [InlineData("explorer")]
    [InlineData("svchost")]
    [InlineData(" ")]
    public void IndraAndWindowsPrograms_CantHaveAProfile(string exeName)
    {
        var store = new GameProfileSettings.GameProfileSettingsStore();

        Assert.Null(GameProfileEdits.EnsureProfile(store, exeName, null, exeName));
        Assert.Empty(store.Profiles);
    }

    [Fact]
    public void TurningOnAProfileThatChangesOtherApps_AsksFirst_Once()
    {
        Assert.False(GameProfileEdits.NeedsConfirmationToEnable(new GameProfile()));
        Assert.True(GameProfileEdits.NeedsConfirmationToEnable(new GameProfile { CloseApps = ["discord"] }));
        Assert.True(GameProfileEdits.NeedsConfirmationToEnable(new GameProfile { PauseServices = ["wuauserv"] }));
        Assert.False(GameProfileEdits.NeedsConfirmationToEnable(new GameProfile { CloseApps = ["discord"], ChangesConfirmed = true }));
    }
}
