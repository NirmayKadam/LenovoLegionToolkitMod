using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using LenovoLegionToolkit.WPF;
using LenovoLegionToolkit.WPF.Pages;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// Round F1 (page layout, step 1): Games, Performance and Display pages, a slimmer Settings, and the search box. Reads
/// the real sources where the layout is defined.
/// </summary>
public class F1LayoutTests
{
    private static string Wpf => Path.Combine(HelpContentTests.FindRepositoryRoot(), "LenovoLegionToolkit.WPF");

    private static List<string> PageTags() =>
        Regex.Matches(File.ReadAllText(Path.Combine(Wpf, "Windows", "MainWindow.xaml")), "PageTag=\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();

    private static HashSet<string> SettingsKeys() =>
        Regex.Matches(File.ReadAllText(Path.Combine(Wpf, "Pages", "SettingsPage.xaml.cs")), "Key = \"([^\"]+)\"").Select(m => m.Groups[1].Value).ToHashSet();

    // ---- Pages ----

    [Fact]
    public void TheNewPages_AreInTheMenu_EachOnce()
    {
        var tags = PageTags();

        Assert.Equal(tags.Count, tags.Distinct().Count());
        Assert.Contains("games", tags);
        Assert.Contains("performance", tags);
        Assert.Contains("display", tags);
        Assert.True(tags.IndexOf("health") < tags.IndexOf("games"), "Health stays right after the Dashboard.");
    }

    [Fact]
    public void SettingsKeepsOnlyTheAppsOwnSettings()
    {
        var keys = SettingsKeys();

        Assert.DoesNotContain("Power", keys);
        Assert.DoesNotContain("Display", keys);
        Assert.Equal(["AppBehavior", "Appearance", "Integrations", "SmartKeys", "SoftwareControl", "Updates"], keys.Order());
    }

    [Fact]
    public void TheMovedSettings_AreShownOnTheirNewPages()
    {
        Assert.Contains("new SettingsPowerControl()", File.ReadAllText(Path.Combine(Wpf, "Pages", "PerformancePage.xaml.cs")));
        Assert.Contains("new SettingsDisplayControl()", File.ReadAllText(Path.Combine(Wpf, "Pages", "DisplayPage.xaml.cs")));
    }

    [Fact]
    public void ThePagesShowTheDashboardsCards_ForTheirArea()
    {
        var dashboard = DashboardGroup.GetDefaultGroups(supportsItsMode: true, supportsChargeThreshold: true).SelectMany(g => g.Items).ToHashSet();

        // Only cards the Dashboard already has (each with its help text and tests), and none twice.
        var all = HubPageContent.Games.Concat(HubPageContent.Performance).Concat(HubPageContent.Display).ToList();
        Assert.All(all, item => Assert.Contains(item, dashboard));
        Assert.Equal(all.Count, all.Distinct().Count());

        Assert.Contains(DashboardItem.GameProfiles, HubPageContent.Games);
        Assert.Contains(DashboardItem.OverclockDiscreteGpu, HubPageContent.Performance);
        Assert.Contains(DashboardItem.RefreshRate, HubPageContent.Display);
    }

    [Fact]
    public void ASettingsSection_ShownInAPage_ScrollsWithThePage()
    {
        StaRunner.Run(() =>
        {
            var content = new StackPanel();
            var section = new UserControl { Content = new ScrollViewer { Content = content } };

            HostedSection.WithoutOwnScrolling(section);

            Assert.Same(content, section.Content);

            var plain = new UserControl { Content = new StackPanel() };
            Assert.IsType<StackPanel>(HostedSection.WithoutOwnScrolling(plain).Content);
        });
    }

    // ---- Search ----

    [Fact]
    public void EveryPageAndSettingsSection_CanBeFound()
    {
        var tags = PageTags();
        var keys = SettingsKeys();

        Assert.All(tags, tag => Assert.Contains(SearchIndex.All, e => e.PageTag == tag && e.SettingsTab is null));
        Assert.All(keys, key => Assert.Contains(SearchIndex.All, e => e.SettingsTab == key));
        Assert.All(keys, key => Assert.False(string.IsNullOrWhiteSpace(SearchIndex.SettingsSectionTitle(key))));
        Assert.Null(SearchIndex.SettingsSectionTitle("Power"));   // moved to the Performance page
    }

    [Fact]
    public void EverySearchResult_LeadsSomewhereThatExists()
    {
        var tags = PageTags();
        var keys = SettingsKeys();

        Assert.All(SearchIndex.All, e =>
        {
            Assert.Contains(e.PageTag, tags);
            if (e.SettingsTab is not null)
            {
                Assert.Equal("settings", e.PageTag);
                Assert.Contains(e.SettingsTab, keys);
            }
        });
    }

    [Theory]
    [InlineData("fan", "performance", "Fan")]
    [InlineData("refresh", "display", "Refresh")]
    [InlineData("charge", "battery", null)]
    [InlineData("osd", "games", null)]
    [InlineData("power plan", "performance", "Windows")]
    [InlineData("vantage", "settings", null)]
    [InlineData("PÉRFORMANCE", "performance", null)]
    public void TheBestMatch_ComesFirst(string query, string pageTag, string? titleStart)
    {
        var first = SearchIndex.Find(query, _ => true).First();

        Assert.Equal(pageTag, first.PageTag);
        if (titleStart is not null)
            Assert.StartsWith(titleStart, first.Title);
    }

    [Fact]
    public void SearchFindsNothing_ForNonsense_AndOnlyPagesThisLaptopHas()
    {
        Assert.Empty(SearchIndex.Find("zzzq", _ => true));
        Assert.Empty(SearchIndex.Find("   ", _ => true));

        // A laptop without a keyboard page (removed at start) gets no keyboard results.
        static bool IsKeyboard(SearchEntry e) => e.PageTag is "keyboardBacklight" or "lampArrayKeyboardBacklight";
        Assert.Contains(SearchIndex.Find("rgb", _ => true), IsKeyboard);
        Assert.DoesNotContain(SearchIndex.Find("rgb", e => !IsKeyboard(e)), IsKeyboard);
    }

    [Fact]
    public void AWordOfTheTitle_CountsMoreThanAPartOfOne_OrAnExtraWord()
    {
        var titleWord = new SearchEntry("Quiet fan", "a", null);
        var insideWord = new SearchEntry("Profane", "b", null);
        var extraWord = new SearchEntry("Cooling", "c", null, "fan");

        Assert.True(SearchIndex.Score(titleWord, "fan") > SearchIndex.Score(insideWord, "fan"));
        Assert.True(SearchIndex.Score(titleWord, "fan") > SearchIndex.Score(extraWord, "fan"));
    }

    [Fact]
    public void EveryWordOfTheQuery_MustMatch()
    {
        var entry = new SearchEntry("Fan curves", "performance", null, "cooling");

        Assert.True(SearchIndex.Score(entry, "fan cool") > 0);
        Assert.Equal(0, SearchIndex.Score(entry, "fan battery"));
        Assert.True(SearchIndex.Score(entry, "fan curves") > SearchIndex.Score(entry, "fan"));
    }
}
