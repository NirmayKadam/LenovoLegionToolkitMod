using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Automation;
using LenovoLegionToolkit.Lib.Automation.Pipeline;
using LenovoLegionToolkit.Lib.Automation.Pipeline.Triggers;
using LenovoLegionToolkit.Lib.Automation.Steps;
using Xunit;

namespace LenovoLegionToolkit.Tests.Automation;

/// <summary>
/// Steps that are dangerous at start-up (a GPU mode switch, closing apps, turning off the screen …) are skipped when
/// an automation runs because Indra started: with an "On startup" trigger, and since Round 30E also for an automation
/// with "Run on startup" and another trigger. The steps here only record that they ran.
/// </summary>
public class Round30EAutomationTests
{
    private sealed class RecordingStep(string name, bool dangerousOnStartup, List<string> ran) : IAutomationStep
    {
        public bool IsDangerousOnStartup => dangerousOnStartup;
        public Task<bool> IsSupportedAsync() => Task.FromResult(true);

        public Task RunAsync(AutomationContext context, AutomationEnvironment environment, CancellationToken token)
        {
            ran.Add(name);
            return Task.CompletedTask;
        }

        public IAutomationStep DeepCopy() => this;
    }

    private static (AutomationPipeline Pipeline, List<string> Ran) Pipeline(IAutomationPipelineTrigger trigger, bool runOnStartup = false)
    {
        var ran = new List<string>();
        var pipeline = new AutomationPipeline(trigger)
        {
            RunOnStartup = runOnStartup,
            Steps = { new RecordingStep("switch GPU mode", true, ran), new RecordingStep("show OSD", false, ran) },
        };
        return (pipeline, ran);
    }

    [Fact]
    public async Task OnStartupTrigger_SkipsTheDangerousSteps()
    {
        var (pipeline, ran) = Pipeline(new OnStartupAutomationPipelineTrigger());

        await pipeline.RunAsync([]);

        Assert.Equal(["show OSD"], ran);
    }

    [Fact]
    public async Task RunOnStartupWithAnotherTrigger_SkipsTheDangerousStepsAtStartup()
    {
        var (pipeline, ran) = Pipeline(new PeriodicAutomationPipelineTrigger(TimeSpan.FromMinutes(5)), runOnStartup: true);

        await pipeline.RunAsync([], CancellationToken.None, startup: true);

        Assert.Equal(["show OSD"], ran);
    }

    [Fact]
    public async Task TheSameAutomation_LaterOn_RunsEveryStep()
    {
        var (pipeline, ran) = Pipeline(new PeriodicAutomationPipelineTrigger(TimeSpan.FromMinutes(5)), runOnStartup: true);

        await pipeline.RunAsync([]);

        Assert.Equal(["switch GPU mode", "show OSD"], ran);
    }
}
