using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers;
using LenovoLegionToolkit.Lib.Listeners;
using LenovoLegionToolkit.Lib.System;
using LenovoLegionToolkit.Lib.System.Management;
using LenovoLegionToolkit.Lib.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.UI;

/// <summary>
/// Part 2 of the bug hunt (listeners and system access). Real Windows where it matters: real message-only windows and
/// a real low-level keyboard hook, checked with Windows' own functions and only counting this test process's windows
/// (Indra itself may be running on the same machine). No key is pressed on purpose while the hook is installed, and
/// the listener here has no Smart Fn Lock part, so a key press would only post a message to its own window.
/// </summary>
public class Round30BListenerTests
{
    private const string MessageWindow = "LenovoLegionToolkit_MessageWindow";
    private const string PowerWindow = "LenovoLegionToolkit_PowerListener";
    private static readonly IntPtr HwndMessage = new(-3);

    /// <summary>Runs the listener's window work right away on the calling (STA) thread, as the app's UI thread would.</summary>
    private sealed class SameThread : IMainThreadDispatcher
    {
        public void Dispatch(Action callback) => callback();
        public Task DispatchAsync(Func<Task> callback) => callback();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? className, string? windowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    /// <summary>How many message-only windows with this caption this test process has.</summary>
    private static int OwnWindows(string caption)
    {
        var count = 0;
        var window = IntPtr.Zero;
        while ((window = FindWindowEx(HwndMessage, window, null, caption)) != IntPtr.Zero)
        {
            GetWindowThreadProcessId(window, out var processId);
            if (processId == (uint)Environment.ProcessId)
                count++;
        }

        return count;
    }

    // ---- The keyboard hook only while something uses it ----

    [Theory]
    [InlineData(false, false, false, false, false)]   // nothing uses it
    [InlineData(false, true, false, false, true)]     // Caps Lock pop-up
    [InlineData(false, false, true, false, true)]     // Num Lock pop-up
    [InlineData(true, true, true, false, false)]      // pop-ups on, but all notifications switched off
    [InlineData(false, false, false, true, true)]     // Smart Fn Lock
    [InlineData(true, false, false, true, true)]      // Smart Fn Lock doesn't depend on notifications
    public void TheKeyboardHook_IsNeededOnlyForThePopUpsOrSmartFnLock(bool notificationsOff, bool capsLock, bool numLock, bool smartFnLock, bool needed)
    {
        Assert.Equal(needed, NativeWindowsMessageListener.IsKeyboardHookNeeded(notificationsOff, capsLock, numLock, smartFnLock));
    }

    [Fact]
    public void MessageWindow_HookFollowsTheSettingsAndGameSafeMode_AndStoppingLeavesNothing() => StaRunner.RunWithDispatcher(async () =>
    {
        var wanted = false;
        var listener = new NativeWindowsMessageListener(new SameThread(), null, null, null, () => wanted);

        await listener.StartAsync();
        Assert.Equal(1, OwnWindows(MessageWindow));
        Assert.False(listener.IsKeyboardHookInstalled);          // nothing needs it

        wanted = true;                                           // e.g. the Caps Lock pop-up switched on
        await listener.RefreshKeyboardHookAsync();
        Assert.True(listener.IsKeyboardHookInstalled);

        await listener.SetKeyboardHookSuspendedAsync(true);      // game-safe mode
        Assert.False(listener.IsKeyboardHookInstalled);
        await listener.SetKeyboardHookSuspendedAsync(false);
        Assert.True(listener.IsKeyboardHookInstalled);

        wanted = false;                                          // switched off again
        await listener.RefreshKeyboardHookAsync();
        Assert.False(listener.IsKeyboardHookInstalled);

        await listener.StartAsync();                             // a second start opens no second window
        Assert.Equal(1, OwnWindows(MessageWindow));

        wanted = true;
        await listener.RefreshKeyboardHookAsync();
        await listener.StopAsync();
        Assert.Equal(0, OwnWindows(MessageWindow));              // destroyed, not left behind
        Assert.False(listener.IsKeyboardHookInstalled);
        Assert.Equal(IntPtr.Zero, listener.Handle);

        await listener.StopAsync();                              // stopping twice is harmless

        await listener.StartAsync();                             // and it starts again
        Assert.Equal(1, OwnWindows(MessageWindow));
        Assert.True(listener.IsKeyboardHookInstalled);
        await listener.StopAsync();
        Assert.Equal(0, OwnWindows(MessageWindow));
    });

