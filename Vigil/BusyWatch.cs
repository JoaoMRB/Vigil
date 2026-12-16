namespace Vigil;

/// <summary>
/// What keeps the PC busy in the background. Every couple of seconds the display thread hands it a sample: the whole
/// CPU first, which costs nothing, and only once that is busy, every app's share. The apps left out (the one in
/// front, a game, those the user named) don't count. When the rest together stay past <see cref="Limit"/> for
/// <see cref="Hold"/>, it is <see cref="Current"/>: the screen can show it. Once they stay under it for
/// <see cref="Release"/>, it is over and goes into the <see cref="History"/>, kept in busy.json, also when the screen
/// could not show it (during a game, while locked). It never goes online, and never touches the apps it names.
/// </summary>
public sealed class BusyWatch : IDisposable
{
    /// <summary>The apps in the background together past this share of the whole CPU keep the PC busy.</summary>
    public const float Limit = 0.15f;
    /// <summary>An app with a smaller share is not named, unless none has more (the load spread thin over many).</summary>
    private const float MinShare = 0.01f;
    /// <summary>How many apps are named, the busiest first.</summary>
    public const int MaxApps = 3;
    public const int MaxHistory = 50;
    private const string FileName = "busy.json";
    /// <summary>A longer gap between samples (the PC slept, the screen was unplugged): what went on ends at the last one.</summary>
    private static readonly TimeSpan MaxGap = TimeSpan.FromSeconds(10);

    private readonly IBusyProbe _probe;
    private readonly bool _keepFiles;
    private readonly object _historyLock = new();

    private DateTime? _last, _underSince;
    /// <summary>From the first sample past the limit; it counts once it has lasted <see cref="Hold"/>.</summary>
    private Episode? _episode;
    private volatile BusyNow? _current;
    private volatile IReadOnlyList<BusyEpisode>? _history;

    /// <param name="probe">Where the CPU is read: Windows, or the simulator's pretend PC.</param>
    /// <param name="keepFiles">Read and write busy.json (not in the checks).</param>
    public BusyWatch(IBusyProbe probe, bool keepFiles)
    {
        _probe = probe;
        _keepFiles = keepFiles;
    }

