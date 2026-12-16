using System.Runtime.InteropServices;

namespace Vigil;

/// <summary>Where <see cref="BusyWatch"/> learns how busy the CPU is, and with what. Windows, or the simulator's pretend PC.</summary>
public interface IBusyProbe
{
    /// <summary>How busy the whole CPU was since the last call, from 0 to 1; null on the first call. Cheap.</summary>
    float? Total();

    /// <summary>
    /// Each app's share of the whole CPU since the last call to this, the busiest first; null when there is no recent
    /// reading to compare with (the first call, or one long after the last). Reads every process: only asked once
    /// the CPU is busy.
    /// </summary>
    IReadOnlyList<AppLoad>? Apps();

    /// <summary>The app in front, by <see cref="GameApp.Id"/>.</summary>
    string? Foreground();

    /// <summary>
    /// What an app is called: the name its file gives, or for svchost the Windows services it runs. Only asked for the
    /// few apps named, as it opens their files; <see cref="AppLoad.Name"/> when there is nothing better.
    /// </summary>
    string NameOf(AppLoad app);
}

/// <summary>
/// An app's share of the whole CPU, from 0 to 1. <see cref="Id"/> is its program as <see cref="GameApp.Id"/> has it
/// ("msmpeng"), what the apps left out go by. <see cref="Key"/> tells apart what is summed separately: one per
/// program, but one per process for svchost, which runs a different set of Windows services in each.
/// <see cref="Name"/> is its process's until <see cref="IBusyProbe.NameOf"/> finds better; <see cref="ProcessId"/> is
/// one of its processes, to look it up.
/// </summary>
public sealed record AppLoad(string Key, string Id, string Name, float Share, long ProcessId = 0);

/// <summary>
/// The CPU as Windows counts it. The whole CPU comes from GetSystemTimes; the apps from one call that lists every
/// process with the time it has run, as Task Manager does, compared with the call before. No sensors and no rights:
/// it works the same without administrator mode.
/// </summary>
public sealed class WindowsBusyProbe : IBusyProbe, IDisposable
{
    /// <summary>A reading of the apps older than this is not compared with: the shares would be of something else.</summary>
    private const long StaleMs = 30_000;

    private long _idle, _total;

    private IntPtr _buffer;
    private int _size = 1 << 19;
    /// <summary>Each process's CPU time (100 ns) now and at the last reading, by process id and start time.</summary>
    private Dictionary<(long Id, long Started), long> _times = [], _lastTimes = [];
    private readonly Dictionary<(long Id, long Started), (string Key, string Id, string Name)> _names = [];
    private long _lastCapacity, _lastAt;

    public float? Total()
    {
        if (!GetSystemTimes(out long idle, out long kernel, out long user)) return null;
        long total = kernel + user; // the kernel's time counts the idle time too
        float? busy = _total > 0 && total > _total ? 1f - (float)(idle - _idle) / (total - _total) : null;
        _idle = idle;
        _total = total;
        return busy is { } b ? Math.Clamp(b, 0, 1) : null;
    }

    public IReadOnlyList<AppLoad>? Apps()
    {
        // All the CPUs' time together, as the processes' times are counted.
        if (!GetSystemTimes(out _, out long kernel, out long user) || !ReadProcesses()) return null;
        long capacity = kernel + user;
        long at = Environment.TickCount64;
        List<AppLoad>? apps = null;
        if (_lastCapacity > 0 && capacity > _lastCapacity && at - _lastAt <= StaleMs)
        {
            float span = capacity - _lastCapacity;
            var byKey = new Dictionary<string, AppLoad>();
            foreach (((long Id, long Started) process, long time) in _times)
            {
                // A process started since the last reading is left out of this one.
                if (!_lastTimes.TryGetValue(process, out long before) || time <= before) continue;
                (string key, string id, string name) = _names[process];
                float share = (time - before) / span;
                byKey[key] = byKey.TryGetValue(key, out AppLoad? app) ? app with { Share = app.Share + share } : new AppLoad(key, id, name, share, process.Id);
            }
            apps = [.. byKey.Values.OrderByDescending(a => a.Share)];
        }
        (_lastTimes, _times) = (_times, _lastTimes);
        _times.Clear();
        _lastCapacity = capacity;
        _lastAt = at;
        // The names of processes gone go too.
        if (_names.Count > 2 * _lastTimes.Count + 64)
        {
            foreach ((long, long) gone in _names.Keys.Where(k => !_lastTimes.ContainsKey(k)).ToList()) _names.Remove(gone);
        }
        return apps;
    }

