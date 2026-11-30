using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.WPF.Controls;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>Round F4: the tray quick panel — what a click does, where the panel goes, and its temperature line.</summary>
public class F4QuickPanelTests
{
    private static string Wpf => Path.Combine(HelpContentTests.FindRepositoryRoot(), "LenovoLegionToolkit.WPF");

    [Theory]
    [InlineData(true, false, TrayClickAction.ToggleQuickPanel)]
    [InlineData(true, true, TrayClickAction.OpenIndra)]     // a double click always opens Indra
    [InlineData(false, false, TrayClickAction.OpenIndra)]   // turned off: a click opens Indra as before
    [InlineData(false, true, TrayClickAction.OpenIndra)]
    public void ATrayClick_DoesWhatTheSettingSays(bool setting, bool doubleClick, TrayClickAction action) =>
        Assert.Equal(action, QuickPanel.OnClick(setting, doubleClick));

    [Fact]
    public void TheQuickPanel_IsOnByDefault() =>
        Assert.True(new ApplicationSettings.ApplicationSettingsStore().TrayClickOpensQuickPanel);

    private static readonly Rect Screen = new(0, 0, 1920, 1080);
    private static readonly Size Panel = new(400, 500);

    [Fact]
    public void ThePanel_GoesInTheCornerNextToTheTaskbar()
    {
        Assert.Equal(new Point(1920 - 400 - 12, 1032 - 500 - 12), QuickPanel.Place(new Rect(0, 0, 1920, 1032), Screen, Panel));   // taskbar at the bottom
        Assert.Equal(new Point(1920 - 400 - 12, 48 + 12), QuickPanel.Place(new Rect(0, 48, 1920, 1032), Screen, Panel));          // at the top
        Assert.Equal(new Point(60 + 12, 1080 - 500 - 12), QuickPanel.Place(new Rect(60, 0, 1860, 1080), Screen, Panel));          // on the left
        Assert.Equal(new Point(1860 - 400 - 12, 1080 - 500 - 12), QuickPanel.Place(new Rect(0, 0, 1860, 1080), Screen, Panel));   // on the right
    }

    [Fact]
    public void ThePanel_NeverGoesOutsideTheWorkArea()
    {
        var place = QuickPanel.Place(new Rect(0, 0, 300, 400), new Rect(0, 0, 300, 400), Panel);   // a work area smaller than the panel

        Assert.Equal(new Point(0, 0), place);
    }

    [Fact]
    public void Temperatures_SayWhenTheGpuSleeps()
    {
        Assert.Equal("CPU 62 °C · GPU 55 °C", QuickPanel.Temperatures(62, 55, c => $"{c} °C", "GPU asleep"));
        Assert.Equal("CPU 62 °C · GPU asleep", QuickPanel.Temperatures(62, -1, c => $"{c} °C", "GPU asleep"));
        Assert.Equal("CPU – · GPU asleep", QuickPanel.Temperatures(-1, 0, c => $"{c} °C", "GPU asleep"));
    }

    [Fact]
    public void TheTrayIcon_RoutesClicksThroughTheRule_AndThePanelCountsAsShown()
    {
        var tray = File.ReadAllText(Path.Combine(Wpf, "Utils", "TrayHelper.cs"));
        var icon = File.ReadAllText(Path.Combine(Wpf, "Utils", "NotifyIcon.cs"));
        var efficiency = File.ReadAllText(Path.Combine(Wpf, "Utils", "EfficiencyMode.cs"));
        var panel = File.ReadAllText(Path.Combine(Wpf, "Windows", "Utils", "QuickPanelWindow.xaml.cs"));

        Assert.Contains("QuickPanel.OnClick(", tray);
        Assert.Contains("notifyIcon.OnDoubleClick += (_, _) => HandleClick(doubleClick: true);", tray);
        Assert.Contains("case WM_LBUTTONDBLCLK:", icon);
        Assert.Contains("QuickPanelWindow.IsOpen", efficiency);
        Assert.Contains("_timer.Stop();", panel);   // temperatures are read only while it's open
    }

