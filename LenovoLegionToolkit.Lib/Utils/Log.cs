using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;

namespace LenovoLegionToolkit.Lib.Utils;

public class Log
{
    private static Log? _instance;

    /// <summary>The app's log. Two threads asking first at the same moment get the same one (one log file).</summary>
    public static Log Instance => Volatile.Read(ref _instance) ?? CreateInstance();

    private static Log CreateInstance()
    {
        var created = new Log();
        return Interlocked.CompareExchange(ref _instance, created, null) ?? created;
    }

    /// <summary>For tests: puts <paramref name="log"/> in place of the app's log and returns the one it replaced.</summary>
    internal static Log? ReplaceInstance(Log? log) => Interlocked.Exchange(ref _instance, log);

    private readonly object _lock = new();
    private readonly string _folderPath;
    private readonly string _logPath;

    /// <summary>
    /// The time at the start of each log line. Always written the same way: with the thread's culture, "/" came out as
    /// "-" on some threads (for example en-IN) and as "/" on others in the same file.
    /// </summary>
    internal static string FormatTimestamp(DateTime time) => time.ToString("dd/MM/yyyy HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private readonly Func<DateTime> _utcNow;

    /// <summary>How many error reports are kept in the log folder; older ones are deleted.</summary>
    internal const int MaxErrorReports = 20;

    public bool IsTraceEnabled { get; set; }

    public string LogPath => _logPath;

    private Log() : this(Path.Combine(Folders.AppData, "log"), () => DateTime.UtcNow)
    {
        // The writer is a background thread; what it hasn't written yet goes out before the app ends.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Flush(TimeSpan.FromSeconds(1));
    }

    /// <summary>For tests: a separate folder and clock, so the real log folder is never touched.</summary>
    internal Log(string folderPath, Func<DateTime> utcNow)
    {
        _folderPath = folderPath;
        _utcNow = utcNow;
        Directory.CreateDirectory(_folderPath);
        _logPath = Path.Combine(_folderPath, $"log_{_utcNow():yyyy_MM_dd_HH_mm_ss}.txt");
    }

    /// <summary>When each recent error was last reported, so a repeating error doesn't fill the folder.</summary>
    private readonly Dictionary<string, DateTime> _recentReports = [];

    private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Writes an error report to the local log folder, whether or not trace logging is on. Nothing is sent
    /// anywhere. The same error (type, message and where it was thrown) is written once a minute at most, and
    /// only the newest <see cref="MaxErrorReports"/> reports are kept.
    /// </summary>
    public void ErrorReport(string header, Exception ex)
    {
        try
        {
            // The detailed log's last lines belong before the report (the app may be about to end).
            Flush(TimeSpan.FromSeconds(1));

            var now = _utcNow();
            var key = $"{ex.GetType().FullName}|{ex.Message}|{ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim()}";

            lock (_lock)
            {
                if (_recentReports.TryGetValue(key, out var last) && now - last < RepeatWindow)
                    return;

                _recentReports[key] = now;
                foreach (var old in _recentReports.Where(r => now - r.Value >= RepeatWindow).Select(r => r.Key).ToList())
                    _recentReports.Remove(old);
            }

            var errorReportPath = Path.Combine(_folderPath, $"error_{now:yyyy_MM_dd_HH_mm_ss}.txt");
            Folders.EnsureParentDirectoryExists(errorReportPath);
            File.AppendAllLines(errorReportPath, [header, Serialize(ex)]);

            RemoveOldErrorReports();
        }
        catch
        {
            // Ignored
        }
    }

    /// <summary>
    /// The last <paramref name="count"/> lines of this run's log (empty when there's no log, for example with Detailed
    /// log off). Read while the log may still be written; never throws.
    /// </summary>
    public IReadOnlyList<string> TailLines(int count)
    {
        try
        {
            if (count <= 0)
                return [];

            Flush(TimeSpan.FromSeconds(1));
            if (!File.Exists(_logPath))
                return [];

            using var stream = new FileStream(_logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lines = new Queue<string>(count);
            while (reader.ReadLine() is { } line)
            {
                if (lines.Count == count)
                    lines.Dequeue();
                lines.Enqueue(line);
            }

            return [.. lines];
        }
        catch
        {
            return [];
        }
    }

    /// <summary>Keeps the newest reports (their names sort by time) and deletes the rest.</summary>
    private void RemoveOldErrorReports()
    {
        var reports = Directory.GetFiles(_folderPath, "error_*.txt").OrderBy(f => f, StringComparer.Ordinal).ToArray();
        foreach (var old in reports.Take(Math.Max(0, reports.Length - MaxErrorReports)))
        {
            try
            {
                File.Delete(old);
            }
            catch
            {
                // Ignored: a report that can't be deleted now goes next time.
            }
        }
    }

    /// <summary>Detailed log files may take this much space in total; older ones beyond it are deleted.</summary>
    internal const long MaxLogBytes = 50L * 1024 * 1024;

    /// <summary>
    /// Deletes the oldest detailed log files (their names sort by time) until the rest take at most
    /// <paramref name="maxTotalBytes"/>. This run's own log is always kept. Error reports are kept separately.
    /// </summary>
    public void RemoveOldLogs(long maxTotalBytes = MaxLogBytes)
    {
        try
        {
            var logs = Directory.GetFiles(_folderPath, "log_*.txt")
                .Where(f => !string.Equals(f, _logPath, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f, StringComparer.Ordinal)
                .Select(f => new FileInfo(f))
                .ToList();

            var total = File.Exists(_logPath) ? new FileInfo(_logPath).Length : 0;
            foreach (var log in logs)
            {
                total += log.Length;
                if (total <= maxTotalBytes)
                    continue;

                try
                {
                    log.Delete();
                }
                catch (IOException)
                {
                    // In use by another copy of LLT; it goes next time.
                }
            }
        }
        catch (Exception ex)
        {
            Trace($"Couldn't remove old log files.", ex);
        }
    }

    public void Trace(FormattableString message,
        Exception? ex = null,
        [CallerFilePath] string? file = null,
        [CallerLineNumber] int lineNumber = -1,
        [CallerMemberName] string? caller = null)
    {
        if (!IsTraceEnabled)
        {
            return;
        }

        LogInternal(_logPath, message, ex, file, lineNumber, caller);
    }

    private void LogInternal(string path,
        FormattableString message,
        Exception? ex,
        string? file,
        int lineNumber,
        string? caller)
    {
        // Built outside the lock: an exception's text can take a while.
        var line = $"[{FormatTimestamp(DateTime.Now)}] [Thread Id: {Environment.CurrentManagedThreadId}] [{Path.GetFileName(file)}#{lineNumber}:{caller}] {message}";
        var exceptionText = ex is null ? null : Serialize(ex);

#if DEBUG
        Debug.WriteLine(line);
        if (exceptionText is not null)
            Debug.WriteLine(exceptionText);
#endif

        lock (_lock)
        {
            var count = exceptionText is null ? 1 : 2;
            if (_pending.Count + count > MaxPendingLines)
            {
                _dropped += count;
            }
            else
            {
                _pending.Add(line);
                if (exceptionText is not null)
                    _pending.Add(exceptionText);
            }

            _written.Reset();
        }

        StartWriterOnce(path);
        _wake.Set();
    }

    /// <summary>
    /// Starts the writer thread the first time a line is logged; it then runs as long as the app (Round F0). It used to
    /// end after 10 s with nothing to write and be started again by the next line inside the lock, so a thread start that
    /// was slow (the app in power saving on a busy PC) held up every thread that logged, the window's too: on 29 Nov the
    /// threads waited 16 s and an Fn+Q pop-up came 33 s late.
    /// </summary>
    private void StartWriterOnce(string path)
    {
        if (Interlocked.CompareExchange(ref _writerStarted, 1, 0) != 0)
            return;

        new Thread(() => WriterLoop(path)) { IsBackground = true, Name = "Indra log writer" }.Start();
    }

    // ---- Writing (Round 30G) ----
    // Each line used to be written to disk by the thread that logged it, opening and closing the file every time, under
    // one lock for the whole app. When the disk stalled (Windows Update), the window's thread waited with it, and the
    // window stopped answering for up to 40 s. Now lines go to memory and one background thread writes them.

    /// <summary>Lines kept waiting at most; beyond that (a disk that has stopped) new ones are dropped and counted.</summary>
    internal const int MaxPendingLines = 20_000;

    private List<string> _pending = [];
    private int _dropped;

    /// <summary>1 once the writer thread was started (it runs as long as the app); 0 before, or after it failed.</summary>
    private int _writerStarted;
    private readonly AutoResetEvent _wake = new(false);
    private readonly ManualResetEventSlim _written = new(true);

    /// <summary>
    /// Waits until every line logged so far is in the file, or <paramref name="timeout"/> has passed. True when all
    /// is written. Never throws.
    /// </summary>
    public bool Flush(TimeSpan timeout)
    {
        try
        {
            return _written.Wait(timeout);
        }
        catch
        {
            return false;
        }
    }

    private void WriterLoop(string path)
    {
        try
        {
            while (true)
            {
                List<string>? batch = null;
                var dropped = 0;
                lock (_lock)
                {
                    if (_pending.Count == 0 && _dropped == 0)
                    {
                        _written.Set();
                    }
                    else
                    {
                        batch = _pending;
                        dropped = _dropped;
                        _pending = [];
                        _dropped = 0;
                    }
                }

                if (batch is not null)
                {
                    WriteBatch(path, batch, dropped);
                    continue;
                }

                _wake.WaitOne();   // until the next line; the thread never ends while the app runs
            }
        }
        catch
        {
            // The log must never take the app down. The next line starts a new writer (outside the lock).
            _written.Set();
            Volatile.Write(ref _writerStarted, 0);
        }
    }

    /// <summary>For tests: runs on the writer thread before each write, to hold it as a stalled disk would.</summary>
    internal Action? BeforeWriteForTests { get; set; }

    private void WriteBatch(string path, List<string> lines, int dropped)
    {
        BeforeWriteForTests?.Invoke();

        if (dropped > 0)
            lines.Insert(0, $"[{FormatTimestamp(DateTime.Now)}] [Log] {dropped} lines were dropped: the disk didn't keep up.");

        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                // Others may read the log (the freeze report) and write it (another copy of Indra) meanwhile.
                using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var writer = new StreamWriter(stream);
                foreach (var l in lines)
                    writer.WriteLine(l);
                return;
            }
            catch (DirectoryNotFoundException) when (attempt == 0)
            {
                try
                {
                    Directory.CreateDirectory(_folderPath);
                }
                catch
                {
                    return;
                }
            }
            catch
            {
                return;   // as before: a line that can't be written is lost, never an error
            }
        }
    }

    private static string Serialize(Exception ex) => new StringBuilder()
        .AppendLine("=== Exception ===")
        .AppendLine(ex.ToString())
        .AppendLine()
        .AppendLine("=== Exception demystified ===")
        .AppendLine(ex.ToStringDemystified())
        .ToString();
}
