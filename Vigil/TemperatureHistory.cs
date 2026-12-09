using System.Globalization;

namespace Vigil;

/// <summary>
/// One day of temperatures, by how loaded the part was: ten bands of 10% each. Only the sums and the counts are
/// kept, never the readings themselves, so a year takes about 100 KB.
/// </summary>
public sealed class DayTemperatures
{
    public const int Bands = 10;

    public double[] CpuSum { get; set; } = new double[Bands];
    public int[] CpuCount { get; set; } = new int[Bands];
    public double[] GpuSum { get; set; } = new double[Bands];
    public int[] GpuCount { get; set; } = new int[Bands];

    public bool IsValid => CpuSum?.Length == Bands && CpuCount?.Length == Bands && GpuSum?.Length == Bands && GpuCount?.Length == Bands;
}

/// <summary>What is kept on the disk: the days by date ("2026-12-09"), and the days the PC was cleaned.</summary>
public sealed class TemperatureHistoryData
{
    public Dictionary<string, DayTemperatures> Days { get; set; } = [];
    public List<string> Cleaned { get; set; } = [];
    /// <summary>When the last "hotter than normal" warning was given, so it comes at most once a week.</summary>
    public DateTime? LastWarning { get; set; }
}

/// <summary>The PC runs hotter than it used to, at the same load.</summary>
public sealed record HotterThanNormal(string Part, double Degrees);

/// <summary>A month of one part: its average temperature at the part's usual load.</summary>
public sealed record MonthPoint(string Month, double? Cpu, double? Gpu);

/// <summary>
/// Learns how warm the CPU and the GPU usually run, at each load, from the sensors' readings while they run (the
/// system view on the screen, a game summed up, or the window open), and notices when they run warmer than they
/// used to at the same load: dust in the fans, dried thermal paste. Summer warms a room too, so it only speaks up for
/// a clear difference that lasts a week. The history stays on this PC.
/// </summary>
public sealed class TemperatureHistory : IDisposable
{
    public const string FileName = "temperature-history.json";
    private static readonly TimeSpan WriteEvery = TimeSpan.FromMinutes(10);
    private const int KeepDays = 730;
    /// <summary>The last week is compared with what came before it, up to two months back.</summary>
    private const int RecentDays = 7, BaselineDays = 60;
    /// <summary>A band counts once it has this many readings on both sides (a minute at one every two seconds).</summary>
    private const int MinBandReadings = 30;
    /// <summary>At least this many readings compared in all (ten minutes), from enough days on each side.</summary>
    private const int MinReadings = 300, MinRecentDays = 3, MinBaselineDays = 7;

    private readonly object _lock = new();
    private readonly bool _keep;
    private TemperatureHistoryData? _data;
    private bool _dirty;
    private DateTime? _lastWrite;

    /// <param name="keep">Read and write the file. The simulator keeps it all in memory.</param>
    public TemperatureHistory(bool keep = true) => _keep = keep;

    /// <summary>How many degrees warmer than normal counts. Set from the settings.</summary>
    public int Threshold { get; set; } = 8;

    /// <summary>Raised (on the sensors' thread) when the PC runs hotter than normal; at most once a week.</summary>
    public event Action<HotterThanNormal>? Hotter;

    private TemperatureHistoryData Data
    {
        get
        {
            if (_data is not null) return _data;
            TemperatureHistoryData? read = _keep ? DataFiles.Read<TemperatureHistoryData>(FileName) : null;
            if (read is not null)
            {
                read.Days = (read.Days ?? []).Where(d => d.Value?.IsValid == true).ToDictionary(d => d.Key, d => d.Value);
                read.Cleaned ??= [];
            }
            return _data = read ?? new TemperatureHistoryData();
        }
    }

    public void Add(SystemSnapshot s, DateTime now)
    {
        lock (_lock)
        {
            string key = DayKey(now);
            if (!Data.Days.TryGetValue(key, out DayTemperatures? day)) Data.Days[key] = day = new DayTemperatures();
            // The approximate CPU temperature is the motherboard's, not the CPU's own: it would skew the history.
            if (s.CpuTemp is { } cpu && !s.CpuTempApprox && s.CpuLoad is { } cpuLoad)
            {
                day.CpuSum[Band(cpuLoad)] += cpu;
                day.CpuCount[Band(cpuLoad)]++;
            }
            if (s.GpuTemp is { } gpu && s.GpuLoad is { } gpuLoad)
            {
                day.GpuSum[Band(gpuLoad)] += gpu;
                day.GpuCount[Band(gpuLoad)]++;
            }
            _dirty = true;
            // Counted from the first reading; a clock set back counts as time gone by too.
            _lastWrite ??= now;
            if ((now - _lastWrite.Value).Duration() < WriteEvery) return;
            Save(now);
            CheckHotter(now);
        }
    }

    /// <summary>Writes what is new; at exit, and every ten minutes while readings come.</summary>
    public void Flush()
    {
        lock (_lock) Save(DateTime.Now);
    }

    public void Dispose() => Flush();

    /// <summary>The PC was cleaned today: from now on, it is compared with itself after the cleaning.</summary>
    public void MarkCleaned(DateTime now)
    {
        lock (_lock)
        {
            string today = DayKey(now);
            if (!Data.Cleaned.Contains(today)) Data.Cleaned.Add(today);
            _dirty = true;
            Save(now);
        }
    }

