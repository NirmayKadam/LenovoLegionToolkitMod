using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// Round F3 (windows into pages): Custom mode, fan curves, power mode profiles, GPU overclock and the discrete GPU are
/// views shown in the Performance page, the on-screen display settings in the Games page; their windows only host the
/// same views for the places that open them as dialogs. The views need the app's services (the firmware), so these checks
/// read the real sources; how they behave is on the laptop checklist.
/// </summary>
public class F3ViewsTests
{
    private static string Wpf => Path.Combine(HelpContentTests.FindRepositoryRoot(), "LenovoLegionToolkit.WPF");

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([Wpf, .. path]));

    [Theory]
    [InlineData("Dashboard", "FanCurvesWindow", "FanCurvesView")]
    [InlineData("Dashboard", "PowerModeProfilesWindow", "PowerModeProfilesView")]
    [InlineData("Dashboard", "GodModeSettingsWindow", "CustomModeView")]
    [InlineData("Dashboard", "OverclockDiscreteGPUSettingsWindow", "GpuOverclockView")]
    [InlineData("Dashboard", "DiscreteGPUManagementWindow", "DiscreteGPUView")]
    [InlineData("Osd", "OsdSettingsWindow", "OsdSettingsView")]
    public void TheWindow_OnlyHostsTheView(string folder, string window, string view)
    {
        var xaml = Read("Windows", folder, window + ".xaml");
        var code = Read("Windows", folder, window + ".xaml.cs");

        Assert.Contains($"<views:{view} x:Name=\"_view\"", xaml);
        Assert.Contains("_view.CloseRequested += (_, _) => Close();", code);
        Assert.DoesNotContain("IoCContainer", code);   // no logic of its own: it's all in the view
        Assert.True(code.Split('\n').Length < 45, $"{window} has grown logic again.");
    }

    [Theory]
    [InlineData("PerformancePage", "CustomModeView")]
    [InlineData("PerformancePage", "FanCurvesView")]
    [InlineData("PerformancePage", "PowerModeProfilesView")]
    [InlineData("PerformancePage", "GpuOverclockView")]
    [InlineData("PerformancePage", "DiscreteGPUView")]
    [InlineData("GamesPage", "OsdSettingsView")]
    public void ThePage_ShowsTheView_WithoutItsCloseButton_AndPassesTheWheelOn(string page, string view)
    {
        var source = Read("Pages", page + ".xaml.cs");

        Assert.Matches(new Regex($@"{view} _\w+ = HostedSection\.PassingWheelToPage\(new {view} {{ ShowCloseButton = false }}\);"), source);
    }

    [Theory]
    [InlineData("CustomModeView", "_saveAndCloseButton")]
    [InlineData("GpuOverclockView", "_applyAndCloseButton")]
    [InlineData("FanCurvesView", "_closeButton")]
    [InlineData("OsdSettingsView", "_closeButton")]
    public void InAPage_TheCloseKindOfButtonIsHidden(string view, string button)
    {
        Assert.Contains($"x:Name=\"{button}\"", Read("Controls", "Views", view + ".xaml"));
        Assert.Matches(new Regex($@"{button}\.Visibility = value \? Visibility\.Visible : Visibility\.Collapsed"), Read("Controls", "Views", view + ".xaml.cs"));
    }

    [Fact]
    public void ThePowerSettings_NoLongerOpenTheseWindows()
    {
        var settings = Read("Controls", "Settings", "SettingsPowerControl.xaml.cs") + Read("Controls", "Settings", "SettingsPowerControl.xaml");

        Assert.DoesNotContain("FanCurvesWindow {", settings);
        Assert.DoesNotContain("PowerModeProfilesWindow {", settings);
        Assert.DoesNotContain("FanCurvesButton_Click", settings);
        Assert.DoesNotContain("OsdSettingsButton_Click", Read("Pages", "GamesPage.xaml.cs"));
    }

    [Fact]
    public void LeavingTheFanCurvesView_PutsBackACurveOnlyTriedWithApplyNow()
    {
        // What the window did when it closed now happens when the view is left (page changed or window closed).
        var view = Read("Controls", "Views", "FanCurvesView.xaml.cs");
        var whileLoaded = view[view.IndexOf("this.WhileLoaded(", global::System.StringComparison.Ordinal)..];
        whileLoaded = whileLoaded[..whileLoaded.IndexOf("});", global::System.StringComparison.Ordinal)];

        Assert.Contains("_controller.Applied -= Controller_Applied;", whileLoaded);
        Assert.Contains("PutSavedCurveBackAsync(previewed)", whileLoaded);
    }

    [Fact]
    public void TheDiscreteGpuView_HoldsTheGpuCheckOnlyWhileShown()
    {
        // 30 Nov: held while on screen, not while loaded (a hidden window keeps its views loaded, so the GPU check ran in
        // the tray). The event is still held while loaded.
        var view = Read("Controls", "Views", "DiscreteGPUView.xaml.cs");
        var sync = view[view.IndexOf("private void SyncGpuCheck()", global::System.StringComparison.Ordinal)..];
        sync = sync[..sync.IndexOf("private void ShownOnScreen()", global::System.StringComparison.Ordinal)];

        Assert.Contains("this.WhileLoaded(() => _gpuController.Refreshed += GpuController_Refreshed, () => _gpuController.Refreshed -= GpuController_Refreshed);", view);
        Assert.Contains("OnScreen.Track(this, SyncGpuCheck);", view);
        Assert.Contains("OnScreen.Is(this)", sync);
        Assert.Contains("_gpuController.Release(this);", sync);
        Assert.DoesNotContain("OnClosed", view);
    }

    [Fact]
    public void EachView_SaysWhenItChangedSomething_SoTheOtherIsReadAgain()
    {
        var page = Read("Pages", "PerformancePage.xaml.cs");

        Assert.Contains("_fanCurves.Changed += async (_, _) => await ReloadQuietlyAsync(_profiles.ReloadAsync);", page);
        Assert.Contains("_profiles.Changed += async (_, _) => await ReloadQuietlyAsync(_fanCurves.ReloadAsync);", page);
        Assert.Contains("Changed?.Invoke(this, EventArgs.Empty);", Read("Controls", "Views", "FanCurvesView.xaml.cs"));
        Assert.True(Regex.Matches(Read("Controls", "Views", "PowerModeProfilesView.xaml.cs"), @"Changed\?\.Invoke\(this, EventArgs\.Empty\);").Count >= 3);
    }

    // ---- The mouse wheel in a page ----

    [Theory]
    [InlineData(120, 0, 0, true)]        // nothing to scroll in the list: the page scrolls
    [InlineData(-120, 0, 0, true)]
    [InlineData(120, 0, 300, true)]      // at the list's top, turning up
    [InlineData(-120, 300, 300, true)]   // at its bottom, turning down
    [InlineData(-120, 0, 300, false)]    // the list can still scroll down: it does
    [InlineData(120, 150, 300, false)]
    public void TheWheel_GoesToThePage_OnlyWhenTheListCantScrollThatWay(int delta, double offset, double scrollable, bool toPage) =>
        Assert.Equal(toPage, HostedSection.ShouldPassToPage(delta, offset, scrollable));
}
