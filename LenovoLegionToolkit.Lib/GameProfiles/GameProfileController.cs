using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.AutoListeners;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.GameProfiles;

/// <summary>What a game profile did when its game started (or what was put back when it ended).</summary>
public sealed record GameProfileReport(string GameName, bool Started, int AppsEased, int AppsClosed, int AppsLeftOpen, int ServicesPaused, int Problems);

/// <summary>
/// Game profiles: while a chosen game runs, LLT can force game-safe mode, ease listed apps (Windows efficiency
/// mode and a lower priority), ask listed apps to close, and stop listed services; when the game ends, everything
/// it changed is put back.
/// <para>
/// The game is recognised from the names Windows reports for started and ended processes, and from the process
/// list: LLT never opens, reads or changes the game's process. Only apps and services the user listed are touched,
/// a fixed deny list protects critical services (<see cref="ServiceRules"/>), and every change is written to a
/// session note first, so it is put back when the game ends, when LLT exits, or at the next start if LLT was
/// ended while the game ran. Closed apps aren't reopened.
/// </para>
/// </summary>
public class GameProfileController
{
    public static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(20);


    private readonly GameProfileSettings _settings;
    private readonly GameProfileSessionSettings _session;
    private readonly IGameProfileSystem _system;
    private readonly Action<string, Exception> _reportError;
    private readonly InstanceStartedEventAutoAutoListener? _startedListener;
    private readonly InstanceStoppedEventAutoAutoListener? _stoppedListener;
    private readonly WindowsGameSignals? _signals;

    /// <summary>Reads the names of the games Windows has recognised (for Game mode).</summary>
    private readonly Func<IReadOnlyCollection<string>> _readKnownGames;

    /// <summary>The known games' names, read when Game mode turns on and when Windows' list changes. Guarded by <see cref="_lock"/>.</summary>
    private HashSet<string> _knownGames = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The name Windows reported for each running game process, by id. Guarded by <see cref="_lock"/>.</summary>
    private readonly Dictionary<int, string> _gameNames = [];

