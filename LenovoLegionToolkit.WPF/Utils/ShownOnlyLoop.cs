using System;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.WPF.Utils;

/// <summary>
/// A refresh loop for something on screen: it reads only while the window is shown, and while it isn't (minimized,
/// in the tray) it only waits, so Indra stays idle. A failed round is logged and tried again after 5 s. Runs until
/// <c>token</c> is cancelled.
/// </summary>
internal static class ShownOnlyLoop
{
    internal static readonly TimeSpan AfterAFailure = TimeSpan.FromSeconds(5);

    /// <param name="isShown">Whether the window is shown now.</param>
    /// <param name="readAndShow">One round: read and put on screen.</param>
    /// <param name="interval">The wait between rounds (read each time, so a changed setting applies).</param>
    /// <param name="delay">How to wait (<see cref="Task.Delay(TimeSpan, CancellationToken)"/>; tests count instead).</param>
    /// <param name="what">For the log.</param>
    internal static async Task RunAsync(Func<bool> isShown, Func<Task> readAndShow, Func<TimeSpan> interval,
        Func<TimeSpan, CancellationToken, Task> delay, string what, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (isShown())
                    await readAndShow();

                await delay(interval(), token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Instance.Trace($"{what} refresh failed.", ex);
                try
                {
                    await delay(AfterAFailure, token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }
}
