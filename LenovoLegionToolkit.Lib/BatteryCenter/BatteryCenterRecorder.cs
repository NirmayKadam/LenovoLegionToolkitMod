using System;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.BatteryCenter;

/// <summary>
/// Once a minute (Round F6): the battery's health once a day, the drain of the current power mode while on battery, and
/// the travel charge check. Reads Windows' battery information (no firmware writes; travel charge's switch is the only
/// write, and only when the user started it). Nothing is sent anywhere.
/// </summary>
public sealed class BatteryCenterRecorder(PowerModeFeature powerMode, TravelChargeController travelCharge)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private readonly RepeatedErrorFilter _errors = new();
    private int _started;

    internal BatteryCenterStore Store { get; set; } = BatteryCenterStore.Default;

    /// <summary>Starts the minute loop once (later calls do nothing). Nothing runs on a laptop without a battery.</summary>
    public void Start()
    {
        if (Interlocked.Exchange(ref _started, 1) != 0 || !Battery.IsBatteryPresent)
            return;

        _ = Task.Run(async () =>
        {
            while (true)
            {
                await RecordOnceAsync().ConfigureAwait(false);
                await Task.Delay(Interval).ConfigureAwait(false);
            }
        });
    }

    internal async Task RecordOnceAsync()
    {
        try
        {
            if (!Battery.TryGetBatteryInformation(out var info))
                return;

            Store.RecordHealth(new BatteryHealthEntry(DateTime.Now.Date, info.DesignCapacity, info.FullChargeCapacity, info.CycleCount));

            if (IsDraining(info.IsCharging, info.DischargeRate, info.BatteryPercentage))
                Store.AddDrain((int)await powerMode.GetStateAsync().ConfigureAwait(false), Math.Abs(info.DischargeRate));

            await travelCharge.CheckAsync(info.BatteryPercentage).ConfigureAwait(false);
            _errors.Reset();
        }
        catch (Exception ex)
        {
            if (_errors.ShouldLog(ex.GetType().Name + ex.Message))
                Log.Instance.Trace($"Battery center: a reading failed.", ex);
        }
    }

    /// <summary>On battery and draining (a full battery on the charger can report small rates; those aren't counted).</summary>
    internal static bool IsDraining(bool isCharging, int dischargeRate, int percent) => !isCharging && dischargeRate != 0 && percent < 100;
}
