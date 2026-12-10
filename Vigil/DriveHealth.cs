using System.Management;

namespace Vigil;

/// <summary>How a drive is doing, as CrystalDiskInfo would judge it (or, without its SMART data, as Windows does).</summary>
public enum DriveState { Unknown, Good, Caution, Bad }

/// <summary>
/// One drive's health.
/// <list type="bullet">
/// <item>Its SMART data (administrator mode): the state, the life left (an SSD's own figure, a hard disk's estimated
/// from its counters), what was written, the hours, and the findings that tell a drive is failing.</item>
/// <item>Without it, only the state Windows gives (healthy, warning, unhealthy) and the kind.</item>
/// </list>
/// </summary>
/// <param name="Id">The serial number (the same drive in either mode), or Windows' device id.</param>
/// <param name="Kind">"nvme", "ssd" or "hdd".</param>
/// <param name="Life">The life left, in percent: 100 is new. Null when unknown.</param>
/// <param name="WrittenGb">How much the PC has written to it, in GB.</param>
/// <param name="Findings">What was found, by kind, with its count (see <see cref="DriveHealth.Evaluate"/>).</param>
/// <param name="Source">"smart" (the drive's own data) or "windows" (Windows' state only).</param>
/// <param name="LifeEstimated">The life is a hard disk's, estimated from its counters, not a figure the drive keeps.</param>
/// <param name="Disk">Windows' number for the drive (PhysicalDrive0, 1...), which ties it to its letters.</param>
/// <param name="Temp">Its temperature at the reading, in °C, when the drive gives it.</param>
/// <param name="Asleep">A hard disk that was resting: it was not woken, and the values are the last ones read.</param>
public sealed record DriveHealthInfo(
    string Id, string Name, string Kind, DriveState State, int? Life, double? WrittenGb, long? Hours,
    IReadOnlyDictionary<string, long> Findings, string Source, bool LifeEstimated = false, int? Disk = null, int? Temp = null,
    bool Asleep = false);

/// <summary>One ATA SMART attribute: its id, normalized value and the vendor's threshold for it, and its raw value.</summary>
public readonly record struct SmartValue(byte Id, byte Current, byte Threshold, ulong Raw);

/// <summary>Why a warning came: the state got worse, or an SSD's life went under 20% or 10%.</summary>
/// <param name="From">For "drop": the health at the last warning (or when first read).</param>
/// <param name="Since">For "drop": when that was.</param>
public sealed record DriveWarning(DriveHealthInfo Drive, string Reason, int? From = null, DateTime? Since = null);

/// <summary>What the warnings have already said about each drive, so each comes once, across restarts.</summary>
public sealed class DriveHealthData
{
    public Dictionary<string, DriveMark> Marks { get; set; } = [];

    /// <summary>The last reading and when: shown at once on the next start, which reads again only once it is old.</summary>
    public DateTime? ReadAt { get; set; }

    public List<DriveHealthInfo> Drives { get; set; } = [];
}

/// <param name="Life">The lowest life step warned about: 100 (none yet), 20 or 10.</param>
/// <param name="Health">A hard disk's estimated health when last told (or first read), to warn when it drops again.</param>
/// <param name="HealthAt">When that was.</param>
public sealed record DriveMark(DriveState State, int Life, int? Health = null, DateTime? HealthAt = null);

/// <summary>
/// Reads the drives' health now and then, and warns when one gets worse. A drive's health changes over weeks, and
/// asking a hard disk for its SMART data can wake it up, so it is read a minute after start and then every six
/// hours (and when the window shows it, if the last reading is older than ten minutes). The warnings come once each:
/// the state worse than before (good to caution, caution to bad), and an SSD's life under 20%, then under 10%.
/// </summary>
public sealed class DriveHealth : IDisposable
{
    public const string FileName = "drive-health.json";
    private static readonly TimeSpan FirstRead = TimeSpan.FromSeconds(15), ReadEvery = TimeSpan.FromHours(6);
    private static readonly int[] LifeSteps = [20, 10];

    private readonly Func<IReadOnlyList<DriveHealthInfo>?> _readSmart;
    private readonly bool _keep;
    private readonly object _lock = new();
    private System.Threading.Timer? _timer;
    private DriveHealthData? _data;

    /// <param name="readSmart">Reads the drives' SMART data; null or empty without administrator mode.</param>
    /// <param name="keep">Read and write the warnings' file. The simulator keeps it in memory.</param>
    public DriveHealth(Func<IReadOnlyList<DriveHealthInfo>?> readSmart, bool keep = true)
    {
        _readSmart = readSmart;
        _keep = keep;
        if (keep && Data.ReadAt is { } at)
        {
            Latest = Data.Drives;
            ReadAt = at;
        }
    }

