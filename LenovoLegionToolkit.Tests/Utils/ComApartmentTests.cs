using System;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;
using LenovoLegionToolkit.Tests.UI;
using Xunit;

namespace LenovoLegionToolkit.Tests.Utils;

/// <summary>
/// Windows COM work (WMI, audio devices) called from the UI thread runs on a background thread instead, so the
/// objects it creates can also be used from Windows' callback threads. Real threads and real apartments.
/// </summary>
public class ComApartmentTests
{
    [Fact]
    public void FromTheUiKindOfThread_RunsOnABackgroundThread() => StaRunner.Run(() =>
    {
        var caller = Environment.CurrentManagedThreadId;

        var (apartment, thread) = ComApartment.RunOutsideSta(() => (Thread.CurrentThread.GetApartmentState(), Environment.CurrentManagedThreadId));

        Assert.Equal(ApartmentState.MTA, apartment);
        Assert.NotEqual(caller, thread);
    });

    [Fact]
    public async Task FromABackgroundThread_RunsRightHere()
    {
        await Task.Run(() =>
        {
            var caller = Environment.CurrentManagedThreadId;
            Assert.Equal(caller, ComApartment.RunOutsideSta(() => Environment.CurrentManagedThreadId));
        });
    }

    [Fact]
    public void AsyncForm_FromTheUiKindOfThread_StartsOnABackgroundThread() => StaRunner.Run(() =>
    {
        var apartment = ApartmentState.Unknown;

        ComApartment.RunOutsideStaAsync(() =>
        {
            apartment = Thread.CurrentThread.GetApartmentState();
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();

        Assert.Equal(ApartmentState.MTA, apartment);
    });

    [Fact]
    public void AFailure_ReachesTheCaller() => StaRunner.Run(() =>
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ComApartment.RunOutsideSta<int>(() => throw new InvalidOperationException("query failed")));
        Assert.Equal("query failed", ex.Message);
    });
}
