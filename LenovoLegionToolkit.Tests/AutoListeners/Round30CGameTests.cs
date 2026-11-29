using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.AutoListeners;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.Tests.UI;
using LenovoLegionToolkit.Tests.Utils;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.AutoListeners;

/// <summary>
/// Part 3 of the bug hunt (games): Windows' own programs and launchers counted as games, the anti-cheat check, apps
/// that already ended, and a failing listener of an auto listener.
/// </summary>
[Collection(nameof(AppLoggerCollection))]
public class Round30CGameTests
{
    private static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    // ---- Windows' own programs are never games (seen in the LOQ's logs and game reports) ----

    [Theory]
    [InlineData(@"System32\ShellHost.exe")]
    [InlineData(@"System32\taskhostw.exe")]
    [InlineData(@"System32\svchost.exe")]
    [InlineData(@"System32\consent.exe")]
    [InlineData(@"System32\PickerHost.exe")]
    [InlineData(@"System32\RuntimeBroker.exe")]
    [InlineData(@"ImmersiveControlPanel\SystemSettings.exe")]
    public void ProgramsInTheWindowsFolder_AreNotGames(string relative)
    {
        var path = Path.Combine(Windows, relative);

        Assert.True(GameAutoListener.IsInWindowsFolder(path));
        Assert.True(GameAutoListener.IsWindowsProgramNotIncluded(Path.GetFileNameWithoutExtension(path), path, []));
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\Steam\steamapps\common\The Witcher 3\bin\x64_dx12\witcher3.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.MinecraftUWP_1.0.0.0_x64__8wekyb3d8bbwe\Minecraft.Windows.exe")]
    [InlineData(@"C:\XboxGames\Forza\Content\ForzaHorizon5.exe")]
    [InlineData(@"C:\WindowsGames\Game.exe")]   // only the Windows folder itself, not a folder whose name starts the same
    [InlineData(null)]                          // path unknown: decided by the other rules, as before
    public void ProgramsElsewhere_AreNotRuledOut(string? path)
    {
        Assert.False(GameAutoListener.IsInWindowsFolder(path));
    }

    [Fact]
    public void AWindowsProgramTheUserIncluded_StillCounts()
    {
        var path = Path.Combine(Windows, @"System32\SomeTool.exe");

        Assert.False(GameAutoListener.IsWindowsProgramNotIncluded("SomeTool", path, ["sometool"]));
    }

    [Theory]
    [InlineData("EpicGamesLauncher")]
    [InlineData("EOSOverlayRenderer-Win64-Shipping")]
    [InlineData("vgm")]
    [InlineData("CrashReporter")]
    [InlineData("gldriverquery64")]
    [InlineData("testhost")]
    public void LaunchersAndHelpersSeenAsGames_AreNeverGames(string name)
    {
        Assert.True(GameAutoListener.IsNeverAGame(name));
    }

    /// <summary>29 Nov: Firefox (Microsoft Store install, outside the Windows folder) and Steam's Vulkan check, by the discrete-GPU source.</summary>
    [Theory]
    [InlineData("firefox")]
    [InlineData("vulkandriverquery")]
    [InlineData("vulkandriverquery64")]
    [InlineData("chrome")]
    [InlineData("brave")]
    [InlineData("opera")]
    [InlineData("vivaldi")]
    public void BrowsersAndSteamsVulkanCheck_AreNeverGames(string name)
    {
        Assert.True(GameAutoListener.IsNeverAGame(name));
    }

    // ---- The anti-cheat check ----

    [Fact]
    public async Task AnOlderCheckFinishingLate_DoesNotOverwriteANewerOne()
    {
        using var firstCallInside = new ManualResetEventSlim();
        using var letFirstCallFinish = new ManualResetEventSlim();
        var calls = 0;

        // The first service query (of the first check) says "running" but answers late; every later query says
        // "not running", as after the game ended.
        var monitor = new AntiCheatMonitor(_ =>
        {
            if (Interlocked.Increment(ref calls) != 1)
                return false;

            firstCallInside.Set();
            letFirstCallFinish.Wait(TimeSpan.FromSeconds(10));
            return true;
        });
        var changes = 0;
        monitor.ProtectedGameChanged += (_, _) => Interlocked.Increment(ref changes);

        var older = Task.Run(monitor.Poll);
        Assert.True(firstCallInside.Wait(TimeSpan.FromSeconds(10)));

        Assert.False(monitor.Poll());       // the newer check: nothing running
        letFirstCallFinish.Set();
        await older.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(monitor.IsProtectedGameRunning);   // the late "running" wasn't written back
        Assert.Equal(0, changes);
    }

    [Fact]
    public void TheAntiCheatServices_AreCheckedEverySecond()
    {
        Assert.Equal(TimeSpan.FromSeconds(1), GameSafeMode.CheckInterval);
    }

    // ---- An app that already ended ----

    [Theory]
    [InlineData(true, "argument")]
    [InlineData(true, "invalid operation")]
    [InlineData(false, "access denied")]
    public void AnAppThatEnded_IsToldApartFromOtherFailures(bool gone, string kind)
    {
        Exception ex = kind switch
        {
            "argument" => new ArgumentException("Process with an Id of 9308 is not running."),
            "invalid operation" => new InvalidOperationException("Cannot process request because the process (13284) has exited."),
            _ => new global::System.ComponentModel.Win32Exception(5),
        };

        Assert.Equal(gone, WindowsGameProfileSystem.IsGone(ex));
    }

    [Fact]
    public void ReadingAnAppThatIsGone_LogsOneShortLine()
    {
        using var testLog = new TestLog();

        // No process has this id (ids are multiples of 4), so Windows answers "not running", as for an app that ended.
        Assert.Null(new WindowsGameProfileSystem().ReadApp(int.MaxValue));

        Assert.Contains("App process already ended.", testLog.Text);
        Assert.DoesNotContain("=== Exception", testLog.Text);
    }

    // ---- A failing listener of an auto listener ----

    private sealed class TestAutoListener : AbstractAutoListener<EventArgs>
    {
        protected override Task StartAsync() => Task.CompletedTask;
        protected override Task StopAsync() => Task.CompletedTask;
        public void Raise() => RaiseChanged(EventArgs.Empty);
    }

    [Fact]
    public async Task AFailingListener_DoesNotStopTheOthers_OrReachTheCaller()
    {
        var listener = new TestAutoListener();
        var later = 0;
        await listener.SubscribeChangedAsync((_, _) => throw new InvalidOperationException("listener failed"));
        await listener.SubscribeChangedAsync((_, _) => later++);

        listener.Raise();

        Assert.Equal(1, later);
    }
}
