using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.System;

namespace LenovoLegionToolkit.Lib.GameLibrary;

/// <summary>
/// Starts a game from the Game Center the way the user would: Explorer opens the launcher's link (or the .exe) with the
/// signed-in user's rights. Indra runs as administrator, but the game never does, and Indra never holds a handle to the
/// game's process (it starts Explorer, which starts the game). Nothing is started when that isn't possible.
/// </summary>
public static class GameLauncher
{
    /// <summary>The program and argument used: Explorer, with the link or .exe quoted.</summary>
    internal static (string Program, string Arguments) Command(string launchTarget)
    {
        var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        return (explorer, $"\"{launchTarget.Trim().Trim('"')}\"");
    }

    /// <summary>Whether a launch target is something Explorer can open safely: a known launcher link or an existing .exe.</summary>
    public static bool IsLaunchable(string? launchTarget, Func<string, bool> fileExists)
    {
        if (string.IsNullOrWhiteSpace(launchTarget))
            return false;

        if (launchTarget.StartsWith("steam://", StringComparison.OrdinalIgnoreCase) ||
            launchTarget.StartsWith("com.epicgames.launcher://", StringComparison.OrdinalIgnoreCase) ||
            launchTarget.StartsWith(@"shell:AppsFolder\", StringComparison.OrdinalIgnoreCase))
            return true;

        return launchTarget.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && fileExists(launchTarget);
    }

    /// <summary>Starts <paramref name="game"/>. The result says whether it started, or why not.</summary>
    public static async Task<StandardUserStart> LaunchAsync(GameCenterGame game, CancellationToken token = default)
    {
        if (!IsLaunchable(game.LaunchTarget, File.Exists))
            return StandardUserStart.Refused("This game can't be started from here.");

        var (program, arguments) = Command(game.LaunchTarget!);
        return await StandardUserProcess.RunAsync(program, arguments, hidden: false, waitForExit: false, environment: null, token).ConfigureAwait(false);
    }
}