    public string? Foreground() => GameDetector.ForegroundApp()?.Id;

    /// <summary>Names already found, by app and process: a name opens a file, or lists the services.</summary>
    private readonly Dictionary<(string Key, long Process), string> _found = [];
    /// <summary>The services each svchost process runs, by process id, as display names; read again after a minute.</summary>
    private Dictionary<long, List<string>>? _services;
    private long _servicesAt;

    public string NameOf(AppLoad app)
    {
        if (_found.TryGetValue((app.Key, app.ProcessId), out string? found)) return found;
        string? name = app.Id == "svchost" ? ServicesOf(app.ProcessId)
            : app.ProcessId is > 0 and <= uint.MaxValue ? GameDetector.AppOfProcess((uint)app.ProcessId)?.Name : null;
        if (_found.Count > 256) _found.Clear();
        // Not kept when nothing was found: the process may have been starting, or the services not yet running.
        if (name is null) return app.Name;
        _found[(app.Key, app.ProcessId)] = name;
        return name;
    }

    /// <summary>The services a svchost process runs: "Windows Update", or "Windows Update +2" for more than one.</summary>
    private string? ServicesOf(long processId)
    {
        if (_services is null || Environment.TickCount64 - _servicesAt > 60_000 || !_services.ContainsKey(processId))
        {
            // A process not seen yet may be new: the list is read again, though not more than every few seconds.
            if (_services is null || Environment.TickCount64 - _servicesAt > 5_000)
            {
                _services = WindowsServices.ByProcess();
                _servicesAt = Environment.TickCount64;
            }
        }
        if (!_services.TryGetValue(processId, out List<string>? names) || names.Count == 0) return null;
        return names.Count == 1 ? names[0] : $"{names[0]} +{names.Count - 1}";
    }

    /// <summary>Every process's CPU time into <see cref="_times"/>, in one call. False when Windows would not say.</summary>
    private bool ReadProcesses()
    {
        while (true)
        {
            if (_buffer == IntPtr.Zero) _buffer = Marshal.AllocHGlobal(_size);
            int status = NtQuerySystemInformation(SystemProcessInformation, _buffer, _size, out int needed);
            if (status == StatusInfoLengthMismatch)
            {
                // More processes than room: a bigger buffer, kept for the next time.
                Marshal.FreeHGlobal(_buffer);
                _buffer = IntPtr.Zero;
                _size = Math.Max(_size * 2, needed + (1 << 16));
                if (_size > 1 << 26) return false;
                continue;
            }
            if (status != 0) return false;
            break;
        }
        int offset = 0;
        while (true)
        {
            var entry = Marshal.PtrToStructure<ProcessEntry>(_buffer + offset);
            long id = entry.ProcessId.ToInt64();
            if (id != 0) // the idle "process" is time nobody used
            {
                var process = (id, entry.CreateTime);
                _times[process] = entry.UserTime + entry.KernelTime;
                if (!_names.ContainsKey(process)) _names[process] = NameOf(entry, id);
            }
            if (entry.NextEntryOffset == 0) return true;
            offset += (int)entry.NextEntryOffset;
        }
    }

    private static (string Key, string Id, string Name) NameOf(ProcessEntry entry, long processId)
    {
        string image = entry.ImageName.Buffer == IntPtr.Zero ? "" : Marshal.PtrToStringUni(entry.ImageName.Buffer, entry.ImageName.Length / 2);
        string name = image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? image[..^4] : image;
        if (name.Length == 0) name = processId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        string id = name.ToLowerInvariant();
        return (id == "svchost" ? $"svchost:{processId}" : id, id, name);
    }

    public void Dispose()
    {
        if (_buffer != IntPtr.Zero) Marshal.FreeHGlobal(_buffer);
        _buffer = IntPtr.Zero;
    }

