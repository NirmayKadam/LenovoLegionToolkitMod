using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Macro;
using LenovoLegionToolkit.Lib.Macro.Utils;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Utils;
using LenovoLegionToolkit.WPF.Windows.Osd;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

public sealed class GameSafeModeTests : IDisposable
{
    /// <summary>Macro settings live here (never created unless something saves), not in the real settings folder.</summary>
    private readonly string _settingsDir = Path.Combine(Path.GetTempPath(), "llt-gamesafe-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_settingsDir))
            Directory.Delete(_settingsDir, true);
    }

    private MacroSettings FreshMacroSettings() => new(_settingsDir);

    // ---- Detecting a protected game (from service status only) ----

    [Fact]
    public void WatchesVanguardEasyAntiCheatAndBattlEye() =>
        Assert.Equal(["vgc", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService"], AntiCheatMonitor.WatchedServices);

    [Fact]
    public void Poll_RaisesOnlyOnChanges_AndReportsWhichServiceIsRunning()
    {
        var running = new HashSet<string>();
        var monitor = new AntiCheatMonitor(running.Contains);
        var events = new List<bool>();
        monitor.ProtectedGameChanged += (_, active) => events.Add(active);

        Assert.False(monitor.Poll());          // nothing running: no event
        running.Add("vgc");
        Assert.True(monitor.Poll());           // Valorant starts
        Assert.True(monitor.Poll());           // still running: no second event
        Assert.Equal(["vgc"], monitor.ActiveServices);
        running.Clear();
        Assert.False(monitor.Poll());          // game closed

        Assert.Equal([true, false], events);
        Assert.Empty(monitor.ActiveServices);
    }

    [Fact]
    public void Poll_ServiceQueryErrors_CountAsNotRunning()
    {
        var monitor = new AntiCheatMonitor(_ => throw new global::System.InvalidOperationException("no access"));
        Assert.False(monitor.Poll());
    }

    [Fact]
    public void Poll_AnyOneServiceIsEnough()
    {
        var monitor = new AntiCheatMonitor(name => name == "EasyAntiCheat_EOS");
        Assert.True(monitor.Poll());
        Assert.Equal(["EasyAntiCheat_EOS"], monitor.ActiveServices);
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]   // user turned it off
    [InlineData(false, false, false)]
    public void ShouldBeActive_NeedsTheSettingAndAProtectedGame(bool setting, bool game, bool expected) =>
        Assert.Equal(expected, GameSafeMode.ShouldBeActive(setting, game));

    /// <summary>A game profile that asks for game-safe mode wins, even with the setting off and no anti-cheat.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ShouldBeActive_AForcingGameProfileAlwaysWins(bool setting, bool game) =>
        Assert.True(GameSafeMode.ShouldBeActive(setting, game, forcedByProfile: true));

    [Fact]
    public async Task ForcedByAGameProfile_SwitchesOnWithTheSettingOff_AndOffAgain()
    {
        var forced = false;
        using var monitor = new AntiCheatMonitor(_ => false);
        var switches = new List<bool>();
        var mode = new GameSafeMode(monitor, () => false, active => { switches.Add(active); return Task.CompletedTask; }, (_, _) => { }, () => forced);

        forced = true;
        await mode.RefreshAsync();
        Assert.True(mode.IsActive);
        Assert.False(monitor.IsRunning);   // the anti-cheat check still follows the setting only

        forced = false;
        await mode.RefreshAsync();
        Assert.False(mode.IsActive);
        Assert.Equal([true, false], switches);
    }

    // ---- Switching on and off ----

    /// <summary>
    /// The 5-second service check and the Settings toggle can both ask game-safe mode to switch at the same time.
    /// The pausing/resuming is supplied by the test and records what it is asked to do; it takes a moment, like
    /// the real one (it waits for the UI thread). Switches must never overlap, must alternate on/off, and must end
    /// in the state the setting and the game call for.
    /// </summary>
    [Fact]
    public async Task Switching_FromSeveralPlacesAtOnce_NeverOverlaps_AndEndsInTheRightState()
    {
        var gameRunning = false;
        var settingOn = true;
        var monitor = new AntiCheatMonitor(_ => gameRunning);

        var running = 0;
        var maxRunning = 0;
        var switches = new List<bool>();
        var mode = new GameSafeMode(monitor, () => settingOn, async active =>
        {
            var now = Interlocked.Increment(ref running);
            lock (switches)
            {
                maxRunning = Math.Max(maxRunning, now);
                switches.Add(active);
            }
            await Task.Delay(5);
            Interlocked.Decrement(ref running);
        }, (_, _) => { });

        // Each call sets its own inputs first, so the calls really disagree and race each other.
        var calls = new List<Task>();
        for (var i = 0; i < 40; i++)
        {
            var game = i % 2 == 0;
            var setting = i % 3 != 0;
            calls.Add(Task.Run(() => { gameRunning = game; monitor.Poll(); }));
            calls.Add(Task.Run(() => { settingOn = setting; return mode.RefreshAsync(); }));
        }
        await Task.WhenAll(calls);

        // Then two known phases, each hammered from several places at once: game on, then game off.
        foreach (var game in new[] { true, false })
        {
            gameRunning = game;
            settingOn = true;
            var phase = new List<Task>();
            for (var i = 0; i < 20; i++)
            {
                phase.Add(Task.Run(() => monitor.Poll()));
                phase.Add(Task.Run(mode.RefreshAsync));
            }
            await Task.WhenAll(phase);
            await mode.RefreshAsync();
            Assert.Equal(game, mode.IsActive);
        }

        Assert.True(switches.Count >= 2, $"only {switches.Count} switch(es): the test didn't exercise switching");
        Assert.Equal(1, maxRunning);
        for (var i = 1; i < switches.Count; i++)
            Assert.NotEqual(switches[i - 1], switches[i]);
        Assert.Equal(GameSafeMode.ShouldBeActive(settingOn, monitor.IsProtectedGameRunning), mode.IsActive);
        monitor.Dispose();
    }

    // ---- The service check runs only while the setting is on ----

    /// <summary>Waits up to two seconds for a condition set by a timer thread.</summary>
    private static async Task<bool> EventuallyAsync(Func<bool> condition)
    {
        for (var i = 0; i < 40 && !condition(); i++)
            await Task.Delay(50);
        return condition();
    }

    /// <summary>
    /// With game-safe mode turned off, nothing needs the anti-cheat check, so starting the app must not start
    /// polling the services. The service query is supplied by the test and counts how often it is asked.
    /// </summary>
    [Fact]
    public async Task Start_WithTheSettingOff_DoesNotQueryServices()
    {
        var queries = 0;
        using var monitor = new AntiCheatMonitor(_ => { Interlocked.Increment(ref queries); return false; });
        var mode = new GameSafeMode(monitor, () => false, _ => Task.CompletedTask, (_, _) => { });

        mode.Start();
        await Task.Delay(500); // the check's first run is immediate when it starts

        Assert.Equal(0, Volatile.Read(ref queries));
        Assert.False(monitor.IsRunning);
    }

    /// <summary>Turning the setting on starts the check (first run straight away); turning it off stops it.</summary>
    [Fact]
    public async Task RefreshAsync_StartsAndStopsTheCheck_WithTheSetting()
    {
        var queries = 0;
        var settingOn = false;
        using var monitor = new AntiCheatMonitor(_ => { Interlocked.Increment(ref queries); return false; });
        var mode = new GameSafeMode(monitor, () => settingOn, _ => Task.CompletedTask, (_, _) => { });
        mode.Start();
        Assert.False(monitor.IsRunning);

        settingOn = true;
        await mode.RefreshAsync();
        Assert.True(monitor.IsRunning);
        Assert.True(await EventuallyAsync(() => Volatile.Read(ref queries) > 0), "the check didn't run after turning the setting on");

        settingOn = false;
        await mode.RefreshAsync();
        Assert.False(monitor.IsRunning);
    }

    /// <summary>A "game running" seen before the check stopped must not count once it is off.</summary>
    [Fact]
    public void Stop_ForgetsTheLastResult_WithoutRaisingAChange()
    {
        using var monitor = new AntiCheatMonitor(name => name == "vgc");
        Assert.True(monitor.Poll());

        var events = 0;
        monitor.ProtectedGameChanged += (_, _) => events++;
        monitor.Stop();

        Assert.False(monitor.IsProtectedGameRunning);
        Assert.Empty(monitor.ActiveServices);
        Assert.Equal(0, events);
    }

    /// <summary>
    /// If pausing fails part-way (the switch is supplied by the test and throws), the error must not escape
    /// (an escaped exception from a background task is lost, or ends the app from an event handler), it is
    /// reported, and when the game ends the resume still runs, so nothing stays paused.
    /// </summary>
    [Fact]
    public async Task Switch_ThatThrows_IsReported_AndTheResumeStillRunsWhenTheGameEnds()
    {
        var gameRunning = true;
        using var monitor = new AntiCheatMonitor(_ => gameRunning);
        monitor.Poll();

        var switches = new List<bool>();
        var reports = new List<Exception>();
        var mode = new GameSafeMode(monitor, () => true, active =>
        {
            lock (switches)
                switches.Add(active);
            if (active)
                throw new InvalidOperationException("pause failed");
            return Task.CompletedTask;
        }, (_, ex) => { lock (reports) reports.Add(ex); });

        var error = await Record.ExceptionAsync(mode.RefreshAsync);
        Assert.Null(error);
        Assert.Single(reports);

        gameRunning = false;
        monitor.Poll();
        await mode.RefreshAsync();

        Assert.False(mode.IsActive);
        lock (switches)
            Assert.Equal([true, false], switches);
    }

    // ---- Macros pause ----

    [Fact]
    public void Macros_SuspendAndResume_TrackTheirState()
    {
        var controller = new MacroController(FreshMacroSettings());
        var changes = 0;
        controller.StateChanged += (_, _) => changes++;

        controller.Suspend();
        controller.Suspend(); // idempotent
        Assert.True(controller.IsSuspended);

        controller.Resume();
        Assert.False(controller.IsSuspended);
        Assert.Equal(2, changes);
    }

    /// <summary>
    /// Windows delivers a low-level keyboard hook's events only to the thread that installed it, and only while
    /// that thread runs a message loop. Game-safe mode resumes macros from a background timer thread, so the hook
    /// must still be installed on the thread that started macros (the UI thread), not on the timer's thread.
    /// This installs a real hook for a moment. Since Round 30E the hook is only installed while macros are on and one
    /// exists, so the settings have one, on F12: macros only ever start from the numeric keypad, so no key press can
    /// play it and every key passes straight through.
    /// </summary>
    [Fact]
    public void Macros_ResumedFromABackgroundThread_HookIsInstalledOnTheStartingThread() => StaRunner.Run(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var uiThread = Environment.CurrentManagedThreadId;
        var installedOn = new List<int>();

        var settings = FreshMacroSettings();
        settings.Store.IsEnabled = true;
        settings.Store.Sequences = new() { [new MacroIdentifier(MacroSource.Keyboard, 0x7B)] = NeverPlayed };
        var controller = new MacroController(settings) { HookInstalledOnThread = installedOn.Add };
        try
        {
            controller.Start();
            controller.Suspend();

            // Resume from a thread-pool thread, the way game-safe mode's timer does, while this thread pumps messages.
            var resume = Task.Run(controller.Resume);
            var frame = new DispatcherFrame();
            resume.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            resume.GetAwaiter().GetResult();

            Assert.Equal([uiThread, uiThread], installedOn);
        }
        finally
        {
            controller.Suspend();
        }
    });

    /// <summary>A macro on F12 that presses and releases F24 (a key no app uses). Macros start only from the numeric keypad, so it never plays.</summary>
    private static readonly MacroSequence NeverPlayed = new()
    {
        RepeatCount = 1,
        Events =
        [
            new MacroEvent { Source = MacroSource.Keyboard, Direction = MacroDirection.Down, Key = 0x87 },
            new MacroEvent { Source = MacroSource.Keyboard, Direction = MacroDirection.Up, Key = 0x87 },
        ],
    };

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]    // on, but no macro set up (as on the LOQ)
    [InlineData(false, true, false)]    // a macro, but macros off
    [InlineData(true, true, true)]
    public void TheMacroHook_IsNeededOnlyWhileMacrosAreOnAndOneExists(bool enabled, bool hasMacro, bool needed)
    {
        MacroSequence[] sequences = hasMacro ? [NeverPlayed] : [new MacroSequence { Events = [] }];

        Assert.Equal(needed, MacroController.IsHookNeeded(enabled, sequences));
    }

