using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib;
using LenovoLegionToolkit.Lib.Controllers;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.Lib.SoftwareDisabler;
using Xunit;

namespace LenovoLegionToolkit.Tests.Controllers;

/// <summary>
/// Two rules of the GPU overclock apply itself, checked through the controller (not the crash guard on its own):
/// an apply the previous run never confirmed switches the overclock off before anything else, and two applies never
/// run at once. Whether MSI Afterburner runs is supplied by the test and answers "yes", so nothing ever reaches the
/// GPU driver. Settings live in a test folder.
/// </summary>
public sealed class GPUOverclockApplyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-oc-apply-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private GPUOverclockController Create(Func<bool> isAfterburnerRunning)
    {
        // A new settings object reads the file again, as the next run of the app would.
        var settings = new GPUOverclockSettings(_dir);
        return new GPUOverclockController(settings, new OverclockApplyGuard(settings),
            new VantageDisabler(), new LegionSpaceDisabler(), new LegionZoneDisabler(), isAfterburnerRunning);
    }

    [Fact]
    public async Task AnApplyThePreviousRunNeverConfirmed_SwitchesTheOverclockOff_BeforeAnythingElse()
    {
        var values = new GPUOverclockInfo(150, 400);
        var previousRun = new GPUOverclockSettings(_dir);
        previousRun.Store.Enabled = true;
        previousRun.Store.Info = values;
        previousRun.Store.PendingInfo = values;   // the note saved before an apply that never got confirmed
        previousRun.SynchronizeStore();

        var askedAboutAfterburner = false;
        var controller = Create(() =>
        {
            askedAboutAfterburner = true;
            return true;
        });

        var result = await controller.ApplyStateAsync();

        Assert.Equal(GPUOverclockApplyResult.DisabledAfterInterruptedApply, result);
        Assert.False(askedAboutAfterburner);   // stopped before any other step
        var saved = new GPUOverclockSettings(_dir).Store;
        Assert.False(saved.Enabled);
        Assert.Null(saved.PendingInfo);
        Assert.True(saved.DisabledAfterInterruptedApply);
        Assert.Equal(values, saved.Info);      // the values are kept for the user to lower
    }

    [Fact]
    public async Task TwoApplies_NeverRunAtOnce()
    {
        using var firstInside = new ManualResetEventSlim();
        using var secondInside = new ManualResetEventSlim();
        using var letFirstFinish = new ManualResetEventSlim();
        var calls = 0;

        var controller = Create(() =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                firstInside.Set();
                letFirstFinish.Wait(TimeSpan.FromSeconds(10));
            }
            else
            {
                secondInside.Set();
            }

            return true;
        });

        var first = Task.Run(() => controller.ApplyStateAsync());
        Assert.True(firstInside.Wait(TimeSpan.FromSeconds(10)));

        var second = Task.Run(() => controller.ApplyStateAsync());

        // While the first apply is still running, the second one waits instead of starting.
        Assert.False(secondInside.Wait(TimeSpan.FromMilliseconds(500)));

        letFirstFinish.Set();
        var results = await Task.WhenAll(first, second);

        Assert.True(secondInside.IsSet);
        Assert.All(results, r => Assert.Equal(GPUOverclockApplyResult.SkippedForAfterburner, r));
    }
}