    /// <summary>The drives at the last reading; empty before the first.</summary>
    public IReadOnlyList<DriveHealthInfo> Latest { get; private set; } = [];

    private int _reading;

    /// <summary>Whether a reading is under way.</summary>
    public bool Reading => Volatile.Read(ref _reading) == 1;

    /// <summary>When the drives were last read.</summary>
    public DateTime? ReadAt { get; private set; }

    /// <summary>Raised (on a worker thread) once for each thing that got worse.</summary>
    public event Action<DriveWarning>? Worse;

    /// <summary>Raised (on a worker thread) after each reading.</summary>
    public event Action? Changed;

    private DriveHealthData Data => _data ??= (_keep ? DataFiles.Read<DriveHealthData>(FileName) : null) ?? new DriveHealthData();

    /// <summary>
    /// The readings on their own, shortly from now and then every six hours, while something uses them (the Drives
    /// view, the Custom card, the warnings); off, the drives are only read when asked.
    /// </summary>
    public void SetScheduled(bool on)
    {
        lock (_lock)
        {
            if (on) _timer ??= new System.Threading.Timer(_ => Refresh(), null, FirstDue(ReadAt, DateTime.Now), ReadEvery);
            else
            {
                _timer?.Dispose();
                _timer = null;
            }
        }
    }

    /// <summary>
    /// When the first reading is due: a reading kept from before (the PC restarted) waits out its six hours; none, or an
    /// older one, is read shortly.
    /// </summary>
    public static TimeSpan FirstDue(DateTime? readAt, DateTime now)
    {
        if (readAt is not { } at || at > now) return FirstRead;
        TimeSpan left = ReadEvery - (now - at);
        return left > FirstRead ? left : FirstRead;
    }

    /// <summary>Whether the readings run on their own.</summary>
    public bool Scheduled { get { lock (_lock) return _timer is not null; } }

    /// <summary>Reads again if the last reading is older than this (the window asks when it shows the drives).</summary>
    public void RefreshIfOlder(TimeSpan age)
    {
        if (ReadAt is { } at && (DateTime.Now - at).Duration() < age) return;
        ThreadPool.QueueUserWorkItem(_ => Refresh());
    }

    /// <summary>Reads the drives now, warns about what got worse, and tells the window.</summary>
    public void Refresh()
    {
        // Each source on its own: one failing leaves the other.
        // One reading at a time: a second ask while one runs is the same answer.
        if (Interlocked.Exchange(ref _reading, 1) == 1) return;
        IReadOnlyList<DriveHealthInfo> merged;
        try
        {
            IReadOnlyList<DriveHealthInfo> smart = Try("SMART", _readSmart), windows = Try("Windows", ReadWindows);
            merged = Merge(smart, windows);
        }
        finally
        {
            Volatile.Write(ref _reading, 0);
        }
        Update(merged, DateTime.Now);

        static IReadOnlyList<DriveHealthInfo> Try(string source, Func<IReadOnlyList<DriveHealthInfo>?> read)
        {
            try
            {
                return read() ?? [];
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                Log.Warn($"drive health ({source})", e);
                return [];
            }
        }
    }

    /// <summary>Takes a reading: the simulator gives its own.</summary>
    internal void Update(IReadOnlyList<DriveHealthInfo> drives, DateTime now)
    {
        var warnings = new List<DriveWarning>();
        lock (_lock)
        {
            Latest = drives;
            ReadAt = now;
            warnings.AddRange(Check(drives, now));
            Data.Drives = [.. drives];
            Data.ReadAt = now;
            if (_keep) DataFiles.Write(FileName, Data);
        }
        foreach (DriveWarning warning in warnings)
        {
            Log.Info($"drive health: {warning.Drive.Name} {warning.Reason} ({warning.Drive.State}, life {warning.Drive.Life?.ToString() ?? "-"})");
            Worse?.Invoke(warning);
        }
        Changed?.Invoke();
    }

    /// <summary>What got worse since the marks; the marks follow the drives both ways, so a drive that gets better and
    /// then worse again is warned about again.</summary>
    /// <summary>How many points a hard disk's health must drop since the last warning to warn again.</summary>
    public const int HealthDrop = 5;