    /// <summary>Forgets everything: the file goes.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _data = new TemperatureHistoryData();
            _dirty = false;
            if (_keep) DataFiles.Delete(FileName);
        }
    }

    /// <summary>How big the file is, in bytes.</summary>
    public long FileSize => _keep ? DataFiles.Size(FileName) : 0;

    /// <summary>
    /// Everything the window shows: how many days are known, the last twelve months at each part's usual load, the
    /// cleanings, and whether it runs hotter than normal now.
    /// </summary>
    public HistoryReport Report(DateTime now)
    {
        lock (_lock)
        {
            int cpuBand = UsualBand(d => d.CpuCount), gpuBand = UsualBand(d => d.GpuCount);
            var months = new List<MonthPoint>();
            for (int i = 11; i >= 0; i--)
            {
                DateTime month = new DateTime(now.Year, now.Month, 1).AddMonths(-i);
                string prefix = month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                DayTemperatures[] days = Data.Days.Where(d => d.Key.StartsWith(prefix, StringComparison.Ordinal)).Select(d => d.Value).ToArray();
                months.Add(new MonthPoint(prefix, Average(days, d => d.CpuSum, d => d.CpuCount, cpuBand), Average(days, d => d.GpuSum, d => d.GpuCount, gpuBand)));
            }
            return new HistoryReport(
                Data.Days.Count, months, cpuBand, gpuBand, [.. Data.Cleaned], Compare(now, "cpu"), Compare(now, "gpu"));
        }
    }

    private void Save(DateTime now)
    {
        _lastWrite = now;
        if (!_dirty || !_keep) return;
        // Two years are plenty to compare against.
        string oldest = DayKey(now.AddDays(-KeepDays));
        foreach (string old in Data.Days.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) Data.Days.Remove(old);
        DataFiles.Write(FileName, Data);
        _dirty = false;
    }

    private void CheckHotter(DateTime now)
    {
        if (Data.LastWarning is { } last && now - last < TimeSpan.FromDays(7)) return;
        HotterThanNormal? hotter = new[] { Compare(now, "cpu"), Compare(now, "gpu") }
            .Where(h => h is not null && h.Degrees >= Threshold).OrderByDescending(h => h!.Degrees).FirstOrDefault();
        if (hotter is null) return;
        Data.LastWarning = now;
        _dirty = true;
        Save(now);
        Log.Info($"temperature history: {hotter.Part} {hotter.Degrees:0.0}° warmer than normal");
        Hotter?.Invoke(hotter);
    }

    /// <summary>
    /// The last week against the two months before it (or since the last cleaning, if later), band by band, each band
    /// weighted by how much both sides saw of it. Null when there is not enough of either side to tell.
    /// </summary>
    private HotterThanNormal? Compare(DateTime now, string part)
    {
        string recentFrom = DayKey(now.AddDays(-(RecentDays - 1)));
        string baselineFrom = DayKey(now.AddDays(-BaselineDays));
        string cleaned = Data.Cleaned.Count > 0 ? Data.Cleaned.Max(StringComparer.Ordinal)! : "";
        if (string.CompareOrdinal(cleaned, baselineFrom) > 0) baselineFrom = cleaned;

        var recent = Data.Days.Where(d => string.CompareOrdinal(d.Key, recentFrom) >= 0).Select(d => d.Value).ToArray();
        var baseline = Data.Days.Where(d => string.CompareOrdinal(d.Key, baselineFrom) >= 0 && string.CompareOrdinal(d.Key, recentFrom) < 0)
            .Select(d => d.Value).ToArray();
        Func<DayTemperatures, double[]> sums = part == "cpu" ? d => d.CpuSum : d => d.GpuSum;
        Func<DayTemperatures, int[]> counts = part == "cpu" ? d => d.CpuCount : d => d.GpuCount;
        if (recent.Count(d => counts(d).Sum() > 0) < MinRecentDays || baseline.Count(d => counts(d).Sum() > 0) < MinBaselineDays) return null;

        double weighted = 0, weight = 0;
        for (int band = 0; band < DayTemperatures.Bands; band++)
        {
            int rc = recent.Sum(d => counts(d)[band]), bc = baseline.Sum(d => counts(d)[band]);
            if (rc < MinBandReadings || bc < MinBandReadings) continue;
            double difference = recent.Sum(d => sums(d)[band]) / rc - baseline.Sum(d => sums(d)[band]) / bc;
            double w = Math.Min(rc, bc);
            weighted += difference * w;
            weight += w;
        }
        return weight < MinReadings ? null : new HotterThanNormal(part, weighted / weight);
    }

    /// <summary>The load band the part spends the most readings in: its temperature there is the one charted.</summary>
    private int UsualBand(Func<DayTemperatures, int[]> counts)
    {
        var totals = new long[DayTemperatures.Bands];
        foreach (DayTemperatures day in Data.Days.Values)
        {
            for (int band = 0; band < DayTemperatures.Bands; band++) totals[band] += counts(day)[band];
        }
        return totals.Max() == 0 ? -1 : Array.IndexOf(totals, totals.Max());
    }

    private static double? Average(DayTemperatures[] days, Func<DayTemperatures, double[]> sums, Func<DayTemperatures, int[]> counts, int band)
    {
        if (band < 0) return null;
        int count = days.Sum(d => counts(d)[band]);
        return count < MinBandReadings ? null : days.Sum(d => sums(d)[band]) / count;
    }

    private static int Band(float load) => Math.Clamp((int)(load / 10), 0, DayTemperatures.Bands - 1);

    private static string DayKey(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>The history as the window shows it. A band of -1 means nothing known yet.</summary>
public sealed record HistoryReport(
    int Days, IReadOnlyList<MonthPoint> Months, int CpuBand, int GpuBand, IReadOnlyList<string> Cleaned,
    HotterThanNormal? Cpu, HotterThanNormal? Gpu);