    [Fact]
    public void TheMacroHook_FollowsTheSettings() => StaRunner.Run(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var controller = new MacroController(FreshMacroSettings());
        try
        {
            controller.Start();
            Assert.False(controller.IsHookInstalled);   // nothing set up: no hook

            controller.SetSequences(new() { [new MacroIdentifier(MacroSource.Keyboard, 0x7B)] = NeverPlayed });
            Assert.False(controller.IsHookInstalled);   // a macro, but macros are off

            controller.SetEnabled(true);
            Assert.True(controller.IsHookInstalled);

            controller.Suspend();                       // game-safe mode
            Assert.False(controller.IsHookInstalled);
            controller.Resume();
            Assert.True(controller.IsHookInstalled);

            controller.SetEnabled(false);
            Assert.False(controller.IsHookInstalled);
        }
        finally
        {
            controller.Suspend();
        }
    });

    // ---- OSD readings without the driver ----

    private static SensorsData Lenovo(int cpuTemp = 71, int cpuUse = 40, int cpuClock = 3800, int cpuFan = 3100, int gpuTemp = 65, int gpuUse = 90, int gpuClock = 2100, int gpuFan = 3300) =>
        new(new SensorData(cpuUse, 100, cpuClock, 5000, -1, -1, cpuTemp, 100, cpuFan, 5000),
            new SensorData(gpuUse, 100, gpuClock, 2500, 8000, 9000, gpuTemp, 87, gpuFan, 5000),
            50,
            [new FanData(FanId: 4, DisplayNumber: 1, Speed: 2000, MaxSpeed: 4000)]);

    [Fact]
    public void DriverFree_UsesLenovoSensorsAndWindowsMemory()
    {
        var s = OsdSnapshotBuilder.Build(null, Lenovo(), (55, 8.8, 16), showAverageFrequency: false);

        Assert.Equal(71, s.CpuTemp);
        Assert.Equal(40, s.CpuUsage);
        Assert.Equal(3800, s.CpuFrequency);
        Assert.Equal(3100, s.CpuFanSpeed);
        Assert.Equal(65, s.GpuTemp);
        Assert.Equal(90, s.GpuUsage);
        Assert.Equal(2100, s.GpuFrequency);
        Assert.Equal(55, s.MemUsage);
        Assert.Equal(8.8, s.MemUsed, precision: 3);
        Assert.Equal(16, s.MemTotal);
        Assert.Equal(50, s.MotherboardTemp);
        Assert.Equal(2000, Assert.Single(s.SystemFans).Speed);
    }

    [Fact]
    public void DriverFree_DriverOnlyReadings_AreMissingNotGuessed()
    {
        var s = OsdSnapshotBuilder.Build(null, Lenovo(), (55, 8.8, 16), false);

        foreach (var value in new[] { s.CpuPower, s.CpuVoltage, s.CpuPClock, s.CpuEClock, s.GpuPower, s.GpuVramUsage, s.GpuVramUsed, s.GpuVramTotal, s.GpuVramTemp, s.MemTemp, s.Disk1Temp, s.Disk2Temp })
            Assert.Equal(-1, value);
    }

    [Fact]
    public void DriverFree_ZeroClockIsMissing_AndNoSourcesMeansAllMissing()
    {
        Assert.Equal(-1, OsdSnapshotBuilder.Build(null, Lenovo(cpuClock: 0, gpuClock: 0), null, false).CpuFrequency);

        var empty = OsdSnapshotBuilder.Build(null, null, null, false);
        Assert.Equal(-1, empty.CpuTemp);
        Assert.Equal(-1, empty.GpuUsage);
        Assert.Equal(-1, empty.MemUsage);
        Assert.Equal(-1, empty.CpuFanSpeed);
    }

    [Fact]
    public void Detailed_UsesLibreHardwareMonitor_WithFansFromLenovo()
    {
        var detailed = new HardwareSensorSnapshot
        {
            [SensorItem.CpuTemperature] = 80,
            [SensorItem.CpuPower] = 45.5f,
            [SensorItem.CpuMaxFrequency] = 4900,
            [SensorItem.CpuAverageFrequency] = 4100,
            [SensorItem.GpuVramUsed] = 5.5f,
        };

        var max = OsdSnapshotBuilder.Build(detailed, Lenovo(cpuTemp: 71), null, showAverageFrequency: false);
        Assert.Equal(80, max.CpuTemp);                // LHM reading, not Lenovo's 71
        Assert.Equal(45.5, max.CpuPower, 3);
        Assert.Equal(4900, max.CpuFrequency);
        Assert.Equal(5.5, max.GpuVramUsed, 3);
        Assert.Equal(3100, max.CpuFanSpeed);          // fans always come from Lenovo's sensors

        Assert.Equal(4100, OsdSnapshotBuilder.Build(detailed, Lenovo(), null, showAverageFrequency: true).CpuFrequency);
    }

    [Fact]
    public void Memory_FromWindowsByteCounts()
    {
        var gib = 1024UL * 1024 * 1024;
        var (load, used, total) = SystemMemory.FromBytes(75, 16 * gib, 4 * gib);
        Assert.Equal(75, load);
        Assert.Equal(12, used, 6);
        Assert.Equal(16, total, 6);

        Assert.Equal(0, SystemMemory.FromBytes(10, 4 * gib, 8 * gib).UsedGb); // never negative
    }

    [Fact]
    public void Memory_ThisPcAnswers()
    {
        var status = SystemMemory.GetStatus();
        Assert.NotNull(status);
        Assert.True(status!.Value.TotalGb > 0.5);
        Assert.InRange(status.Value.LoadPercent, 0, 100);
    }
}
