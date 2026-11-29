using System;
using System.Management;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.System.Management;

/// <summary>
/// A WMI event watcher that comes back by itself. Windows can stop a watcher on its own (the WMI service restarted, a
/// provider was unloaded); before, the listener behind it (Fn+Q, special keys, lighting, program starts, the system
/// theme) then went silent until Indra restarted, without a log line. Now the stop is logged once and the watcher is
/// started again after a growing wait (<see cref="RestartDelay"/>). A watcher that fails to start is released.
/// </summary>
internal sealed class ResilientEventWatcher : IDisposable
{
    private readonly Func<ManagementEventWatcher> _create;
    private readonly Action<EventArrivedEventArgs> _onEvent;
    private readonly string _what;
    private readonly object _lock = new();
    private readonly RepeatedErrorFilter _stopErrors = new();

    private ManagementEventWatcher? _watcher;
    private int _restartAttempt;
    private bool _disposed;

    private ResilientEventWatcher(Func<ManagementEventWatcher> create, Action<EventArrivedEventArgs> onEvent, string what)
    {
        _create = create;
        _onEvent = onEvent;
        _what = what;
    }

    /// <summary>Creates and starts the watcher. Throws, with nothing left behind, when it can't start.</summary>
    public static ResilientEventWatcher Start(Func<ManagementEventWatcher> create, Action<EventArrivedEventArgs> onEvent, string what)
    {
        var resilient = new ResilientEventWatcher(create, onEvent, what);
        lock (resilient._lock)
            resilient._watcher = resilient.CreateAndStart();
        return resilient;
    }

    /// <summary>The wait before restart number <paramref name="attempt"/> (1 = first): 1, 2, 4 … seconds, at most a minute.</summary>
    internal static TimeSpan RestartDelay(int attempt) =>
        TimeSpan.FromSeconds(Math.Min(60, Math.Pow(2, Math.Clamp(attempt, 1, 7) - 1)));

    private ManagementEventWatcher CreateAndStart()
    {
        var watcher = _create();
        try
        {
            watcher.EventArrived += Watcher_EventArrived;
            watcher.Stopped += Watcher_Stopped;
            watcher.Start();
            return watcher;
        }
        catch
        {
            watcher.EventArrived -= Watcher_EventArrived;
            watcher.Stopped -= Watcher_Stopped;
            watcher.Dispose();
            throw;
        }
    }

    // Runs on a WMI thread: an exception escaping here would end the whole app.
    private void Watcher_EventArrived(object sender, EventArrivedEventArgs e)
    {
        try
        {
            lock (_lock)
            {
                if (_restartAttempt > 0)
                    Log.Instance.Trace($"WMI watcher working again. [{_what}]");
                _restartAttempt = 0;
                _stopErrors.Reset();
            }

            _onEvent(e);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Handling a WMI event failed. [{_what}]", ex);
        }
    }

    private void Watcher_Stopped(object sender, StoppedEventArgs e)
    {
        int attempt;
        lock (_lock)
        {
            // Stopped by Dispose, or an old watcher already replaced: nothing to do.
            if (_disposed || !ReferenceEquals(sender, _watcher))
                return;

            attempt = ++_restartAttempt;
            if (_stopErrors.ShouldLog(e.Status.ToString()))
                Log.Instance.Trace($"WMI watcher stopped by Windows; starting it again. [status={e.Status}, {_what}]");
        }

        _ = RestartAsync(sender, attempt);
    }

    private async Task RestartAsync(object stopped, int attempt)
    {
        await Task.Delay(RestartDelay(attempt)).ConfigureAwait(false);

        ManagementEventWatcher? old;
        lock (_lock)
        {
            if (_disposed || !ReferenceEquals(stopped, _watcher))
                return;

            old = _watcher;
            _watcher = null;
        }

        // Released outside the lock: stopping a watcher may wait for an event handler that is waiting for the lock.
        Release(old);

        lock (_lock)
        {
            if (_disposed)
                return;

            try
            {
                _watcher = CreateAndStart();
                return;
            }
            catch (Exception ex)
            {
                if (_stopErrors.ShouldLog(ex.Message))
                    Log.Instance.Trace($"Starting the WMI watcher again failed; trying again later. [{_what}]", ex);
                attempt = ++_restartAttempt;
            }
        }

        // Nothing is running now: no Stopped event will come, so the next try is scheduled here.
        await RetryWithoutWatcherAsync(attempt).ConfigureAwait(false);
    }

    private async Task RetryWithoutWatcherAsync(int attempt)
    {
        while (true)
        {
            await Task.Delay(RestartDelay(attempt)).ConfigureAwait(false);

            lock (_lock)
            {
                if (_disposed || _watcher is not null)
                    return;

                try
                {
                    _watcher = CreateAndStart();
                    Log.Instance.Trace($"WMI watcher started again. [{_what}]");
                    return;
                }
                catch (Exception ex)
                {
                    if (_stopErrors.ShouldLog(ex.Message))
                        Log.Instance.Trace($"Starting the WMI watcher again failed; trying again later. [{_what}]", ex);
                    attempt = ++_restartAttempt;
                }
            }
        }
    }

    private void Release(ManagementEventWatcher? watcher)
    {
        if (watcher is null)
            return;

        watcher.EventArrived -= Watcher_EventArrived;
        watcher.Stopped -= Watcher_Stopped;
        try
        {
            watcher.Stop();
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Stopping a WMI watcher failed. [{_what}]", ex);
        }

        watcher.Dispose();
    }

    public void Dispose()
    {
        ManagementEventWatcher? watcher;
        lock (_lock)
        {
            if (_disposed)
                return;

            _disposed = true;
            watcher = _watcher;
            _watcher = null;
        }

        // Outside the lock, for the same reason as in RestartAsync.
        Release(watcher);
    }
}
