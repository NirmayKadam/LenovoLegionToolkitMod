using System;
using System.Threading.Tasks;
using System.Windows;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Controls.Settings;
using LenovoLegionToolkit.WPF.Controls.Views;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;

namespace LenovoLegionToolkit.WPF.Pages;

/// <summary>
/// Power modes, Custom mode, fan curves, power mode profiles, GPU overclock and the discrete GPU (all shown in the page
/// since Round F3, no longer only in their own windows), and the remaining power settings from the old Settings → Power.
/// </summary>
public partial class PerformancePage
{
    private readonly SettingsPowerControl _powerSettings = HostedSection.WithoutOwnScrolling(new SettingsPowerControl());
    private readonly CustomModeView _customMode = HostedSection.PassingWheelToPage(new CustomModeView { ShowCloseButton = false });
    private readonly FanCurvesView _fanCurves = HostedSection.PassingWheelToPage(new FanCurvesView { ShowCloseButton = false });
    private readonly PowerModeProfilesView _profiles = HostedSection.PassingWheelToPage(new PowerModeProfilesView { ShowCloseButton = false });
    private readonly GpuOverclockView _gpuOverclock = HostedSection.PassingWheelToPage(new GpuOverclockView { ShowCloseButton = false });
    private readonly DiscreteGPUView _discreteGpu = HostedSection.PassingWheelToPage(new DiscreteGPUView { ShowCloseButton = false });
    private readonly HistoryView _history = new();
    private readonly ModeCompareView _modeCompare = new();

    public PerformancePage()
    {
        InitializeComponent();
        IsVisibleChanged += PerformancePage_IsVisibleChanged;

        // Both show the fan curves: a change in one is shown in the other.
        _fanCurves.Changed += async (_, _) => await ReloadQuietlyAsync(_profiles.ReloadAsync);
        _profiles.Changed += async (_, _) => await ReloadQuietlyAsync(_fanCurves.ReloadAsync);
    }

    private static async Task ReloadQuietlyAsync(Func<Task> reload)
    {
        try
        {
            await reload();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Performance page: reloading a section failed.", ex);
        }
    }

    private async void PerformancePage_Initialized(object? sender, EventArgs e)
    {
        try
        {
            _cards.Children.Add(HubPageContent.Title(Resource.DashboardPage_Graphics_Title));
            await HubPageContent.AddCardsAsync(_cards, HubPageContent.Performance);

            AddSection(Resource.History_Title, _history);
            AddSection(Resource.ModeCompare_Title, _modeCompare);
            AddSection(Resource.GodModeSettingsWindow_Title, _customMode);
            AddSection(Resource.FanCurvesWindow_Title, _fanCurves);
            AddSection(Resource.PowerModeProfiles_Title, _profiles);
            AddSection(Resource.OverclockDiscreteGPUSettingsWindow_Title, _gpuOverclock);
            AddSection(Resource.DiscreteGPUControl_ManagementWindowTitle, _discreteGpu);
            AddSection(Resource.PerformancePage_PowerSettings, _powerSettings);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Building the Performance page failed.", ex);
        }
    }

    private void AddSection(string title, UIElement content)
    {
        _settings.Children.Add(HubPageContent.Title(title));
        _settings.Children.Add(content);
    }

    private async void PerformancePage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            return;

        try
        {
            await _powerSettings.RefreshAsync();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Refreshing the power settings failed.", ex);
        }
    }
}
