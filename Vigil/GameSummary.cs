namespace Vigil;

/// <summary>
/// What the summary after a game can show, by id: the user picks up to <see cref="Max"/> of them, in order.
/// Temperatures and loads come as the highest or the average over the game; the power is the CPU's and the GPU's
/// together; the alert time counts how long a temperature was past its limit.
/// </summary>
public static class GameSummaryItems
{
    public const int Max = 4;

    public static readonly string[] All =
    [
        "cpu-temp-max", "cpu-temp-avg", "cpu-load-avg",
        "gpu-temp-max", "gpu-temp-avg", "gpu-load-avg",
        "power-max", "ram-max", "vram-max", "alert-time"
    ];

    public static readonly string[] Defaults = ["cpu-temp-max", "gpu-temp-max", "gpu-load-avg", "alert-time"];

    /// <summary>Known ids only, each once, at most <see cref="Max"/>. An empty list stays empty: just the length.</summary>
    public static List<string> Clean(IReadOnlyList<string>? items) =>
        (items ?? []).Where(All.Contains).Distinct().Take(Max).ToList();
}

/// <summary>How the screen sums up a game once it is over.</summary>
public sealed class GameSummarySettings
{
    public static readonly int[] SecondsChoices = [10, 20, 30, 60];
    public static readonly int[] MinutesChoices = [5, 10, 20, 30];

    public bool On { get; set; } = true;
    /// <summary>How long the summary stays on the screen.</summary>
    public int Seconds { get; set; } = 20;
    /// <summary>
    /// Shorter games get no summary: a quick look at a full-screen video, or a game left after a minute, is not
    /// worth one.
    /// </summary>
    public int MinMinutes { get; set; } = 10;
    public List<string> Items { get; set; } = [.. GameSummaryItems.Defaults];

    /// <summary>A copy with every value in range: the display thread may be reading this one.</summary>
    public GameSummarySettings Cleaned() => new()
    {
        On = On,
        Seconds = SecondsChoices.Contains(Seconds) ? Seconds : 20,
        MinMinutes = MinutesChoices.Contains(MinMinutes) ? MinMinutes : 10,
        Items = GameSummaryItems.Clean(Items)
    };
}

/// <summary>
/// One game, summed up: when it ran, and the highest and average readings while it did. <see cref="App"/> is the app
/// that filled the screen (none in a summary from before Vigil told apps apart).
/// </summary>
public sealed record GameSummary(
    DateTime Start,
    DateTime End,
    float? CpuTempMax,
    float? CpuTempAvg,
    bool CpuTempApprox,
    float? CpuLoadAvg,
    float? GpuTempMax,
    float? GpuTempAvg,
    float? GpuLoadAvg,
    float? PowerMax,
    float? RamMaxGb,
    float? VramMaxGb,
    TimeSpan AlertTime,
    bool CpuHot,
    bool GpuHot,
    GameApp? App = null)
{
    public TimeSpan Length => End - Start;

    /// <summary>Made-up numbers, for the window's preview.</summary>
    public static GameSummary Sample { get; } = new(
        new DateTime(2026, 1, 1, 21, 12, 0), new DateTime(2026, 1, 1, 23, 25, 0),
        84, 71, false, 38, 76, 69, 92, 312, 18.2f, 7.1f, TimeSpan.Zero, false, false);
}

/// <summary>
/// Sums up a game while it runs, from the sensors' readings. Each reading counts once, however often it is offered
/// (the screen asks every second, the sensors read every two).
/// </summary>
public sealed class GameRecorder(DateTime start, GameApp? app = null)
{
    /// <summary>A gap longer than this between readings (the sensors paused) does not count as time in alert.</summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(10);
    private const AlertFlags TempAlerts = AlertFlags.CpuTemp | AlertFlags.CoreTemp | AlertFlags.GpuTemp;

    private SystemSnapshot? _last;
    private DateTime _lastAt;
    private Stat _cpuTemp, _cpuLoad, _gpuTemp, _gpuLoad;
    private float? _power, _ram, _vram;
    private bool _approx;
    private TimeSpan _alert;

    public DateTime Start { get; } = start;

    /// <summary>The app that filled the screen when the game began.</summary>
    public GameApp? App { get; } = app;

    /// <summary>How many readings were taken: none means the sensors never ran, and there is nothing to show.</summary>
    public int Samples { get; private set; }

    public void Add(SystemSnapshot s, DateTime now)
    {
        if (ReferenceEquals(s, _last) || ReferenceEquals(s, SystemSnapshot.Empty)) return;
        if (_last is not null && (_last.Alerts & TempAlerts) != 0 && now - _lastAt <= MaxGap) _alert += now - _lastAt;
        _last = s;
        _lastAt = now;
        Samples++;

        _cpuTemp.Add(s.CpuTemp);
        _cpuLoad.Add(s.CpuLoad);
        _gpuTemp.Add(s.GpuTemp);
        _gpuLoad.Add(s.GpuLoad);
        _approx |= s.CpuTempApprox && s.CpuTemp is not null;
        float? power = s.CpuPowerW is null && s.GpuPowerW is null ? null : (s.CpuPowerW ?? 0) + (s.GpuPowerW ?? 0);
        _power = Max(_power, power);
        _ram = Max(_ram, s.RamUsedGb);
        _vram = Max(_vram, s.VramUsedGb);
    }

    public GameSummary Finish(DateTime end, AlertLimits limits) => new(
        Start, end,
        _cpuTemp.Max, _cpuTemp.Average, _approx, _cpuLoad.Average,
        _gpuTemp.Max, _gpuTemp.Average, _gpuLoad.Average,
        _power, _ram, _vram, _alert,
        _cpuTemp.Max >= limits.CpuTemp, _gpuTemp.Max >= limits.GpuTemp, App);

    private static float? Max(float? a, float? b) => a is null ? b : b is null ? a : MathF.Max(a.Value, b.Value);

    private struct Stat
    {
        private double _sum;
        private int _count;

        public float? Max { get; private set; }
        public readonly float? Average => _count == 0 ? null : (float)(_sum / _count);

        public void Add(float? value)
        {
            if (value is not { } v || float.IsNaN(v)) return;
            _sum += v;
            _count++;
            Max = Max is { } m ? MathF.Max(m, v) : v;
        }
    }
}
