using System;
using System.Collections.Generic;
using System.Linq;
using LenovoLegionToolkit.Lib.Automation.Pipeline;
using LenovoLegionToolkit.Lib.Automation.Pipeline.Triggers;
using LenovoLegionToolkit.Lib.Automation.Steps;

namespace LenovoLegionToolkit.Lib.Automation;

/// <summary>The ready-made automations offered on the Automation page (Round F8).</summary>
public enum AutomationRecipe
{
    /// <summary>Charger unplugged: Quiet and a low refresh rate. Plugged in: Balance and the highest refresh rate.</summary>
    Travel,

    /// <summary>22:00 to 07:00: Quiet. At 07:00: Balance.</summary>
    QuietNight,

    /// <summary>A game starts: Performance and the highest refresh rate. Games stop: Balance.</summary>
    Gaming,

    /// <summary>Battery below 30%: integrated GPU only, a low refresh rate and Quiet.</summary>
    BatterySaver
}

/// <summary>
/// Builds the ready-made automations (Round F8) from the existing triggers and steps. Nothing is saved here: the page adds
/// them to the list for the user to check, change and save like any automation they made themselves.
/// </summary>
public static class AutomationRecipes
{
    public const int BatterySaverPercent = 30;
    public static readonly (int Hour, int Minute) NightStart = (22, 0);
    public static readonly (int Hour, int Minute) NightEnd = (7, 0);

    /// <summary>The automations of a recipe. Steps this laptop doesn't support are left out, and so is an automation left with none.</summary>
    /// <param name="name">The name each automation gets (the recipe's name, in the user's language).</param>
    /// <param name="low">The refresh rate to save power with (null: no refresh rate step).</param>
    /// <param name="high">The highest refresh rate (null: no refresh rate step).</param>
    /// <param name="isSupported">Whether this laptop supports a step (the Automation page's list of supported steps).</param>
    /// <param name="utcOffset">The local time zone's offset (the time triggers store UTC).</param>
    public static IReadOnlyList<AutomationPipeline> Build(AutomationRecipe recipe, string name, RefreshRate? low, RefreshRate? high,
        Func<IAutomationStep, bool> isSupported, TimeSpan utcOffset)
    {
        var all = recipe switch
        {
            AutomationRecipe.Travel =>
            [
                Pipeline(name, new ACAdapterDisconnectedAutomationPipelineTrigger(), new PowerModeAutomationStep(PowerModeState.Quiet), RefreshRateStep(low)),
                Pipeline(name, new ACAdapterConnectedAutomationPipelineTrigger(), new PowerModeAutomationStep(PowerModeState.Balance), RefreshRateStep(high)),
            ],
            AutomationRecipe.QuietNight =>
            [
                Pipeline(name, new TimeRangeAutomationPipelineTrigger(false, false, LocalToUtc(NightStart.Hour, NightStart.Minute, utcOffset),
                    LocalToUtc(NightEnd.Hour, NightEnd.Minute, utcOffset), Enum.GetValues<DayOfWeek>()), new PowerModeAutomationStep(PowerModeState.Quiet)),
                Pipeline(name, new TimeAutomationPipelineTrigger(false, false, LocalToUtc(NightEnd.Hour, NightEnd.Minute, utcOffset), Enum.GetValues<DayOfWeek>()),
                    new PowerModeAutomationStep(PowerModeState.Balance)),
            ],
            AutomationRecipe.Gaming =>
            [
                Pipeline(name, new GamesAreRunningAutomationPipelineTrigger(), new PowerModeAutomationStep(PowerModeState.Performance), RefreshRateStep(high)),
                Pipeline(name, new GamesStopAutomationPipelineTrigger(), new PowerModeAutomationStep(PowerModeState.Balance)),
            ],
            AutomationRecipe.BatterySaver =>
            [
                Pipeline(name, new BatteryPercentageAutomationPipelineTrigger(BatterySaverPercent, true),
                    new HybridModeAutomationStep(HybridModeState.OnIGPUOnly), RefreshRateStep(low), new PowerModeAutomationStep(PowerModeState.Quiet)),
            ],
            _ => Array.Empty<AutomationPipeline>(),
        };

        return all
            .Select(p => new AutomationPipeline { Name = p.Name, Trigger = p.Trigger, Steps = p.Steps.Where(isSupported).ToList() })
            .Where(p => p.Steps.Count > 0)
            .ToList();
    }

    /// <summary>
    /// The triggers of <paramref name="recipe"/> that can exist only once and already have an automation (the Automation
    /// page allows one automation per such trigger); empty when the recipe can be added.
    /// </summary>
    public static IReadOnlyList<IAutomationPipelineTrigger> Conflicts(IEnumerable<AutomationPipeline> existing, IEnumerable<AutomationPipeline> recipe)
    {
        var taken = existing.Select(p => p.Trigger?.GetType()).Where(t => t is not null).ToHashSet();
        return recipe
            .Select(p => p.Trigger)
            .OfType<IDisallowDuplicatesAutomationPipelineTrigger>()
            .Where(t => taken.Contains(t.GetType()))
            .Cast<IAutomationPipelineTrigger>()
            .ToList();
    }

    /// <summary>The refresh rate to save power with: 60 Hz when the display has it, otherwise its lowest. Dynamic modes are skipped.</summary>
    public static RefreshRate? PickLow(IEnumerable<RefreshRate> rates)
    {
        var fixedRates = rates.Where(r => !r.IsDynamic && r.Frequency > 0).ToList();
        if (fixedRates.Count == 0)
            return null;

        return fixedRates.Any(r => r.Frequency == 60) ? fixedRates.First(r => r.Frequency == 60) : fixedRates.MinBy(r => r.Frequency);
    }

    /// <summary>The display's highest fixed refresh rate.</summary>
    public static RefreshRate? PickHigh(IEnumerable<RefreshRate> rates)
    {
        var fixedRates = rates.Where(r => !r.IsDynamic && r.Frequency > 0).ToList();
        return fixedRates.Count == 0 ? null : fixedRates.MaxBy(r => r.Frequency);
    }

    /// <summary>A local time of day as the UTC time the time triggers store.</summary>
    public static Time LocalToUtc(int hour, int minute, TimeSpan utcOffset)
    {
        const int day = 24 * 3600;
        var seconds = (int)(((hour * 3600L + minute * 60L - (long)utcOffset.TotalSeconds) % day + day) % day);
        return new Time(seconds / 3600, seconds % 3600 / 60, seconds % 60);
    }

    private static IAutomationStep? RefreshRateStep(RefreshRate? rate) => rate is { } r ? new RefreshRateAutomationStep(r) : null;

    private static AutomationPipeline Pipeline(string name, IAutomationPipelineTrigger trigger, params IAutomationStep?[] steps) => new()
    {
        Name = name,
        Trigger = trigger,
        Steps = steps.OfType<IAutomationStep>().ToList(),
    };
}
