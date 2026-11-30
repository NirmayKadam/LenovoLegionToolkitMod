using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LenovoLegionToolkit.Lib.Settings;

namespace LenovoLegionToolkit.Lib.GameProfiles;

/// <summary>
/// One Windows QoS policy (Round F9): Windows' own network priority rules, the same as <c>New-NetQosPolicy</c> makes.
/// It matches a program by its file name; nothing is injected into it and its process is never opened.
/// </summary>
/// <param name="Name">The policy's name (always starts with <see cref="NetworkPriority.Prefix"/>).</param>
/// <param name="AppName">The program's file name, with ".exe".</param>
/// <param name="Dscp">The priority mark for its traffic, or null.</param>
/// <param name="ThrottleBitsPerSecond">The upload limit, or null.</param>
public sealed record NetworkPolicy(string Name, string AppName, int? Dscp, long? ThrottleBitsPerSecond);

/// <summary>
/// Network priority per game (Round F9): while a game with it on runs, Windows QoS policies mark the game's traffic as
/// high priority (DSCP 46, "expedited forwarding") and can limit the upload speed of chosen programs. The policies go
/// in Windows' active store, which a restart always empties; they are removed when the game ends, and the names are
/// written to the session note first, so they are also removed at the next start if Indra was ended mid-game.
/// </summary>
public static partial class NetworkPriority
{
    /// <summary>Every policy Indra makes starts with this, so leftovers can be found and nothing else is ever touched.</summary>
    public const string Prefix = "Indra game ";

    /// <summary>Expedited forwarding: the mark for real-time traffic (voice, games).</summary>
    public const int GameDscp = 46;

    public const int MinLimitMbps = 1;
    public const int MaxLimitMbps = 1000;

    /// <summary>File names only: letters, digits, spaces and <c>_ . ( ) + -</c>. Anything else (quotes, paths, wildcards) is refused.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9 _.()+\-]{1,100}$")]
    private static partial Regex AppNameRegex();

    /// <summary>A program name from a profile (no ".exe", as the profile lists keep them) as the policy's file name; null when it isn't a plain file name.</summary>
    public static string? ToAppName(string? exeName)
    {
        var name = exeName?.Trim();
        if (string.IsNullOrEmpty(name))
            return null;

        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            name = name[..^4];

        return name.Length > 0 && AppNameRegex().IsMatch(name) && !name.All(c => c == '.') ? name + ".exe" : null;
    }

    /// <summary>The upload limit in bits per second, kept within <see cref="MinLimitMbps"/>–<see cref="MaxLimitMbps"/> Mbit/s.</summary>
    public static long LimitBitsPerSecond(int mbps) => Math.Clamp(mbps, MinLimitMbps, MaxLimitMbps) * 1_000_000L;

    /// <summary>
    /// The policies for a game's session: the game's priority mark when the profile asks for it, and a limit for each
    /// listed program. The game itself, Windows' own programs and Indra are never limited, and names that aren't plain
    /// file names are skipped.
    /// </summary>
    /// <param name="gameExeName">The game's file name without ".exe" (the profile's, or the name Windows reported for Game mode).</param>
    public static IReadOnlyList<NetworkPolicy> Build(GameProfile profile, string gameExeName)
    {
        var policies = new List<NetworkPolicy>();
        var game = ToAppName(gameExeName);

        if (profile.PrioritizeNetwork && game is not null)
            policies.Add(new NetworkPolicy(Prefix + "priority " + game, game, GameDscp, null));

        foreach (var app in profile.LimitNetworkApps.Select(ToAppName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(app, game, StringComparison.OrdinalIgnoreCase) || AppRules.IsProtectedName(app[..^4]))
                continue;

            policies.Add(new NetworkPolicy(Prefix + "limit " + app, app, null, LimitBitsPerSecond(profile.NetworkLimitMbps)));
        }

        return policies;
    }

    /// <summary>Whether a profile asks for any network change.</summary>
    public static bool IsUsed(GameProfile profile) => profile.PrioritizeNetwork || profile.LimitNetworkApps.Count > 0;

    /// <summary>The PowerShell command that creates a policy in the active store (gone after a restart).</summary>
    public static string CreateCommand(NetworkPolicy policy)
    {
        var action = policy.Dscp is { } dscp
            ? string.Create(CultureInfo.InvariantCulture, $"-DSCPAction {dscp}")
            : string.Create(CultureInfo.InvariantCulture, $"-ThrottleRateActionBitsPerSecond {policy.ThrottleBitsPerSecond ?? LimitBitsPerSecond(MinLimitMbps)}");

        return $"New-NetQosPolicy -Name {Quote(policy.Name)} -AppPathNameMatchCondition {Quote(policy.AppName)} {action} -NetworkProfile All -PolicyStore ActiveStore -ErrorAction Stop | Out-Null";
    }

    /// <summary>The PowerShell command that removes these policies (by name, Indra's only) from the active store.</summary>
    public static string RemoveCommand(IEnumerable<string> names)
    {
        var own = names.Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Select(Quote).ToList();
        return own.Count == 0
            ? string.Empty
            : $"Get-NetQosPolicy -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object {{ @({string.Join(",", own)}) -contains $_.Name }} | Remove-NetQosPolicy -PolicyStore ActiveStore -Confirm:$false -ErrorAction Stop";
    }

    /// <summary>The PowerShell command that removes every policy of Indra's left in the active store.</summary>
    public static string RemoveLeftoversCommand() =>
        $"Get-NetQosPolicy -PolicyStore ActiveStore -ErrorAction SilentlyContinue | Where-Object {{ $_.Name.StartsWith({Quote(Prefix)}) }} | Remove-NetQosPolicy -PolicyStore ActiveStore -Confirm:$false -ErrorAction Stop";

    /// <summary>The arguments that run <paramref name="script"/> in a hidden PowerShell, encoded so nothing in it is read as an argument.</summary>
    public static string PowerShellArguments(string script) =>
        "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    /// <summary>A PowerShell single-quoted string (a quote inside is doubled; nothing in it is expanded).</summary>
    private static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
}
