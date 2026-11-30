using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Extensions;
using LenovoLegionToolkit.WPF.Utils.Skins;

namespace LenovoLegionToolkit.WPF.Pages;

/// <summary>
/// What the Games, Performance and Display pages show (Round F1): the Dashboard's cards for that area at full width,
/// then the settings that used to be in Settings. Nothing here is new; the same cards and settings are only given a
/// page of their own.
/// </summary>
public static class HubPageContent
{
    public static readonly DashboardItem[] Games =
    [
        DashboardItem.GameDetection,
        DashboardItem.GameSafeMode,
        DashboardItem.GameProfiles,
        DashboardItem.BackgroundServices,
        DashboardItem.GameSessions,
    ];

    public static readonly DashboardItem[] Performance =
    [
        DashboardItem.ItsMode,
        DashboardItem.HybridMode,
        DashboardItem.DiscreteGpu,
        DashboardItem.OverclockDiscreteGpu,
    ];

    public static readonly DashboardItem[] Display =
    [
        DashboardItem.Resolution,
        DashboardItem.RefreshRate,
        DashboardItem.DpiScale,
        DashboardItem.Hdr,
        DashboardItem.AutoColorManagement,
        DashboardItem.OverDrive,
        DashboardItem.TurnOffMonitors,
    ];

    /// <summary>A section title, styled like the Dashboard's group titles.</summary>
    internal static TextBlock Title(string text)
    {
        var title = new TextBlock { Text = text, Focusable = true, FontSize = 24, FontWeight = FontWeights.Medium, Margin = new(0, 16, 0, 24) };
        System.Windows.Automation.AutomationProperties.SetName(title, text);
        title.SetResourceReference(UIElement.EffectProperty, SkinKeys.TextGlowEffect);
        return title;
    }

    /// <summary>Adds the cards for <paramref name="items"/> to <paramref name="panel"/>; a card that can't be built is left out.</summary>
    internal static async Task AddCardsAsync(Panel panel, DashboardItem[] items)
    {
        var controls = await Task.WhenAll(items.Select(async item =>
        {
            try
            {
                return (await item.GetControlAsync()).ToArray();
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Card couldn't be built and is left out. [item={item}]", ex);
                return [];
            }
        }));

        foreach (var control in controls.SelectMany(c => c))
            panel.Children.Add(control);
    }
}
