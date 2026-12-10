using System.Globalization;

namespace Vigil;

/// <summary>
/// One day of one part (the CPU or the GPU). Only sums and counts are kept, never the readings themselves, so a year
/// takes a few hundred KB at most.
/// <list type="bullet">
/// <item>Idle: the readings at under 10% load. Their temperature is the room's, give or take what the part gives off
/// at rest, so the rise over it no longer depends on the room.</item>
/// <item>By power: the temperature, the power and the fan, in bands of <see cref="PartHistory.BandWatts"/> watts.</item>
/// <item>By load: the temperature in ten bands of 10%, for a part whose power cannot be read.</item>
/// </list>
/// </summary>
public sealed class PartDay
{
    public const int PowerBands = 30, LoadBands = 10;

    public double IdleTemp { get; set; }
    public double IdlePower { get; set; }
    public int IdleCount { get; set; }
    /// <summary>The idle readings that had a power reading too.</summary>
    public int IdlePowerCount { get; set; }

    public double[] Temp { get; set; } = new double[PowerBands];
    public double[] Power { get; set; } = new double[PowerBands];
    public int[] Count { get; set; } = new int[PowerBands];
    public double[] Fan { get; set; } = new double[PowerBands];
    public int[] FanCount { get; set; } = new int[PowerBands];

    public double[] LoadTemp { get; set; } = new double[LoadBands];
    public int[] LoadCount { get; set; } = new int[LoadBands];

    public bool IsValid =>
        Temp?.Length == PowerBands && Power?.Length == PowerBands && Count?.Length == PowerBands &&
        Fan?.Length == PowerBands && FanCount?.Length == PowerBands && LoadTemp?.Length == LoadBands && LoadCount?.Length == LoadBands;

    public double? IdleMean => IdleCount >= PartHistory.MinReadings ? IdleTemp / IdleCount : null;
    public double? IdlePowerMean => IdlePowerCount >= PartHistory.MinReadings ? IdlePower / IdlePowerCount : null;

    /// <summary>
    /// How many degrees the part rises over its own idle that day, per watt over its idle power, in one power band:
    /// its thermal resistance there. Dust in the fans and dried paste raise it; the room does not.
    /// </summary>
    public double? PerWatt(int band)
    {
        if (Count[band] < PartHistory.MinReadings || IdleMean is not { } idle || IdlePowerMean is not { } idlePower) return null;
        double watts = Power[band] / Count[band] - idlePower;
        return watts < PartHistory.MinWatts ? null : (Temp[band] / Count[band] - idle) / watts;
    }

    /// <summary>The rise over idle in one power band that day, in degrees.</summary>
    public double? Rise(int band) =>
        Count[band] < PartHistory.MinReadings || IdleMean is not { } idle ? null : Temp[band] / Count[band] - idle;
}

/// <summary>One day: the CPU and the GPU.</summary>
public sealed class DayTemperatures
{
    public PartDay Cpu { get; set; } = new();
    public PartDay Gpu { get; set; } = new();

    public bool IsValid => Cpu?.IsValid == true && Gpu?.IsValid == true;

    public PartDay Part(string part) => part == "cpu" ? Cpu : Gpu;
}

/// <summary>What is kept on the disk: the days by date ("2026-12-09"), and the days the PC was cleaned.</summary>
public sealed class TemperatureHistoryData
{
    /// <summary>2: by power over idle. A file without it (the first shape, by load only) starts over.</summary>
    public int Version { get; set; }
    public Dictionary<string, DayTemperatures> Days { get; set; } = [];
    public List<string> Cleaned { get; set; } = [];
    /// <summary>When the last "hotter than normal" warning was given, so it comes at most once a week.</summary>
    public DateTime? LastWarning { get; set; }
}

/// <summary>
/// How a part compares now with before, at the same power (or, without a power reading, the same load).
/// </summary>
/// <param name="Degrees">How much warmer it runs now, in degrees, at its usual power over idle (or its usual load).</param>
/// <param name="PerWattBefore">Degrees per watt over idle before; null when compared by load.</param>
/// <param name="PerWattNow">Degrees per watt over idle in the last week; null when compared by load.</param>
/// <param name="FanPercent">How much faster its fan turns now at the same power, in percent; null when unknown.</param>
public sealed record HotterThanNormal(string Part, double Degrees, double? PerWattBefore = null, double? PerWattNow = null, double? FanPercent = null);

/// <summary>
/// A month of both parts: by power, the rise over idle at the part's usual power; by load, the temperature at its
/// usual load.
/// </summary>
public sealed record MonthPoint(string Month, double? Cpu, double? Gpu);

