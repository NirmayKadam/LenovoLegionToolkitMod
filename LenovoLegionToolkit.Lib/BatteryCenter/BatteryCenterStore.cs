using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using LenovoLegionToolkit.Lib.Utils;
using Newtonsoft.Json;

namespace LenovoLegionToolkit.Lib.BatteryCenter;

/// <summary>The battery's health on one day.</summary>
public sealed record BatteryHealthEntry(DateTime Date, int DesignCapacity, int FullChargeCapacity, int CycleCount)
{
    /// <summary>How much of its designed capacity the battery still holds, in percent; null when the battery doesn't say.</summary>
    public double? HealthPercent => DesignCapacity > 0 && FullChargeCapacity > 0 ? Math.Round(FullChargeCapacity * 100.0 / DesignCapacity, 1) : null;
}

/// <summary>
/// The battery center's records (Round F6), on this laptop only: the battery's health once a day
/// (<c>battery_health.csv</c>) and how fast each power mode drains it (<c>battery_drain.json</c>, a running average).
/// </summary>
public sealed class BatteryCenterStore(string folder)
{
    public static BatteryCenterStore Default { get; } = new(Path.Combine(Folders.AppData, "battery"));

    private string HealthFile => Path.Combine(folder, "battery_health.csv");
    private string DrainFile => Path.Combine(folder, "battery_drain.json");

    /// <summary>Adds today's health unless today already has an entry. True when it was added.</summary>
    public bool RecordHealth(BatteryHealthEntry entry)
    {
        if (ReadHealth().Any(e => e.Date.Date == entry.Date.Date))
            return false;

        Directory.CreateDirectory(folder);
        File.AppendAllLines(HealthFile, [string.Create(CultureInfo.InvariantCulture,
            $"{entry.Date:yyyy-MM-dd},{entry.DesignCapacity},{entry.FullChargeCapacity},{entry.CycleCount}")]);
        return true;
    }

    /// <summary>The health entries, oldest first; lines that can't be read are skipped.</summary>
    public IReadOnlyList<BatteryHealthEntry> ReadHealth()
    {
        if (!File.Exists(HealthFile))
            return [];

        var entries = new List<BatteryHealthEntry>();
        foreach (var line in File.ReadAllLines(HealthFile))
        {
            var p = line.Split(',');
            if (p.Length == 4
                && DateTime.TryParseExact(p[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                && int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var design)
                && int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var full)
                && int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var cycles))
            {
                entries.Add(new BatteryHealthEntry(date, design, full, cycles));
            }
        }

        return entries.OrderBy(e => e.Date).ToList();
    }

    /// <summary>A power mode's drain so far: the sum of the readings (mW) and how many there were.</summary>
    public sealed record Drain(double SumMilliwatts, int Count)
    {
        public double? AverageMilliwatts => Count > 0 ? SumMilliwatts / Count : null;
    }

    public IReadOnlyDictionary<int, Drain> ReadDrain()
    {
        try
        {
            return File.Exists(DrainFile)
                ? JsonConvert.DeserializeObject<Dictionary<int, Drain>>(File.ReadAllText(DrainFile)) ?? new Dictionary<int, Drain>()
                : new Dictionary<int, Drain>();
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            Log.Instance.Trace($"Battery drain file can't be read; starting again.", ex);
            return new Dictionary<int, Drain>();
        }
    }

    /// <summary>Adds one drain reading for <paramref name="powerMode"/>.</summary>
    public void AddDrain(int powerMode, double milliwatts)
    {
        var drain = ReadDrain().ToDictionary(d => d.Key, d => d.Value);
        var old = drain.GetValueOrDefault(powerMode, new Drain(0, 0));
        drain[powerMode] = new Drain(old.SumMilliwatts + milliwatts, old.Count + 1);

        Directory.CreateDirectory(folder);
        File.WriteAllText(DrainFile, JsonConvert.SerializeObject(drain));
    }

    /// <summary>
    /// How long the battery would last from <paramref name="remainingMilliwattHours"/> at <paramref name="averageMilliwatts"/>;
    /// null without enough readings (<paramref name="readings"/> under 10, i.e. 10 minutes on battery in that mode).
    /// </summary>
    public static TimeSpan? Runtime(int remainingMilliwattHours, double? averageMilliwatts, int readings) =>
        readings >= 10 && averageMilliwatts > 0 && remainingMilliwattHours > 0
            ? TimeSpan.FromHours(remainingMilliwattHours / averageMilliwatts.Value)
            : null;
}
