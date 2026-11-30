using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.AutoListeners;
using LenovoLegionToolkit.Lib.History;
using LenovoLegionToolkit.Lib.Integrations;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.GameProfiles;

/// <summary>An optional part of Indra that can pause while a game runs.</summary>
public enum GamingPauseItem
{
    HWiNFOIntegration,
    SensorHistory
}

/// <summary>What the pause decision needs to know.</summary>
public sealed record GamingPauseSettings(bool PauseHWiNFO, bool HWiNFOOn, bool PauseHistory, bool HistoryOn);

/// <summary>
/// Indra's own load while a game runs (30 Nov): optional parts the user chose (HWiNFO integration, sensor history) stop
/// when a game starts and start again when the last game ends. Decided once in Settings, never asked during the launch
/// (a dialog then could pull a fullscreen game out of focus). Nothing is written to the hardware or the settings, so a
/// crash or restart simply starts everything as configured. A game's profile can keep them running.
/// </summary>
public sealed class GamingPauseController
{
    private readonly Func<GamingPauseSettings> _settings;
    private readonly Func<IReadOnlyList<string>> _runningGames;
    private readonly Func<string, bool> _gameKeepsExtras;
    private readonly IReadOnlyDictionary<GamingPauseItem, (Func<Task> Pause, Func<Task> Resume)> _actions;
    private readonly Func<EventHandler<GameAutoListener.ChangedEventArgs>, Task>? _subscribe;
    private readonly Func<EventHandler<GameAutoListener.ChangedEventArgs>, Task>? _unsubscribe;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private readonly List<GamingPauseItem> _paused = [];
    private bool _subscribed;

    /// <summary>Raised (on a background thread) with what was paused when a game started.</summary>
    public event EventHandler<IReadOnlyList<GamingPauseItem>>? Paused;

    public GamingPauseController(GameAutoListener games, HWiNFOIntegration hwinfo, SensorHistoryRecorder history,
        ApplicationSettings settings, IntegrationsSettings integrations, GameProfileSettings profiles)
        : this(
            () => new GamingPauseSettings(settings.Store.PauseHWiNFOWhileGaming, integrations.Store.HWiNFO,
                settings.Store.PauseSensorHistoryWhileGaming, settings.Store.KeepSensorHistory),
            () => games.RunningGames,
            game => profiles.Store.Profiles.Any(p => p.Enabled && p.KeepIndraExtrasRunning && !string.IsNullOrWhiteSpace(p.ExeName) && GameProfileController.IsGame(game, p.ExeName)),
            new Dictionary<GamingPauseItem, (Func<Task>, Func<Task>)>
            {
                [GamingPauseItem.HWiNFOIntegration] = (hwinfo.StopAsync, hwinfo.StartStopIfNeededAsync),
                [GamingPauseItem.SensorHistory] = (() => { history.Apply(false); return Task.CompletedTask; }, () => { history.Apply(settings.Store.KeepSensorHistory); return Task.CompletedTask; }),
            },
            games.SubscribeChangedAsync,
            games.UnsubscribeChangedAsync)
    {
    }

    /// <summary>For tests: the settings, the running games, the per-game rule and what pausing and resuming do.</summary>
    internal GamingPauseController(Func<GamingPauseSettings> settings, Func<IReadOnlyList<string>> runningGames, Func<string, bool> gameKeepsExtras,
        IReadOnlyDictionary<GamingPauseItem, (Func<Task> Pause, Func<Task> Resume)> actions,
        Func<EventHandler<GameAutoListener.ChangedEventArgs>, Task>? subscribe = null,
        Func<EventHandler<GameAutoListener.ChangedEventArgs>, Task>? unsubscribe = null)
    {
        _settings = settings;
        _runningGames = runningGames;
        _gameKeepsExtras = gameKeepsExtras;
        _actions = actions;
        _subscribe = subscribe;
        _unsubscribe = unsubscribe;
    }

    /// <summary>The parts to pause now: chosen to pause, switched on, and no running game's profile keeps them.</summary>
    public static IReadOnlyList<GamingPauseItem> WhatToPause(GamingPauseSettings settings, bool aGameKeepsExtras)
    {
        if (aGameKeepsExtras)
            return [];

        var items = new List<GamingPauseItem>();
        if (settings.PauseHWiNFO && settings.HWiNFOOn)
            items.Add(GamingPauseItem.HWiNFOIntegration);
        if (settings.PauseHistory && settings.HistoryOn)
            items.Add(GamingPauseItem.SensorHistory);
        return items;
    }

    /// <summary>Whether game detection is needed: only when something could be paused (it isn't started for nothing).</summary>
    public static bool NeedsGameDetection(GamingPauseSettings s) => (s.PauseHWiNFO && s.HWiNFOOn) || (s.PauseHistory && s.HistoryOn);

    /// <summary>Paused right now (tests and the Settings card).</summary>
    public IReadOnlyList<GamingPauseItem> PausedNow
    {
        get
        {
            lock (_paused)
                return [.. _paused];
        }
    }

    /// <summary>
    /// At start and after the settings changed: watches for games only while something could be paused. Parts already
    /// paused are started again if they shouldn't be paused any more.
    /// </summary>
    public async Task ApplyAsync()
    {
        try
        {
            var needed = NeedsGameDetection(_settings());
            if (needed != _subscribed && _subscribe is not null && _unsubscribe is not null)
            {
                _subscribed = needed;
                if (needed)
                    await _subscribe(Games_Changed).ConfigureAwait(false);
                else
                    await _unsubscribe(Games_Changed).ConfigureAwait(false);
            }

            if (!needed)
                await GameEndedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Gaming pause: applying the settings failed.", ex);
        }
    }

    private async void Games_Changed(object? sender, GameAutoListener.ChangedEventArgs e)
    {
        try
        {
            if (e.Running)
                await GameStartedAsync().ConfigureAwait(false);
            else
                await GameEndedAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Gaming pause: handling a game change failed.", ex);
        }
    }

    /// <summary>A game started: pauses what the settings say (once; a second game changes nothing).</summary>
    internal async Task GameStartedAsync()
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_paused)
            {
                if (_paused.Count > 0)
                    return;
            }

            var keeps = _runningGames().Any(_gameKeepsExtras);
            var items = WhatToPause(_settings(), keeps);
            if (items.Count == 0)
            {
                if (keeps)
                    Log.Instance.Trace($"Gaming pause: a running game's profile keeps Indra's extras running.");
                return;
            }

            foreach (var item in items)
            {
                try
                {
                    await _actions[item].Pause().ConfigureAwait(false);
                    lock (_paused)
                        _paused.Add(item);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Gaming pause: pausing {item} failed.", ex);
                }
            }

            var paused = PausedNow;
            Log.Instance.Trace($"Gaming pause: paused while a game runs: {string.Join(", ", paused)}.");
            if (paused.Count > 0)
                Paused?.Invoke(this, paused);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    /// <summary>The last game ended (or the pause was switched off): starts again what was paused.</summary>
    internal async Task GameEndedAsync()
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            List<GamingPauseItem> toResume;
            lock (_paused)
            {
                toResume = [.. _paused];
                _paused.Clear();
            }

            foreach (var item in toResume)
            {
                try
                {
                    await _actions[item].Resume().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    Log.Instance.Trace($"Gaming pause: starting {item} again failed.", ex);
                }
            }

            if (toResume.Count > 0)
                Log.Instance.Trace($"Gaming pause: started again: {string.Join(", ", toResume)}.");
        }
        finally
        {
            _oneAtATime.Release();
        }
    }
}
