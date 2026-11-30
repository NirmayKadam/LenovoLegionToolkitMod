using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.GameSessions;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.WPF.Resources;
using LenovoLegionToolkit.WPF.Utils;
using LenovoLegionToolkit.WPF.Controls.Views;
using LenovoLegionToolkit.WPF.Windows.Settings;

namespace LenovoLegionToolkit.WPF.Pages;

/// <summary>
/// The Game Center (Round F2): every installed game (Steam, Epic, GOG, Xbox / Microsoft Store, Windows' game list, and
/// games Indra has a profile or a session for) with its picture, a quick profile editor, its sessions (trend, the last
/// ones, two side by side), the GPU driver errors during it, and Play; then the game settings cards.
/// </summary>
public partial class GamesPage
{
    /// <summary>A row of the list.</summary>
    public sealed record GameRow(GameCenterGame Game, string Name, string Info);

    /// <summary>A row of the comparison.</summary>
    public sealed record CompareRow(string Measure, string A, string B, string Delta);

    private const double NarrowWidth = 820;

    private readonly GameProfileSettings _profiles = IoCContainer.Resolve<GameProfileSettings>();
    private readonly GameSessionSettings _sessionSettings = IoCContainer.Resolve<GameSessionSettings>();
    private readonly ApplicationSettings _settings = IoCContainer.Resolve<ApplicationSettings>();
    private readonly GameProfileController _profileController = IoCContainer.Resolve<GameProfileController>();
    private readonly PowerModeFeature _powerModeFeature = IoCContainer.Resolve<PowerModeFeature>();
    private readonly OsdSettingsView _osdSettings = HostedSection.PassingWheelToPage(new OsdSettingsView { ShowCloseButton = false });

    private IReadOnlyList<GameCenterGame> _games = [];
    private GameCenterGame? _shown;
    private bool _loading;
    private bool _updatingEditor;

    public GamesPage()
    {
        InitializeComponent();
        IsVisibleChanged += GamesPage_IsVisibleChanged;
    }

    private async void GamesPage_Initialized(object? sender, EventArgs e)
    {
        try
        {
            _centerHeader.Children.Add(HubPageContent.Title(Resource.GameCenter_Title));
            await FillPowerModesAsync();
            _cards.Children.Add(HubPageContent.Title(Resource.DashboardPage_Games_Title));
            await HubPageContent.AddCardsAsync(_cards, HubPageContent.Games);
            _cards.Children.Add(new GamingPauseView());

            _osdSection.Children.Add(HubPageContent.Title(Resource.SettingsPage_Osd_Title));
            _osdSection.Children.Add(_osdSettings);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Building the Games page failed.", ex);
        }
    }

    /// <summary>"Don't change", then the power modes this laptop has.</summary>
    private async Task FillPowerModesAsync()
    {
        _updatingEditor = true;
        try
        {
            _powerMode.Items.Add(new ComboBoxItem { Content = Resource.GameCenter_PowerModeUnchanged, Tag = null });
            PowerModeState[] modes;
            try
            {
                modes = await _powerModeFeature.IsSupportedAsync() ? await _powerModeFeature.GetAllStatesAsync() : [];
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Game Center: couldn't read the power modes.", ex);
                modes = [];
            }

            foreach (var mode in modes)
                _powerMode.Items.Add(new ComboBoxItem { Content = mode.GetDisplayName(), Tag = mode });
        }
        finally
        {
            _updatingEditor = false;
        }
    }

