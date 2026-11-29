using System.Threading;
using System.Threading.Tasks;
using Windows.Win32;
using LenovoLegionToolkit.Lib.System.Management;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.System;

public static class Power
{
    public static async Task<PowerAdapterStatus> IsPowerAdapterConnectedAsync()
    {
        if (!PInvoke.GetSystemPowerStatus(out var sps))
            return PowerAdapterStatus.Connected;

        var adapterConnected = sps.ACLineStatus == 1;
        var acFitForOc = await IsAcFitForOc().ConfigureAwait(false) ?? true;
        var chargingNormally = await IsChargingNormally().ConfigureAwait(false) ?? true;

        return (adapterConnected, acFitForOc && chargingNormally) switch
        {
            (true, false) => PowerAdapterStatus.ConnectedLowWattage,
            (true, _) => PowerAdapterStatus.Connected,
            (false, _) => PowerAdapterStatus.Disconnected,
        };
    }

    public static bool IsBatterySaverEnabled()
    {
        if (!PInvoke.GetSystemPowerStatus(out var sps))
            return false;

        return sps.SystemStatusFlag == 1;
    }

    public static async Task RestartAsync()
    {
        Log.Instance.Trace($"Restarting...");

        await CMD.RunAsync("shutdown", "/r /t 0").ConfigureAwait(false);
    }

    // The last value each check saw (int.MinValue = not read yet). Both are read on every power mode change, AI mode
    // refresh and power event; logging every read wrote the same "Mode = 1" lines over and over.
    private static int _lastAcFitForOc = int.MinValue;
    private static int _lastChargeMode = int.MinValue;

    /// <summary>Stores <paramref name="value"/> in <paramref name="last"/>; true when it differs from what was there.</summary>
    internal static bool Changed(ref int last, int value) => Interlocked.Exchange(ref last, value) != value;

    private static async Task<bool?> IsAcFitForOc()
    {
        try
        {
            var result = await WMI.LenovoGameZoneData.IsACFitForOCAsync().ConfigureAwait(false);

            if (Changed(ref _lastAcFitForOc, result))
                Log.Instance.Trace($"Power adapter fit for overclocking: {result}");

            return result == 1;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<bool?> IsChargingNormally()
    {
        try
        {
            var result = await WMI.LenovoGameZoneData.GetPowerChargeModeAsync().ConfigureAwait(false);

            if (Changed(ref _lastChargeMode, result))
                Log.Instance.Trace($"Power charge mode: {result}");

            return result == 1;
        }
        catch
        {
            return null;
        }
    }
}