    private const int SystemProcessInformation = 5;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    /// <summary>The start of SYSTEM_PROCESS_INFORMATION, as far as the process id: laid out as Windows does on 64 and 32 bits.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessEntry
    {
        public uint NextEntryOffset;
        public uint NumberOfThreads;
        public long WorkingSetPrivateSize;
        public uint HardFaultCount;
        public uint NumberOfThreadsHighWatermark;
        public ulong CycleTime;
        public long CreateTime;
        public long UserTime;
        public long KernelTime;
        public UnicodeString ImageName;
        public int BasePriority;
        public IntPtr ProcessId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(int infoClass, IntPtr buffer, int size, out int needed);
}

/// <summary>The simulator's pretend PC: the apps and their shares are whatever it is told.</summary>
public sealed class SimulatedBusyProbe : IBusyProbe
{
    /// <summary>The apps busy now, and how much.</summary>
    public IReadOnlyList<AppLoad> Loads { get; set; } = [];

    /// <summary>The app in front.</summary>
    public string? Front { get; set; }

    /// <summary>How often the apps were read: the costly part, only once the CPU is busy.</summary>
    public int AppReads { get; private set; }

    public float? Total() => Math.Min(1, Loads.Sum(a => a.Share) + 0.02f);

    public IReadOnlyList<AppLoad>? Apps()
    {
        AppReads++;
        return [.. Loads.OrderByDescending(a => a.Share)];
    }

    public string? Foreground() => Front;

    /// <summary>What the pretend PC calls its apps, by key; the process's name otherwise.</summary>
    public Dictionary<string, string> Names { get; } = [];

    public string NameOf(AppLoad app) => Names.GetValueOrDefault(app.Key, app.Name);

    /// <summary>An app's load, for the checks.</summary>
    public static AppLoad Load(string id, float share) => new(id, id, id, share);
}

/// <summary>The Windows services running now, asked of the service manager: no administrator rights needed.</summary>
public static class WindowsServices
{
    /// <summary>The display names of the services each process runs ("Windows Update"), in Windows' language.</summary>
    public static Dictionary<long, List<string>> ByProcess()
    {
        var byProcess = new Dictionary<long, List<string>>();
        IntPtr manager = OpenSCManager(null, null, SC_MANAGER_ENUMERATE_SERVICE);
        if (manager == IntPtr.Zero) return byProcess;
        IntPtr buffer = IntPtr.Zero;
        try
        {
            int size = 0, resume = 0;
            // Asked once with no room for how much is needed; services may start in between, hence the loop.
            while (true)
            {
                bool done = EnumServicesStatusEx(manager, SC_ENUM_PROCESS_INFO, SERVICE_WIN32, SERVICE_ACTIVE, buffer, size,
                    out int needed, out int count, ref resume, null);
                if (!done && Marshal.GetLastWin32Error() == ERROR_MORE_DATA && buffer == IntPtr.Zero)
                {
                    size = needed + 4096;
                    buffer = Marshal.AllocHGlobal(size);
                    resume = 0;
                    continue;
                }
                if (!done && Marshal.GetLastWin32Error() != ERROR_MORE_DATA) return byProcess;
                int stride = Marshal.SizeOf<ServiceEntry>();
                for (int i = 0; i < count; i++)
                {
                    var entry = Marshal.PtrToStructure<ServiceEntry>(buffer + i * stride);
                    if (entry.ProcessId == 0) continue;
                    string? name = Marshal.PtrToStringUni(entry.DisplayName) ?? Marshal.PtrToStringUni(entry.ServiceName);
                    if (string.IsNullOrWhiteSpace(name)) continue;
                    if (!byProcess.TryGetValue(entry.ProcessId, out List<string>? names)) byProcess[entry.ProcessId] = names = [];
                    names.Add(name.Trim());
                }
                if (done) return byProcess;
            }
        }
        finally
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }
    }

    private const uint SC_MANAGER_ENUMERATE_SERVICE = 0x0004;
    private const int SC_ENUM_PROCESS_INFO = 0;
    private const uint SERVICE_WIN32 = 0x30;
    private const uint SERVICE_ACTIVE = 0x1;
    private const int ERROR_MORE_DATA = 234;

    /// <summary>ENUM_SERVICE_STATUS_PROCESSW: the two names, then SERVICE_STATUS_PROCESS.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceEntry
    {
        public IntPtr ServiceName;
        public IntPtr DisplayName;
        public uint ServiceType;
        public uint CurrentState;
        public uint ControlsAccepted;
        public uint Win32ExitCode;
        public uint ServiceSpecificExitCode;
        public uint CheckPoint;
        public uint WaitHint;
        public uint ProcessId;
        public uint ServiceFlags;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusEx(IntPtr manager, int infoLevel, uint serviceType, uint serviceState, IntPtr services,
        int size, out int needed, out int count, ref int resume, string? group);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);
}
