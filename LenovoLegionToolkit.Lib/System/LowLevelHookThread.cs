using System;
using System.Runtime.InteropServices;
using System.Threading;
using LenovoLegionToolkit.Lib.Utils;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace LenovoLegionToolkit.Lib.System;

/// <summary>
/// A low-level hook on a thread of its own (30 Nov). Windows calls a low-level keyboard or mouse hook on the thread
/// that installed it, and every key press on the PC waits for that call. Installed on the UI thread, any moment the UI
/// was busy (a display lookup took up to half a second) delayed typing everywhere. This thread only runs the hook's
/// message loop, so the UI being busy no longer delays keys. Callbacks must stay short and must not touch the UI
/// directly (post to it instead).
/// </summary>
public sealed class LowLevelHookThread : IDisposable
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(2);

    private readonly WINDOWS_HOOK_ID _hookId;
    private readonly HOOKPROC _proc;
    private readonly string _name;
    private readonly object _lock = new();
    private Thread? _thread;
    private uint _threadId;

    public LowLevelHookThread(WINDOWS_HOOK_ID hookId, HOOKPROC proc, string name)
    {
        _hookId = hookId;
        _proc = proc;
        _name = name;
    }

    /// <summary>Whether the hook is installed right now.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
                return _thread is not null;
        }
    }

    /// <summary>Installs the hook on its thread. True when it is installed (also when it already was).</summary>
    public bool Start()
    {
        lock (_lock)
        {
            if (_thread is not null)
                return true;

            using var ready = new ManualResetEventSlim();
            var installed = false;
            var error = 0;

            var thread = new Thread(() => Run(ready, ref installed, ref error))
            {
                IsBackground = true,
                Name = _name,
                // Short callbacks on every key press: ahead of ordinary work so typing is never kept waiting.
                Priority = ThreadPriority.AboveNormal,
            };
            thread.Start();

            if (!ready.Wait(StartTimeout) || !installed)
            {
                Log.Instance.Trace($"{_name}: the hook couldn't be installed. [error={error}]");
                return false;
            }

            _thread = thread;
            return true;
        }
    }

    private void Run(ManualResetEventSlim ready, ref bool installed, ref int error)
    {
        HHOOK hook = default;
        try
        {
            _threadId = PInvoke.GetCurrentThreadId();

            // Creates this thread's message queue before anyone can post WM_QUIT to it.
            PInvoke.PeekMessage(out _, HWND.Null, 0, 0, PEEK_MESSAGE_REMOVE_TYPE.PM_NOREMOVE);

            hook = PInvoke.SetWindowsHookEx(_hookId, _proc, HINSTANCE.Null, 0);
            installed = !hook.IsNull;
            if (!installed)
                error = Marshal.GetLastWin32Error();
        }
        finally
        {
            ready.Set();
        }

        if (!installed)
            return;

        try
        {
            // The hook is called from inside GetMessage; WM_QUIT (from Stop) ends the loop.
            while (PInvoke.GetMessage(out var message, HWND.Null, 0, 0).Value > 0)
            {
                PInvoke.TranslateMessage(message);
                PInvoke.DispatchMessage(message);
            }
        }
        catch (Exception ex)
        {
            Log.Instance.Trace($"{_name}: the hook's message loop failed.", ex);
        }
        finally
        {
            PInvoke.UnhookWindowsHookEx(hook);
        }
    }

    /// <summary>Removes the hook and ends its thread (waits up to 2 s). Safe to call when it isn't running.</summary>
    public void Stop()
    {
        Thread? thread;
        uint threadId;
        lock (_lock)
        {
            thread = _thread;
            threadId = _threadId;
            _thread = null;
        }

        if (thread is null)
            return;

        PInvoke.PostThreadMessage(threadId, PInvoke.WM_QUIT, 0, 0);
        if (!thread.Join(StopTimeout))
            Log.Instance.Trace($"{_name}: the hook's thread didn't end within {StopTimeout.TotalSeconds:0} s.");
    }

    public void Dispose() => Stop();
}
