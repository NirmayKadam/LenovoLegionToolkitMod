using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// Part 7 of the bug hunt (windows, pages, app shell): power saving while hidden without idle priority, start-up steps
/// that can't stop each other, and starting Indra again while it is still starting.
/// </summary>
public class Round30GShellTests
{
    // ---- Power saving while hidden ----

    [Theory]
    [InlineData(false, false, true)]    // in the tray, no OSD: save power
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]    // in the tray with the OSD in a game: the OSD must not lag
    [InlineData(true, true, false)]
    public void PowerIsSaved_OnlyWhileNothingIsOnScreen(bool window, bool osd, bool save) =>
        Assert.Equal(save, EfficiencyMode.ShouldSave(window, osd));

    [Fact]
    public void ThePowerSavingMode_IsSetAndCleared_WithoutTouchingThePriority()
    {
        using var self = Process.GetCurrentProcess();
        var priority = self.PriorityClass;
        try
        {
            Assert.True(ProcessEfficiency.Set(true));
            Assert.True(ProcessEfficiency.IsOn());
            self.Refresh();
            Assert.Equal(priority, self.PriorityClass);

            Assert.True(ProcessEfficiency.Set(false));
            Assert.False(ProcessEfficiency.IsOn());
        }
        finally
        {
            ProcessEfficiency.Set(false);
        }
    }

    [Fact]
    public void NothingLowersIndrasOwnPriority()
    {
        // Idle priority while hidden made pop-ups late, the OSD lag and the keyboard hook risk being removed by Windows.
        var root = HelpContentTests.FindRepositoryRoot();
        var offenders = new[] { "LenovoLegionToolkit.WPF", "LenovoLegionToolkit.Lib" }
            .SelectMany(p => Directory.GetFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f =>
            {
                var text = File.ReadAllText(f);
                return text.Contains("SetPriorityClass(") || text.Contains("IDLE_PRIORITY_CLASS") || text.Contains("GetCurrentProcess().PriorityClass");
            })
            .Select(f => Path.GetRelativePath(root, f))
            .ToList();

        Assert.True(offenders.Count == 0, "Changes Indra's own priority:\n" + string.Join("\n", offenders));
    }

    // ---- Start-up steps ----

    [Fact]
    public void AStartupStepThatFails_DoesNotStopTheOthers()
    {
        var ran = new List<string>();

        var failed = StartupSteps.RunAll(
        [
            ("game-safe mode", () => ran.Add("game-safe mode")),
            ("OSD", () => throw new NullReferenceException()),
            ("fan profiles", () => ran.Add("fan profiles")),
            ("game profiles", () => throw new InvalidOperationException("failed")),
            ("app messages", () => ran.Add("app messages")),
        ]);

        Assert.Equal(["game-safe mode", "fan profiles", "app messages"], ran);
        Assert.Equal(["OSD", "game profiles"], failed);
    }

    [Fact]
    public void AtStartUp_GameSafeModeIsTheFirstStep_AndEveryStepRunsOnItsOwn()
    {
        var app = File.ReadAllText(Path.Combine(HelpContentTests.FindRepositoryRoot(), "LenovoLegionToolkit.WPF", "App.xaml.cs"));
        var block = app[app.IndexOf("StartupSteps.RunAll(", StringComparison.Ordinal)..];
        block = block[..block.IndexOf("]);", StringComparison.Ordinal)];

        var firstStep = block.IndexOf("(\"", StringComparison.Ordinal);
        Assert.StartsWith("(\"game-safe mode\"", block[firstStep..]);
        foreach (var step in new[] { "InitOsd", "GlobalHotkeyService", "StartExtraKeyListeners", "StartFanProfiles", "StartGameProfiles", "UiFreezeWatchdog" })
            Assert.Contains(step, block);
    }

    // ---- Starting Indra again ----

    [Fact]
    public void StartedAgain_WhileStarting_ShowsTheWindowWhenReady_InsteadOfClosing()
    {
        var launch = new SecondLaunch();

        Assert.Equal(SecondLaunch.Response.ShowWhenReady, launch.OnStartedAgain(windowExists: false, shuttingDown: false));
        Assert.True(launch.TakePending());
        Assert.False(launch.TakePending());   // once
    }

    [Theory]
    [InlineData(true, false, "BringToFront")]
    [InlineData(true, true, "Ignore")]
    [InlineData(false, true, "Ignore")]
    public void StartedAgain_Otherwise(bool window, bool closing, string response)
    {
        var launch = new SecondLaunch();

        Assert.Equal(response, launch.OnStartedAgain(window, closing).ToString());
        Assert.False(launch.TakePending());
    }
}
