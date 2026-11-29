using System.Linq;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers.Sensors;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.Controllers;

/// <summary>
/// Smaller rules from the part 1 bug hunt (hardware control): a screen still coming up, the motherboard reading a
/// firmware leaves empty, the charge threshold's driver calls, and a lighting error that repeats 30 times a second.
/// </summary>
public class Round30AHardwareTests
{
    // ---- A screen still coming up (the resolution card failed on it a minute after start-up) ----

    [Theory]
    [InlineData(1920, 1080, 144, true)]
    [InlineData(1920, 1080, 60, true)]
    [InlineData(0, 0, 0, false)]          // what the LOQ's log showed just after start-up
    [InlineData(1920, 1080, 0, false)]
    [InlineData(0, 1080, 144, false)]
    [InlineData(1920, 0, 144, false)]
    public void OnlyARealMode_CountsAsReady(int width, int height, int frequency, bool ready)
    {
        Assert.Equal(ready, DisplayExtensions.IsReadyMode(width, height, frequency));
    }

    // ---- Motherboard temperature (the LOQ 15IRH8's firmware answers 0) ----

    [Theory]
    [InlineData(0, -1)]
    [InlineData(-5, -1)]
    [InlineData(1, 1)]
    [InlineData(38, 38)]
    public void AMotherboardReadingOfZero_IsNoReading(int raw, int shown)
    {
        Assert.Equal(shown, SensorsController.MotherboardReading(raw));
    }

    // ---- Charge threshold driver calls ----

    private static uint For(int battery, int value) => ((uint)battery << 8) | (uint)value;

    [Fact]
    public void TurningItOn_TellsEachBattery_StopThenStartThenMode()
    {
        var requests = ChargeThresholdFeature.DriverRequests(new ChargeThreshold(true, 40, 80), [1, 2]);

        Assert.Equal(
        [
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_STOP, For(1, 80)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_START, For(1, 40)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_MODE, For(1, 1)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_STOP, For(2, 80)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_START, For(2, 40)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_MODE, For(2, 1)),
        ], requests);
    }

    [Fact]
    public void TurningItOff_TellsEachBattery_TheModeIncluded()
    {
        var requests = ChargeThresholdFeature.DriverRequests(new ChargeThreshold(false, 40, 80), [1, 2]);

        Assert.Equal(
        [
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_STOP, For(1, 0)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_START, For(1, 0)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_MODE, For(1, 0)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_STOP, For(2, 0)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_START, For(2, 0)),
            (Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_MODE, For(2, 0)),
        ], requests);
        Assert.All(requests.Where(r => r.Code == Drivers.IOCTL_IBMPMDRV_CHARGE_THRESHOLD_MODE), r => Assert.NotEqual(0u, r.Value >> 8));
    }

    // ---- A repeating error in a loop that runs 30 times a second ----

    [Fact]
    public void ARepeatingError_IsLoggedOnce_AgainWhenItChanges_OrAfterAGoodRound()
    {
        var filter = new RepeatedErrorFilter();

        Assert.True(filter.ShouldLog("device gone"));
        Assert.False(filter.ShouldLog("device gone"));
        Assert.False(filter.ShouldLog("device gone"));
        Assert.True(filter.ShouldLog("access denied"));    // a different error
        Assert.False(filter.ShouldLog("access denied"));

        filter.Reset();                                     // a round without an error
        Assert.True(filter.ShouldLog("access denied"));
    }
}
