using System;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using Microsoft.Win32;

namespace LenovoLegionToolkit.Lib.Listeners;

/// <summary>
/// Display settings changes (resolution, refresh rate, HDR, a display coming or going). Windows raises the event on the
/// thread that subscribed, which is the UI thread; the display lookup that follows took up to half a second there
/// (444 and 532 ms in the 29–30 Nov logs), freezing the window and, through the keyboard hook, every key press. Since
/// 30 Nov the event only starts the work: the lookup and <see cref="Changed"/> run on a worker, one change at a time.
/// </summary>
public class DisplayConfigurationListener : IListener<DisplayConfigurationListener.ChangedEventArgs>
{
    public class ChangedEventArgs : EventArgs
    {
        public bool? HDR { get; init; }
    }

    private readonly Func<Task<bool?>> _readHdr;
    private readonly SemaphoreSlim _oneAtATime = new(1, 1);
    private bool _started;

    public DisplayConfigurationListener() : this(ReadHdrAsync) { }

    /// <summary>For tests: how the HDR state is read.</summary>
    internal DisplayConfigurationListener(Func<Task<bool?>> readHdr) => _readHdr = readHdr;

    public bool? IsHDROn { get; private set; }

    public event EventHandler<ChangedEventArgs>? Changed;

    public async Task StartAsync()
    {
        if (_started)
            return;

        // Subscribed first (a change during the first read isn't missed); the first read goes through the same gate.
        _started = true;
        SystemEvents.DisplaySettingsChanged += SystemEvents_DisplaySettingsChanged;

        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            IsHDROn = await SafeReadHdrAsync().ConfigureAwait(false);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    public Task StopAsync()
    {
        SystemEvents.DisplaySettingsChanged -= SystemEvents_DisplaySettingsChanged;
        _started = false;

        IsHDROn = null;

        return Task.CompletedTask;
    }

    private void SystemEvents_DisplaySettingsChanged(object? sender, EventArgs e) => OnDisplaySettingsChanged();

    /// <summary>What the event does on the UI thread: only cheap work; the lookup runs on a worker. Returns at once.</summary>
    internal Task OnDisplaySettingsChanged()
    {
        Log.Instance.Trace($"Event received.");

        // Cheap: the next lookup starts again.
        InternalDisplay.SetNeedsRefresh();
        return Task.Run(HandleChangeAsync);
    }

    /// <summary>One display change: the HDR state is read again and <see cref="Changed"/> raised, never two at once.</summary>
    internal async Task HandleChangeAsync()
    {
        await _oneAtATime.WaitAsync().ConfigureAwait(false);
        try
        {
            var previousIsHDROn = IsHDROn;
            IsHDROn = await SafeReadHdrAsync().ConfigureAwait(false);
            var changed = previousIsHDROn != IsHDROn;

            Changed?.Invoke(this, new() { HDR = changed ? IsHDROn : null });
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Handling a display change failed.", ex);
        }
        finally
        {
            _oneAtATime.Release();
        }
    }

    private async Task<bool?> SafeReadHdrAsync()
    {
        try
        {
            return await _readHdr().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Failed to get HDR status. Assuming unavailable.", ex);
            return null;
        }
    }

    private static async Task<bool?> ReadHdrAsync() =>
        (await InternalDisplay.GetAsync().ConfigureAwait(false))?.GetAdvancedColorInfo().HighDynamicRangeEnabled;
}
