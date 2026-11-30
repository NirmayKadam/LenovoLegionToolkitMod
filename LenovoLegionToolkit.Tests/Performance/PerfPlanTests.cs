using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.GameSessions;
using LenovoLegionToolkit.Lib.Integrations;
using LenovoLegionToolkit.Lib.Listeners;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Utils;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using Xunit;

namespace LenovoLegionToolkit.Tests.Performance;

/// <summary>
/// The performance, lag and hang plan of 30 Nov (docs-private/PERF-PLAN.md, items 1–17): work moved off the UI thread,
/// nothing read while nobody sees it, no silent stops, and the Game Center listing only what's installed.
/// </summary>
public sealed class PerfPlanTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-perf-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static string Wpf(params string[] parts) =>
        File.ReadAllText(Path.Combine([UI.HelpContentTests.FindRepositoryRoot(), "LenovoLegionToolkit.WPF", .. parts]));

    // ---- 1: display changes off the UI thread ----

    [Fact]
    public async Task ADisplayChange_ReturnsAtOnce_AndTheLookupRunsElsewhere()
    {
        using var release = new ManualResetEventSlim();
        var readThread = -1;
        var listener = new DisplayConfigurationListener(() =>
        {
            readThread = Environment.CurrentManagedThreadId;
            release.Wait(TimeSpan.FromSeconds(10));   // a slow display lookup (up to half a second was seen)
            return Task.FromResult<bool?>(false);
        });

        var watch = Stopwatch.StartNew();
        var handled = listener.OnDisplaySettingsChanged();
        var returnedAfter = watch.Elapsed;

        Assert.True(returnedAfter < TimeSpan.FromMilliseconds(500), $"took {returnedAfter.TotalMilliseconds} ms");
        release.Set();
        await handled;
        Assert.NotEqual(Environment.CurrentManagedThreadId, readThread);
    }

    [Fact]
    public async Task DisplayChanges_AreHandledOneAtATime_AndSayWhenHdrChanged()
    {
        var inside = 0;
        var most = 0;
        var hdr = new Queue<bool?>([true, true, false]);
        var listener = new DisplayConfigurationListener(async () =>
        {
            var now = Interlocked.Increment(ref inside);
            lock (hdr)
                most = Math.Max(most, now);
            await Task.Delay(30);
            Interlocked.Decrement(ref inside);
            lock (hdr)
                return hdr.Dequeue();
        });
        var reported = new ConcurrentQueue<bool?>();
        listener.Changed += (_, e) => reported.Enqueue(e.HDR);

        await Task.WhenAll(listener.HandleChangeAsync(), listener.HandleChangeAsync(), listener.HandleChangeAsync());

        Assert.Equal(1, most);
        Assert.Equal([true, null, false], reported);   // null: HDR didn't change that time
    }

    // ---- 2–4, 8–9: nothing read while nobody sees it ----

    [Theory]
    [InlineData(true, WindowState.Normal, true)]
    [InlineData(true, WindowState.Maximized, true)]
    [InlineData(true, WindowState.Minimized, false)]   // WPF still calls a minimized window visible
    [InlineData(false, WindowState.Normal, false)]     // hidden in the tray
    public void OnScreen_MeansShownAndNotMinimized(bool visible, WindowState state, bool onScreen) =>
        Assert.Equal(onScreen, OnScreen.IsShown(visible, state));

    [Fact]
    public void SensorCards_TheBatteryPage_AndTheGpuCheck_StopWhileNobodySeesThem()
    {
        Assert.Contains("private bool ShouldCollect() => OnScreen.Is(this)", Wpf("Controls", "Dashboard", "SensorsControlV2.xaml.cs"));
        Assert.Contains("OnScreen.Track(this, SyncSensorUpdates);", Wpf("Controls", "Dashboard", "SensorsControlV2.xaml.cs"));
        Assert.Contains("if (!Motion.IsWindowShown)", Wpf("Pages", "BatteryPage.xaml.cs"));
        Assert.Contains("if (!Motion.IsWindowShown)", Wpf("Controls", "Dashboard", "SensorsControl.xaml.cs"));
        Assert.Contains("OnScreen.Track(this, SyncWithScreen);", Wpf("Controls", "Dashboard", "DiscreteGPUControl.xaml.cs"));
    }

    // ---- 5: charge threshold ----

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(1, false, true)]
    [InlineData(0, true, true)]    // debug shows the card with placeholders
    public void ChargeThreshold_IsSupportedOnlyWithABattery(int batteries, bool debug, bool supported) =>
        Assert.Equal(supported, ChargeThresholdFeature.HasSupportedBattery(batteries, debug));

    // ---- 6: keyboard hooks on their own thread ----

    [Fact]
    public void TheKeyboardHook_RunsOnAThreadOfItsOwn_AndStops()
    {
        static LRESULT PassOn(int code, WPARAM w, LPARAM l) => PInvoke.CallNextHookEx(HHOOK.Null, code, w, l);
        using var hook = new LowLevelHookThread(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, PassOn, "Test hook");

        Assert.True(hook.Start());
        Assert.True(hook.IsRunning);
        Assert.True(hook.Start());                  // a second start changes nothing

        hook.Stop();
        Assert.False(hook.IsRunning);
        hook.Stop();                                // safe when stopped

        Assert.True(hook.Start());                  // and it can start again
        hook.Stop();
    }

    [Fact]
    public void BothKeyboardListeners_UseTheHookThread_AndPostTheirWorkToTheUi()
    {
        var root = UI.HelpContentTests.FindRepositoryRoot();
        var native = File.ReadAllText(Path.Combine(root, "LenovoLegionToolkit.Lib", "Listeners", "NativeWindowsMessageListener.cs"));
        var keys = File.ReadAllText(Path.Combine(root, "LenovoLegionToolkit.Lib", "Listeners", "KeyboardHookListener.cs"));

        Assert.DoesNotContain("SetWindowsHookEx", native);
        Assert.DoesNotContain("SetWindowsHookEx", keys);
        Assert.Contains("new LowLevelHookThread(", native);
        Assert.Contains("new LowLevelHookThread(", keys);
        Assert.Contains("_ = _mainThreadDispatcher.DispatchAsync(() =>", keys);   // the event and the action run on the UI thread
    }

    // ---- 7: HWiNFO integration ----

    private sealed class FakeHWiNFO
    {
        public bool Running { get; set; }
        public int Reads;
        public int FailNext;
        public int CpuFan = 3000;
        public List<(string Key, string Name, object Value)> Writes { get; } = [];

        public HWiNFOIntegration Create(string dir, bool on = true)
        {
            var settings = new IntegrationsSettings(dir);
            settings.Store.HWiNFO = on;
            return new HWiNFOIntegration(settings,
                () =>
                {
                    Interlocked.Increment(ref Reads);
                    if (FailNext > 0)
                    {
                        FailNext--;
                        throw new InvalidOperationException("WMI timed out.");
                    }
                    return Task.FromResult(new FanSpeedTable(CpuFan, 2800, []));
                },
                () => 31.5,
                () => Running,
                (key, name, value) => { lock (Writes) Writes.Add((key, name, value)); },
                () => { })
            {
                RefreshInterval = TimeSpan.FromMilliseconds(10),
                WaitInterval = TimeSpan.FromMilliseconds(10),
            };
        }
    }

    [Fact]
    public async Task HWiNFOIntegration_DoesNothingWhileHWiNFOIsClosed()
    {
        var fake = new FakeHWiNFO { Running = false };
        var integration = fake.Create(_dir);

        await integration.StartStopIfNeededAsync();
        await Task.Delay(150);
        await integration.StopAsync();

        Assert.Equal(0, fake.Reads);
        Assert.Empty(fake.Writes);
    }

    [Fact]
    public async Task HWiNFOIntegration_WritesOnlyWhatChanged_WhileHWiNFORuns()
    {
        var fake = new FakeHWiNFO { Running = true };
        var integration = fake.Create(_dir);

        await integration.RoundAsync();
        var first = fake.Writes.Count;
        await integration.RoundAsync();
        var afterSame = fake.Writes.Count;
        fake.CpuFan = 3200;
        await integration.RoundAsync();

        Assert.Equal(6, first);                    // CPU fan, GPU fan, battery: a value and a name each
        Assert.Equal(first, afterSame);            // nothing changed: nothing written
        Assert.Equal((object)3200, fake.Writes[^1].Value);
        Assert.Equal(first + 1, fake.Writes.Count);
    }

    [Fact]
    public async Task HWiNFOIntegration_KeepsGoingAfterAFailedRead()
    {
        // One failure used to end it for the rest of the session.
        var fake = new FakeHWiNFO { Running = true, FailNext = 2 };
        var integration = fake.Create(_dir);

        await integration.StartStopIfNeededAsync();
        var waited = SpinWait.SpinUntil(() => integration.Rounds >= 2, TimeSpan.FromSeconds(10));
        await integration.StopAsync();

        Assert.True(waited);
        Assert.False(integration.IsLoopRunning);
    }

    // ---- 10: anti-cheat check without exceptions ----

    [Fact]
    public void TheRealAntiCheatCheck_AsksWindowsWithoutThrowing()
    {
        // A service that isn't installed is an error code now, not a caught exception every second.
        var monitor = new AntiCheatMonitor();
        var state = monitor.Poll();

        Assert.Equal(AntiCheatMonitor.WatchedServices.Any(s => global::System.ServiceProcess.ServiceController.GetServices().Any(x => x.ServiceName == s && x.Status == global::System.ServiceProcess.ServiceControllerStatus.Running)), state);
    }

    [Fact]
    public void AServiceThatIsntInstalled_CountsAsNotRunning()
    {
        var monitor = new AntiCheatMonitor(name => name == "vgc" ? true : (bool?)null);
        Assert.True(monitor.Poll());
        Assert.Equal(["vgc"], monitor.ActiveServices);

        var none = new AntiCheatMonitor(_ => (bool?)null);
        Assert.False(none.Poll());
    }

    // ---- 11–12 ----

    [Fact]
    public void TheItsPowerModePoll_IsEveryTwoSeconds() => Assert.Equal(2000, PowerListener.PollIntervalMs);

    [Fact]
    public void SpectrumScan_RemembersNoneForFiveMinutes()
    {
        Assert.True(SpectrumDeviceFactory.ShouldSearchAgain(null, 1_000));
        Assert.False(SpectrumDeviceFactory.ShouldSearchAgain(1_000, 1_000 + 60_000));
        Assert.False(SpectrumDeviceFactory.ShouldSearchAgain(1_000, 1_000 + 299_999));
        Assert.True(SpectrumDeviceFactory.ShouldSearchAgain(1_000, 1_000 + 300_000));
    }

    // ---- 13: Indra's extras pause while a game runs ----

    private sealed class PauseRig
    {
        public GamingPauseSettings Settings = new(true, true, true, true);
        public List<string> Games = ["witcher3"];
        public HashSet<string> Keep = [];
        public List<string> Calls { get; } = [];

        public GamingPauseController Create() => new(
            () => Settings,
            () => Games,
            game => Keep.Contains(game),
            new Dictionary<GamingPauseItem, (Func<Task>, Func<Task>)>
            {
                [GamingPauseItem.HWiNFOIntegration] = (() => Add("pause hwinfo"), () => Add("resume hwinfo")),
                [GamingPauseItem.SensorHistory] = (() => Add("pause history"), () => Add("resume history")),
            });

        private Task Add(string call)
        {
            lock (Calls)
                Calls.Add(call);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task AGame_PausesTheChosenExtras_AndTheyComeBackAfter()
    {
        var rig = new PauseRig();
        var controller = rig.Create();
        IReadOnlyList<GamingPauseItem>? reported = null;
        controller.Paused += (_, items) => reported = items;

        await controller.GameStartedAsync();
        await controller.GameStartedAsync();   // a second game: nothing more
        Assert.Equal(["pause hwinfo", "pause history"], rig.Calls);
        Assert.Equal([GamingPauseItem.HWiNFOIntegration, GamingPauseItem.SensorHistory], reported);

        await controller.GameEndedAsync();
        Assert.Equal(["pause hwinfo", "pause history", "resume hwinfo", "resume history"], rig.Calls);
        Assert.Empty(controller.PausedNow);
    }

    [Fact]
    public async Task OnlyWhatIsOnAndChosen_IsPaused()
    {
        var rig = new PauseRig { Settings = new GamingPauseSettings(PauseHWiNFO: true, HWiNFOOn: false, PauseHistory: true, HistoryOn: true) };
        await rig.Create().GameStartedAsync();
        Assert.Equal(["pause history"], rig.Calls);

        var none = new PauseRig { Settings = new GamingPauseSettings(false, true, false, true) };
        await none.Create().GameStartedAsync();
        Assert.Empty(none.Calls);
    }

    [Fact]
    public async Task AGamesProfile_CanKeepTheExtrasRunning()
    {
        var rig = new PauseRig { Keep = ["witcher3"] };
        await rig.Create().GameStartedAsync();
        Assert.Empty(rig.Calls);
    }

    [Theory]
    [InlineData(true, true, false, false, true)]
    [InlineData(true, false, true, false, false)]   // nothing that could be paused is on: game detection isn't started for it
    [InlineData(false, true, true, true, true)]
    [InlineData(false, true, false, true, false)]
    public void GameDetection_RunsForThePause_OnlyWhenSomethingCouldBePaused(bool pauseHwinfo, bool hwinfoOn, bool pauseHistory, bool historyOn, bool needed) =>
        Assert.Equal(needed, GamingPauseController.NeedsGameDetection(new GamingPauseSettings(pauseHwinfo, hwinfoOn, pauseHistory, historyOn)));

    [Fact]
    public void TheNotice_NamesWhatWasPaused() =>
        Assert.Contains(WPF.Resources.Resource.GamingPause_HWiNFO, GamingPauseText.Notice([GamingPauseItem.HWiNFOIntegration]));

    // ---- 14–17: Game Center ----

    private static GameSessionReport Session(DateTime end, params string[] games) =>
        new([.. games], end.AddMinutes(-60), end, 90, 60, 80, 70, 1800, 80, []);

    private static readonly DateTime Day = new(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void WindowsListEntries_WhoseExeIsGone_AreNotListed()
    {
        // Windows keeps games in its list after they're uninstalled: 41 there, 2 on disk on the LOQ.
        var known = new[]
        {
            new ProcessInfo("VALORANT-Win64-Shipping", @"C:\Riot Games\VALORANT\live\ShooterGame\Binaries\Win64\VALORANT-Win64-Shipping.exe"),
            new ProcessInfo("eldenring", @"C:\Steam\steamapps\common\ELDEN RING\Game\eldenring.exe"),
        };

        var games = GameCenterLibrary.Build([], known, [], [], _ => null, fileExists: p => p.Contains("VALORANT"));

        var game = Assert.Single(games);
        Assert.Equal("VALORANT-Win64-Shipping", game.ExeName);
        Assert.True(game.IsInstalled);
    }

    [Fact]
    public void AGameWithAProfileOrSessions_StaysListed_MarkedNotInstalled()
    {
        var profile = new GameProfile { Name = "bf6", ExeName = "bf6" };
        var known = new[] { new ProcessInfo("bf6", @"C:\Steam\steamapps\common\Battlefield 6\bf6.exe") };

        var game = Assert.Single(GameCenterLibrary.Build([], known, [profile], [], _ => null, fileExists: _ => false));

        Assert.False(game.IsInstalled);
        Assert.Same(profile, game.Profile);
        Assert.Equal(@"C:\Steam\steamapps\common\Battlefield 6\bf6.exe", game.ExePath);   // the old path, for showing where it was
        Assert.False(GameCenterText.Shown(game, installedOnly: true));
        Assert.True(GameCenterText.Shown(game, installedOnly: false));
    }

    [Fact]
    public void WindowsProgramsAndOverlays_FromOldSessions_AreNotGames()
    {
        // Recorded as games on 24 Nov, before Round 30C's filters.
        var sessions = new[]
        {
            Session(Day, "RuntimeBroker"),
            Session(Day.AddHours(-2), "witcher3", "svchost"),
            Session(Day.AddHours(-4), "TheIsle", "EOSOverlayRenderer-Win64-Shipping", "GameOverlayUI"),
        };

        var names = GameCenterLibrary.Build([], [], [], sessions, _ => null, fileExists: _ => false).Select(g => g.ExeName).ToList();

        Assert.Equal(["witcher3", "TheIsle"], names);
    }

    [Fact]
    public void AGamesLauncherAndClient_FromSessions_AreOneGame()
    {
        var known = new[]
        {
            new ProcessInfo("TheIsle", @"C:\Steam\steamapps\common\The Isle\TheIsle.exe"),
            new ProcessInfo("TheIsleClient-Win64-Shipping", @"C:\Steam\steamapps\common\The Isle\TheIsle\Binaries\Win64\TheIsleClient-Win64-Shipping.exe"),
        };
        var session = Session(Day, "TheIsle", "TheIsleClient-Win64-Shipping");

        var game = Assert.Single(GameCenterLibrary.Build([], known, [], [session], _ => null, fileExists: _ => false));

        Assert.Equal("TheIsle", game.ExeName);
        Assert.Single(game.Sessions);
        Assert.False(game.IsInstalled);
    }

    [Fact]
    public void ALaunchersGame_IsInstalled_EvenWithoutAnExePath()
    {
        var installed = new[] { new InstalledGame("Forza Horizon 5", GameSource.Steam, @"C:\Steam\steamapps\common\ForzaHorizon5", null, "steam://rungameid/1551360") };

        Assert.True(Assert.Single(GameCenterLibrary.Build(installed, [], [], [], _ => null, fileExists: _ => false)).IsInstalled);
    }

    [Fact]
    public void TheListLine_SaysNotInstalled()
    {
        var game = new GameCenterGame { Name = "bf6", IsInstalled = false };
        game.Sources.Add(GameSource.Indra);

        Assert.Contains(WPF.Resources.Resource.GameCenter_NotInstalled, GameCenterText.Info(game, Day));
    }
}
