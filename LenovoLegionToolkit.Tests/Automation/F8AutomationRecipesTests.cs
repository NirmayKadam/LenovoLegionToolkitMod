using System;
using System.Collections.Generic;
using System.Linq;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Automation;
using LenovoLegionToolkit.Lib.Automation.Pipeline;
using LenovoLegionToolkit.Lib.Automation.Pipeline.Triggers;
using LenovoLegionToolkit.Lib.Automation.Steps;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.Automation;

/// <summary>Round F8: the ready-made automations are built from the real triggers and steps, as the user would make them.</summary>
public sealed class F8AutomationRecipesTests
{
    private static readonly RefreshRate Low = new(60);
    private static readonly RefreshRate High = new(144);
    private static readonly Func<IAutomationStep, bool> All = _ => true;

    private static IReadOnlyList<AutomationPipeline> Build(AutomationRecipe recipe, Func<IAutomationStep, bool>? supported = null, RefreshRate? low = null, RefreshRate? high = null, TimeSpan offset = default) =>
        AutomationRecipes.Build(recipe, "Recipe", low ?? Low, high ?? High, supported ?? All, offset);

    private static PowerModeState PowerMode(AutomationPipeline p) => p.Steps.OfType<PowerModeAutomationStep>().Single().State;
    private static int? Hz(AutomationPipeline p) => p.Steps.OfType<RefreshRateAutomationStep>().SingleOrDefault()?.State.Frequency;

    [Fact]
    public void Travel_QuietAndLowRefreshUnplugged_BalanceAndHighestPluggedIn()
    {
        var pipelines = Build(AutomationRecipe.Travel);

        Assert.Equal(2, pipelines.Count);
        Assert.IsType<ACAdapterDisconnectedAutomationPipelineTrigger>(pipelines[0].Trigger);
        Assert.Equal(PowerModeState.Quiet, PowerMode(pipelines[0]));
        Assert.Equal(60, Hz(pipelines[0]));
        Assert.IsType<ACAdapterConnectedAutomationPipelineTrigger>(pipelines[1].Trigger);
        Assert.Equal(PowerModeState.Balance, PowerMode(pipelines[1]));
        Assert.Equal(144, Hz(pipelines[1]));
        Assert.All(pipelines, p => Assert.Equal("Recipe", p.Name));
        Assert.NotEqual(pipelines[0].Id, pipelines[1].Id);
    }

    [Fact]
    public void Gaming_PerformanceWhileAGameRuns_BalanceAfter()
    {
        var pipelines = Build(AutomationRecipe.Gaming);

        Assert.IsType<GamesAreRunningAutomationPipelineTrigger>(pipelines[0].Trigger);
        Assert.Equal(PowerModeState.Performance, PowerMode(pipelines[0]));
        Assert.Equal(144, Hz(pipelines[0]));
        Assert.IsType<GamesStopAutomationPipelineTrigger>(pipelines[1].Trigger);
        Assert.Equal(PowerModeState.Balance, PowerMode(pipelines[1]));
    }

    [Fact]
    public void BatterySaver_IntegratedGpuLowRefreshAndQuiet_Below30Percent()
    {
        var pipeline = Assert.Single(Build(AutomationRecipe.BatterySaver));

        var trigger = Assert.IsType<BatteryPercentageAutomationPipelineTrigger>(pipeline.Trigger);
        Assert.Equal(30, trigger.Percentage);
        Assert.True(trigger.IsBelow);
        Assert.Equal(HybridModeState.OnIGPUOnly, pipeline.Steps.OfType<HybridModeAutomationStep>().Single().State);
        Assert.Equal(60, Hz(pipeline));
        Assert.Equal(PowerModeState.Quiet, PowerMode(pipeline));
    }

    [Fact]
    public void QuietNight_TimesAreStoredAsUtc_EveryDay()
    {
        // India (UTC+5:30): 22:00 local is 16:30 UTC, 07:00 local is 01:30 UTC.
        var pipelines = Build(AutomationRecipe.QuietNight, offset: new TimeSpan(5, 30, 0));

        var range = Assert.IsType<TimeRangeAutomationPipelineTrigger>(pipelines[0].Trigger);
        Assert.Equal(new Time(16, 30, 0), range.StartTime);
        Assert.Equal(new Time(1, 30, 0), range.EndTime);
        Assert.Equal(7, range.Days.Length);
        Assert.Equal(PowerModeState.Quiet, PowerMode(pipelines[0]));

        var morning = Assert.IsType<TimeAutomationPipelineTrigger>(pipelines[1].Trigger);
        Assert.Equal(new Time(1, 30, 0), morning.Time);
        Assert.Equal(PowerModeState.Balance, PowerMode(pipelines[1]));
    }