    // Read again each time the page is shown: a game installed or played meanwhile shows up.
    private async void GamesPage_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (IsVisible)
            await LoadAsync();
    }

    private async Task LoadAsync()
    {
        if (_loading)
            return;
        _loading = true;

        try
        {
            var selected = _shown?.Name;
            _games = await GameCenterLibrary.LoadAsync(_profiles, _sessionSettings);
            ShowList(selected);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Loading the Game Center failed.", ex);
            _placeholder.Text = Resource.GameCenter_None;
        }
        finally
        {
            _loading = false;
        }
    }

    private void ShowList(string? keepSelected)
    {
        var now = DateTime.UtcNow;
        var installedOnly = _installedOnly.IsChecked == true;
        var rows = _games.Where(g => GameCenterText.Shown(g, installedOnly) && GameCenterText.Matches(g, _filter.Text))
            .Select(g => new GameRow(g, g.Name, GameCenterText.Info(g, now))).ToList();

        _gameList.ItemsSource = rows;
        _count.Text = string.Format(CultureInfo.CurrentCulture, Resource.GameCenter_Count, rows.Count);
        _gameList.SelectedItem = rows.FirstOrDefault(r => r.Game.Name == keepSelected) ?? rows.FirstOrDefault();

        if (rows.Count == 0)
            ShowDetails(null);
    }

    private void Filter_TextChanged(object sender, TextChangedEventArgs e) => ShowList(_shown?.Name);

    private void Scope_Checked(object sender, RoutedEventArgs e)
    {
        // Raised while the page is still being built (the first button starts checked).
        if (_count is null || _gameList is null)
            return;

        ShowList(_shown?.Name);
    }

    private void GameList_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowDetails((_gameList.SelectedItem as GameRow)?.Game);

    private void ShowDetails(GameCenterGame? game)
    {
        _shown = game;
        _playStatus.Text = string.Empty;

        if (game is null)
        {
            _details.Visibility = Visibility.Collapsed;
            _placeholder.Visibility = Visibility.Visible;
            _placeholder.Text = _games.Count == 0 ? Resource.GameCenter_None : Resource.GameCenter_SelectGame;
            return;
        }

        _placeholder.Visibility = Visibility.Collapsed;
        _details.Visibility = Visibility.Visible;

        _gameName.Text = game.Name;
        _gameSources.Text = GameCenterText.Sources(game) + (game.IsInstalled ? string.Empty : " · " + Resource.GameCenter_NotInstalled);
        _gamePath.Text = game.InstallPath ?? game.ExePath ?? string.Empty;
        _gamePath.ToolTip = string.IsNullOrEmpty(_gamePath.Text) ? null : _gamePath.Text;
        _playButton.IsEnabled = GameLauncher.IsLaunchable(game.LaunchTarget, System.IO.File.Exists);
        _ = ShowArtAsync(game);

        ShowProfile(game);
        ShowSessions(game);
        ShowComparison(game);
        ShowProblems(game);
    }

    private async Task ShowArtAsync(GameCenterGame game)
    {
        _art.Source = null;
        try
        {
            var picture = await Task.Run(() => GameArt.Load(game, decodeWidth: 192));
            if (ReferenceEquals(_shown, game))
                _art.Source = picture;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Game Center: picture failed.", ex);
        }
    }

    // ---- Profile ----

    private void ShowProfile(GameCenterGame game)
    {
        var profile = game.Profile;
        _profileText.Text = GameCenterText.Profile(profile, mode => mode.GetDisplayName())
                            ?? (game.ExeName is null ? Resource.GameCenter_NoProfileNeedsExe : Resource.GameCenter_NoProfile);
        if (!game.IsInstalled)
            _profileText.Text += Environment.NewLine + Resource.GameCenter_ProfileWhenInstalled;

        _createProfile.Visibility = profile is null ? Visibility.Visible : Visibility.Collapsed;
        _createProfile.IsEnabled = game.ExeName is not null;
        _profileEditor.Visibility = profile is null ? Visibility.Collapsed : Visibility.Visible;
        if (profile is null)
            return;

        _updatingEditor = true;
        try
        {
            _profileOn.IsChecked = profile.Enabled;
            _gameSafe.IsChecked = profile.ForceGameSafe;
            _networkPriority.IsChecked = profile.PrioritizeNetwork;
            _keepExtras.IsChecked = profile.KeepIndraExtrasRunning;
            _networkLimitApps.Text = GameProfileEdits.FormatAppList(profile.LimitNetworkApps);
            _networkLimitMbps.Text = profile.NetworkLimitMbps.ToString(CultureInfo.CurrentCulture);
            _powerMode.SelectedItem = _powerMode.Items.OfType<ComboBoxItem>().FirstOrDefault(i => Equals(i.Tag, profile.PowerMode))
                                      ?? _powerMode.Items.OfType<ComboBoxItem>().FirstOrDefault();
        }
        finally
        {
            _updatingEditor = false;
        }
    }

    /// <summary>Saves the profiles and lets the controller pick up the change, as the profiles window does.</summary>
    private void SaveProfiles(GameCenterGame game)
    {
        _profiles.SynchronizeStore();
        _ = Task.Run(_profileController.RefreshAsync);
        ShowProfile(game);
        if (_gameList.ItemsSource is List<GameRow> rows && rows.FindIndex(r => ReferenceEquals(r.Game, game)) is var index and >= 0)
            rows[index] = rows[index] with { Info = GameCenterText.Info(game, DateTime.UtcNow) };
        _gameList.Items.Refresh();
    }

    private void CreateProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is not { ExeName: { } exeName } game)
            return;

        var profile = GameProfileEdits.EnsureProfile(_profiles.Store, exeName, game.ExePath, game.Name);
        if (profile is null)
        {
            _profileText.Text = Resource.GameCenter_CantProfile;
            return;
        }

        game.Profile = profile;
        SaveProfiles(game);
    }

    private async void ProfileOn_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingEditor || _shown is not { Profile: { } profile } game)
            return;

        var on = _profileOn.IsChecked == true;
        if (on && GameProfileEdits.NeedsConfirmationToEnable(profile))
        {
            var message = string.Format(Resource.GameProfiles_Confirm_Message, profile.Name, profile.EfficiencyApps.Count, profile.CloseApps.Count, profile.PauseServices.Count);
            if (Window.GetWindow(this) is not { } owner || !await MessageBoxHelper.ShowAsync(owner, Resource.GameProfiles_Confirm_Title, message, Resource.Yes, Resource.No))
            {
                _profileOn.IsChecked = false;
                return;
            }

            profile.ChangesConfirmed = true;
        }

        profile.Enabled = on;
        SaveProfiles(game);
    }

    private void PowerMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingEditor || _shown is not { Profile: { } profile } game || _powerMode.SelectedItem is not ComboBoxItem item)
            return;

        profile.PowerMode = item.Tag as PowerModeState?;
        SaveProfiles(game);
    }

    private void GameSafe_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingEditor || _shown is not { Profile: { } profile } game)
            return;

        profile.ForceGameSafe = _gameSafe.IsChecked == true;
        SaveProfiles(game);
    }

    private void KeepExtras_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingEditor || _shown is not { Profile: { } profile } game)
            return;

        profile.KeepIndraExtrasRunning = _keepExtras.IsChecked == true;
        SaveProfiles(game);
    }

    private void NetworkPriority_Click(object sender, RoutedEventArgs e)
    {
        if (_updatingEditor || _shown is not { Profile: { } profile } game)
            return;

        profile.PrioritizeNetwork = _networkPriority.IsChecked == true;
        SaveProfiles(game);
    }

    /// <summary>Round F9: the programs to limit and the limit, saved when the box loses focus (shown again cleaned up).</summary>
    private void NetworkLimit_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_updatingEditor || _shown is not { Profile: { } profile } game)
            return;

        var apps = GameProfileEdits.ParseAppList(_networkLimitApps.Text);
        var mbps = GameProfileEdits.ParseMbps(_networkLimitMbps.Text, profile.NetworkLimitMbps);
        if (apps.SequenceEqual(profile.LimitNetworkApps, StringComparer.OrdinalIgnoreCase) && mbps == profile.NetworkLimitMbps)
        {
            ShowProfile(game);
            return;
        }

        // Limiting other programs changes other software: a profile that's on and wasn't confirmed for that is turned off
        // until the user turns it on again (and confirms), as the profiles window does.
        profile.LimitNetworkApps = apps;
        profile.NetworkLimitMbps = mbps;
        if (profile.Enabled && GameProfileEdits.NeedsConfirmationToEnable(profile))
            profile.Enabled = false;

        SaveProfiles(game);
    }

    // ---- Sessions ----

    private void ShowSessions(GameCenterGame game)
    {
        var unit = _settings.Store.TemperatureUnit;
        _sessionsSummary.Text = GameCenterText.SessionsSummary(game) ?? Resource.GameCenter_NoSessions;

        var trend = SessionInsights.Trend(game);
        _trend.Points = trend;
        var hasTrend = trend.Count(p => p.AverageFps is > 0) >= 2;
        _trend.Visibility = hasTrend ? Visibility.Visible : Visibility.Collapsed;
        _trendLegend.Visibility = _trend.Visibility;

        _sessions.ItemsSource = game.Sessions.Take(10)
            .Select(s => $"{s.StartUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)}  ·  {GameSessionText.Summary(s, unit)}")
            .ToList();
    }

    private void ShowComparison(GameCenterGame game)
    {
        var enough = game.Sessions.Count >= 2;
        _compareHint.Visibility = enough ? Visibility.Collapsed : Visibility.Visible;
        _comparePanel.Visibility = enough ? Visibility.Visible : Visibility.Collapsed;
        if (!enough)
            return;

        _updatingEditor = true;
        try
        {
            foreach (var box in new[] { _compareA, _compareB })
            {
                box.Items.Clear();
                foreach (var session in game.Sessions)
                    box.Items.Add(new ComboBoxItem
                    {
                        Content = $"{session.StartUtc.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)} · {GameSessionText.Duration(session.Duration)}",
                        Tag = session
                    });
            }

            // The newest against the one before it.
            _compareA.SelectedIndex = 1;
            _compareB.SelectedIndex = 0;
        }
        finally
        {
            _updatingEditor = false;
        }

        ShowComparisonRows();
    }

    private void Compare_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingEditor)
            ShowComparisonRows();
    }

    private void ShowComparisonRows()
    {
        if ((_compareA.SelectedItem as ComboBoxItem)?.Tag is not GameSessionReport a || (_compareB.SelectedItem as ComboBoxItem)?.Tag is not GameSessionReport b)
        {
            _comparison.ItemsSource = null;
            return;
        }

        var unit = _settings.Store.TemperatureUnit;
        _comparison.ItemsSource = SessionInsights.Compare(a, b)
            .Select(r => new CompareRow(GameCenterText.Measure(r.Measure), GameCenterText.Value(r.Measure, r.A, unit), GameCenterText.Value(r.Measure, r.B, unit), GameCenterText.Delta(r, unit)))
            .ToList();
    }

    private void ShowProblems(GameCenterGame game)
    {
        var problems = SessionInsights.Problems(game);
        _problemsText.Text = problems.Count == 0 ? Resource.GameCenter_NoProblems : string.Empty;
        _problemsText.Visibility = problems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        _problems.ItemsSource = problems.Select(GameCenterText.Problem).ToList();
    }

    // ---- Buttons ----

    private async void PlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_shown is not { } game)
            return;

        _playButton.IsEnabled = false;
        try
        {
            var result = await GameLauncher.LaunchAsync(game);
            _playStatus.Text = result.Started ? string.Format(Resource.GameCenter_Starting, game.Name) : result.Refusal ?? Resource.GameCenter_CantStart;
            Log.Instance.Trace($"Game Center: start {game.Name}: {(result.Started ? "started" : result.Refusal)}");
        }
        catch (Exception ex)
        {
            _playStatus.Text = Resource.GameCenter_CantStart;
            Log.Instance.Trace($"Game Center: starting {game.Name} failed.", ex);
        }
        finally
        {
            _playButton.IsEnabled = true;
        }
    }

    private async void ProfilesButton_Click(object sender, RoutedEventArgs e)
    {
        new GameProfilesWindow { Owner = Window.GetWindow(this) }.ShowDialog();
        await LoadAsync();   // a profile may have been added or changed
    }

    /// <summary>Side by side when there's room; the details under the list in a narrow window.</summary>
    private void GamesPage_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < NarrowWidth;
        _listColumn.Width = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(340);
        _gapColumn.Width = narrow ? new GridLength(0) : new GridLength(16);
        Grid.SetRow(_detailsPanel, narrow ? 1 : 0);
        Grid.SetColumn(_detailsPanel, narrow ? 0 : 2);
        Grid.SetColumnSpan(_detailsPanel, narrow ? 3 : 1);
        _detailsPanel.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(0);
    }
}
