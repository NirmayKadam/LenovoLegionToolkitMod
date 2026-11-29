using System;
using System.Collections.Generic;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// The last start-up steps (game-safe mode, hotkeys, the OSD, fan and game profiles, ...). They used to run in one
/// block, so one that failed (the OSD, Round 30G) stopped all after it, game-safe mode included, and ended the app with
/// the start-up error. Now each runs on its own: a failure is logged and the rest still start.
/// </summary>
internal static class StartupSteps
{
    /// <summary>Runs each step in order. Returns the names of the steps that failed. Never throws.</summary>
    internal static IReadOnlyList<string> RunAll(IEnumerable<(string Name, Action Run)> steps)
    {
        var failed = new List<string>();
        foreach (var (name, run) in steps)
        {
            try
            {
                run();
            }
            catch (Exception ex)
            {
                failed.Add(name);
                Log.Instance.ErrorReport($"Start-up step failed: {name}. The other steps still ran.", ex);
                Log.Instance.Trace($"Start-up step failed: {name}.", ex);
            }
        }

        return failed;
    }
}