/// <summary>How one part is followed: "power" (the rise over idle at a power band) or "load", and which band.</summary>
/// <param name="From">The band's start: watts, or a load in percent.</param>
/// <param name="To">The band's end.</param>
public sealed record PartMethod(string Method, int From, int To);

/// <summary>The constants both parts share.</summary>
public static class PartHistory
{
    /// <summary>A band counts once it has this many readings (a minute at one every two seconds).</summary>
    public const int MinReadings = 30;
    /// <summary>A power band this close to idle says little about the cooling.</summary>
    public const double MinWatts = 10;
    /// <summary>Under this load, a reading counts as idle.</summary>
    public const float IdleLoad = 10;

    /// <summary>How wide a power band is: a CPU in 10 W steps up to 300 W, a GPU in 20 W steps up to 600 W.</summary>
    public static int BandWatts(string part) => part == "cpu" ? 10 : 20;
}

/// <summary>
/// Learns how well the CPU and the GPU are cooled, from the sensors' readings while they run (the system view on the
/// screen, a game, or the window open), and notices when they run warmer than they used to: dust in the fans, dried
/// thermal paste.
/// <para>
/// The room must not count: a summer afternoon warms every part without anything wrong. So what is compared is how
/// much a part rises over its own idle temperature that day, per watt it draws over its idle power, power band by
/// power band: its thermal resistance. The room lifts idle and load alike, and the difference stays. A heavier game
/// draws more watts, and the watts are divided out. Where a part's power cannot be read (the CPU without
/// administrator mode), its temperature at the same load is compared instead, and only a clear difference that lasts
/// a week counts.
/// </para>
/// The fan is kept too: it turns faster to make up for dust, which shows before the temperature does. The history
/// stays on this PC.
/// </summary>
public sealed class TemperatureHistory : IDisposable
{
    public const string FileName = "temperature-history.json";
    private static readonly TimeSpan WriteEvery = TimeSpan.FromMinutes(10);
    private const int KeepDays = 730;
    /// <summary>The last week is compared with what came before it, up to two months back.</summary>
    private const int RecentDays = 7, BaselineDays = 60;
    /// <summary>At least this many readings compared in all (ten minutes), from enough days on each side.</summary>
    private const int MinCompared = 300, MinRecentDays = 3, MinBaselineDays = 7;
    private static readonly string[] Parts = ["cpu", "gpu"];

    private readonly object _lock = new();
    private readonly bool _keep;
    private TemperatureHistoryData? _data;
    private bool _dirty;
    private DateTime? _lastWrite;

    /// <param name="keep">Read and write the file. The simulator keeps it all in memory.</param>
    public TemperatureHistory(bool keep = true) => _keep = keep;