    [Theory]
    [InlineData(22, 0, -8, 6, 0)]       // UTC-8: the next morning in UTC
    [InlineData(7, 0, 9, 22, 0)]        // UTC+9: the evening before in UTC
    [InlineData(0, 15, 0, 0, 15)]
    public void LocalTimes_WrapAroundMidnight(int hour, int minute, int offsetHours, int utcHour, int utcMinute) =>
        Assert.Equal(new Time(utcHour, utcMinute, 0), AutomationRecipes.LocalToUtc(hour, minute, TimeSpan.FromHours(offsetHours)));

    [Fact]
    public void UnsupportedSteps_AreLeftOut_AndAnAutomationWithNoneIsDropped()
    {
        // A laptop without hybrid mode: the battery saver keeps the refresh rate and Quiet.
        var saver = Assert.Single(Build(AutomationRecipe.BatterySaver, s => s is not HybridModeAutomationStep));
        Assert.DoesNotContain(saver.Steps, s => s is HybridModeAutomationStep);
        Assert.Equal(2, saver.Steps.Count);

        // No power mode steps: Quiet night has nothing left.
        Assert.Empty(Build(AutomationRecipe.QuietNight, s => s is not PowerModeAutomationStep));
    }

    [Fact]
    public void WithoutRefreshRates_NoRefreshRateStepIsAdded()
    {
        var pipelines = AutomationRecipes.Build(AutomationRecipe.Travel, "Travel", null, null, All, TimeSpan.Zero);

        Assert.All(pipelines, p => Assert.Null(Hz(p)));
        Assert.All(pipelines, p => Assert.Single(p.Steps));
    }

    [Fact]
    public void TheLowRate_Is60HzWhenOffered_OtherwiseTheLowest_AndDynamicModesAreSkipped()
    {
        Assert.Equal(60, AutomationRecipes.PickLow([new(165), new(60), new(48)])?.Frequency);
        Assert.Equal(90, AutomationRecipes.PickLow([new(165), new(90), new(30, isDynamic: true)])?.Frequency);
        Assert.Equal(165, AutomationRecipes.PickHigh([new(60), new(165), new(240, isDynamic: true)])?.Frequency);
        Assert.Null(AutomationRecipes.PickLow([]));
        Assert.Null(AutomationRecipes.PickHigh([new(144, isDynamic: true)]));
    }

    [Fact]
    public void ARecipe_IsNotAdded_OverAnAutomationForTheSameOneOnlyTrigger()
    {
        var existing = new[] { new AutomationPipeline(new ACAdapterDisconnectedAutomationPipelineTrigger()) };

        var conflicts = AutomationRecipes.Conflicts(existing, Build(AutomationRecipe.Travel));

        Assert.IsType<ACAdapterDisconnectedAutomationPipelineTrigger>(Assert.Single(conflicts));
        Assert.Empty(AutomationRecipes.Conflicts(existing, Build(AutomationRecipe.Gaming)));
    }

    [Fact]
    public void BatteryPercentTriggers_CanExistMoreThanOnce()
    {
        var existing = new[] { new AutomationPipeline(new BatteryPercentageAutomationPipelineTrigger(50, true)) };

        Assert.Empty(AutomationRecipes.Conflicts(existing, Build(AutomationRecipe.BatterySaver)));
    }

    [Fact]
    public void EveryRecipe_HasANameAndDescription()
    {
        foreach (var recipe in Enum.GetValues<AutomationRecipe>())
        {
            Assert.False(string.IsNullOrWhiteSpace(AutomationRecipeText.Name(recipe)));
            Assert.False(string.IsNullOrWhiteSpace(AutomationRecipeText.Description(recipe)));
            Assert.NotEmpty(Build(recipe));
        }

        Assert.Equal(Enum.GetValues<AutomationRecipe>().Length, Enum.GetValues<AutomationRecipe>().Select(AutomationRecipeText.Name).Distinct().Count());
    }
}