    [Fact]
    public void ThePanel_IsPlacedAgainWhenItsSizeChanges_AndItsCardsShowTitlesOnly()
    {
        // Cards hide themselves after they're added; the panel then shrank, kept its top edge and sat near the top of
        // the screen (seen on the laptop, 30 Nov).
        var panel = File.ReadAllText(Path.Combine(Wpf, "Windows", "Utils", "QuickPanelWindow.xaml.cs"));

        Assert.Contains("SizeChanged += (_, _) => PlaceNearTray();", panel);
        Assert.Contains("QuickPanel.MakeHeadersCompact(_cards);", panel);
    }

    [Fact]
    public void ACompactHeader_MovesItsDescriptionToATooltip() => StaRunner.Run(() =>
    {
        var header = new CardHeaderControl();
        header.BeginInit();
        header.EndInit();
        header.Title = "GPU Working Mode";
        header.Subtitle = "Select GPU operating mode based on your computer's usage and power conditions.";
        Assert.Null(header.ToolTip);

        header.Compact = true;
        Assert.Equal(header.Subtitle, header.ToolTip);

        header.Compact = false;
        Assert.Null(header.ToolTip);
    });

    [Fact]
    public void EveryPowerModeName_FitsItsButton_AtThePanelsWidth() => StaRunner.Run(() =>
    {
        // 30 Nov: "Performance" was cut to "Performa" in the 520 px panel: the buttons share the width equally (about
        // 84 px each there) and the name needs about 108. The control's own button style is used, as in the app.
        var xaml = File.ReadAllText(Path.Combine(Wpf, "Controls", "Dashboard", "PowerModeSelectorControl.xaml"));
        var start = xaml.IndexOf("<Style x:Key=\"SegmentStyle\"", global::System.StringComparison.Ordinal);
        var end = xaml.IndexOf("</Style>", start, global::System.StringComparison.Ordinal) + "</Style>".Length;
        var dictionary = (ResourceDictionary)global::System.Windows.Markup.XamlReader.Parse(
            "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\">"
            + xaml[start..end] + "</ResourceDictionary>");
        var style = (Style)dictionary["SegmentStyle"];

        var buttons = new[] { "Quiet", "Balance", "Performance", "Extreme", "Custom" }
            .Select(name => new RadioButton { Content = name, Style = style }).ToList();
        var row = new global::System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Width = 420 };
        foreach (var button in buttons)
            row.Children.Add(button);

        row.Measure(new Size(420, 60));
        row.Arrange(new Rect(0, 0, 420, 60));
        row.UpdateLayout();

        foreach (var button in buttons)
        {
            var presenter = FindChild<ContentPresenter>(button)!;
            // The name's own size (DesiredSize): a clipped name is arranged at the cut width, so its RenderSize looked fine.
            var bounds = presenter.TransformToAncestor(button).TransformBounds(new Rect(presenter.DesiredSize));
            // Inside the segment's padding: the app cuts the name off at that edge ("Performa").
            var root = (Border)button.Template.FindName("Root", button);
            var outer = root.TransformToAncestor(button).TransformBounds(new Rect(root.RenderSize));
            var inner = new Rect(outer.Left + root.Padding.Left, outer.Top, outer.Width - root.Padding.Left - root.Padding.Right, outer.Height);
            Assert.True(bounds.Left >= inner.Left - 0.5 && bounds.Right <= inner.Right + 0.5,
                $"{button.Content}: drawn from {bounds.Left:0.#} to {bounds.Right:0.#}, room from {inner.Left:0.#} to {inner.Right:0.#}");
        }
    });

    private static T? FindChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < global::System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = global::System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
                return found;
            if (FindChild<T>(child) is { } deeper)
                return deeper;
        }

        return null;
    }

    [Fact]
    public void EveryCardHeaderInThePanel_IsMadeCompact() => StaRunner.Run(() =>
    {
        var first = new CardHeaderControl();
        var second = new CardHeaderControl();
        var root = new StackPanel { Children = { new Border { Child = first }, new Border { Child = new Border { Child = second } } } };

        Assert.Equal(2, QuickPanel.MakeHeadersCompact(root));
        Assert.True(first.Compact);
        Assert.True(second.Compact);
    });
}
