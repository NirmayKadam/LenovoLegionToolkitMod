using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.WindowsAndMessaging;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.Listeners;

public class KeyboardHookListener : NativeWindow, IListener<KeyboardHookListener.ChangedEventArgs>
{
    public class ChangedEventArgs(KeyboardKey key) : EventArgs
    {
        public KeyboardKey Key { get; } = key;
    }

    private readonly IMainThreadDispatcher _mainThreadDispatcher;
    private readonly HOOKPROC _hookProc;

    // On a thread of its own (30 Nov): on the UI thread, a busy UI delayed every key press on the PC.
    private readonly LowLevelHookThread _hookThread;
    private uint _downKeyboardKeyVk;

    public Func<KeyboardKey, Task<bool>>? CustomKeyHandler { get; set; }

    public Func<ConsumerControlKey, bool>? SuppressConsumerControlKey { get; set; }

    public Func<KeyboardKey, bool>? SuppressKeyboardKey { get; set; }

    public event EventHandler<ChangedEventArgs>? Changed;

    public KeyboardHookListener(IMainThreadDispatcher mainThreadDispatcher)
    {
        _mainThreadDispatcher = mainThreadDispatcher;
        _hookProc = HookProc;
        _hookThread = new LowLevelHookThread(WINDOWS_HOOK_ID.WH_KEYBOARD_LL, _hookProc, "Keyboard hook (extra keys)");
    }

    public Task StartAsync() => _mainThreadDispatcher.DispatchAsync(() =>
    {
        if (Handle != IntPtr.Zero)
            return Task.CompletedTask;

        CreateHandle(new CreateParams
        {
            Caption = "LenovoLegionToolkit_KeyboardHookListenerWindow",
            Parent = new IntPtr(-3)
        });

        if (!_hookThread.Start())
            Log.Instance.Trace($"Failed to install keyboard hook.");

        return Task.CompletedTask;
    });

    /// <summary>Removes the hook and closes the window (it used to only let go of the window, which stayed open).</summary>
    public Task StopAsync() => _mainThreadDispatcher.DispatchAsync(() =>
    {
        _hookThread.Stop();

        if (Handle != IntPtr.Zero)
            DestroyHandle();

        return Task.CompletedTask;
    });

    /// <summary>Whether the low-level keyboard hook is installed right now.</summary>
    public bool IsHookInstalled => _hookThread.IsRunning;

    private unsafe LRESULT HookProc(int nCode, WPARAM wParam, LPARAM lParam)
    {
        if (nCode != PInvoke.HC_ACTION)
            return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);

        // Runs on the hook's own thread. Only the "block this key?" decision is made here (Windows needs it now); the
        // event and the key's action are posted to the UI thread, as they ran there before. Nothing may escape: an
        // exception can't pass back through Windows to the hook's caller.
        try
        {
            ref var kbStruct = ref Unsafe.AsRef<KBDLLHOOKSTRUCT>((void*)lParam.Value);

            var consumerControlKey = GetConsumerControlKey(kbStruct.vkCode);

            if (consumerControlKey is { } cck && SuppressConsumerControlKey is not null && SuppressConsumerControlKey(cck))
                return new LRESULT(1);

            var keyboardKey = GetKeyboardKey(kbStruct.vkCode);

            if (keyboardKey is { } kk)
            {
                var suppress = SuppressKeyboardKey is not null && SuppressKeyboardKey(kk);

                if (wParam.Value == PInvoke.WM_KEYUP)
                {
                    if (_downKeyboardKeyVk == kbStruct.vkCode)
                        _downKeyboardKeyVk = 0;
                }
                else if (wParam.Value == PInvoke.WM_KEYDOWN && _downKeyboardKeyVk != kbStruct.vkCode)
                {
                    _downKeyboardKeyVk = kbStruct.vkCode;

                    Log.Instance.Trace($"Keyboard key detected. [key={kk}, suppress={suppress}]");

                    _ = _mainThreadDispatcher.DispatchAsync(() =>
                    {
                        Changed?.Invoke(this, new(kk));
                        return HandleAsync(kk);
                    });
                }

                if (suppress)
                    return new LRESULT(1);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Keyboard hook: handling a key failed.", ex);
        }

        return PInvoke.CallNextHookEx(HHOOK.Null, nCode, wParam, lParam);
    }

    private static ConsumerControlKey? GetConsumerControlKey(uint vkCode) => vkCode switch
    {
        (uint)VIRTUAL_KEY.VK_VOLUME_MUTE => ConsumerControlKey.FnF1,
        (uint)VIRTUAL_KEY.VK_VOLUME_DOWN => ConsumerControlKey.FnF2,
        (uint)VIRTUAL_KEY.VK_VOLUME_UP => ConsumerControlKey.FnF3,
        (uint)VIRTUAL_KEY.VK_LAUNCH_APP2 => ConsumerControlKey.FnF12,
        (uint)VIRTUAL_KEY.VK_MEDIA_PLAY_PAUSE => ConsumerControlKey.FnHome,
        (uint)VIRTUAL_KEY.VK_MEDIA_STOP => ConsumerControlKey.FnEnd,
        (uint)VIRTUAL_KEY.VK_MEDIA_PREV_TRACK => ConsumerControlKey.FnPgUp,
        (uint)VIRTUAL_KEY.VK_MEDIA_NEXT_TRACK => ConsumerControlKey.FnPgDn,
        _ => null,
    };

    private static KeyboardKey? GetKeyboardKey(uint vkCode) => vkCode switch
    {
        (uint)VIRTUAL_KEY.VK_INSERT => KeyboardKey.FnI,
        (uint)VIRTUAL_KEY.VK_SCROLL => KeyboardKey.FnK,
        _ => null,
    };

    private async Task HandleAsync(KeyboardKey key)
    {
        try
        {
            if (CustomKeyHandler is not null && await CustomKeyHandler(key).ConfigureAwait(false))
                return;
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"Couldn't handle keyboard key. [key={key}]", ex);
        }
    }
}
