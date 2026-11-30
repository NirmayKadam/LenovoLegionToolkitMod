using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.BatteryCenter;
using LenovoLegionToolkit.WPF.Controls.Views;
using Xunit;

namespace LenovoLegionToolkit.Tests.BatteryCenter;

/// <summary>Round F6: the battery center's records (real files in a temporary folder), runtime estimates and travel charge's rules.</summary>
public sealed class F6BatteryCenterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-battery-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private static readonly DateTime Day = new(2026, 11, 29);

    [Fact]
    public void Health_IsRecordedOncePerDay_AndReadBackInOrder()
    {
        var store = new BatteryCenterStore(_dir);

        Assert.True(store.RecordHealth(new BatteryHealthEntry(Day.AddDays(-30), 60000, 57000, 80)));
        Assert.True(store.RecordHealth(new BatteryHealthEntry(Day, 60000, 54000, 112)));
        Assert.False(store.RecordHealth(new BatteryHealthEntry(Day, 60000, 53000, 113)));   // today already has one

        var health = store.ReadHealth();
        Assert.Equal([95.0, 90.0], health.Select(h => h.HealthPercent!.Value));
        Assert.Equal(112, health[^1].CycleCount);
    }

    [Fact]
    public void ABatteryThatDoesntReportCapacity_HasNoHealth() =>
        Assert.Null(new BatteryHealthEntry(Day, 0, 0, 0).HealthPercent);

    [Fact]
    public void Drain_IsAveragedPerPowerMode()
    {
        var store = new BatteryCenterStore(_dir);
        store.AddDrain(0, 10000);
        store.AddDrain(0, 14000);
        store.AddDrain(2, 30000);

        var drain = store.ReadDrain();
        Assert.Equal(12000, drain[0].AverageMilliwatts);
        Assert.Equal(2, drain[0].Count);
        Assert.Equal(30000, drain[2].AverageMilliwatts);
    }

    [Fact]
    public void ABrokenDrainFile_StartsAgain()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "battery_drain.json"), "{ not json");

        Assert.Empty(new BatteryCenterStore(_dir).ReadDrain());
    }

    [Theory]
    [InlineData(40000, 10000.0, 10, 4.0)]     // 40 Wh at 10 W: 4 h
    [InlineData(40000, 10000.0, 9, null)]     // under 10 minutes on battery in that mode: not yet
    [InlineData(0, 10000.0, 30, null)]
    [InlineData(40000, null, 30, null)]
    public void Runtime_IsRemainingEnergyOverAverageDrain_OnceThereAreEnoughReadings(int remaining, double? average, int readings, double? hours) =>
        Assert.Equal(hours, BatteryCenterStore.Runtime(remaining, average, readings)?.TotalHours);

    [Fact]
    public void RuntimeTexts_NameEachModeAndSayWhenNotKnownYet()
    {
        var drain = new Dictionary<int, BatteryCenterStore.Drain> { [0] = new(10000 * 20, 20), [2] = new(30000, 1) };

        var lines = BatteryCenterText.Runtimes(drain, 40000, m => m == 0 ? "Quiet" : "Performance");

        Assert.StartsWith("Quiet: about 4 h", lines[0]);
        Assert.Contains("10.0 W", lines[0]);
        Assert.Contains("not enough time", lines[1]);
        Assert.Single(BatteryCenterText.Runtimes(new Dictionary<int, BatteryCenterStore.Drain>(), 40000, m => ""));
    }

    // ---- Travel charge ----

    [Theory]
    [InlineData(true, BatteryState.Conservation, TravelChargeStart.Started)]
    [InlineData(true, BatteryState.Normal, TravelChargeStart.AlreadyCharges)]
    [InlineData(true, BatteryState.RapidCharge, TravelChargeStart.AlreadyCharges)]
    [InlineData(false, BatteryState.Conservation, TravelChargeStart.NotSupported)]
    public void TravelCharge_StartsOnlyFromConservationMode(bool supported, BatteryState current, TravelChargeStart result) =>
        Assert.Equal(result, TravelChargeController.Decide(supported, current));

    [Theory]
    [InlineData(BatteryState.Conservation, 100, true)]
    [InlineData(BatteryState.Conservation, 99, false)]
    [InlineData(null, 100, false)]   // not on
    public void TheModeComesBack_WhenTheBatteryIsFull(BatteryState? restoreTo, int percent, bool restore) =>
        Assert.Equal(restore, TravelChargeController.ShouldRestore(restoreTo, percent));

    [Fact]
    public void TheModeToGoBackTo_IsSavedBeforeTheSwitch()
    {
        // So a crash or restart between the two still puts conservation mode back.
        var source = File.ReadAllText(Path.Combine(UI.HelpContentTests.FindRepositoryRoot(), "LenovoLegionToolkit.Lib", "BatteryCenter", "TravelCharge.cs"));
        var start = source[source.IndexOf("public async Task<TravelChargeStart> StartAsync()", StringComparison.Ordinal)..];

        Assert.True(start.IndexOf("settings.SynchronizeStore();", StringComparison.Ordinal) < start.IndexOf("battery.SetStateAsync(BatteryState.Normal)", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, -12000, 80, true)]
    [InlineData(true, 30000, 80, false)]     // charging
    [InlineData(false, 0, 80, false)]
    [InlineData(false, -500, 100, false)]    // full on the charger
    public void OnlyRealDrainIsCounted(bool charging, int rate, int percent, bool draining) =>
        Assert.Equal(draining, BatteryCenterRecorder.IsDraining(charging, rate, percent));
}
