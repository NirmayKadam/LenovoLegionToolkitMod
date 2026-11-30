using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.System.Power;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using LenovoLegionToolkit.Lib.Controllers;
using LenovoLegionToolkit.Lib.Extensions;
using LenovoLegionToolkit.Lib.Features;
using LenovoLegionToolkit.Lib.Features.Hybrid.Notify;
using LenovoLegionToolkit.Lib.Messaging;
using LenovoLegionToolkit.Lib.Messaging.Messages;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.Listeners;

public class NativeWindowsMessageListener : NativeWindow, IListener<NativeWindowsMessageListener.ChangedEventArgs>
{
    private const uint WM_APP_CHECK_CAPS = PInvoke.WM_APP + 0;
    private const uint WM_APP_CHECK_NUMLOCK = PInvoke.WM_APP + 1;

    public class ChangedEventArgs(NativeWindowsMessage message, object? data = null) : EventArgs
    {
        public NativeWindowsMessage Message { get; } = message;
        public object? Data { get; } = data;
    }

    private readonly IMainThreadDispatcher _mainThreadDispatcher;
    private readonly DGPUNotify? _dgpuNotify;
    private readonly SmartFnLockController? _smartFnLockController;
    private readonly PowerModeFeature? _powerModeFeature;
    private readonly Func<bool> _isKeyboardHookWanted;

    private readonly HOOKPROC _kbProc;

    /// <summary>Game-safe mode has the keyboard hook removed (see <see cref="SetKeyboardHookSuspendedAsync"/>).</summary>
    private bool _keyboardHookSuspended;

    private readonly TaskCompletionSource _isMonitorOnTaskCompletionSource = new();
    private readonly TaskCompletionSource _isLidOpenTaskCompletionSource = new();

    private HDEVNOTIFY _deviceNotificationHandle;
    private HPOWERNOTIFY _consoleDisplayStateNotificationHandle;
    private HPOWERNOTIFY _lidSwitchStateChangeNotificationHandle;
    private HPOWERNOTIFY _powerSavingStateChangeNotificationHandle;
    // The keyboard hook runs on a thread of its own (30 Nov): on the UI thread, a busy UI delayed every key press.
    private readonly LowLevelHookThread _kbHookThread;

    private bool _lastCapslockState;
    private bool _lastNumlockState;

    public bool IsMonitorOn { get; private set; }
    public bool IsLidOpen { get; private set; }

    public event EventHandler<ChangedEventArgs>? Changed;

    public NativeWindowsMessageListener(IMainThreadDispatcher mainThreadDispatcher, DGPUNotify dgpuNotify, SmartFnLockController smartFnLockController, PowerModeFeature powerModeFeature,
        NotificationSettings notificationSettings, ApplicationSettings applicationSettings)
        : this(mainThreadDispatcher, dgpuNotify, smartFnLockController, powerModeFeature, () => IsKeyboardHookNeeded(
            notificationSettings.Store.DontShowNotifications,
            notificationSettings.Store.Notifications.CapsLock,
            notificationSettings.Store.Notifications.NumLock,
            applicationSettings.Store.SmartFnLockFlags != 0))
    { }

    /// <summary>
    /// For tests: whether the keyboard hook is wanted is supplied by the caller, and the dGPU, Smart Fn Lock and power
    /// mode parts can be left out (they are only used when their events arrive).
    /// </summary>
    internal NativeWindowsMessageListener(IMainThreadDispatcher mainThreadDispatcher, DGPUNotify? dgpuNotify, SmartFnLockController? smartFnLockController, PowerModeFeature? powerModeFeature,
        Func<bool> isKeyboardHookWanted)
    {
        _mainThreadDispatcher = mainThreadDispatcher;
        _dgpuNotify = dgpuNotify;
        _smartFnLockController = smartFnLockController;
        _powerModeFeature = powerModeFeature;
        _isKeyboardHookWanted = isKeyboardHookWanted;

        ReadLockKeyStates();
        _kbProc = LowLevelKeyboardProc;
        _kbHookThread = new LowLevelHookThread(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _kbProc, "Keyboard hook (lock keys, Smart Fn Lock)");
    }

    /// <summary>
    /// The system-wide keyboard hook is only for the Caps Lock / Num Lock pop-ups and Smart Fn Lock. It runs on the UI
    /// thread, so every key press in every app passed through it even with both off; and when the UI thread was busy
    /// for too long, Windows removed the hook without a word.
    /// </summary>
    internal static bool IsKeyboardHookNeeded(bool notificationsOff, bool capsLockNotification, bool numLockNotification, bool smartFnLockOn) =>
        smartFnLockOn || (!notificationsOff && (capsLockNotification || numLockNotification));

