using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.Win32;
using Windows.Win32.System.Services;

namespace LenovoLegionToolkit.Lib.Utils;

/// <summary>
/// Notices when a game protected by a kernel anti-cheat is running, by checking whether the anti-cheat's own
/// Windows service is running. It only asks the Service Control Manager for service status: it never looks at,
/// opens or enumerates game processes.
/// </summary>
/// <remarks>
/// The services start with a protected game and stop after it. Vanguard's boot driver (vgk) is always loaded
/// once installed; its user-mode client service (vgc) is what runs during a Riot game.
/// </remarks>
public sealed class AntiCheatMonitor : IDisposable
{
    /// <summary>Riot Vanguard, Easy Anti-Cheat (classic and Epic Online Services), BattlEye.</summary>
    public static readonly IReadOnlyList<string> WatchedServices = ["vgc", "EasyAntiCheat", "EasyAntiCheat_EOS", "BEService"];

    /// <summary>A service's state: true running, false stopped, null not installed.</summary>
    private readonly Func<string, bool?> _serviceState;
    private readonly object _lock = new();
    private Timer? _timer;

    public bool IsProtectedGameRunning { get; private set; }

    public IReadOnlyList<string> ActiveServices { get; private set; } = [];

    /// <summary>True while the periodic check runs.</summary>
    public bool IsRunning
    {
        get
        {
            lock (_lock)
                return _timer is not null;
        }
    }

    /// <summary>Raised on a change, with the new state. Raised on a background thread.</summary>
    public event EventHandler<bool>? ProtectedGameChanged;

    public AntiCheatMonitor() : this(ServiceState) { }

    internal AntiCheatMonitor(Func<string, bool> isServiceRunning) : this(name => (bool?)isServiceRunning(name)) { }

    /// <summary>For tests: the service states (null = not installed).</summary>
    internal AntiCheatMonitor(Func<string, bool?> serviceState) => _serviceState = serviceState;

    public void Start(TimeSpan interval)
    {
        lock (_lock)
        {
            _timer ??= new Timer(_ => PollUnlessBusy(), null, TimeSpan.Zero, interval);
        }
    }

    /// <summary>1 while a timer check runs: a tick that comes meanwhile is skipped, so a stalled service query can't pile up a thread a second.</summary>
    private int _timerCheckRunning;

    private void PollUnlessBusy()
    {
        if (Interlocked.Exchange(ref _timerCheckRunning, 1) == 1)
            return;

        try
        {
            Poll();
        }
        finally
        {
            Volatile.Write(ref _timerCheckRunning, 0);
        }
    }

    /// <summary>
    /// Stops the periodic check and forgets its last result (without raising <see cref="ProtectedGameChanged"/>),
    /// so a game seen before can't count while nothing is checking.
    /// </summary>
    public void Stop()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
            _committed = ++_issued; // a check still running from before Stop won't write its result
            IsProtectedGameRunning = false;
            ActiveServices = [];
        }
    }

    // Each check takes a number before asking the services and writes its result only if no later check (or
    // Stop) has written already, so checks that overlap can't put an older answer back.
    private long _issued;
    private long _committed;

    /// <summary>Checks the services once; raises <see cref="ProtectedGameChanged"/> if the state changed.</summary>
    public bool Poll()
    {
        long ticket;
        lock (_lock)
            ticket = ++_issued;

        // The service queries run outside the lock: nothing waits on them except this check.
        var active = WatchedServices.Where(SafeIsRunning).ToArray();
        var state = active.Length > 0;
        bool changed;

        lock (_lock)
        {
            if (ticket < _committed)
                return state;

            _committed = ticket;
            changed = state != IsProtectedGameRunning;
            IsProtectedGameRunning = state;
            ActiveServices = active;
        }

        if (changed)
        {
            Log.Instance.Trace($"Protected game {(state ? "started" : "stopped")}. [services={string.Join(",", ActiveServices)}]");
            try
            {
                ProtectedGameChanged?.Invoke(this, state);
            }
            catch (Exception ex)
            {
                // Usually raised from the timer's thread: an exception escaping here would end the app.
                Log.Instance.Trace($"Handling a protected game change failed. [state={state}]", ex);
            }
        }

        return state;
    }

    private bool SafeIsRunning(string name)
    {
        try
        {
            return _serviceState(name) == true;
        }
        catch
        {
            return false;
        }
    }

    private const int ERROR_SERVICE_DOES_NOT_EXIST = 1060;

    /// <summary>
    /// Running (or starting), stopped, or null when the service isn't installed. Asks the Service Control Manager
    /// directly (30 Nov): <c>ServiceController.Status</c> threw for a service that isn't installed, so a laptop without
    /// BattlEye threw and caught an exception every second, about 86 000 a day. A missing service is now an error code,
    /// and every service is still checked every second (Easy Anti-Cheat installs its service on a game's first launch).
    /// </summary>
    private static bool? ServiceState(string name)
    {
        using var manager = PInvoke.OpenSCManager(null as string, null, PInvoke.SC_MANAGER_CONNECT);
        if (manager.IsInvalid)
            return false;

        using var service = PInvoke.OpenService(manager, name, PInvoke.SERVICE_QUERY_STATUS);
        if (service.IsInvalid)
            return Marshal.GetLastWin32Error() == ERROR_SERVICE_DOES_NOT_EXIST ? null : false;

        if (!PInvoke.QueryServiceStatus(service, out var status))
            return false;

        return status.dwCurrentState is SERVICE_STATUS_CURRENT_STATE.SERVICE_RUNNING or SERVICE_STATUS_CURRENT_STATE.SERVICE_START_PENDING;
    }

    public void Dispose() => Stop();
}
