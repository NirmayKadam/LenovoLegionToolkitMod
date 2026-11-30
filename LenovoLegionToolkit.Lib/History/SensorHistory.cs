using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib.Utils;

namespace LenovoLegionToolkit.Lib.History;

/// <summary>One reading in the history. -1 means not read (for example the GPU while it sleeps).</summary>
public sealed record HistorySample(DateTime Utc, int CpuTemperature, int GpuTemperature, int CpuFan, int GpuFan, int CpuLoad, int GpuLoad, int PowerMode)
{
    internal string ToLine() => string.Create(CultureInfo.InvariantCulture,
        $"{Utc:O},{CpuTemperature},{GpuTemperature},{CpuFan},{GpuFan},{CpuLoad},{GpuLoad},{PowerMode}");

    /// <summary>Null for a line that can't be read (a file cut off by a crash, an edited file).</summary>
    internal static HistorySample? FromLine(string line)
    {
        var parts = line.Split(',');
        if (parts.Length != 8 || !DateTime.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var utc))
            return null;

        var values = new int[7];
        for (var i = 0; i < 7; i++)
        {
            if (!int.TryParse(parts[i + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out values[i]))
                return null;
        }

        return new HistorySample(utc.ToUniversalTime(), values[0], values[1], values[2], values[3], values[4], values[5], values[6]);
    }
}

/// <summary>
/// The temperature and fan history (Round F5): one file per day (<c>history_yyyyMMdd.csv</c>) in its own folder, kept
/// <see cref="Retention"/>. Only on this laptop; nothing is sent anywhere. Written by one thread (the recorder).
/// </summary>
public sealed class SensorHistoryStore(string folder, Func<DateTime> utcNow)
{
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

    public static SensorHistoryStore Default { get; } = new(Path.Combine(Folders.AppData, "history"), () => DateTime.UtcNow);

    public string Folder => folder;

    private string FileFor(DateTime utc) => Path.Combine(folder, $"history_{utc:yyyyMMdd}.csv");

    public void Append(HistorySample sample)
    {
        Directory.CreateDirectory(folder);
        File.AppendAllLines(FileFor(sample.Utc), [sample.ToLine()]);
    }

    /// <summary>The samples from <paramref name="fromUtc"/> to now, oldest first. Lines that can't be read are skipped.</summary>
    public IReadOnlyList<HistorySample> Read(DateTime fromUtc)
    {
        if (!Directory.Exists(folder))
            return [];

        var samples = new List<HistorySample>();
        for (var day = fromUtc.Date; day <= utcNow().Date; day = day.AddDays(1))
        {
            var file = FileFor(day);
            if (!File.Exists(file))
                continue;

            string[] lines;
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                lines = reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
            catch (IOException ex)
            {
                Log.Instance.Trace($"History file can't be read: {file}", ex);
                continue;
            }

            samples.AddRange(lines.Select(HistorySample.FromLine).OfType<HistorySample>().Where(s => s.Utc >= fromUtc));
        }

        return samples.OrderBy(s => s.Utc).ToList();
    }

    /// <summary>Deletes the days older than <see cref="Retention"/>.</summary>
    public void Prune()
    {
        if (!Directory.Exists(folder))
            return;

        var oldest = utcNow().Date - Retention;
        foreach (var file in Directory.GetFiles(folder, "history_*.csv"))
        {
            var name = Path.GetFileNameWithoutExtension(file)["history_".Length..];
            if (DateTime.TryParseExact(name, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var day) && day.Date < oldest)
            {
                try
                {
                    File.Delete(file);
                }
                catch (IOException)
                {
                    // Next time.
                }
            }
        }
    }
}

/// <summary>Whether the fans now spin faster for the same CPU temperature than when the history began (dust).</summary>
/// <param name="Percent">Average change in fan speed across the temperature bands compared; null when not ready.</param>
public sealed record FanDrift(double? Percent, int BandsCompared, double DaysOfHistory)
{
    /// <summary>The history needed: two weeks to learn how the fans behave, then the last week to compare.</summary>
    public static readonly TimeSpan BaselineLength = TimeSpan.FromDays(14);
    public static readonly TimeSpan RecentLength = TimeSpan.FromDays(7);

    /// <summary>Fan speed this much higher (and in at least two bands) is reported.</summary>
    public const double ReportFrom = 15;

    private const int BandWidth = 5;
    private const int MinSamplesPerBand = 30;

    public bool IsReady => Percent is not null;

    public bool ShouldReport => Percent >= ReportFrom && BandsCompared >= 2;

    /// <summary>
    /// Compares the CPU fan's average speed per 5 °C band of CPU temperature (from 50 °C) between the first two weeks of
    /// the history and the last week. Bands need enough readings in both; readings with no fan speed or temperature are
    /// left out.
    /// </summary>
    public static FanDrift Compute(IReadOnlyList<HistorySample> samples, DateTime nowUtc)
    {
        var valid = samples.Where(s => s.CpuTemperature >= 50 && s.CpuFan > 0).ToList();
        if (samples.Count == 0)
            return new(null, 0, 0);

        var start = samples.Min(s => s.Utc);
        var days = (nowUtc - start).TotalDays;
        var baselineEnd = start + BaselineLength;
        var recentStart = nowUtc - RecentLength;
        if (recentStart < baselineEnd)
            return new(null, 0, days);

        static Dictionary<int, double> Bands(IEnumerable<HistorySample> s) => s
            .GroupBy(x => x.CpuTemperature / BandWidth * BandWidth)
            .Where(g => g.Count() >= MinSamplesPerBand)
            .ToDictionary(g => g.Key, g => g.Average(x => x.CpuFan));

        var baseline = Bands(valid.Where(s => s.Utc < baselineEnd));
        var recent = Bands(valid.Where(s => s.Utc >= recentStart));
        var common = baseline.Keys.Intersect(recent.Keys).ToList();
        if (common.Count == 0)
            return new(null, 0, days);

        var percent = common.Average(band => (recent[band] - baseline[band]) / baseline[band] * 100);
        return new(Math.Round(percent, 1), common.Count, days);
    }
}
