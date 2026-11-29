using System;
using System.Threading;
using System.Threading.Tasks;

namespace LenovoLegionToolkit.Lib.Utils;

/// <summary>
/// Windows COM objects (WMI queries, audio devices) belong to the kind of thread that created them. Created on the
/// UI thread (a single-threaded apartment), they can only be used from that thread; used from a background thread
/// they fail ("Unable to cast COM object", "Specified cast is not valid"). Work that runs on background threads too
/// is therefore done on a background (multi-threaded) thread from the start.
/// </summary>
public static class ComApartment
{
    /// <summary>
    /// Runs <paramref name="work"/> on a background thread when called from a single-threaded apartment (the UI
    /// thread), and right here otherwise. The caller waits for it either way, as it did before.
    /// </summary>
    public static T RunOutsideSta<T>(Func<T> work) =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
            ? Task.Run(work).GetAwaiter().GetResult()
            : work();

    /// <inheritdoc cref="RunOutsideSta{T}(Func{T})"/>
    public static Task RunOutsideStaAsync(Func<Task> work) =>
        Thread.CurrentThread.GetApartmentState() == ApartmentState.STA
            ? Task.Run(work)
            : work();
}
