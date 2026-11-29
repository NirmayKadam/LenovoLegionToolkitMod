using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LenovoLegionToolkit.Lib.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.Utils;

/// <summary>
/// Round 30G: log lines are written by the log's own thread, so a thread that logs (the window's included) never
/// waits for the disk. Real files in a temporary folder; each test has its own <see cref="Log"/>.
/// </summary>
public sealed class LogWriterTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-log-writer-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private Log NewLog() => new(_dir, () => DateTime.UtcNow) { IsTraceEnabled = true };

    private static string[] Lines(Log log)
    {
        using var stream = new FileStream(log.LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
    }

    [Fact]
    public void LoggingDoesNotWait_WhileTheDiskStalls_AndNothingIsLost()
    {
        var log = NewLog();
        using var disk = new ManualResetEventSlim(false);
        var stalled = 0;
        log.BeforeWriteForTests = () =>
        {
            // The first write hangs, as on a stalled disk (at most 5 s, so writing on the caller's thread fails here
            // instead of hanging the test run).
            if (Interlocked.Exchange(ref stalled, 1) == 0)
                disk.Wait(TimeSpan.FromSeconds(5));
        };

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 500; i++)
            log.Trace($"line {i}");
        watch.Stop();

        Assert.True(watch.ElapsedMilliseconds < 1000, $"Logging waited for the disk: {watch.ElapsedMilliseconds} ms.");
        Assert.False(log.Flush(TimeSpan.FromMilliseconds(100)));   // still waiting for the disk

        disk.Set();
        Assert.True(log.Flush(TimeSpan.FromSeconds(10)));
        var lines = Lines(log);
        Assert.Equal(500, lines.Length);
        Assert.EndsWith("line 0", lines[0]);
        Assert.EndsWith("line 499", lines[^1]);
    }

    [Fact]
    public void ADiskThatStops_CostsLinesNotMemory_AndTheLogSaysHowMany()
    {
        var log = NewLog();
        using var disk = new ManualResetEventSlim(false);
        using var writing = new ManualResetEventSlim(false);
        log.BeforeWriteForTests = () =>
        {
            writing.Set();
            disk.Wait(TimeSpan.FromSeconds(30));
        };
        log.Trace($"first");
        Assert.True(writing.Wait(TimeSpan.FromSeconds(5)));   // the writer has taken "first" and is stuck writing it

        for (var i = 0; i < Log.MaxPendingLines + 50; i++)
            log.Trace($"queued {i}");

        disk.Set();
        Assert.True(log.Flush(TimeSpan.FromSeconds(10)));
        var lines = Lines(log);
        Assert.Contains(lines, l => l.EndsWith("50 lines were dropped: the disk didn't keep up.", StringComparison.Ordinal));
        Assert.Equal(1 + Log.MaxPendingLines + 1, lines.Length);   // "first", what fit, and the note
    }

    [Fact]
    public void LoggingDoesNotWait_WhileTheFileCantBeWritten()
    {
        var log = NewLog();
        log.Trace($"first");
        Assert.True(log.Flush(TimeSpan.FromSeconds(5)));

        // Something holds the file so that nobody else may write (as a disk that has stalled: writes can't finish).
        string[] lines;
        using (new FileStream(log.LogPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var watch = Stopwatch.StartNew();
            for (var i = 0; i < 200; i++)
                log.Trace($"while blocked {i}");
            watch.Stop();

            Assert.True(watch.ElapsedMilliseconds < 1000, $"Logging waited for the file: {watch.ElapsedMilliseconds} ms.");
        }

        // The file is free again: the next lines are written as normal.
        log.Trace($"after");
        Assert.True(log.Flush(TimeSpan.FromSeconds(5)));
        lines = Lines(log);
        Assert.EndsWith("first", lines[0]);
        Assert.EndsWith("after", lines[^1]);
    }

    [Fact]
    public void LinesFromManyThreads_AreAllWritten_EachThreadsInOrder()
    {
        var log = NewLog();

        Parallel.For(0, 8, thread =>
        {
            for (var i = 0; i < 250; i++)
                log.Trace($"t{thread} n{i}");
        });

        Assert.True(log.Flush(TimeSpan.FromSeconds(10)));
        var lines = Lines(log);
        Assert.Equal(2000, lines.Length);

        for (var thread = 0; thread < 8; thread++)
        {
            var numbers = lines.Where(l => l.Contains($" t{thread} n")).Select(l => int.Parse(l[(l.LastIndexOf('n') + 1)..])).ToList();
            Assert.Equal(Enumerable.Range(0, 250), numbers);
        }
    }

    [Fact]
    public void AnException_IsWrittenWithItsLine()
    {
        var log = NewLog();
        log.Trace($"read failed", new InvalidOperationException("sensor gone"));

        Assert.True(log.Flush(TimeSpan.FromSeconds(5)));
        var text = string.Join("\n", Lines(log));
        Assert.Contains("read failed", text);
        Assert.Contains("sensor gone", text);
    }

    [Fact]
    public void WithDetailedLogOff_NothingIsWritten()
    {
        var log = new Log(_dir, () => DateTime.UtcNow);
        log.Trace($"not written");

        Assert.True(log.Flush(TimeSpan.FromSeconds(1)));
        Assert.False(File.Exists(log.LogPath));
    }
}