    /// <summary>How long the background must stay busy before it counts. A spike shorter than this is nothing.</summary>
    public TimeSpan Hold { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long it must stay calm again before it is over, so it doesn't go and come back at each dip.</summary>
    public TimeSpan Release { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>What keeps the PC busy now, once it has lasted; null when nothing does.</summary>
    public BusyNow? Current => _current;

    /// <summary>What kept the PC busy, the latest first, at most <see cref="MaxHistory"/>.</summary>
    public IReadOnlyList<BusyEpisode> History
    {
        get
        {
            if (_history is { } history) return history;
            lock (_historyLock)
            {
                return _history ??= _keepFiles ? Clean(DataFiles.Read<List<BusyEpisode>>(FileName)) : [];
            }
        }
    }

    /// <summary>
    /// Raised when something starts keeping the PC busy (once it has lasted), when it is over and in the history, and
    /// when the history is cleared. On the display thread, but for a clear.
    /// </summary>
    public event Action? Changed;

    /// <summary>One sample: how busy the CPU is now, and with what. On the display thread only.</summary>
    public void Sample(DateTime now, BusyContext context)
    {
        if (_last is { } last && now - last > MaxGap) End(last);
        DateTime? previous = _last;
        _last = now;

        float? total = _probe.Total();
        if (total is null) return;
        // Only a busy CPU is worth reading every process for: the apps in the background are part of the whole.
        IReadOnlyList<AppLoad>? apps = total >= Limit ? _probe.Apps() : [];
        if (apps is null) return; // a first reading of the apps, for the next one to be compared with

        HashSet<string> leftOut = [.. context.LeaveOut];
        if (apps.Count > 0 && _probe.Foreground() is { } front) leftOut.Add(front);
        List<AppLoad> background = [.. apps.Where(a => !leftOut.Contains(a.Id)).OrderByDescending(a => a.Share)];
        // The few that may be named get their real names: their files', or the services svchost runs.
        for (int i = 0; i < Math.Min(MaxApps, background.Count); i++) background[i] = background[i] with { Name = _probe.NameOf(background[i]) };

        if (background.Sum(a => a.Share) >= Limit)
        {
            _underSince = null;
            // The readings cover the time since the sample before: that is when it began.
            _episode ??= new Episode(previous ?? now);
            _episode.Add(background, previous is { } p ? now - p : TimeSpan.Zero, context.During);
            if (now - _episode.Start >= Hold)
            {
                bool started = _current is null;
                _current = new BusyNow(_episode.Start, Named(background), total.Value);
                if (started) Changed?.Invoke();
            }
        }
        else if (_episode is not null)
        {
            if (_current is null)
            {
                _episode = null; // a spike, shorter than the hold
                return;
            }
            _underSince ??= now;
            if (now - _underSince >= Release) End(_underSince.Value);
            // Still on the screen for a moment: its apps as they were, the whole CPU as it is now, calming down.
            else _current = _current with { Total = total.Value };
        }
    }

    /// <summary>Switched off: whatever was going on is let go, not kept in the history.</summary>
    public void Stop()
    {
        bool shown = _current is not null;
        _episode = null;
        _current = null;
        _underSince = null;
        _last = null;
        if (shown) Changed?.Invoke();
    }

    /// <summary>Clears the history and its file.</summary>
    public void ClearHistory()
    {
        lock (_historyLock)
        {
            _history = [];
            if (_keepFiles) DataFiles.Delete(FileName);
        }
        Changed?.Invoke();
    }

    /// <summary>Lets go of what the probe holds (its buffer). After the display thread has stopped.</summary>
    public void Dispose() => (_probe as IDisposable)?.Dispose();

    /// <summary>What was going on is over at <paramref name="end"/>: into the history, if it lasted long enough to count.</summary>
    private void End(DateTime end)
    {
        Episode? episode = _episode;
        bool counted = _current is not null;
        _episode = null;
        _current = null;
        _underSince = null;
        if (episode is null || !counted) return;

        var entry = new BusyEpisode(episode.Start, end, episode.During, episode.Busiest(end));
        List<BusyEpisode> history;
        lock (_historyLock)
        {
            history = [entry, .. History.Take(MaxHistory - 1)];
            _history = history;
        }
        if (_keepFiles) DataFiles.Write(FileName, history);
        Changed?.Invoke();
        // Which programs, as for games; never how much: the log keeps no readings.
        Log.Info($"busy: {entry.End - entry.Start:h\\:mm\\:ss}{(entry.During is { } d ? $" during {(d.Game ? "a game" : "a video")}" : "")}, " +
            string.Join(", ", entry.Apps.Select(a => a.Id)));
    }

    private static List<BusyApp> Named(IEnumerable<AppLoad> apps) => Busiest(apps.Select(a => new BusyApp(a.Id, a.Name, a.Share)));

    /// <summary>The busiest apps, at most <see cref="MaxApps"/>, leaving out the ones under <see cref="MinShare"/> when others are not.</summary>
    private static List<BusyApp> Busiest(IEnumerable<BusyApp> apps)
    {
        List<BusyApp> top = [.. apps.OrderByDescending(a => a.Share).Take(MaxApps)];
        return top.Count > 0 && top[0].Share >= MinShare ? [.. top.Where(a => a.Share >= MinShare)] : top;
    }

    /// <summary>A history read back from its file, with whatever a hand edit broke left out.</summary>
    private static List<BusyEpisode> Clean(List<BusyEpisode>? read) =>
        [.. (read ?? []).Where(e => e is not null && e.End >= e.Start && e.Apps is not null).OrderByDescending(e => e.Start).Take(MaxHistory)];

    /// <summary>What keeps the PC busy, summed up as it goes: each app's share times how long, for its average at the end.</summary>
    private sealed class Episode(DateTime start)
    {
        private readonly Dictionary<string, (string Id, string Name, double Seconds)> _apps = [];

        public DateTime Start { get; } = start;

        /// <summary>What filled the screen while it went on, the first seen.</summary>
        public BusyDuring? During { get; private set; }

        /// <summary>
        /// One sample's apps, the busiest first. The first <see cref="MaxApps"/> carry their real names; the others
        /// keep a real name found before.
        /// </summary>
        public void Add(IReadOnlyList<AppLoad> apps, TimeSpan span, BusyDuring? during)
        {
            During ??= during;
            for (int i = 0; i < apps.Count; i++)
            {
                AppLoad app = apps[i];
                bool known = _apps.TryGetValue(app.Key, out var sum);
                string name = known && i >= MaxApps ? sum.Name : app.Name;
                _apps[app.Key] = (app.Id, name, (known ? sum.Seconds : 0) + app.Share * span.TotalSeconds);
            }
        }

        /// <summary>The apps with the biggest average share from the start to <paramref name="end"/>.</summary>
        public List<BusyApp> Busiest(DateTime end)
        {
            double length = Math.Max(1, (end - Start).TotalSeconds);
            return BusyWatch.Busiest(_apps.Values.Select(a => new BusyApp(a.Id, a.Name, (float)(a.Seconds / length))));
        }
    }
}

/// <summary>What a sample needs to know: the apps that don't count (<see cref="GameApp.Id"/>), and what fills the screen.</summary>
public sealed record BusyContext(IReadOnlyCollection<string> LeaveOut, BusyDuring? During);

/// <summary>
/// Windows' own work in the background, by program: what it is in plain words (a text on the screen, in the user's
/// language) rather than what its file calls it ("Antimalware Service Executable").
/// </summary>
public static class WindowsWork
{
    private static readonly Dictionary<string, string> Kinds = new()
    {
        ["msmpeng"] = "antivirus", ["mpdefendercoreservice"] = "antivirus", ["nissrv"] = "antivirus", ["msmpengcp"] = "antivirus",
        ["mpcmdrun"] = "antivirus", ["mrt"] = "antivirus",
        ["tiworker"] = "update", ["trustedinstaller"] = "update", ["wuauclt"] = "update", ["usoclient"] = "update",
        ["mousocoreworker"] = "update", ["usocoreworker"] = "update", ["sihclient"] = "update",
        ["searchindexer"] = "search", ["searchprotocolhost"] = "search", ["searchfilterhost"] = "search",
        ["compattelrunner"] = "telemetry", ["devicecensus"] = "telemetry",
        ["system"] = "system", ["memory compression"] = "memory"
    };

    /// <summary>"antivirus", "update", "search", "telemetry", "system" or "memory"; null for any other program.</summary>
    public static string? Kind(string id) => Kinds.GetValueOrDefault(id);

    public static IEnumerable<string> AllKinds => Kinds.Values.Distinct();
}

/// <summary>What filled the screen: a game by its name, or a film in an app marked as no game.</summary>
public sealed record BusyDuring(string Name, bool Game);

/// <summary>An app keeping the PC busy, and its share of the whole CPU, from 0 to 1.</summary>
public sealed record BusyApp(string Id, string Name, float Share);

/// <summary>What keeps the PC busy now: since when, the busiest apps now, and the whole CPU.</summary>
public sealed record BusyNow(DateTime Start, IReadOnlyList<BusyApp> Apps, float Total)
{
    /// <summary>Made-up apps, to draw the panel without a busy PC (--png --view busy, the window's preview).</summary>
    public static BusyNow Sample(DateTime now, int apps = MaxSampleApps) => new(now.AddMinutes(-12),
        [.. new BusyApp[]
        {
            new("msmpeng", "Microsoft Defender Antivirus", 0.41f),
            new("tiworker", "Windows Update", 0.18f),
            new("chrome", "Google Chrome", 0.06f)
        }.Take(Math.Clamp(apps, 0, MaxSampleApps))], 0.68f);

    private const int MaxSampleApps = 3;
}

/// <summary>What kept the PC busy once: when, what filled the screen meanwhile, and the busiest apps on average.</summary>
public sealed record BusyEpisode(DateTime Start, DateTime End, BusyDuring? During, IReadOnlyList<BusyApp> Apps);

/// <summary>What keeps the PC busy, on the screen and in the history.</summary>
public sealed class BusySettings
{
    public const int MaxIgnore = 200;

    public bool On { get; set; } = true;

    /// <summary>Apps that work in the background on purpose (a media server, a backup), by <see cref="GameApp.Id"/>: they don't count.</summary>
    public List<string> Ignore { get; set; } = [];

    /// <summary>A copy with every value known: the display thread may be reading this one.</summary>
    public BusySettings Cleaned() => new()
    {
        On = On,
        Ignore = [.. (Ignore ?? []).OfType<string>().Select(Settings.CleanAppId).Where(id => id.Length is > 0 and <= 260).Distinct().Take(MaxIgnore)]
    };
}
