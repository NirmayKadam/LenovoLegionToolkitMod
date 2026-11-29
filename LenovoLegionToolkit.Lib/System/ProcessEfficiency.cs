using System;
using Windows.Win32;
using Windows.Win32.System.Threading;

namespace LenovoLegionToolkit.Lib.System;

/// <summary>
/// Windows' power-saving mode for this process (EcoQoS: lower clocks, efficient cores), used while nothing of Indra's
/// is on screen. It never changes the process priority: Indra handles keys (a keyboard hook Windows removes when it
/// answers late), shows pop-ups and the OSD, and applies fan and power settings, so its work must not wait for an idle
/// CPU.
/// </summary>
public static class ProcessEfficiency
{
    private const uint IgnoreTimerResolution = 0x00000004;   // PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION

    /// <summary>Turns the power-saving mode on or off for this process. False when Windows refused; never throws.</summary>
    public static unsafe bool Set(bool on)
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = PInvoke.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                ControlMask = PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED | IgnoreTimerResolution,
                StateMask = on ? PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED | IgnoreTimerResolution : 0,
            };

            return PInvoke.SetProcessInformation(PInvoke.GetCurrentProcess(), PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                &state, (uint)sizeof(PROCESS_POWER_THROTTLING_STATE));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Whether the power-saving mode is on for this process, as Windows reports it (null when it can't be read).</summary>
    public static unsafe bool? IsOn()
    {
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE { Version = PInvoke.PROCESS_POWER_THROTTLING_CURRENT_VERSION };
            if (!PInvoke.GetProcessInformation(PInvoke.GetCurrentProcess(), PROCESS_INFORMATION_CLASS.ProcessPowerThrottling,
                    &state, (uint)sizeof(PROCESS_POWER_THROTTLING_STATE)))
                return null;

            return (state.StateMask & PInvoke.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
