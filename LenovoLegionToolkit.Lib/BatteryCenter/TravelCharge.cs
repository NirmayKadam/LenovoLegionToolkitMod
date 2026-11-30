using System;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.BatteryCenter;

/// <summary>What starting travel charge would do.</summary>
public enum TravelChargeStart
{
    /// <summary>Conservation mode is turned off until the battery is full.</summary>
    Started,

    /// <summary>The battery already charges to full (Normal or Rapid charge): nothing to do.</summary>
    AlreadyCharges,

    /// <summary>This laptop has no battery modes Indra can switch.</summary>
    NotSupported
}

/// <summary>
/// Travel charge (Round F6): charge to 100% once, then the charge limit comes back by itself. While the battery is kept in
/// conservation mode (it stops charging well below full to last longer), starting travel charge switches to Normal; when
/// the battery reaches 100% (or travel charge is cancelled), conservation mode is set again. The mode to go back to is
/// saved first, so it is put back after a restart too. It uses the same battery mode switch as the Battery page.
/// </summary>
public sealed class TravelChargeController(BatteryFeature battery, ApplicationSettings settings)
{
    /// <summary>Whether travel charge is on (until the battery is full).</summary>
    public bool IsActive => settings.Store.TravelChargeRestoreTo is not null;

    /// <summary>When to put the mode back: the battery is full.</summary>
    public static bool ShouldRestore(BatteryState? restoreTo, int batteryPercent) => restoreTo is not null && batteryPercent >= 100;

    /// <summary>What starting does for the mode the battery is in now.</summary>
    public static TravelChargeStart Decide(bool supported, BatteryState current) => !supported
        ? TravelChargeStart.NotSupported
        : current == BatteryState.Conservation ? TravelChargeStart.Started : TravelChargeStart.AlreadyCharges;

    public async Task<TravelChargeStart> StartAsync()
    {
        var supported = await battery.IsSupportedAsync().ConfigureAwait(false);
        var current = supported ? await battery.GetStateAsync().ConfigureAwait(false) : BatteryState.Normal;
        var decision = Decide(supported, current);
        if (decision != TravelChargeStart.Started)
            return decision;

        // Saved before the change, so a crash or restart still puts conservation mode back.
        settings.Store.TravelChargeRestoreTo = current;
        settings.SynchronizeStore();
        await battery.SetStateAsync(BatteryState.Normal).ConfigureAwait(false);
        Log.Instance.Trace($"Travel charge: conservation mode off until the battery is full.");
        return decision;
    }

    /// <summary>Puts the saved mode back now (cancelled, or the battery is full). Does nothing when travel charge is off.</summary>
    public async Task RestoreAsync(string why)
    {
        if (settings.Store.TravelChargeRestoreTo is not { } restoreTo)
            return;

        try
        {
            await battery.SetStateAsync(restoreTo).ConfigureAwait(false);
            Log.Instance.Trace($"Travel charge: {restoreTo} set again ({why}).");
        }
        finally
        {
            // Cleared even when the switch failed: the user sees the battery mode on the Battery page and can set it there.
            settings.Store.TravelChargeRestoreTo = null;
            settings.SynchronizeStore();
        }
    }

    /// <summary>Called every minute with the battery level: puts the mode back once the battery is full.</summary>
    public async Task CheckAsync(int batteryPercent)
    {
        if (ShouldRestore(settings.Store.TravelChargeRestoreTo, batteryPercent))
            await RestoreAsync("battery full").ConfigureAwait(false);
    }
}