    /// <summary>One start or end of a session at a time.</summary>
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);

    /// <summary>Guards <see cref="_gamePids"/>; never held across a Windows call.</summary>
    private readonly object _lock = new();

    /// <summary>Running processes of profiled games, by id, with their profile.</summary>
    private readonly Dictionary<int, Guid> _gamePids = [];

    private bool _subscribed;

    public GameProfileController(GameProfileSettings settings, GameProfileSessionSettings session,
        InstanceStartedEventAutoAutoListener startedListener, InstanceStoppedEventAutoAutoListener stoppedListener)
        : this(settings, session, new WindowsGameProfileSystem(), Log.Instance.ErrorReport, WindowsGameSignals.ReadKnownGameNames)
    {
        _startedListener = startedListener;
        _stoppedListener = stoppedListener;

        _signals = new WindowsGameSignals();
        _signals.KnownGamesChanged += (_, _) => Task.Run(RefreshAsync).Forget("Refreshing game profiles");
        _signals.GameModeGameStarted += (_, game) => _ = ProcessStartedAsync(game.Name, game.ProcessId, fromWindowsGameMode: true);
    }

    /// <summary>
    /// For tests: Windows' answers, the known-games list and the error report are supplied by the caller; no process
    /// events or Windows Game Mode are listened to.
    /// </summary>
    internal GameProfileController(GameProfileSettings settings, GameProfileSessionSettings session, IGameProfileSystem system, Action<string, Exception> reportError,
        Func<IReadOnlyCollection<string>>? readKnownGames = null)
    {
        _settings = settings;
        _session = session;
        _system = system;
        _reportError = reportError;
        _readKnownGames = readKnownGames ?? (() => []);
    }

    /// <summary>True while the running game's profile asks for game-safe mode.</summary>
    public bool ForceGameSafe { get; private set; }

    /// <summary>Raised when <see cref="ForceGameSafe"/> changes (on a background thread).</summary>
    public event EventHandler? ForceGameSafeChanged;

    /// <summary>Raised after a profile was applied or put back (on a background thread).</summary>
    public event EventHandler<GameProfileReport>? Reported;

    /// <summary>The last apply or put-back, for the window.</summary>
    public GameProfileReport? LastReport { get; private set; }

    /// <summary>The game whose profile is in effect, or null.</summary>
    public string? ActiveGameName => _session.Store.ProfileId is null ? null : _session.Store.GameName;

    /// <summary>The power mode the running game's profile switched to, or null (no game, or the profile left it alone).</summary>
    public PowerModeState? ActivePowerMode => _session.Store.ProfileId is null ? null : _session.Store.PowerModeSet;

    /// <summary>
    /// At startup: puts back whatever a session LLT didn't get to finish changed (LLT was ended while a game
    /// ran), then watches for profiled games, including ones already running.
    /// </summary>
    public async Task StartAsync()
    {
        await RecoverAsync().ConfigureAwait(false);
        await RemoveLeftoverNetworkPoliciesAsync().ConfigureAwait(false);
        await RefreshAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Round F9: network policies of Indra's still in Windows' active store (Indra was ended before the session note
    /// was written, which shouldn't happen) are removed. Only checked when a profile uses network priority, so
    /// PowerShell isn't started at every start for nothing.
    /// </summary>
    private async Task RemoveLeftoverNetworkPoliciesAsync()
    {
        try
        {
            if (_settings.Store.Profiles.Append(_settings.Store.GameMode).Any(NetworkPriority.IsUsed))
                await _system.RemoveLeftoverNetworkPoliciesAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Removing leftover network policies failed.", ex);
        }
    }

    /// <summary>
    /// Refreshes run one at a time. The window and Windows' list of known games changing used to refresh at the same
    /// moment; both then subscribed to process events, and switching profiles off later left one subscription running.
    /// </summary>
    private readonly SemaphoreSlim _refreshing = new(1, 1);

    /// <summary>After the profiles changed: ends a session whose profile is gone or off, and updates what is watched.</summary>
    public async Task RefreshAsync()
    {
        await _refreshing.WaitAsync().ConfigureAwait(false);
        try
        {
            await RefreshOnceAsync().ConfigureAwait(false);
        }
        finally
        {
            _refreshing.Release();
        }
    }

    private async Task RefreshOnceAsync()
    {
        try
        {
            var enabled = EnabledProfiles();
            var gameMode = ActiveGameMode();

            if (_session.Store.ProfileId is { } activeId && enabled.All(p => p.Id != activeId) && gameMode?.Id != activeId)
                await EndSessionAsync().ConfigureAwait(false);

            if (gameMode is not null)
                LoadKnownGames();

            var watching = enabled.Count > 0 || gameMode is not null;
            if (!watching)
            {
                // Nothing reports games ending while nothing is watched, so the list would only go stale: a game that
                // quits now would later look "still running" and keep the next session from ending.
                lock (_lock)
                {
                    _gamePids.Clear();
                    _gameNames.Clear();
                }
            }

            await UpdateSubscriptionAsync(watching).ConfigureAwait(false);
            if (_signals is not null)
                await _signals.SetRunningAsync(gameMode is not null).ConfigureAwait(false);

            // Games already running: found in the process list, without opening them.
            foreach (var profile in enabled)
                foreach (var pid in _system.FindByName(profile.ExeName))
                    await ProcessStartedAsync(profile.ExeName, pid).ConfigureAwait(false);

            if (gameMode is not null)
            {
                string[] known;
                lock (_lock)
                    known = [.. _knownGames];
                foreach (var name in known)
                    foreach (var pid in _system.FindByName(name))
                        await ProcessStartedAsync(name, pid).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Updating game profiles failed.", ex);
            _reportError("Updating game profiles failed.", ex);
        }
    }

    /// <summary>Puts back what a session left behind; used at startup.</summary>
    internal async Task RecoverAsync()
    {
        if (_session.Store.ProfileId is null)
            return;

        Log.Instance.Trace($"Putting back what the game profile for {_session.Store.GameName} changed before LLT was ended.");
        await EndSessionAsync().ConfigureAwait(false);
    }

    private List<GameProfile> EnabledProfiles() =>
        _settings.Store.Profiles.Where(p => p.Enabled && !string.IsNullOrWhiteSpace(p.ExeName)).ToList();

    /// <summary>Game mode, when it is on.</summary>
    private GameProfile? ActiveGameMode() => _settings.Store.GameMode is { Enabled: true } gameMode ? gameMode : null;

    /// <summary>An enabled per-game profile, or Game mode when it's on, by id.</summary>
    private GameProfile? EnabledProfile(Guid id) =>
        EnabledProfiles().FirstOrDefault(p => p.Id == id) ?? (ActiveGameMode() is { } gameMode && gameMode.Id == id ? gameMode : null);

    private void LoadKnownGames()
    {
        try
        {
            var names = _readKnownGames().ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (_lock)
                _knownGames = names;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Game mode: couldn't read Windows' known games.", ex);
        }
    }

    private bool IsKnownGame(string reportedName)
    {
        lock (_lock)
            return _knownGames.Any(known => IsGame(reportedName, known));
    }

    // ---- Watching processes ----

    private async Task UpdateSubscriptionAsync(bool needed)
    {
        if (_startedListener is null || _stoppedListener is null || needed == _subscribed)
            return;

        _subscribed = needed;
        if (needed)
        {
            await _startedListener.SubscribeChangedAsync(Started_Changed).ConfigureAwait(false);
            await _stoppedListener.SubscribeChangedAsync(Stopped_Changed).ConfigureAwait(false);
        }
        else
        {
            await _startedListener.UnsubscribeChangedAsync(Started_Changed).ConfigureAwait(false);
            await _stoppedListener.UnsubscribeChangedAsync(Stopped_Changed).ConfigureAwait(false);
        }
    }

    private void Started_Changed(object? sender, InstanceStartedEventAutoAutoListener.ChangedEventArgs e) => _ = ProcessStartedAsync(e.ProcessName, e.ProcessId);

    private void Stopped_Changed(object? sender, InstanceStoppedEventAutoAutoListener.ChangedEventArgs e) => _ = ProcessStoppedAsync(e.ProcessName, e.ProcessId);

    /// <summary>
    /// Whether a process name Windows reported is this game. The process trace may cut names to the 15 characters
    /// of the kernel's image name (".exe" included), so a cut name also matches.
    /// </summary>
    public static bool IsGame(string reportedName, string exeName)
    {
        if (string.Equals(reportedName, exeName, StringComparison.OrdinalIgnoreCase))
            return true;

        var fullName = exeName + ".exe";
        return fullName.Length > 15
               && string.Equals(reportedName, Path.GetFileNameWithoutExtension(fullName[..15]), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A process started (or was found running). A game with its own profile uses that profile; any other game
    /// Windows knows, or the program that turned Windows Game Mode on, uses Game mode when it's on.
    /// </summary>
    internal async Task ProcessStartedAsync(string name, int pid, bool fromWindowsGameMode = false)
    {
        try
        {
            var profile = EnabledProfiles().FirstOrDefault(p => IsGame(name, p.ExeName));

            if (profile is null && ActiveGameMode() is { } gameMode
                                && !AppRules.IsProtectedName(name)
                                && (fromWindowsGameMode || IsKnownGame(name)))
                profile = gameMode;

            if (profile is null)
                return;

            lock (_lock)
            {
                _gamePids[pid] = profile.Id;
                _gameNames[pid] = name;
            }

            if (_session.Store.ProfileId is null)
                await StartSessionAsync(profile, name).ConfigureAwait(false);
            else
                await PutBackIfEasedAsync(pid).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Handling a started game failed. [name={name}, pid={pid}]", ex);
            _reportError("Handling a started game failed.", ex);
        }
    }

    internal async Task ProcessStoppedAsync(string name, int pid)
    {
        try
        {
            Guid profileId;
            lock (_lock)
            {
                if (!_gamePids.Remove(pid, out profileId))
                    return;
                _gameNames.Remove(pid);
            }

            // Entries whose end was never reported (a missed event) would otherwise count as "still running" and keep
            // the session on after the last game quit.
            ForgetGamesNoLongerRunning();

            bool stillRunning;
            lock (_lock)
                stillRunning = _gamePids.ContainsValue(profileId);

            if (stillRunning || _session.Store.ProfileId != profileId)
                return;

            await EndSessionAsync().ConfigureAwait(false);

            // Another game may still be running; its profile (or Game mode) applies now.
            (int Pid, Guid Id)? next;
            string? nextName = null;
            lock (_lock)
            {
                next = _gamePids.Select(p => ((int, Guid)?)(p.Key, p.Value)).FirstOrDefault();
                if (next is { } n)
                    nextName = _gameNames.GetValueOrDefault(n.Pid);
            }

            if (next is { } nextGame && EnabledProfile(nextGame.Id) is { } nextProfile)
                await StartSessionAsync(nextProfile, nextName ?? nextProfile.Name).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Handling an ended game failed. [name={name}, pid={pid}]", ex);
            _reportError("Handling an ended game failed.", ex);
        }
    }

    /// <summary>Drops the games the process list no longer shows (checked by id and reported name; nothing is opened).</summary>
    private void ForgetGamesNoLongerRunning()
    {
        (int Pid, string Name)[] tracked;
        lock (_lock)
            tracked = [.. _gameNames.Select(g => (g.Key, g.Value))];

        var gone = tracked.Where(g => !_system.IsRunning(g.Pid, g.Name)).ToArray();
        if (gone.Length == 0)
            return;

        lock (_lock)
        {
            foreach (var (gonePid, _) in gone)
            {
                _gamePids.Remove(gonePid);
                _gameNames.Remove(gonePid);
            }
        }

        Log.Instance.Trace($"Game processes that ended without being reported were forgotten. [pids={string.Join(",", gone.Select(g => g.Pid))}]");
    }

    // ---- Applying ----

    private async Task StartSessionAsync(GameProfile profile, string gameName)
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            bool gameRunning;
            lock (_lock)
                gameRunning = _gamePids.ContainsValue(profile.Id);

            if (_session.Store.ProfileId is not null || !gameRunning)
                return;

            // Game mode names the game it is applied for (as Windows reports it).
            var shownName = profile.IsGameMode ? $"{profile.Name}: {gameName}" : profile.Name;
            Log.Instance.Trace($"Game profile for {shownName} starting.");

            // The note exists before anything changes, so even a change made just before LLT is ended is put back.
            _session.Store.ProfileId = profile.Id;
            _session.Store.GameName = shownName;
            _session.Store.PausedServices = [];
            _session.Store.EasedApps = [];
            _session.Store.PowerModeBefore = null;
            _session.Store.PowerModeSet = null;
            _session.Store.NetworkPolicies = [];
            _session.SynchronizeStore();

            var counts = new Counts();

            // First, while the game is still loading: automations for the new mode (for example an Afterburner
            // profile) then run now rather than mid-game.
            await SetGamePowerModeAsync(profile, counts).ConfigureAwait(false);

            EaseApps(profile, counts);
            await CloseAppsAsync(profile, counts).ConfigureAwait(false);
            await PauseServicesAsync(profile, counts).ConfigureAwait(false);
            await ApplyNetworkPriorityAsync(profile, profile.IsGameMode ? FullGameName(gameName) : profile.ExeName, counts).ConfigureAwait(false);

            if (profile.ForceGameSafe)
                SetForceGameSafe(true);

            Publish(new GameProfileReport(shownName, true, counts.Eased, counts.Closed, counts.LeftOpen, counts.Paused, counts.Problems));
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private sealed class Counts
    {
        public int Eased, Closed, LeftOpen, Paused, Problems;
    }

    /// <summary>
    /// Switches to the profile's power mode, noting the earlier one first. Nothing happens when the profile leaves
    /// the mode alone or the laptop is already in it. When the current mode can't be read, it isn't changed either,
    /// because it couldn't be put back.
    /// </summary>
    private async Task SetGamePowerModeAsync(GameProfile profile, Counts counts)
    {
        if (profile.PowerMode is not { } wanted)
            return;

        var before = await _system.GetPowerModeAsync().ConfigureAwait(false);
        if (before is null)
        {
            counts.Problems++;
            Log.Instance.Trace($"Power mode not changed for the game: the current mode couldn't be read.");
            return;
        }

        if (before == wanted)
            return;

        _session.Store.PowerModeBefore = before;
        _session.Store.PowerModeSet = wanted;
        _session.SynchronizeStore();

        if (await _system.SetPowerModeAsync(wanted).ConfigureAwait(false))
            return;

        counts.Problems++;
        _session.Store.PowerModeBefore = null;
        _session.Store.PowerModeSet = null;
        _session.SynchronizeStore();
    }

    /// <summary>
    /// Puts back the power mode from before the game, but only while the laptop is still in the mode the session set:
    /// a mode chosen during the game (Fn+Q, an automation) is kept.
    /// </summary>
    private async Task RestorePowerModeAsync(Counts counts)
    {
        if (_session.Store.PowerModeSet is not { } set || _session.Store.PowerModeBefore is not { } before)
            return;

        var now = await _system.GetPowerModeAsync().ConfigureAwait(false);
        if (now != set)
        {
            Log.Instance.Trace($"Power mode changed during the game ({set} -> {now?.ToString() ?? "unknown"}); left as it is.");
            return;
        }

        if (!await _system.SetPowerModeAsync(before).ConfigureAwait(false))
            counts.Problems++;
    }

    /// <summary>
    /// Never the game itself (the profile's game, or any game running now, which is how Game mode knows it), nor LLT
    /// or Windows' own shell and system processes (<see cref="AppRules"/>).
    /// </summary>
    private bool IsOffLimits(string app, GameProfile profile)
    {
        if ((!string.IsNullOrEmpty(profile.ExeName) && IsGame(app, profile.ExeName)) || AppRules.IsProtectedName(app))
            return true;

        lock (_lock)
            return _gameNames.Values.Any(game => IsGame(game, app));
    }

    /// <summary>
    /// A program the running session eased turned out to be a game (recognised only after the session started,
    /// e.g. when Windows Game Mode turned on for it): its priority and efficiency mode are put back at once, so a
    /// game is never left slowed down.
    /// </summary>
    private async Task PutBackIfEasedAsync(int pid)
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            var eased = _session.Store.EasedApps.Where(a => a.ProcessId == pid).ToList();
            foreach (var app in eased)
            {
                ThrottleState? throttle = app.OriginalThrottleControlMask is { } control
                    ? new ThrottleState(control, app.OriginalThrottleStateMask ?? 0)
                    : null;

                _system.SetApp(app.ProcessId, app.StartTimeUtc, app.OriginalPriority, throttle);
                _session.Store.EasedApps.Remove(app);
                Log.Instance.Trace($"{app.ExeName} turned out to be a game; its priority was put back.");
            }

            if (eased.Count > 0)
                _session.SynchronizeStore();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Putting back a game that was eased failed. [pid={pid}]", ex);
            _reportError("Putting back a game that was eased failed.", ex);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>A running game's own process: never opened or changed, whatever the lists say.</summary>
    private bool IsGamePid(int pid)
    {
        lock (_lock)
            return _gamePids.ContainsKey(pid);
    }

    /// <summary>Only apps in the user's own session, outside the Windows folder.</summary>
    private static bool IsUserApp(AppProcess app) => app.SessionId != 0 && AppRules.IsAllowedPath(app.Path);

    private void EaseApps(GameProfile profile, Counts counts)
    {
        // An app also listed to close is only closed: easing it first would be pointless.
        foreach (var exe in profile.EfficiencyApps.Distinct(StringComparer.OrdinalIgnoreCase)
                     .Where(e => !profile.CloseApps.Contains(e, StringComparer.OrdinalIgnoreCase)))
        {
            if (IsOffLimits(exe, profile))
            {
                counts.Problems++;
                continue;
            }

            foreach (var pid in _system.FindByName(exe))
            {
                try
                {
                    if (IsGamePid(pid) || _system.ReadApp(pid) is not { } app)
                        continue;

                    if (!IsUserApp(app) || app.Priority == ProcessPriorityClass.RealTime)
                    {
                        counts.Problems++;
                        continue;
                    }

                    var lowerPriority = app.Priority is ProcessPriorityClass.Normal or ProcessPriorityClass.AboveNormal or ProcessPriorityClass.High;
                    // Efficiency mode only when Windows reports the app's setting and it isn't on already.
                    ThrottleState? throttle = app.Throttle is { IsEfficient: false } ? ThrottleState.Efficient : null;
                    if (!lowerPriority && throttle is null)
                        continue;   // already as eased as LLT would make it

                    _session.Store.EasedApps.Add(new EasedApp
                    {
                        ProcessId = pid,
                        StartTimeUtc = app.StartTimeUtc,
                        ExeName = exe,
                        OriginalPriority = app.Priority,
                        OriginalThrottleControlMask = throttle is null ? null : app.Throttle!.Value.ControlMask,
                        OriginalThrottleStateMask = throttle is null ? null : app.Throttle!.Value.StateMask,
                    });
                    _session.SynchronizeStore();

                    if (_system.SetApp(pid, app.StartTimeUtc, lowerPriority ? ProcessPriorityClass.BelowNormal : app.Priority, throttle))
                        counts.Eased++;
                    else
                        counts.Problems++;
                }
                catch (Exception ex)
                {
                    counts.Problems++;
                    Log.Instance.Trace($"Easing an app failed. [exe={exe}, pid={pid}]", ex);
                }
            }
        }
    }

    private async Task CloseAppsAsync(GameProfile profile, Counts counts)
    {
        foreach (var exe in profile.CloseApps.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (IsOffLimits(exe, profile))
            {
                counts.Problems++;
                continue;
            }

            // Counted per app, not per process: an app's windowless helpers (WebView2, Electron) are never asked, so
            // they aren't "left open". It used to report "left open: 12" for three apps with helpers.
            var anyClosed = false;
            var anyLeftOpen = false;

            foreach (var pid in _system.FindByName(exe))
            {
                try
                {
                    if (IsGamePid(pid) || _system.ReadApp(pid) is not { } app)
                        continue;

                    if (!IsUserApp(app))
                    {
                        counts.Problems++;
                        continue;
                    }

                    switch (await _system.CloseAppAsync(pid, app.StartTimeUtc, CloseTimeout).ConfigureAwait(false))
                    {
                        case CloseOutcome.Closed:
                            anyClosed = true;
                            break;
                        case CloseOutcome.LeftOpen:
                            anyLeftOpen = true;
                            break;
                    }
                }
                catch (Exception ex)
                {
                    counts.Problems++;
                    Log.Instance.Trace($"Closing an app failed. [exe={exe}, pid={pid}]", ex);
                }
            }

            if (anyLeftOpen)
                counts.LeftOpen++;
            else if (anyClosed)
                counts.Closed++;
        }
    }

    private async Task PauseServicesAsync(GameProfile profile, Counts counts)
    {
        foreach (var name in profile.PauseServices.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var service = _system.ReadService(name);
                if (ServiceRules.Check(name, service) is { } refusal)
                {
                    if (refusal != ServiceRefusal.NotRunning)   // not running: nothing to pause, nothing wrong
                    {
                        counts.Problems++;
                        Log.Instance.Trace($"Not pausing service {name}: {refusal}.");
                    }
                    continue;
                }

                _session.Store.PausedServices.Add(service!.Name);
                _session.SynchronizeStore();

                if (await _system.StopServiceAsync(name, ServiceTimeout).ConfigureAwait(false))
                {
                    counts.Paused++;
                    continue;
                }

                counts.Problems++;
                if (_system.ReadService(name) is { Running: true })
                {
                    // Still running: there is nothing to put back for it.
                    _session.Store.PausedServices.Remove(service.Name);
                    _session.SynchronizeStore();
                }
            }
            catch (Exception ex)
            {
                counts.Problems++;
                Log.Instance.Trace($"Pausing a service failed. [name={name}]", ex);
            }
        }
    }

    /// <summary>
    /// The game's full file name for Game mode: Windows may report it cut to 15 characters, and a network policy matches
    /// the whole file name, so the known game it stands for is used when there is one.
    /// </summary>
    private string FullGameName(string reportedName)
    {
        lock (_lock)
            return _knownGames.FirstOrDefault(known => IsGame(reportedName, known)) ?? reportedName;
    }

    /// <summary>
    /// Round F9: the game's priority mark and the upload limits, as Windows QoS policies. Each name is written to the
    /// session note before the policy is made, so it is removed even if Indra is ended right after.
    /// </summary>
    private async Task ApplyNetworkPriorityAsync(GameProfile profile, string gameExeName, Counts counts)
    {
        foreach (var policy in NetworkPriority.Build(profile, gameExeName))
        {
            try
            {
                _session.Store.NetworkPolicies.Add(policy.Name);
                _session.SynchronizeStore();

                if (await _system.AddNetworkPolicyAsync(policy).ConfigureAwait(false))
                    continue;

                counts.Problems++;
                _session.Store.NetworkPolicies.Remove(policy.Name);
                _session.SynchronizeStore();
            }
            catch (Exception ex)
            {
                counts.Problems++;
                Log.Instance.Trace($"Making network policy {policy.Name} failed.", ex);
            }
        }
    }

    // ---- Putting back ----

    /// <summary>
    /// Puts back everything the session changed, in reverse order: services started again, apps' priority and
    /// efficiency mode restored (only for the same process; an id now used by another process is left alone), and
    /// game-safe released. Called when the game ends, when LLT exits, and at startup after LLT was ended.
    /// </summary>
    public async Task EndSessionAsync()
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_session.Store.ProfileId is null)
                return;

            var gameName = _session.Store.GameName ?? string.Empty;
            var counts = new Counts();

            // The network policies were made last, so they're removed first.
            if (_session.Store.NetworkPolicies.Count > 0)
            {
                try
                {
                    if (!await _system.RemoveNetworkPoliciesAsync([.. _session.Store.NetworkPolicies]).ConfigureAwait(false))
                        counts.Problems++;
                }
                catch (Exception ex)
                {
                    counts.Problems++;
                    Log.Instance.Trace($"Removing the network policies failed.", ex);
                }
            }

            foreach (var name in Enumerable.Reverse(_session.Store.PausedServices).ToList())
            {
                try
                {
                    var service = _system.ReadService(name);
                    if (service is null || service.Running)
                        continue;   // gone, or already running again

                    if (await _system.StartServiceAsync(name, ServiceTimeout).ConfigureAwait(false))
                        counts.Paused++;
                    else
                        counts.Problems++;
                }
                catch (Exception ex)
                {
                    counts.Problems++;
                    Log.Instance.Trace($"Starting service {name} again failed.", ex);
                }
            }

            foreach (var app in Enumerable.Reverse(_session.Store.EasedApps).ToList())
            {
                try
                {
                    ThrottleState? throttle = app.OriginalThrottleControlMask is { } control
                        ? new ThrottleState(control, app.OriginalThrottleStateMask ?? 0)
                        : null;

                    // False when the app has closed or its id is now another process's: nothing to put back.
                    if (_system.SetApp(app.ProcessId, app.StartTimeUtc, app.OriginalPriority, throttle))
                        counts.Eased++;
                }
                catch (Exception ex)
                {
                    counts.Problems++;
                    Log.Instance.Trace($"Restoring app {app.ExeName} failed.", ex);
                }
            }

            // The power mode was the first thing set, so it's the last put back.
            await RestorePowerModeAsync(counts).ConfigureAwait(false);

            SetForceGameSafe(false);

            _session.Store.ProfileId = null;
            _session.Store.GameName = null;
            _session.Store.PausedServices = [];
            _session.Store.EasedApps = [];
            _session.Store.PowerModeBefore = null;
            _session.Store.PowerModeSet = null;
            _session.Store.NetworkPolicies = [];
            _session.SynchronizeStore();

            Log.Instance.Trace($"Game profile for {gameName} ended. [services={counts.Paused}, apps={counts.Eased}, problems={counts.Problems}]");
            Publish(new GameProfileReport(gameName, false, counts.Eased, 0, 0, counts.Paused, counts.Problems));
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Ending a game profile failed.", ex);
            _reportError("Ending a game profile failed.", ex);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private void SetForceGameSafe(bool force)
    {
        if (ForceGameSafe == force)
            return;

        ForceGameSafe = force;
        try
        {
            ForceGameSafeChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Game-safe update after a game profile change failed.", ex);
        }
    }

    private void Publish(GameProfileReport report)
    {
        LastReport = report;
        try
        {
            Reported?.Invoke(this, report);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Reporting a game profile change failed.", ex);
        }
    }
}