    [SkippableFact]
    public void PowerModeWindow_Stopped_LeavesNoWindow() => StaRunner.RunWithDispatcher(async () =>
    {
        Skip.IfNot(WindowsPowerModeController.IsOverlaySupported, "This Windows has no power mode overlay, so the listener never opens its window.");

        var listener = new PowerListener(new SameThread());

        for (var cycle = 0; cycle < 3; cycle++)
        {
            listener.Enable();
            Assert.Equal(1, OwnWindows(PowerWindow));

            await listener.StopAsync();
            Assert.Equal(0, OwnWindows(PowerWindow));
        }

        await listener.StopAsync();
    });

    // ---- A WMI listener starts once ----

    private sealed class ScriptedWatcher : IDisposable
    {
        public int Disposed { get; private set; }
        public void Dispose() => Disposed++;
    }

    private sealed class TestWmiListener(Func<Action<int>, IDisposable> listen) : AbstractWMIListener<TestWmiListener.Args, int, int>(listen)
    {
        public sealed class Args(int value) : EventArgs
        {
            public int Value { get; } = value;
        }

        protected override int GetValue(int value) => value;
        protected override Args GetEventArgs(int value) => new(value);
        protected override Task OnChangedAsync(int value) => Task.CompletedTask;
    }

    [Fact]
    public async Task AWmiListener_StartedTwice_WatchesOnce_AndStopsCleanly()
    {
        var starts = 0;
        ScriptedWatcher? watcher = null;
        Action<int>? deliver = null;
        var listener = new TestWmiListener(handler =>
        {
            starts++;
            deliver = handler;
            return watcher = new ScriptedWatcher();
        });
        var received = 0;
        listener.Changed += (_, _) => received++;

        await listener.StartAsync();
        await listener.StartAsync();
        Assert.Equal(1, starts);

        deliver!(7);
        Assert.Equal(1, received);       // one watcher, so each event once

        await listener.StopAsync();
        await listener.StopAsync();
        Assert.Equal(1, watcher!.Disposed);

        await listener.StartAsync();
        Assert.Equal(2, starts);         // and it starts again after a stop
        await listener.StopAsync();
    }

    // ---- A WMI watcher Windows stopped comes back ----

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(7, 60)]
    [InlineData(50, 60)]
    public void TheWaitBeforeARestart_GrowsToAMinute(int attempt, int seconds)
    {
        Assert.Equal(TimeSpan.FromSeconds(seconds), ResilientEventWatcher.RestartDelay(attempt));
    }

    // ---- Small ones ----

    [Fact]
    public void ASpecialKeyEvent_CarriesItsOwnNumber()
    {
        Assert.Equal(12345, SpecialKeyListener.CreateEventArgs((SpecialKey)12345).RawValue);
        Assert.Equal(7, SpecialKeyListener.CreateEventArgs((SpecialKey)7).RawValue);
    }

    [Fact]
    public void ThePowerAdapterChecks_LogOnlyWhenTheValueChanges()
    {
        var last = int.MinValue;

        Assert.True(Power.Changed(ref last, 1));     // first read
        Assert.False(Power.Changed(ref last, 1));
        Assert.False(Power.Changed(ref last, 1));
        Assert.True(Power.Changed(ref last, 0));
        Assert.True(Power.Changed(ref last, 1));
    }
}
