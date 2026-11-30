using System;
using System.Windows;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Controls.Settings;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Pages;

/// <summary>Resolution, refresh rate, scaling, HDR and colour, and the display settings that were in Settings → Display.</summary>
public partial class DisplayPage
{
    private readonly SettingsDisplayControl _displaySettings = HostedSection.WithoutOwnScrolling(new SettingsDisplayControl());

    public DisplayPage()
    {
        InitializeComponent();
        IsVisibleChanged += DisplayPage_IsVisibleChanged;
    }

    private async void DisplayPage_Initialized(object? sender, EventArgs e)
    {
        try
        {
            _cards.Children.Add(HubPageContent.Title(Resource.DashboardPage_Display_Title));
            await HubPageContent.AddCardsAsync(_cards, HubPageContent.Display);

            _settings.Children.Add(HubPageContent.Title(Resource.DisplayPage_DisplaySettings));
            _settings.Children.Add(_displaySettings);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Building the Display page failed.", ex);
        }
    }

    private async void DisplayPage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            return;

        try
        {
            await _displaySettings.RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Refreshing the display settings failed.", ex);
        }
    }
}
