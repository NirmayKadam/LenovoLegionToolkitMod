using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Listeners;
using LenovoLegionToolkit.Lib.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// The extra Fn key listeners leave nothing behind when stopped (game-safe mode stops them while an anti-cheat game
/// runs). Real Windows: a real message-only window, a real raw-input registration and a real low-level keyboard hook,
/// each checked with Windows' own functions. No key is pressed while the hook is installed.
/// </summary>
public class KeyListenerTeardownTests
{
    private const string MediaKeyWindow = "LenovoLegionToolkit_ConsumerControlKeyListenerWindow";
    private const string HookWindow = "LenovoLegionToolkit_KeyboardHookListenerWindow";
    private static readonly IntPtr HwndMessage = new(-3);

    /// <summary>Runs the listener's window work right away on the calling (STA) thread, as the app's UI thread would.</summary>
    private sealed class SameThread : IMainThreadDispatcher
    {
        public void Dispatch(Action callback) => callback();
        public Task DispatchAsync(Func<Task> callback) => callback();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRegisteredRawInputDevices([Out] RawInputDevice[]? devices, ref uint count, uint size);

    private static bool MediaKeysRegistered()
    {
        uint count = 0;
        var size = (uint)Marshal.SizeOf<RawInputDevice>();
        GetRegisteredRawInputDevices(null, ref count, size);
        if (count == 0)
            return false;

        var devices = new RawInputDevice[count];
        GetRegisteredRawInputDevices(devices, ref count, size);
        return Array.Exists(devices, d => d.UsagePage == 0x0C && d.Usage == 0x01);
    }

    private static bool WindowExists(string caption) => FindWindowEx(HwndMessage, IntPtr.Zero, null, caption) != IntPtr.Zero;

    [Fact]
    public void MediaKeyListener_Stopped_LeavesNoWindowAndNoRegistration() => StaRunner.Run(() =>
    {
        var listener = new ConsumerControlKeyListener(new SameThread());

        for (var cycle = 0; cycle < 3; cycle++)
        {
            listener.StartAsync().GetAwaiter().GetResult();
            Assert.True(WindowExists(MediaKeyWindow));
            Assert.True(MediaKeysRegistered());

            listener.StopAsync().GetAwaiter().GetResult();
            Assert.False(WindowExists(MediaKeyWindow));
            Assert.False(MediaKeysRegistered());
            Assert.Equal(IntPtr.Zero, listener.Handle);
        }
    });

    [Fact]
    public void KeyboardHook_Stopped_LeavesNoWindowAndNoHook() => StaRunner.Run(() =>
    {
        var listener = new KeyboardHookListener(new SameThread());

        for (var cycle = 0; cycle < 3; cycle++)
        {
            listener.StartAsync().GetAwaiter().GetResult();
            Assert.True(WindowExists(HookWindow));
            Assert.True(listener.IsHookInstalled);

            listener.StopAsync().GetAwaiter().GetResult();
            Assert.False(WindowExists(HookWindow));
            Assert.False(listener.IsHookInstalled);
        }
    });

    [Fact]
    public void StoppingTwice_OrBeforeStarting_IsHarmless() => StaRunner.Run(() =>
    {
        var listener = new ConsumerControlKeyListener(new SameThread());

        listener.StopAsync().GetAwaiter().GetResult();
        listener.StartAsync().GetAwaiter().GetResult();
        listener.StartAsync().GetAwaiter().GetResult();   // a second start doesn't open a second window
        listener.StopAsync().GetAwaiter().GetResult();
        listener.StopAsync().GetAwaiter().GetResult();

        Assert.False(WindowExists(MediaKeyWindow));
        Assert.False(MediaKeysRegistered());
    });
}
