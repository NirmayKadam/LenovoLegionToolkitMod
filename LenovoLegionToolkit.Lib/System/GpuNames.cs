using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.System.Management;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.System;

/// <summary>
/// The discrete GPU's name for the sensor card. The hardware monitor doesn't list a dGPU that is asleep, so the card
/// said "Unknown" whenever the NVIDIA GPU was off; it now keeps the last name it saw, and before the first wake uses
/// the name Windows lists for the display adapter (which doesn't wake the GPU).
/// </summary>
public static class GpuNames
{
    /// <summary>
    /// The name to show: the one read now, else the last one seen, else (for the discrete GPU only) Windows' name.
    /// Null when there is none.
    /// </summary>
    public static string? Choose(string? current, string? lastKnown, string? fromWindows, bool integratedSelected)
    {
        if (!string.IsNullOrWhiteSpace(current))
            return current;
        if (!string.IsNullOrWhiteSpace(lastKnown))
            return lastKnown;
        return integratedSelected || string.IsNullOrWhiteSpace(fromWindows) ? null : fromWindows;
    }

    /// <summary>The NVIDIA (or else AMD Radeon RX) adapter among <paramref name="names"/>, or null.</summary>
    internal static string? PickDiscrete(IEnumerable<string?> names)
    {
        var list = names.Where(n => !string.IsNullOrWhiteSpace(n)).Select(n => n!.Trim()).ToList();
        return list.FirstOrDefault(n => n.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
               ?? list.FirstOrDefault(n => n.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The discrete GPU's name as Windows lists it (Win32_VideoController), or null. Never throws.</summary>
    public static async Task<string?> ReadDiscreteFromWindowsAsync()
    {
        try
        {
            var names = await WMI.QueryAsync("root\\CIMV2", "SELECT Name FROM Win32_VideoController", mo => mo["Name"]?.ToString()).ConfigureAwait(false);
            return PickDiscrete(names);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't read the display adapters' names.", ex);
            return null;
        }
    }
}
