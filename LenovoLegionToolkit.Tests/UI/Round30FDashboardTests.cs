using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.WPF.Controls.Dashboard;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// Part 6 of the bug hunt (dashboard controls): the GPU card's name while the dGPU sleeps, rows for readings the
/// laptop doesn't have, and the refresh loop that reads nothing while the window isn't shown.
/// </summary>
public class Round30FDashboardTests
{
    // ---- The GPU card's name ----

    [Theory]
    [InlineData("NVIDIA GeForce RTX 3050 Laptop GPU", null, null, false, "NVIDIA GeForce RTX 3050 Laptop GPU")]
    [InlineData(null, "NVIDIA GeForce RTX 3050 Laptop GPU", null, false, "NVIDIA GeForce RTX 3050 Laptop GPU")]   // asleep now, seen before
    [InlineData(null, null, "NVIDIA GeForce RTX 3050 Laptop GPU", false, "NVIDIA GeForce RTX 3050 Laptop GPU")]   // asleep since start
    [InlineData("", " ", "NVIDIA GeForce RTX 3050 Laptop GPU", false, "NVIDIA GeForce RTX 3050 Laptop GPU")]
    [InlineData(null, null, "NVIDIA GeForce RTX 3050 Laptop GPU", true, null)]                                    // the iGPU is selected: not the NVIDIA name
    [InlineData(null, null, null, false, null)]
    public void TheGpuName_FallsBackToTheLastOneSeen_ThenToWindowsName(string? current, string? last, string? windows, bool integrated, string? shown)
    {
        Assert.Equal(shown, GpuNames.Choose(current, last, windows, integrated));
    }

    [Theory]
    [InlineData(new[] { "Intel(R) UHD Graphics", "NVIDIA GeForce RTX 3050 Laptop GPU" }, "NVIDIA GeForce RTX 3050 Laptop GPU")]
    [InlineData(new[] { "AMD Radeon(TM) Graphics", "AMD Radeon RX 7600S" }, "AMD Radeon RX 7600S")]
    [InlineData(new[] { "Intel(R) UHD Graphics" }, null)]
    public void WindowsAdapterList_GivesTheDiscreteGpu(string[] adapters, string? discrete)
    {
        Assert.Equal(discrete, GpuNames.PickDiscrete(adapters));
    }

    // ---- Rows for readings the laptop doesn't have ----

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(2, 1, false)]   // the LOQ: one disk, no "Disk 2" row
    [InlineData(2, 2, true)]
    [InlineData(1, 0, true)]    // nothing found yet: shown, as before
    [InlineData(2, 0, true)]
    public void ADiskRow_IsShownOnlyForADiskThatWasFound(int disk, int found, bool shown)
    {
        Assert.Equal(shown, SensorsControlV2.IsDiskRowShown(disk, found));
    }

    // ---- Nothing is read while the window isn't shown ----

    [Fact]
    public async Task ReadsHappen_OnlyWhileTheWindowIsShown()
    {
        bool[] shown = [true, false, false, true, false];   // one entry per round
        var round = 0;
        var reads = 0;
        using var cts = new CancellationTokenSource();

        await ShownOnlyLoop.RunAsync(
            () => shown[round],
            () => { reads++; return Task.CompletedTask; },
            () => TimeSpan.FromSeconds(2),
            (_, _) =>
            {
                if (++round == shown.Length)
                    cts.Cancel();
                return Task.CompletedTask;
            },
            "Test",
            cts.Token);

        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task AFailedRound_WaitsFiveSeconds_AndCarriesOn()
    {
        var rounds = 0;
        var waits = new List<TimeSpan>();
        using var cts = new CancellationTokenSource();

        await ShownOnlyLoop.RunAsync(
            () => true,
            () => ++rounds == 1 ? throw new InvalidOperationException("sensor read failed") : Task.CompletedTask,
            () => TimeSpan.FromSeconds(2),
            (wait, _) =>
            {
                waits.Add(wait);
                if (rounds >= 2)
                    cts.Cancel();
                return Task.CompletedTask;
            },
            "Test",
            cts.Token);

        Assert.Equal(2, rounds);
        Assert.Equal([ShownOnlyLoop.AfterAFailure, TimeSpan.FromSeconds(2)], waits);
    }
}
