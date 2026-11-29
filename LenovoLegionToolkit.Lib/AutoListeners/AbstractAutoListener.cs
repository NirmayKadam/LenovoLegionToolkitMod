using System;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;
using NeoSmart.AsyncLock;

namespace LenovoLegionToolkit.Lib.AutoListeners;

public abstract class AbstractAutoListener<TEventArgs> : IAutoListener<TEventArgs> where TEventArgs : EventArgs
{
    private readonly AsyncLock _startStopLock = new();

    private bool _started;

    private event EventHandler<TEventArgs>? Changed;

    public async Task SubscribeChangedAsync(EventHandler<TEventArgs> eventHandler)
    {
        Changed += eventHandler;
        await StartStopAsync().ConfigureAwait(false);
    }

    public async Task UnsubscribeChangedAsync(EventHandler<TEventArgs> eventHandler)
    {
        Changed -= eventHandler;
        await StartStopAsync().ConfigureAwait(false);
    }

    public async Task RestartAsync()
    {
        using (await _startStopLock.LockAsync().ConfigureAwait(false))
        {
            if (!_started)
            {
                OnNoRestart();
                return;
            }

            Log.Instance.Trace($"Restarting... [type={GetType().Name}]");
            await StopInternalAsync().ConfigureAwait(false);
            await StartInternalAsync().ConfigureAwait(false);
            Log.Instance.Trace($"Restarted. [type={GetType().Name}]");
        }
    }

    private async Task StartStopAsync()
    {
        using (await _startStopLock.LockAsync().ConfigureAwait(false))
        {
            var subscribers = Changed?.GetInvocationList().Length ?? 0;

            Log.Instance.Trace($"Subscribers: {subscribers}. [type={GetType().Name}]");

            var wasStarted = _started;
            if (subscribers > 0)
                await StartInternalAsync().ConfigureAwait(false);
            else
                await StopInternalAsync().ConfigureAwait(false);

            if (wasStarted == _started)
                OnNoRestart();
        }
    }

    /// <summary>A subscribe, unsubscribe or restart that neither started nor stopped the listener (others still use it).</summary>
    protected virtual void OnNoRestart() { }

    private async Task StartInternalAsync()
    {
        if (_started)
        {
            Log.Instance.Trace($"Already started. [type={GetType().Name}]");

            return;
        }

        Log.Instance.Trace($"Starting... [type={GetType().Name}]");

        try
        {
            await StartAsync().ConfigureAwait(false);
        }
        catch (Exception startError)
        {
            // A start that failed half-way left its subscriptions and holds behind, and the next try added them again.
            Log.Instance.Trace($"Starting failed; undoing what was started. [type={GetType().Name}]", startError);
            try
            {
                await StopAsync().ConfigureAwait(false);
            }
            catch (Exception stopError)
            {
                Log.Instance.Trace($"Undoing a failed start failed too. [type={GetType().Name}]", stopError);
            }
            throw;
        }

        _started = true;

        Log.Instance.Trace($"Started. [type={GetType().Name}]");
    }

    private async Task StopInternalAsync()
    {
        if (!_started)
        {
            Log.Instance.Trace($"Already stopped. [type={GetType().Name}]");

            return;
        }

        Log.Instance.Trace($"Stopping... [type={GetType().Name}]");

        await StopAsync().ConfigureAwait(false);

        _started = false;

        Log.Instance.Trace($"Stopped. [type={GetType().Name}]");
    }

    protected abstract Task StartAsync();

    protected abstract Task StopAsync();

    /// <summary>
    /// Tells every listener, one by one. One that fails is logged and doesn't stop the others; and nothing escapes to
    /// the caller, which is usually a Windows event thread or the middle of a start or stop (game detection raised its
    /// "game running" change from there).
    /// </summary>
    protected void RaiseChanged(TEventArgs value)
    {
        if (Changed is not { } changed)
            return;

        foreach (var handler in changed.GetInvocationList())
        {
            try
            {
                ((EventHandler<TEventArgs>)handler)(this, value);
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"A listener failed. [type={GetType().Name}]", ex);
            }
        }
    }
}