    /// <summary>How many degrees warmer than normal counts.</summary>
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
                read.Days = read.Version == 2
                    ? (read.Days ?? []).Where(d => d.Value?.IsValid == true).ToDictionary(d => d.Key, d => d.Value)
                    : [];
                read.Version = 2;
                read.Cleaned ??= [];
            }
            return _data = read ?? new TemperatureHistoryData { Version = 2 };
        }
    }

    public void Add(SystemSnapshot s, DateTime now)
    {
        lock (_lock)
        {
            string key = DayKey(now);
            if (!Data.Days.TryGetValue(key, out DayTemperatures? day)) Data.Days[key] = day = new DayTemperatures();
            // The approximate CPU temperature is the motherboard's, not the CPU's own: it would skew the history.
            if (!s.CpuTempApprox) AddPart(day.Cpu, "cpu", s.CpuTemp, s.CpuLoad, s.CpuPowerW, s.CpuFanRpm);
            AddPart(day.Gpu, "gpu", s.GpuTemp, s.GpuLoad, s.GpuPowerW, s.GpuFanRpm);
            _dirty = true;
            // Counted from the first reading; a clock set back counts as time gone by too.
            _lastWrite ??= now;
            if ((now - _lastWrite.Value).Duration() < WriteEvery) return;
            Save(now);
            CheckHotter(now);
        }
    }

    private static void AddPart(PartDay day, string part, float? temp, float? load, float? power, float? fan)
    {
        if (temp is not { } t || load is not { } l) return;
        int loadBand = Math.Clamp((int)(l / 10), 0, PartDay.LoadBands - 1);
        day.LoadTemp[loadBand] += t;
        day.LoadCount[loadBand]++;
        if (l < PartHistory.IdleLoad)
        {
            day.IdleTemp += t;
            day.IdleCount++;
            if (power is { } p0)
            {
                day.IdlePower += p0;
                day.IdlePowerCount++;
            }
            return;
        }
        if (power is not { } p) return;
        int band = Math.Clamp((int)(p / PartHistory.BandWatts(part)), 0, PartDay.PowerBands - 1);
        day.Temp[band] += t;
        day.Power[band] += p;
        day.Count[band]++;
        if (fan is { } f)
        {
            day.Fan[band] += f;
            day.FanCount[band]++;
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
            _data = new TemperatureHistoryData { Version = 2 };
            _dirty = false;
            if (_keep) DataFiles.Delete(FileName);
        }
    }

    /// <summary>How big the file is, in bytes.</summary>
    public long FileSize => _keep ? DataFiles.Size(FileName) : 0;

    /// <summary>
    /// Everything the window shows: how many days are known, how each part is followed, the last twelve months, the
    /// cleanings, and how each part compares now.
    /// </summary>
    public HistoryReport Report(DateTime now)
    {
        lock (_lock)
        {
            PartMethod? cpu = Method("cpu"), gpu = Method("gpu");
            var months = new List<MonthPoint>();
            for (int i = 11; i >= 0; i--)
            {
                string prefix = new DateTime(now.Year, now.Month, 1).AddMonths(-i).ToString("yyyy-MM", CultureInfo.InvariantCulture);
                PartDay[] cpuDays = DaysFrom(prefix, "cpu"), gpuDays = DaysFrom(prefix, "gpu");
                months.Add(new MonthPoint(prefix, MonthValue(cpuDays, cpu), MonthValue(gpuDays, gpu)));
            }
            return new HistoryReport(Data.Days.Count, months, cpu, gpu, [.. Data.Cleaned], Compare(now, "cpu"), Compare(now, "gpu"));
        }
    }

    private PartDay[] DaysFrom(string monthPrefix, string part) =>
        Data.Days.Where(d => d.Key.StartsWith(monthPrefix, StringComparison.Ordinal)).Select(d => d.Value.Part(part)).ToArray();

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
        HotterThanNormal? hotter = Parts.Select(part => Compare(now, part))
            .Where(h => h is not null && h.Degrees >= Threshold).OrderByDescending(h => h!.Degrees).FirstOrDefault();
        if (hotter is null) return;
        Data.LastWarning = now;
        _dirty = true;
        Save(now);
        Log.Info($"temperature history: {hotter.Part} {hotter.Degrees:0.0}° warmer than normal");
        Hotter?.Invoke(hotter);
    }

    /// <summary>
    /// How a part is followed: by power when enough of its days have a power band to compare, otherwise by load. The
    /// band charted is the one with the most readings: its usual power, or its usual load.
    /// </summary>
    private PartMethod? Method(string part)
    {
        PartDay[] days = Data.Days.Values.Select(d => d.Part(part)).ToArray();
        var power = new long[PartDay.PowerBands];
        foreach (PartDay day in days)
        {
            for (int band = 0; band < PartDay.PowerBands; band++)
            {
                if (day.PerWatt(band) is not null) power[band] += day.Count[band];
            }
        }
        int width = PartHistory.BandWatts(part);
        if (power.Max() > 0)
        {
            int band = Array.IndexOf(power, power.Max());
            return new PartMethod("power", band * width, band * width + width);
        }
        var load = new long[PartDay.LoadBands];
        foreach (PartDay day in days)
        {
            for (int band = 0; band < PartDay.LoadBands; band++) load[band] += day.LoadCount[band];
        }
        if (load.Max() == 0) return null;
        int usual = Array.IndexOf(load, load.Max());
        return new PartMethod("load", usual * 10, usual * 10 + 10);
    }

    /// <summary>A month's point: the rise over idle at the usual power band, or the temperature at the usual load.</summary>
    private static double? MonthValue(PartDay[] days, PartMethod? method)
    {
        if (method is null) return null;
        if (method.Method == "power")
        {
            int band = method.From / (method.To - method.From);
            double sum = 0;
            int count = 0;
            foreach (PartDay day in days)
            {
                if (day.Rise(band) is not { } rise || day.PerWatt(band) is null) continue;
                sum += rise * day.Count[band];
                count += day.Count[band];
            }
            return count < PartHistory.MinReadings ? null : sum / count;
        }
        int loadBand = method.From / 10;
        int n = days.Sum(d => d.LoadCount[loadBand]);
        return n < PartHistory.MinReadings ? null : days.Sum(d => d.LoadTemp[loadBand]) / n;
    }

    /// <summary>
    /// The last week against the two months before it (or since the last cleaning, if later). By power: band by band,
    /// the degrees per watt over idle, each band weighted by how much both sides saw of it, and the difference turned
    /// back into degrees at that band's watts over idle. By load, for a part without a power reading: the temperature
    /// band by band, as before. Null when there is not enough of either side to tell.
    /// </summary>
    private HotterThanNormal? Compare(DateTime now, string part)
    {
        string recentFrom = DayKey(now.AddDays(-(RecentDays - 1)));
        string baselineFrom = DayKey(now.AddDays(-BaselineDays));
        string cleaned = Data.Cleaned.Count > 0 ? Data.Cleaned.Max(StringComparer.Ordinal)! : "";
        if (string.CompareOrdinal(cleaned, baselineFrom) > 0) baselineFrom = cleaned;

        PartDay[] recent = Data.Days.Where(d => string.CompareOrdinal(d.Key, recentFrom) >= 0).Select(d => d.Value.Part(part)).ToArray();
        PartDay[] baseline = Data.Days
            .Where(d => string.CompareOrdinal(d.Key, baselineFrom) >= 0 && string.CompareOrdinal(d.Key, recentFrom) < 0)
            .Select(d => d.Value.Part(part)).ToArray();
        // A part with power readings is never compared by load: the room would count again.
        return Method(part)?.Method == "power" ? ByPower(part, recent, baseline) : ByLoad(part, recent, baseline);
    }

    private static HotterThanNormal? ByPower(string part, PartDay[] recent, PartDay[] baseline)
    {
        bool Compared(PartDay d) => Enumerable.Range(0, PartDay.PowerBands).Any(b => d.PerWatt(b) is not null);
        if (recent.Count(Compared) < MinRecentDays || baseline.Count(Compared) < MinBaselineDays) return null;

        double degrees = 0, before = 0, after = 0, weight = 0, fanChange = 0, fanWeight = 0;
        for (int band = 0; band < PartDay.PowerBands; band++)
        {
            (double perWatt, double watts, int n) Side(PartDay[] days)
            {
                double sum = 0, wattSum = 0;
                int count = 0;
                foreach (PartDay day in days)
                {
                    if (day.PerWatt(band) is not { } r) continue;
                    sum += r * day.Count[band];
                    wattSum += (day.Power[band] / day.Count[band] - day.IdlePowerMean!.Value) * day.Count[band];
                    count += day.Count[band];
                }
                return count == 0 ? (0, 0, 0) : (sum / count, wattSum / count, count);
            }
            var (rb, wb, nb) = Side(baseline);
            var (rr, wr, nr) = Side(recent);
            if (nb < PartHistory.MinReadings || nr < PartHistory.MinReadings) continue;
            double w = Math.Min(nb, nr);
            // The change in degrees per watt, at the watts this band runs over idle.
            degrees += (rr - rb) * (wb + wr) / 2 * w;
            before += rb * w;
            after += rr * w;
            weight += w;

            int fb = baseline.Sum(d => d.FanCount[band]), fr = recent.Sum(d => d.FanCount[band]);
            if (fb >= PartHistory.MinReadings && fr >= PartHistory.MinReadings)
            {
                double fanBefore = baseline.Sum(d => d.Fan[band]) / fb, fanNow = recent.Sum(d => d.Fan[band]) / fr;
                if (fanBefore > 0)
                {
                    fanChange += (fanNow / fanBefore - 1) * 100 * w;
                    fanWeight += w;
                }
            }
        }
        if (weight < MinCompared) return null;
        return new HotterThanNormal(part, degrees / weight, before / weight, after / weight, fanWeight > 0 ? fanChange / fanWeight : null);
    }

    private static HotterThanNormal? ByLoad(string part, PartDay[] recent, PartDay[] baseline)
    {
        if (recent.Count(d => d.LoadCount.Sum() > 0) < MinRecentDays || baseline.Count(d => d.LoadCount.Sum() > 0) < MinBaselineDays) return null;
        double weighted = 0, weight = 0;
        for (int band = 0; band < PartDay.LoadBands; band++)
        {
            int rc = recent.Sum(d => d.LoadCount[band]), bc = baseline.Sum(d => d.LoadCount[band]);
            if (rc < PartHistory.MinReadings || bc < PartHistory.MinReadings) continue;
            double difference = recent.Sum(d => d.LoadTemp[band]) / rc - baseline.Sum(d => d.LoadTemp[band]) / bc;
            double w = Math.Min(rc, bc);
            weighted += difference * w;
            weight += w;
        }
        return weight < MinCompared ? null : new HotterThanNormal(part, weighted / weight);
    }

    private static string DayKey(DateTime day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>The history as the window shows it. A method of null means nothing known yet for that part.</summary>
public sealed record HistoryReport(
    int Days, IReadOnlyList<MonthPoint> Months, PartMethod? CpuMethod, PartMethod? GpuMethod, IReadOnlyList<string> Cleaned,
    HotterThanNormal? Cpu, HotterThanNormal? Gpu);