    private List<DriveWarning> Check(IReadOnlyList<DriveHealthInfo> drives, DateTime now)
    {
        var warnings = new List<DriveWarning>();
        foreach (DriveHealthInfo drive in drives)
        {
            if (drive.Id.Length == 0) continue;
            // A drive seen for the first time is compared with a good one: one that is already failing is told about.
            DriveMark before = Data.Marks.TryGetValue(drive.Id, out DriveMark? m) ? m : new DriveMark(DriveState.Good, 100);
            DriveState state = drive.State == DriveState.Unknown ? before.State : drive.State;
            // Windows' own state knows less than SMART (without administrator mode, a worn disk is "healthy" to it): it
            // can raise a mark, never lower one, or the next SMART reading would warn about the same wear again.
            if (drive.Source == "windows" && state < before.State) state = before.State;
            if (state > before.State) warnings.Add(new DriveWarning(drive, state == DriveState.Bad ? "bad" : "caution"));

            // A hard disk's life is an estimate from the same counters that already raise its state: only an SSD's counts.
            int lifeStep = drive.Life is { } life && !drive.LifeEstimated ? LifeSteps.Where(step => life <= step).DefaultIfEmpty(100).Min() : before.Life;
            // The state's warning already says it; the life's would only repeat it.
            if (lifeStep < before.Life && state <= before.State) warnings.Add(new DriveWarning(drive, $"life{lifeStep}"));

            // A hard disk already told about: warned again only when its health drops further, by some points since
            // the last warning, so a failing disk is followed without the same warning every day.
            int? health = before.Health;
            DateTime? healthAt = before.HealthAt;
            // Only a reading that knows (SMART, with a state): an unknown one would move the baseline for nothing.
            if (drive.Life is { } estimate && drive.LifeEstimated && drive.State != DriveState.Unknown && drive.Source != "windows")
            {
                bool drop = health is { } was && estimate <= was - HealthDrop;
                if (drop && state <= before.State) warnings.Add(new DriveWarning(drive, "drop", health, healthAt));
                // The baseline moves when told, or up; small drops add up until they reach the step.
                if (health is null || drop || estimate > health)
                {
                    health = estimate;
                    healthAt = now;
                }
            }

            var mark = new DriveMark(state, lifeStep, health, healthAt);
            Data.Marks[drive.Id] = mark; // written with the reading, by Update
        }
        return warnings;
    }

    // ATA attribute ids whose meaning is the same on every vendor's drive.
    private const byte AtaSpinUpTime = 0x03, AtaReallocated = 0x05, AtaPowerOnHours = 0x09, AtaSpinRetry = 0x0A,
        AtaReportedUncorrectable = 0xBB, AtaPending = 0xC5, AtaOfflineUncorrectable = 0xC6, AtaCrcErrors = 0xC7, AtaLbasWritten = 0xF1;

    /// <summary>The findings that make a drive "caution"; "belowThreshold" makes it "bad"; "crc" only explains.</summary>
    public static readonly string[] CautionFindings = ["reallocated", "pending", "uncorrectable", "reportedUncorrectable", "spinRetry", "mediaErrors"];

    /// <summary>
    /// The verdict on one drive, from what the drive reports and from its counters, the way LibreHardwareHub (and
    /// CrystalDiskInfo before it) judges them. The drive's own state is the start, and the counters only make it worse:
    /// <list type="bullet">
    /// <item>Caution: sectors reallocated, pending or uncorrectable, uncorrectable errors reported, the motor's spin-up
    /// retried, an NVMe drive's media errors.</item>
    /// <item>Bad: an attribute at or under the vendor's threshold, the classic SMART failure.</item>
    /// <item>Only explained: transfer (CRC) errors, which are nearly always the cable, not the drive.</item>
    /// </list>
    /// A hard disk keeps no wear figure, so its life is estimated from the same counters: each one takes points off,
    /// with a cap, and an attribute past its threshold caps it at 50.
    /// </summary>
    /// <param name="reported">The drive's own state; unknown when the reader gives none (hard disks, often).</param>
    public static (DriveState State, Dictionary<string, long> Findings, int? HddLife) Evaluate(
        DriveState reported, bool hdd, IReadOnlyList<SmartValue> attributes, long? mediaErrors)
    {
        var findings = new Dictionary<string, long>();
        DriveState state = reported != DriveState.Unknown ? reported
            : attributes.Count > 0 || mediaErrors is not null ? DriveState.Good : DriveState.Unknown;
        double penalty = 0;
        int failing = 0;
        foreach (SmartValue a in attributes)
        {
            // The low 32 bits: some vendors pack other counters in the upper bytes.
            long raw = (long)(a.Raw & 0xFFFFFFFF);
            string? key = a.Id switch
            {
                AtaReallocated => "reallocated",
                AtaPending => "pending",
                AtaOfflineUncorrectable => "uncorrectable",
                AtaReportedUncorrectable => "reportedUncorrectable",
                AtaSpinRetry => "spinRetry",
                AtaCrcErrors => "crc",
                _ => null
            };
            if (key is not null && raw > 0) findings[key] = raw;
            penalty += a.Id switch
            {
                AtaReallocated => Math.Min(40, raw * 0.5),
                AtaPending or AtaOfflineUncorrectable => Math.Min(40, raw * 2.0),
                AtaReportedUncorrectable => Math.Min(30, raw * 0.1),
                AtaSpinRetry => Math.Min(20, raw * 5.0),
                _ => 0
            };
            if (a.Threshold > 0 && a.Current > 0 && a.Current <= a.Threshold) failing++;
        }
        if (failing > 0) findings["belowThreshold"] = failing;
        if (mediaErrors is > 0) findings["mediaErrors"] = mediaErrors.Value;

        if (failing > 0) state = DriveState.Bad;
        else if (state == DriveState.Good && CautionFindings.Any(findings.ContainsKey)) state = DriveState.Caution;

        int? hddLife = null;
        if (hdd && attributes.Count > 0)
        {
            double score = Math.Clamp(100 - penalty, penalty > 0 ? 1 : 0, 100);
            hddLife = (int)Math.Round(failing > 0 ? Math.Min(score, 50) : score);
        }
        return (state, findings, hddLife);
    }