    /// <summary>Whether the keyboard hook is installed right now.</summary>
    internal bool IsKeyboardHookInstalled => _kbHookThread.IsRunning;

    private void ReadLockKeyStates()
    {
        _lastCapslockState = (PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_CAPITAL) & 0x1) != 0;
        _lastNumlockState = (PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_NUMLOCK) & 0x1) != 0;
    }

    public async Task TurnOffMonitorAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        await _mainThreadDispatcher.DispatchAsync(() =>
        {
            PInvoke.SendMessage(new HWND(Handle), PInvoke.WM_SYSCOMMAND, new WPARAM(PInvoke.SC_MONITORPOWER), new LPARAM(2));
            return Task.CompletedTask;
        }).ConfigureAwait(false);
    }

    public Task StartAsync() => _mainThreadDispatcher.DispatchAsync(() =>
    {
        // A second start would open a second window and register everything twice.
        if (Handle != IntPtr.Zero)
            return Task.CompletedTask;

        CreateHandle(new CreateParams
        {
            Caption = "LenovoLegionToolkit_MessageWindow",
            Parent = new IntPtr(-3)
        });

        UpdateKeyboardHook();

        _deviceNotificationHandle = RegisterDeviceNotification(Handle);
        _consoleDisplayStateNotificationHandle = RegisterPowerNotification(PInvoke.GUID_CONSOLE_DISPLAY_STATE);
        _lidSwitchStateChangeNotificationHandle = RegisterPowerNotification(PInvoke.GUID_LIDSWITCH_STATE_CHANGE);
        _powerSavingStateChangeNotificationHandle = RegisterPowerNotification(PInvoke.GUID_POWER_SAVING_STATUS);

        return EnsureInitializedAsync();
    });

    /// <summary>
    /// Removes (true) or restores (false) the keyboard hook used for the Caps Lock / Num Lock notifications,
    /// for game-safe mode. Device, display and lid notifications keep working: they don't use the hook.
    /// </summary>
    public async Task SetKeyboardHookSuspendedAsync(bool suspended)
    {
        var removed = false;
        await _mainThreadDispatcher.DispatchAsync(() =>
        {
            _keyboardHookSuspended = suspended;
            removed = UpdateKeyboardHook() == false;
            return Task.CompletedTask;
        }).ConfigureAwait(false);

        if (suspended || removed)
            await ReleaseSmartFnLockAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Installs or removes the keyboard hook to match the settings: call after the Caps Lock / Num Lock notification
    /// or Smart Fn Lock settings change.
    /// </summary>
    public async Task RefreshKeyboardHookAsync()
    {
        var removed = false;
        await _mainThreadDispatcher.DispatchAsync(() =>
        {
            removed = UpdateKeyboardHook() == false;
            return Task.CompletedTask;
        }).ConfigureAwait(false);

        if (removed)
            await ReleaseSmartFnLockAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// On the UI thread: installs the hook when it is wanted and not suspended, removes it otherwise. Returns true when
    /// it was installed now, false when it was removed now, null when nothing changed.
    /// </summary>
    private bool? UpdateKeyboardHook()
    {
        bool wanted;
        try
        {
            wanted = Handle != IntPtr.Zero && !_keyboardHookSuspended && _isKeyboardHookWanted();
        }
        catch (Exception ex)
        {
            // The settings couldn't be read: keep the features working, as before this check existed.
            Log.Instance.Trace($"Couldn't tell whether the keyboard hook is needed; keeping it on.", ex);
            wanted = Handle != IntPtr.Zero && !_keyboardHookSuspended;
        }

        if (wanted && !_kbHookThread.IsRunning)
        {
            // The lock keys may have changed while there was no hook: no pop-up for that change.
            ReadLockKeyStates();
            if (!_kbHookThread.Start())
                return null;
            Log.Instance.Trace($"Keyboard hook installed (Caps Lock / Num Lock pop-ups, Smart Fn Lock).");
            return true;
        }

        if (!wanted && _kbHookThread.IsRunning)
        {
            _kbHookThread.Stop();
            Log.Instance.Trace($"Keyboard hook removed. [suspended={_keyboardHookSuspended}]");
            return false;
        }

        return null;
    }

    public async Task StopAsync()
    {
        await _mainThreadDispatcher.DispatchAsync(() =>
        {
            _kbHookThread.Stop();

            if (_deviceNotificationHandle != default)
                PInvoke.UnregisterDeviceNotification(_deviceNotificationHandle);
            if (_consoleDisplayStateNotificationHandle != default)
                PInvoke.UnregisterPowerSettingNotification(_consoleDisplayStateNotificationHandle);
            if (_lidSwitchStateChangeNotificationHandle != default)
                PInvoke.UnregisterPowerSettingNotification(_lidSwitchStateChangeNotificationHandle);
            if (_powerSavingStateChangeNotificationHandle != default)
                PInvoke.UnregisterPowerSettingNotification(_powerSavingStateChangeNotificationHandle);

            // Every handle is cleared, so a second stop doesn't release them again.
            _deviceNotificationHandle = default;
            _consoleDisplayStateNotificationHandle = default;
            _lidSwitchStateChangeNotificationHandle = default;
            _powerSavingStateChangeNotificationHandle = default;

            // Destroyed, not just let go: ReleaseHandle left the hidden window behind.
            if (Handle != IntPtr.Zero)
                DestroyHandle();

            return Task.CompletedTask;
        }).ConfigureAwait(false);

        await ReleaseSmartFnLockAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Without the hook, Smart Fn Lock sees no more key releases: Fn Lock turned off for a held modifier is turned
    /// back on now. Bounded, so removing the hook (game-safe mode, shutdown) never waits long on the Fn Lock driver.
    /// </summary>
    private async Task ReleaseSmartFnLockAsync()
    {
        if (_smartFnLockController is null)
            return;

        try
        {
            await _smartFnLockController.KeysNoLongerSeenAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log.Instance.Trace($"Putting Fn Lock back took longer than 5 s; it carries on in the background.");
        }
    }

    protected override unsafe void WndProc(ref Message m)
    {
        if (m.Msg == PInvoke.WM_DEVICECHANGE && m.LParam != IntPtr.Zero)
        {
            ref var devBroadcastHdr = ref Unsafe.AsRef<DEV_BROADCAST_HDR>((void*)m.LParam);
            if (devBroadcastHdr.dbch_devicetype == DEV_BROADCAST_HDR_DEVICE_TYPE.DBT_DEVTYP_DEVICEINTERFACE)
            {
                ref var devBroadcastDeviceInterface = ref Unsafe.AsRef<DEV_BROADCAST_DEVICEINTERFACE_W>((void*)m.LParam);
                var length = ((int)devBroadcastDeviceInterface.dbcc_size - sizeof(DEV_BROADCAST_DEVICEINTERFACE_W)) / sizeof(char);
                var name = devBroadcastDeviceInterface.dbcc_name.AsSpan(length).ToString();

                var state = (uint)m.WParam.ToInt32();
                switch (state)
                {
                    case PInvoke.DBT_DEVICEARRIVAL:
                        {
                            Log.Instance.Trace($"Event received: Device Arrival [name={name}]");

                            OnDeviceConnected(name);
                            break;
                        }
                    case PInvoke.DBT_DEVICEREMOVECOMPLETE:
                        {
                            Log.Instance.Trace($"Event received: Device Removal Complete [name={name}]");

                            OnDeviceDisconnected(name);
                            break;
                        }
                }

                if (devBroadcastDeviceInterface.dbcc_classguid == PInvoke.GUID_DISPLAY_DEVICE_ARRIVAL)
                {
                    Log.Instance.Trace($"Event received: Display Device Changed");

                    OnDisplayDeviceChanged();
                }

                if (devBroadcastDeviceInterface.dbcc_classguid == PInvoke.GUID_DEVINTERFACE_MONITOR)
                {
                    HandleMonitorEvent(name, state);
                }
            }
        }

        if (m.Msg == PInvoke.WM_POWERBROADCAST && m.WParam == (IntPtr)PInvoke.PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
        {
            ref var str = ref Unsafe.AsRef<POWERBROADCAST_SETTING>((void*)m.LParam);

            if (str.PowerSetting == PInvoke.GUID_CONSOLE_DISPLAY_STATE)
            {
                var state = (PInvokeExtensions.CONSOLE_DISPLAY_STATE)str.Data[0];
                switch (state)
                {
                    case PInvokeExtensions.CONSOLE_DISPLAY_STATE.On:
                        {
                            Log.Instance.Trace($"Event received: Monitor On");

                            OnMonitorOn();
                            break;
                        }
                    case PInvokeExtensions.CONSOLE_DISPLAY_STATE.Off:
                        {
                            Log.Instance.Trace($"Event received: Monitor Off");

                            OnMonitorOff();
                            break;
                        }
                }
            }

            if (str.PowerSetting == PInvoke.GUID_LIDSWITCH_STATE_CHANGE)
            {
                var isOpened = str.Data[0] != 0;
                if (isOpened)
                {
                    Log.Instance.Trace($"Event received: Lid Opened");

                    OnLidOpened();
                }
                else
                {
                    Log.Instance.Trace($"Event received: Lid Closed");

                    OnLidClosed();
                }
            }

            if (str.PowerSetting == PInvoke.GUID_POWER_SAVING_STATUS && str.Data[0] == 0)
            {
                Log.Instance.Trace($"Event received: Battery Saver disabled");

                OnBatterySaverDisabled();
            }
        }

        if (m.Msg == WM_APP_CHECK_CAPS)
        {
            var isOn = (PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_CAPITAL) & 0x1) != 0;
            if (isOn != _lastCapslockState)
            {
                _lastCapslockState = isOn;
                var type = isOn ? NotificationType.CapsLockOn : NotificationType.CapsLockOff;
                MessagingCenter.Publish(new NotificationMessage(type));
            }
        }

        if (m.Msg == WM_APP_CHECK_NUMLOCK)
        {
            var isOn = (PInvoke.GetKeyState((int)VIRTUAL_KEY.VK_NUMLOCK) & 0x1) != 0;
            if (isOn != _lastNumlockState)
            {
                _lastNumlockState = isOn;
                var type = isOn ? NotificationType.NumLockOn : NotificationType.NumLockOff;
                MessagingCenter.Publish(new NotificationMessage(type));
            }
        }

        base.WndProc(ref m);
    }

    public async Task EnsureInitializedAsync()
    {
        var delayTask = Task.Delay(TimeSpan.FromSeconds(3));
        var task = Task.WhenAll(
            _isMonitorOnTaskCompletionSource.Task,
            _isLidOpenTaskCompletionSource.Task
        );

        var completed = await Task.WhenAny(task, delayTask).ConfigureAwait(false);

        if (completed == delayTask)
        {
            Log.Instance.Trace($"Delay expired, state might be inconsistent! [IsMonitorOn={IsMonitorOn}, IsLidOpen={IsLidOpen}]");
        }
    }

    private void HandleMonitorEvent(string name, uint state)
    {
        Task.Run(async () =>
        {
            try
            {
                var id = await InternalDisplay.GetAsync().ConfigureAwait(false);
                var isExternal = !name.Equals(id?.DevicePath, StringComparison.Ordinal);

                switch (state)
                {
                    case PInvoke.DBT_DEVICEARRIVAL:
                    {
                        Log.Instance.Trace($"Event received: Monitor Connected");
                        OnMonitorConnected(isExternal);
                        break;
                    }
                    case PInvoke.DBT_DEVICEREMOVECOMPLETE:
                    {
                        Log.Instance.Trace($"Event received: Monitor Disconnected");
                        OnMonitorDisconnected(isExternal);
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"Error handling monitor event", ex);
            }
        });
    }

    private void OnMonitorOn()
    {
        IsMonitorOn = true;
        _isMonitorOnTaskCompletionSource.TrySetResult();

        RaiseChanged(NativeWindowsMessage.MonitorOn);
    }

    private void OnMonitorOff()
    {
        IsMonitorOn = false;
        _isMonitorOnTaskCompletionSource.TrySetResult();

        RaiseChanged(NativeWindowsMessage.MonitorOff);
    }

    private void OnLidOpened()
    {
        IsLidOpen = true;
        _isLidOpenTaskCompletionSource.TrySetResult();

        RaiseChanged(NativeWindowsMessage.LidOpened);
    }

    private void OnLidClosed()
    {
        IsLidOpen = false;
        _isLidOpenTaskCompletionSource.TrySetResult();

        RaiseChanged(NativeWindowsMessage.LidClosed);
    }

    private void OnBatterySaverDisabled()
    {
        if (_powerModeFeature is not { } powerModeFeature)
            return;

        Task.Run(() => powerModeFeature.EnsureCorrectWindowsPowerSettingsAreSetAsync()).Forget("Re-applying the Windows power settings after battery saver turned off");
    }

    private void OnDeviceConnected(string name)
    {
        if (!string.IsNullOrEmpty(name) &&
            name.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase))
        {
            if (Log.Instance.IsTraceEnabled)
                Log.Instance.Trace($"NVIDIA GPU device arrival detected. Resetting NVAPI cache. [device={name}]");
            NVAPI.SetCache(null);
            NVAPI.IsInitialized = false;
        }

        RaiseChanged(NativeWindowsMessage.DeviceConnected, ConvertDeviceNameToDeviceInstanceId(name));
    }

    private void OnDeviceDisconnected(string name)
    {
        RaiseChanged(NativeWindowsMessage.DeviceDisconnected, ConvertDeviceNameToDeviceInstanceId(name));
    }

    private void OnMonitorConnected(bool isExternal)
    {
        if (isExternal)
            RaiseChanged(NativeWindowsMessage.ExternalMonitorConnected);
    }

    private void OnMonitorDisconnected(bool isExternal)
    {
        if (isExternal)
            RaiseChanged(NativeWindowsMessage.ExternalMonitorDisconnected);
    }

    private void OnDisplayDeviceChanged()
    {
        if (_dgpuNotify is { } dgpuNotify)
        {
            Task.Run(async () =>
            {
                if (await dgpuNotify.IsSupportedAsync().ConfigureAwait(false))
                    await dgpuNotify.NotifyAsync().ConfigureAwait(false);
            }).Forget("Telling the dGPU about a display change");
        }

        RaiseChanged(NativeWindowsMessage.DisplayDeviceChanged);
    }

    private void RaiseChanged(NativeWindowsMessage message, object? data = null) => Changed?.Invoke(this, new ChangedEventArgs(message, data));

    private unsafe LRESULT LowLevelKeyboardProc(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode != PInvoke.HC_ACTION)
            return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);

        // Runs on the hook's own thread: nothing here touches the UI (the lock-key checks are posted to this window),
        // and nothing may escape (an exception can't pass back through Windows to the hook's caller).
        try
        {
            ref var kbStruct = ref Unsafe.AsRef<KBDLLHOOKSTRUCT>((void*)lParam.Value);

            _smartFnLockController?.OnKeyboardEvent(wParam.Value, kbStruct);

            if (wParam.Value == PInvoke.WM_KEYUP)
            {
                if (kbStruct.vkCode == (ulong)VIRTUAL_KEY.VK_CAPITAL)
                    PInvoke.PostMessage(new HWND(Handle), WM_APP_CHECK_CAPS, 0, 0);

                if (kbStruct.vkCode == (ulong)VIRTUAL_KEY.VK_NUMLOCK)
                    PInvoke.PostMessage(new HWND(Handle), WM_APP_CHECK_NUMLOCK, 0, 0);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Keyboard hook: handling a key failed.", ex);
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    private static unsafe HDEVNOTIFY RegisterDeviceNotification(IntPtr handle)
    {
        var ptr = IntPtr.Zero;
        try
        {
            var str = new DEV_BROADCAST_DEVICEINTERFACE_W();
            str.dbcc_size = (uint)Marshal.SizeOf(str);
            str.dbcc_devicetype = (uint)DEV_BROADCAST_HDR_DEVICE_TYPE.DBT_DEVTYP_DEVICEINTERFACE;
            ptr = Marshal.AllocHGlobal(Marshal.SizeOf(str));
            Marshal.StructureToPtr(str, ptr, true);
            return PInvoke.RegisterDeviceNotification(new HANDLE(handle),
                ptr.ToPointer(),
                REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_WINDOW_HANDLE | REGISTER_NOTIFICATION_FLAGS.DEVICE_NOTIFY_ALL_INTERFACE_CLASSES);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private unsafe HPOWERNOTIFY RegisterPowerNotification(Guid guid)
    {
        return PInvoke.RegisterPowerSettingNotification(new HANDLE(Handle), &guid, 0);
    }

    private static string? ConvertDeviceNameToDeviceInstanceId(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return null;

        var parts = name.Split('#');
        if (parts.Length < 3)
            return null;

        var part1 = parts[0].TrimStart('\\', '?');
        var part2 = parts[1].Replace('#', '\\');
        var part3 = parts[2];
        return $@"{part1}\{part2}\{part3}".ToUpperInvariant();
    }
}
