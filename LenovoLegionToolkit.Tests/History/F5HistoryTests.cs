using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib.History;
using LenovoLegionToolkit.Lib.Settings;
using LenovoLegionToolkit.WPF.Utils;
using Xunit;

namespace LenovoLegionToolkit.Tests.History;

/// <summary>
/// Round F5: the temperature and fan history (real files in a temporary folder, a clock set by the test), the fan
/// drift, the charts' lines and the "what may be slowing it down" wording.
/// </summary>
public sealed class F5HistoryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "llt-history-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, true);
    }

    private SensorHistoryStore Store() => new(_dir, () => _now);

    private static HistorySample Sample(DateTime utc, int cpu = 70, int gpu = 60, int cpuFan = 3000, int gpuFan = 2800, int cpuLoad = 30, int gpuLoad = 20) =>
        new(utc, cpu, gpu, cpuFan, gpuFan, cpuLoad, gpuLoad, 2);

    // ---- Store ----

    [Fact]
    public void Readings_AreKeptPerDay_AndReadBackInOrder()
    {
        var store = Store();
        store.Append(Sample(_now.AddDays(-1).AddHours(-1), cpu: 61));
        store.Append(Sample(_now.AddMinutes(-30), cpu: 72));
        store.Append(Sample(_now, cpu: 73));

        Assert.Equal(2, Directory.GetFiles(_dir, "history_*.csv").Length);
        Assert.Equal([61, 72, 73], store.Read(_now.AddDays(-2)).Select(s => s.CpuTemperature));
        Assert.Equal([72, 73], store.Read(_now.AddHours(-1)).Select(s => s.CpuTemperature));
    }

    [Fact]
    public void ALineThatCantBeRead_IsSkipped()
    {
        var store = Store();
        store.Append(Sample(_now.AddMinutes(-1)));
        File.AppendAllText(Path.Combine(_dir, $"history_{_now:yyyyMMdd}.csv"), "2026-11-29T11:59:30Z,7");   // cut off by a crash

        Assert.Single(store.Read(_now.AddHours(-1)));
    }

    [Fact]
    public void DaysOlderThan30_AreDeleted()
    {
        var store = Store();
        store.Append(Sample(_now.AddDays(-31)));
        store.Append(Sample(_now.AddDays(-29)));

        store.Prune();

        Assert.Equal([$"history_{_now.AddDays(-29):yyyyMMdd}.csv"], Directory.GetFiles(_dir).Select(Path.GetFileName));
    }

    [Fact]
    public void ARecord_SurvivesTheTripThroughTheFile_InEveryCulture()
    {
        var previous = global::System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            global::System.Globalization.CultureInfo.CurrentCulture = new global::System.Globalization.CultureInfo("de-DE");
            var sample = Sample(_now, cpu: 81, gpuFan: -1);
            Assert.Equal(sample, HistorySample.FromLine(sample.ToLine()));
        }
        finally
        {
            global::System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }

    [Fact]
    public void TheHistory_IsOffByDefault() => Assert.False(new ApplicationSettings.ApplicationSettingsStore().KeepSensorHistory);

    // ---- Fan drift ----

    /// <summary>One reading every 10 minutes from <paramref name="from"/> to <paramref name="to"/>, CPU at 70 °C and 80 °C in turn.</summary>
    private static IEnumerable<HistorySample> Readings(DateTime from, DateTime to, double fanFactor)
    {
        var hot = false;
        for (var t = from; t < to; t = t.AddMinutes(10), hot = !hot)
            yield return Sample(t, cpu: hot ? 80 : 70, cpuFan: (int)((hot ? 4000 : 3000) * fanFactor));
    }

    [Fact]
    public void FansThatNowSpinFasterForTheSameTemperature_AreReported()
    {
        var start = _now.AddDays(-25);
        var samples = Readings(start, start.AddDays(14), 1.0).Concat(Readings(_now.AddDays(-7), _now, 1.2)).ToList();

        var drift = FanDrift.Compute(samples, _now);

        Assert.Equal(20, drift.Percent);
        Assert.Equal(2, drift.BandsCompared);
        Assert.True(drift.ShouldReport);
        Assert.Contains("20", HistoryChart.Drift(drift));
    }

    [Fact]
    public void FansLikeBefore_AreNotReported()
    {
        var start = _now.AddDays(-25);
        var drift = FanDrift.Compute(Readings(start, _now, 1.0).ToList(), _now);

        Assert.Equal(0, drift.Percent);
        Assert.False(drift.ShouldReport);
    }

    [Fact]
    public void LessThanThreeWeeks_IsNotEnoughToCompare()
    {
        var drift = FanDrift.Compute(Readings(_now.AddDays(-10), _now, 1.0).ToList(), _now);

        Assert.False(drift.IsReady);
        Assert.Contains("11", HistoryChart.Drift(drift));   // about 11 more days
    }

    // ---- Charts ----

    [Fact]
    public void ALine_IsBrokenWhereAReadingIsMissing_OrIndraWasntRunning()
    {
        var from = _now.AddMinutes(-10);
        var readings = new List<(DateTime, int)>
        {
            (from.AddMinutes(0), 50), (from.AddMinutes(1), 60),   // a line
            (from.AddMinutes(2), -1),                             // not read: break
            (from.AddMinutes(3), 70), (from.AddMinutes(4), 80),   // a line
            (from.AddMinutes(9), 90), (from.AddMinutes(10), 100), // after a 5-minute gap: a new line
        };

        var lines = HistoryChart.Lines(readings, from, _now, width: 100, height: 50, min: 50, max: 100, maxGap: TimeSpan.FromMinutes(2));

        Assert.Equal(3, lines.Count);
        Assert.Equal(new global::System.Windows.Point(0, 50), lines[0][0]);
        Assert.Equal(new global::System.Windows.Point(100, 0), lines[2][^1]);
    }

    [Fact]
    public void TheSlowdownLine_SaysOnlyWhatTheReadingsShow()
    {
        string T(int c) => $"{c} °C";

        Assert.Single(HistoryChart.Slowdown(Sample(_now), T), s => s.StartsWith("Nothing", StringComparison.Ordinal));
        Assert.Equal(2, HistoryChart.Slowdown(Sample(_now, cpu: 96, gpuLoad: 99), T).Count);
        Assert.Contains("96 °C", HistoryChart.Slowdown(Sample(_now, cpu: 96), T)[0]);
        Assert.Single(HistoryChart.Slowdown(null, T));
    }
}