    /// <summary>The hours a drive has run, from its attribute 9 when the reader gives none.</summary>
    public static long? PowerOnHours(IReadOnlyList<SmartValue> attributes) =>
        attributes.Where(a => a.Id == AtaPowerOnHours).Select(a => (long)(a.Raw & 0xFFFFFFFF)).FirstOrDefault(h => h > 0) is var h and > 0 ? h : null;

    /// <summary>What a hard disk that keeps the count (Seagate, some others) has written, in GB: attribute F1, in 512-byte sectors.</summary>
    public static double? HddWrittenGb(IReadOnlyList<SmartValue> attributes) =>
        attributes.Where(a => a.Id == AtaLbasWritten).Select(a => a.Raw & 0xFFFFFFFFFFFF).FirstOrDefault(l => l > 0) is var lbas and > 0
            ? lbas * 512.0 / 1e9 : null;

    /// <summary>Whether the attributes are a spinning disk's: spin-up time and spin retries exist only on those.</summary>
    public static bool Spins(IReadOnlyList<SmartValue> attributes) =>
        attributes.Any(a => a.Id == AtaSpinUpTime) && attributes.Any(a => a.Id == AtaSpinRetry);

    /// <summary>
    /// Every drive Windows sees, with its SMART data where the drive gives it. A drive that does not (a USB box that
    /// hides it, a RAID volume, or all of them without administrator mode) still shows, with Windows' own state. The
    /// two lists are matched by model name, the one thing both give alike.
    /// </summary>
    internal static IReadOnlyList<DriveHealthInfo> Merge(IReadOnlyList<DriveHealthInfo> smart, IReadOnlyList<DriveHealthInfo> windows)
    {
        static string Key(string name) => name.Trim().ToUpperInvariant();
        var names = smart.Select(d => Key(d.Name)).ToHashSet();
        var ids = smart.Select(d => d.Id).ToHashSet();
        return [.. smart, .. windows.Where(w => !names.Contains(Key(w.Name)) && !ids.Contains(w.Id))];
    }

    /// <summary>
    /// Without administrator mode: Windows' own state of each physical drive (Storage Management), which anyone may
    /// read. Windows says "warning" when the drive's SMART predicts a failure.
    /// </summary>
    public static IReadOnlyList<DriveHealthInfo> ReadWindows()
    {
        var drives = new List<DriveHealthInfo>();
        using var searcher = new ManagementObjectSearcher(@"root\Microsoft\Windows\Storage",
            "SELECT DeviceId, FriendlyName, SerialNumber, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk");
        foreach (ManagementBaseObject disk in searcher.Get())
        {
            using (disk)
            {
                string serial = (disk["SerialNumber"] as string)?.Trim() ?? "";
                string id = serial.Length > 0 ? serial : $"device-{disk["DeviceId"]}";
                string kind = Convert.ToInt32(disk["BusType"] ?? 0) == 17 ? "nvme" : Convert.ToInt32(disk["MediaType"] ?? 0) switch
                {
                    3 => "hdd",
                    4 => "ssd",
                    _ => "unknown"
                };
                DriveState state = Convert.ToInt32(disk["HealthStatus"] ?? 5) switch
                {
                    0 => DriveState.Good,
                    1 => DriveState.Caution,
                    2 => DriveState.Bad,
                    _ => DriveState.Unknown
                };
                drives.Add(new DriveHealthInfo(id, (disk["FriendlyName"] as string)?.Trim() ?? "Drive", kind, state,
                    null, null, null, new Dictionary<string, long>(), "windows",
                    Disk: int.TryParse(disk["DeviceId"] as string, out int number) ? number : null));
            }
        }
        return drives;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }
}
