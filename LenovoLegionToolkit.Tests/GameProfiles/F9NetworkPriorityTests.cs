using System;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.GameLibrary;
using LenovoLegionToolkit.Lib.GameProfiles;
using LenovoLegionToolkit.Lib.Settings;
using Xunit;

namespace LenovoLegionToolkit.Tests.GameProfiles;

/// <summary>
/// Round F9: the network policies built from a game profile, the PowerShell commands that make and remove them, and
/// (only when the tests run as administrator) a real policy made and removed in Windows' active store.
/// </summary>
public sealed class F9NetworkPriorityTests
{
    private static GameProfile Profile(bool prioritize = false, int limitMbps = 5, params string[] limit) =>
        new() { Name = "Game", ExeName = "witcher3", PrioritizeNetwork = prioritize, LimitNetworkApps = [.. limit], NetworkLimitMbps = limitMbps };

    [Fact]
    public void TheGameGetsThePriorityMark_AndListedAppsTheLimit()
    {
        var policies = NetworkPriority.Build(Profile(true, 8, "OneDrive", "Dropbox.exe"), "witcher3");

        Assert.Equal(3, policies.Count);
        Assert.Equal(new NetworkPolicy("Indra game priority witcher3.exe", "witcher3.exe", 46, null), policies[0]);
        Assert.Equal(new NetworkPolicy("Indra game limit OneDrive.exe", "OneDrive.exe", null, 8_000_000), policies[1]);
        Assert.Equal("Dropbox.exe", policies[2].AppName);
        Assert.All(policies, p => Assert.StartsWith(NetworkPriority.Prefix, p.Name));
    }

    [Fact]
    public void NothingIsMade_WhenTheProfileDoesntAskForIt()
    {
        Assert.Empty(NetworkPriority.Build(Profile(), "witcher3"));
        Assert.False(NetworkPriority.IsUsed(Profile()));
        Assert.True(NetworkPriority.IsUsed(Profile(limit: "OneDrive")));
    }

    [Fact]
    public void TheGameItself_WindowsOwnProgramsAndIndra_AreNeverLimited_AndListedTwiceIsOnce()
    {
        var policies = NetworkPriority.Build(Profile(false, 5, "witcher3", "explorer", "svchost", AppRules.LltProcessName, "OneDrive", "onedrive.exe"), "witcher3");

        Assert.Equal(["OneDrive.exe"], policies.Select(p => p.AppName));
    }

    [Theory]
    [InlineData("game", "game.exe")]
    [InlineData("Game.EXE", "Game.exe")]
    [InlineData(" Cyberpunk2077 ", "Cyberpunk2077.exe")]
    [InlineData("VALORANT-Win64-Shipping", "VALORANT-Win64-Shipping.exe")]
    [InlineData("bad'name", null)]           // a quote would end the PowerShell string
    [InlineData(@"C:\Games\game", null)]     // paths aren't names
    [InlineData("*", null)]                  // wildcards would match every program
    [InlineData("..", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void OnlyPlainFileNames_BecomePolicies(string? name, string? appName) =>
        Assert.Equal(appName, NetworkPriority.ToAppName(name));

    [Theory]
    [InlineData(0, 1_000_000)]
    [InlineData(5, 5_000_000)]
    [InlineData(100_000, 1_000_000_000)]
    public void TheLimit_IsKeptBetween1And1000Mbps(int mbps, long bitsPerSecond) =>
        Assert.Equal(bitsPerSecond, NetworkPriority.LimitBitsPerSecond(mbps));

    [Fact]
    public void Commands_UseTheActiveStore_SoARestartRemovesEverything()
    {
        var create = NetworkPriority.CreateCommand(new NetworkPolicy("Indra game priority game.exe", "game.exe", 46, null));
        var limit = NetworkPriority.CreateCommand(new NetworkPolicy("Indra game limit OneDrive.exe", "OneDrive.exe", null, 5_000_000));

        Assert.Equal("New-NetQosPolicy -Name 'Indra game priority game.exe' -AppPathNameMatchCondition 'game.exe' -DSCPAction 46 -NetworkProfile All -PolicyStore ActiveStore -ErrorAction Stop | Out-Null", create);
        Assert.Contains("-ThrottleRateActionBitsPerSecond 5000000", limit);
        Assert.Contains("-PolicyStore ActiveStore", NetworkPriority.RemoveCommand(["Indra game priority game.exe"]));
        Assert.Contains("-PolicyStore ActiveStore", NetworkPriority.RemoveLeftoversCommand());
    }

    [Fact]
    public void Removing_TouchesOnlyIndrasOwnPolicies()
    {
        Assert.Equal(string.Empty, NetworkPriority.RemoveCommand(["Someone else's policy"]));

        var command = NetworkPriority.RemoveCommand(["Indra game priority game.exe", "Other"]);
        Assert.Contains("'Indra game priority game.exe'", command);
        Assert.DoesNotContain("Other", command);
        Assert.Contains("StartsWith('Indra game ')", NetworkPriority.RemoveLeftoversCommand());
    }

    [Fact]
    public void TheScript_IsPassedEncoded_SoNothingInItIsReadAsAnArgument()
    {
        const string script = "Write-Output 'a \"b\" c'";

        var arguments = NetworkPriority.PowerShellArguments(script);

        Assert.StartsWith("-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand ", arguments);
        var encoded = arguments.Split(' ').Last();
        Assert.Equal(script, Encoding.Unicode.GetString(Convert.FromBase64String(encoded)));
    }

    [Fact]
    public void TheLimitBox_KeepsPlainNamesOnce_WithoutExe()
    {
        Assert.Equal(["OneDrive", "Dropbox", "obs64"], GameProfileEdits.ParseAppList(" OneDrive, Dropbox.exe; onedrive ,, obs64, bad'name, C:\\x\\y"));
        Assert.Empty(GameProfileEdits.ParseAppList(null));
        Assert.Equal("OneDrive, Dropbox", GameProfileEdits.FormatAppList(["OneDrive", "Dropbox"]));
    }

    [Theory]
    [InlineData("8", 5, 8)]
    [InlineData(" 0 ", 5, 1)]
    [InlineData("5000", 5, 1000)]
    [InlineData("fast", 7, 7)]
    public void TheMbpsBox_IsANumberWithinLimits_OrUnchanged(string text, int current, int expected) =>
        Assert.Equal(expected, GameProfileEdits.ParseMbps(text, current));

    [Fact]
    public void LimitingOtherPrograms_NeedsConfirmation_LikeOtherChangesToOtherSoftware()
    {
        Assert.True(GameProfileEdits.NeedsConfirmationToEnable(Profile(limit: "OneDrive")));
        Assert.False(GameProfileEdits.NeedsConfirmationToEnable(Profile(prioritize: true)));   // only the game's own traffic
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    [SkippableFact]
    public async Task ARealPolicy_IsMadeAndRemoved_InTheActiveStore()
    {
        Skip.IfNot(IsAdministrator(), "Network policies need administrator rights (Indra runs as administrator; these tests normally don't).");

        var system = new WindowsGameProfileSystem();
        var policy = new NetworkPolicy(NetworkPriority.Prefix + "test " + Guid.NewGuid().ToString("N")[..8], "indra-test-nothing.exe", 46, null);

        try
        {
            Assert.True(await system.AddNetworkPolicyAsync(policy));
        }
        finally
        {
            Assert.True(await system.RemoveNetworkPoliciesAsync([policy.Name]));
        }
    }
}
