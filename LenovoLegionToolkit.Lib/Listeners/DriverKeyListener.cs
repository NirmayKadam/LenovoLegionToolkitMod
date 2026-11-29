using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Features.WhiteKeyboardBacklight;
using LenovoLegionToolkit.Lib.Messaging;
using LenovoLegionToolkit.Lib.Messaging.Messages;
using LenovoLegionToolkit.Lib.SoftwareDisabler;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;
using System;
using System.Threading;
using System.Threading.Tasks;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace LenovoLegionToolkit.Lib.Listeners;

public class DriverKeyListener(
    FnKeysDisabler fnKeysDisabler,
    MicrophoneFeature microphoneFeature,
    TouchpadLockWmiFeature touchpadLockWmiFeature,
    WhiteKeyboardBacklightFeature whiteKeyboardBacklightFeature)
    : IListener<DriverKeyListener.ChangedEventArgs>
{
    public class ChangedEventArgs(DriverKey driverKey, uint rawValue) : EventArgs
    {
        public DriverKey DriverKey { get; } = driverKey;
        public uint RawValue { get; } = rawValue;
    }

    public bool DiscoveryMode { get; set; }

    public Func<DriverKey, Task<bool>>? CustomKeyHandler { get; set; }

    public event EventHandler<ChangedEventArgs>? Changed;

    private CancellationTokenSource? _cancellationTokenSource;
    private Task? _listenTask;

    public Task StartAsync()
    {
        if (_listenTask is not null)
            return Task.CompletedTask;

        _cancellationTokenSource = new();
        var token = _cancellationTokenSource.Token;
        // A thread of its own: it waits for key presses for the whole run, and on a shared pool thread it took one
        // away from all of Indra's other background work.
        _listenTask = Task.Factory.StartNew(() => Listen(token), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        if (_cancellationTokenSource is not null)
            await _cancellationTokenSource.CancelAsync().ConfigureAwait(false);

        _cancellationTokenSource = null;

        if (_listenTask is not null)
            await _listenTask.ConfigureAwait(false);

        _listenTask = null;
    }

    /// <summary>
    /// The wait loop, on its own thread. Each key press is handled before the next wait (as before); the handling
    /// itself is asynchronous, and this thread waits for it.
    /// </summary>
    private void Listen(CancellationToken token)
    {
        try
        {
            // Not disposed on purpose: the driver keeps this handle to signal key presses, and a closed handle's number
            // could be reused by something else that the driver would then signal.
            var resetEvent = new ManualResetEvent(false);
            var setHandleResult = BindListener(resetEvent);
            if (!setHandleResult)
                PInvokeExtensions.ThrowIfWin32Error("DeviceIoControl, setHandleResult");

            if (!GetValue(out _)) // Clear register
                Log.Instance.Trace($"Couldn't clear the key register; the first key press may be read twice.");

            while (true)
            {
                WaitHandle.WaitAny([resetEvent, token.WaitHandle]);

                token.ThrowIfCancellationRequested();

                // Reset before reading, not after handling: a key pressed while this one is handled (a microphone
                // toggle takes a moment) signals again, and that signal must not be wiped.
                resetEvent.Reset();

                try
                {
                    HandleKeyPressAsync().GetAwaiter().GetResult();
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One failed key press used to end listening until Indra restarted; the next press is read again.
                    Log.Instance.Trace($"Handling a key press failed; still listening.", ex);
                    token.WaitHandle.WaitOne(TimeSpan.FromMilliseconds(250));
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (ThreadAbortException) { }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Unknown error.", ex);
        }
    }

    private async Task HandleKeyPressAsync()
    {
        if (await fnKeysDisabler.GetStatusAsync().ConfigureAwait(false) == SoftwareStatus.Enabled)
        {
            Log.Instance.Trace($"Ignoring, FnKeys are enabled.");
            return;
        }

        var getValueResult = GetValue(out var value);
        if (!getValueResult)
            PInvokeExtensions.ThrowIfWin32Error("DeviceIoControl, getValueResult");

        var key = (DriverKey)value;
        Log.Instance.Trace($"Event received. [key={key}, value={value}]");

        if (!DiscoveryMode)
            await OnChangedAsync(key).ConfigureAwait(false);
        Changed?.Invoke(this, new(key, value));
    }

    private async Task OnChangedAsync(DriverKey value)
    {
        try
        {
            var remaining = (uint)value;

            foreach (DriverKey flag in Enum.GetValues<DriverKey>())
            {
                if (!value.HasFlag(flag))
                    continue;

                remaining &= ~(uint)flag;
                await DispatchAsync(flag).ConfigureAwait(false);
            }

            for (var bit = 1u; bit != 0; bit <<= 1)
            {
                if ((remaining & bit) == 0)
                    continue;

                await DispatchAsync((DriverKey)bit).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't handle key press. [value={value}]", ex);
        }
    }

    private async Task DispatchAsync(DriverKey flag)
    {
        if (flag is DriverKey.FnF10 && touchpadLockWmiFeature.ConsumeExpectedEcho())
        {
            Log.Instance.Trace($"Suppressed. [key={flag}]");
            return;
        }
        if (CustomKeyHandler is not null && await CustomKeyHandler(flag).ConfigureAwait(false))
            return;

        await RunBuiltInAsync(flag).ConfigureAwait(false);
    }

    private async Task RunBuiltInAsync(DriverKey key)
    {
        switch (key)
        {
            case DriverKey.FnQ:
                MessagingCenter.Publish(new DriverKeyPressedMessage(key));
                break;
            case DriverKey.FnF4:
                await ToggleMicrophoneAsync().ConfigureAwait(false);
                break;
            case DriverKey.FnF8:
                ToggleAirplaneMode();
                break;
            case DriverKey.FnF10:
                await NotifyTouchpadLockAsync().ConfigureAwait(false);
                break;
            case DriverKey.FnSpace:
                await NotifyWhiteBacklightAsync().ConfigureAwait(false);
                break;
        }
    }

    private static void ToggleAirplaneMode()
    {
        var isAirplaneModeOn = AirplaneMode.Toggle();
        MessagingCenter.Publish(new NotificationMessage(
            isAirplaneModeOn ? NotificationType.AirplaneModeOn : NotificationType.AirplaneModeOff));
    }

    private async Task ToggleMicrophoneAsync()
    {
        if (!await microphoneFeature.IsSupportedAsync().ConfigureAwait(false))
            return;

        var currentState = await microphoneFeature.GetStateAsync().ConfigureAwait(false);
        var isCurrentlyOn = currentState == MicrophoneState.On;

        var newState = isCurrentlyOn ? MicrophoneState.Off : MicrophoneState.On;
        var notification = isCurrentlyOn ? NotificationType.MicrophoneOff : NotificationType.MicrophoneOn;

        await microphoneFeature.SetStateAsync(newState).ConfigureAwait(false);
        MessagingCenter.Publish(new NotificationMessage(notification));

        await SpecialKeyLedHelper.SetLedAsync(isCurrentlyOn ? SpecialKeyLedState.MicrophoneOn : SpecialKeyLedState.MicrophoneOff).ConfigureAwait(false);
    }

    private async Task NotifyTouchpadLockAsync()
    {
        if (!await touchpadLockWmiFeature.IsSupportedAsync().ConfigureAwait(false))
            return;
        var status = await touchpadLockWmiFeature.GetStateAsync().ConfigureAwait(false);
        MessagingCenter.Publish(status == TouchpadLockState.Off
            ? new NotificationMessage(NotificationType.TouchpadOn)
            : new NotificationMessage(NotificationType.TouchpadOff));
    }

    private async Task NotifyWhiteBacklightAsync()
    {
        if (await whiteKeyboardBacklightFeature.IsSupportedAsync().ConfigureAwait(false))
        {
            var state = await whiteKeyboardBacklightFeature.GetStateAsync().ConfigureAwait(false);
            MessagingCenter.Publish(state == WhiteKeyboardBacklightState.Off
                ? new NotificationMessage(NotificationType.WhiteKeyboardBacklightOff, state.GetDisplayName())
                : new NotificationMessage(NotificationType.WhiteKeyboardBacklightChanged, state.GetDisplayName()));
            return;
        }

        MessagingCenter.Publish(new NotificationMessage(NotificationType.WhiteKeyboardBacklightChangedSpecial));
    }

    /// <summary>
    /// The driver reads 16 bytes; the wait handle goes in the first 4, as it always has. The buffer used to be a single
    /// 4-byte value, so the driver also read 12 bytes of whatever was next on the stack; they are now zero.
    /// </summary>
    private static unsafe bool BindListener(WaitHandle waitHandle)
    {
        const int bufferSize = 16;
        var buffer = stackalloc uint[bufferSize / sizeof(uint)];
        new Span<uint>(buffer, bufferSize / sizeof(uint)).Clear();
        buffer[0] = (uint)waitHandle.SafeWaitHandle.DangerousGetHandle();

        return PInvoke.DeviceIoControl(new HANDLE(Drivers.GetEnergy().DangerousGetHandle()),
            Drivers.IOCTL_KEY_WAIT_HANDLE,
            buffer,
            bufferSize,
            null,
            0,
            null,
            null);
    }

    private static unsafe bool GetValue(out uint value)
    {
        uint inBuff = 0;
        uint outBuff = 0;
        var result = PInvoke.DeviceIoControl(new HANDLE(Drivers.GetEnergy().DangerousGetHandle()),
            Drivers.IOCTL_KEY_VALUE,
            &inBuff,
            4,
            &outBuff,
            4,
            null,
            null);
        value = outBuff;
        return result;
    }
}
