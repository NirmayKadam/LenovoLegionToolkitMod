using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.WPF.Resources;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>The words for the gaming pause (30 Nov).</summary>
public static class GamingPauseText
{
    public static string Name(GamingPauseItem item) => item switch
    {
        GamingPauseItem.HWiNFOIntegration => Resource.GamingPause_HWiNFO,
        _ => Resource.GamingPause_History,
    };

    /// <summary>The one-time notice: what was paused, and where to change it.</summary>
    public static string Notice(IReadOnlyList<GamingPauseItem> items) =>
        string.Format(CultureInfo.CurrentCulture, Resource.GamingPause_Notice, string.Join(", ", items.Select(Name)));
}
