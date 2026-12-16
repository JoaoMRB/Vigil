using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Vigil;

/// <summary>
/// What the user chose, kept in %AppData%\Vigil\settings.json. The display thread reads it while the window
/// changes it: lists are always replaced, never changed in place.
/// </summary>
public sealed class Settings
{
    public const int MinViewSeconds = 10;
    public const int MaxViewSeconds = 60;

    /// <summary>Views shown on the screen, taking turns: "clock", "system", "weather", "world".</summary>
    public List<string> Views { get; set; } = ["clock"];
    /// <summary>How long each view stays before the next one.</summary>
    public int ViewSeconds { get; set; } = 20;
    /// <summary>Where the weather view looks; null until the user picks a city.</summary>
    public WeatherCity? WeatherCity { get; set; }
    /// <summary>IANA time zones of the world clocks view (up to three).</summary>
    public List<string> WorldClocks { get; set; } = [.. global::Vigil.WorldClocks.Defaults];

    /// <summary>Before several views: "clock", "system" or "auto". Only read, to carry an old choice over.</summary>
    public string? View { get; set; }

    /// <summary>How the system view looks: one of <see cref="Render.SystemDesigns.Catalog"/>.</summary>
    public string SystemDesign { get; set; } = Render.SystemDesigns.DefaultId;
    /// <summary>What each card of the Custom design shows: <see cref="Render.SystemDesigns.TileCount"/> metric ids.</summary>
    public List<string> CustomTiles { get; set; } = [.. Render.SystemDesigns.DefaultTiles];
    /// <summary>The user's colour choices per design (design id to colours). A design without an entry uses the theme's.</summary>
    public Dictionary<string, DesignColors> Designs { get; set; } = [];
    /// <summary>When readings count as too high, for every design. Replaced, never changed in place.</summary>
    public AlertLimits Alerts { get; set; } = new();

    public string Theme { get; set; } = Render.Themes.DefaultId;
    public string Font { get; set; } = Render.ClockFonts.DefaultId;
    public int Brightness { get; set; } = 60;
    /// <summary>How the screen stands: one of <see cref="Render.Orientations.All"/>.</summary>
    public string Orientation { get; set; } = Render.Orientations.Default;
    public bool Use24h { get; set; } = true;
    /// <summary>Hardware (RTS/CTS) flow control on the serial port, as in the web app.</summary>
    public bool FlowControl { get; set; } = true;
    /// <summary>What the screen does while the PC is locked: "dim" (the clock, with the backlight low), "off" or "keep".</summary>
    public string LockScreen { get; set; } = "dim";
    public static readonly string[] LockScreenChoices = ["dim", "off", "keep"];

    /// <summary>What the screen shows while a game fills the PC's screen: "off" (the usual views), "system" or "clock".</summary>
    public string GameView { get; set; } = "off";
    public static readonly string[] GameViewChoices = ["off", "system", "clock"];

    /// <summary>Once a game is over, how long it lasted and how hot the PC got, for a few seconds.</summary>
    public GameSummarySettings GameSummary { get; set; } = new();

    /// <summary>
    /// Apps that fill the screen but are no games (a video player, a streaming app), by <see cref="GameApp.Id"/>:
    /// they neither change the screen nor get a summary.
    /// </summary>
    public List<string> NotGames { get; set; } = [];
    public const int MaxNotGames = 200;

    /// <summary>An app's id as <see cref="GameApp.Id"/> has it: the program's name in lower case, without ".exe".</summary>
    public static string CleanAppId(string id)
    {
        id = id.Trim().ToLowerInvariant();
        return id.EndsWith(".exe", StringComparison.Ordinal) ? id[..^4] : id;
    }

    /// <summary>A warning over every view while an app uses the microphone or the camera.</summary>
    public CaptureSettings Capture { get; set; } = new();

    /// <summary>What keeps the PC busy in the background: on the screen, and in the Health tab's history.</summary>
    public BusySettings Busy { get; set; } = new();

    /// <summary>Turn the backlight down to <see cref="NightBrightness"/> between <see cref="NightStart"/> and <see cref="NightEnd"/>.</summary>
    public bool NightDim { get; set; }
    /// <summary>"HH:mm", local time. The night may run past midnight (22:00 to 07:00).</summary>
    public string NightStart { get; set; } = "22:00";
    public string NightEnd { get; set; } = "07:00";
    public int NightBrightness { get; set; } = 15;

    /// <summary>Whether <paramref name="now"/> falls in the night set above. Start and end the same: never.</summary>
    public bool IsNight(DateTime now) =>
        NightDim && TimeOnly.FromDateTime(now).IsBetween(ParseTime(NightStart, 22), ParseTime(NightEnd, 7));

    private static TimeOnly ParseTime(string? text, int fallbackHour) =>
        TimeOnly.TryParseExact(text, "HH:mm", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out TimeOnly time) ? time : new TimeOnly(fallbackHour, 0);

    /// <summary>Ask GitHub once a day whether there is a newer version, and offer it in the tray.</summary>
    public bool CheckUpdates { get; set; } = true;

    /// <summary>Without the CPU's own sensor, show the ACPI thermal zone, marked "~". Off by default: it can be far off.</summary>
    public bool ApproxCpuTemp { get; set; }

    /// <summary>A notification when the PC runs clearly warmer than it used to, at the same load.</summary>
    public bool HotterWarning { get; set; } = true;

    /// <summary>A notification when a drive gets worse: its state, or an SSD's life under 20% and 10%.</summary>
    public bool DriveWarning { get; set; } = true;

    /// <summary>The first-run guide was seen (or skipped). False only for a settings file that did not exist yet.</summary>
    public bool GuideDone { get; set; } = true;
    /// <summary>The user closed the window's guide to turning the CPU temperature on.</summary>
    public bool CpuTempHintDismissed { get; set; }

    /// <summary>Run with administrator rights, so the CPU's temperature can be read. Off by default.</summary>
    public bool RunAsAdmin { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>Another settings file to use instead of the real one (the --settings-file checks never touch the user's).</summary>
    public static string? FilePathOverride { get; set; }

    public static string FilePath => FilePathOverride
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vigil", "settings.json");

    /// <summary>Where the app kept its settings while it was called AuraTime.</summary>
    private static string LegacyFilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AuraTime", "settings.json");

    /// <summary>The file is in the user's own folder: it is read and written with the user's rights (AsUser).</summary>
    public static Settings Load()
    {
        bool firstRun = false;
        try
        {
            string? json = AsUser.Run(() =>
            {
                // First run after the rename: carry over what the user set up in AuraTime.
                if (FilePathOverride is null && !File.Exists(FilePath) && File.Exists(LegacyFilePath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                    File.Copy(LegacyFilePath, FilePath);
                }
                return File.Exists(FilePath) ? File.ReadAllText(FilePath) : null;
            });

            firstRun = json is null;
            if (json is not null)
            {
                Settings? loaded = JsonSerializer.Deserialize<Settings>(json);
                if (loaded is not null)
                {
                    loaded.Normalise();
                    return loaded;
                }
            }
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // A broken or unreadable file must not stop the app: start from the defaults.
            Log.Warn("settings", e);
        }
        // No file: a first run, which opens with the guide. A broken one is someone who has used Vigil before.
        return new Settings { GuideDone = !firstRun };
    }

    /// <summary>
    /// Writes the settings to a file next to the real one, makes sure it is on the disk, and only then puts it in the
    /// real one's place. A crash or a power cut halfway through leaves the old file whole, never a cut-off one that
    /// <see cref="Load"/> would have to throw away for the defaults.
    /// </summary>
    public void Save() => DataFiles.WriteSafely(FilePath, JsonSerializer.SerializeToUtf8Bytes(this, JsonOptions));

    public static readonly string[] AllViews = ["clock", "system", "weather", "world", "music", "drives"];

    /// <summary>Repairs whatever a hand-edited or older file got wrong.</summary>
    public void Normalise()
    {
        // The old single choice becomes the list of views.
        if (View is not null)
        {
            Views = View switch
            {
                "system" => ["system"],
                "auto" => ["clock", "system"],
                _ => ["clock"]
            };
            View = null;
        }
        Views = (Views ?? []).Where(AllViews.Contains).Distinct().ToList();
        if (Views.Count == 0) Views = ["clock"];
        WorldClocks = (WorldClocks ?? []).Where(id => global::Vigil.WorldClocks.Cities.Any(c => c.TimeZoneId == id)).Take(global::Vigil.WorldClocks.Max).ToList();
        ViewSeconds = Math.Clamp(ViewSeconds, MinViewSeconds, MaxViewSeconds);
        Brightness = Math.Clamp(Brightness, 0, 100);
        if (!LockScreenChoices.Contains(LockScreen)) LockScreen = "dim";
        if (!GameViewChoices.Contains(GameView)) GameView = "off";
        GameSummary = (GameSummary ?? new GameSummarySettings()).Cleaned();
        NotGames = (NotGames ?? []).OfType<string>().Select(CleanAppId).Where(id => id.Length is > 0 and <= 260)
            .Distinct().Take(MaxNotGames).ToList();
        Capture = (Capture ?? new CaptureSettings()).Cleaned();
        Busy = (Busy ?? new BusySettings()).Cleaned();
        if (!Render.Orientations.All.Contains(Orientation)) Orientation = Render.Orientations.Default;
        NightStart = ParseTime(NightStart, 22).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        NightEnd = ParseTime(NightEnd, 7).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        NightBrightness = Math.Clamp(NightBrightness, 0, 100);
        if (WeatherCity is { } city && (string.IsNullOrWhiteSpace(city.Name) || Math.Abs(city.Latitude) > 90 || Math.Abs(city.Longitude) > 180))
        {
            WeatherCity = null;
        }
        if (!Render.SystemDesigns.IsKnown(SystemDesign)) SystemDesign = Render.SystemDesigns.DefaultId;
        CustomTiles = Render.SystemDesigns.CleanTiles(CustomTiles);
        Alerts = (Alerts ?? new AlertLimits()).Cleaned();
        // A new dictionary, never changed in place: the display thread may be reading the old one.
        Designs = (Designs ?? [])
            .Where(pair => Render.SystemDesigns.IsKnown(pair.Key) && pair.Value is not null)
            .Select(pair => (pair.Key, Colors: pair.Value.Cleaned()))
            .Where(pair => !pair.Colors.IsEmpty)
            .ToDictionary(pair => pair.Key, pair => pair.Colors);
    }
}

/// <summary>The user's colour choices for one system design. Null means "use the theme's colour".</summary>
public sealed class DesignColors
{
    /// <summary>"#RRGGBB". The main colour: CPU and most highlights.</summary>
    public string? Accent { get; set; }
    /// <summary>"#RRGGBB". The second colour: GPU.</summary>
    public string? Secondary { get; set; }
    /// <summary>"#RRGGBB". What a reading turns into when it is past its limit (<see cref="Settings.Alerts"/>).</summary>
    public string? Alert { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsEmpty => Accent is null && Secondary is null && Alert is null;

    /// <summary>A copy with everything that is not a valid colour dropped. (A limit per design, from before, is let go.)</summary>
    public DesignColors Cleaned() => new()
    {
        Accent = ValidHex(Accent),
        Secondary = ValidHex(Secondary),
        Alert = ValidHex(Alert)
    };

    private static string? ValidHex(string? value) =>
        value is not null && System.Text.RegularExpressions.Regex.IsMatch(value, "^#[0-9a-fA-F]{6}$") ? value.ToUpperInvariant() : null;
}

/// <summary>Administrator rights, which the CPU's temperature sensor needs.</summary>
public static class Elevation
{
    private const int ErrorCancelled = 1223;

    public static bool IsElevated
    {
        get
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Starts this program again with administrator rights (Windows asks first). False when the user says no.</summary>
    public static bool Relaunch(string arguments)
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!, arguments) { UseShellExecute = true, Verb = "runas" })?.Dispose();
            return true;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
    }
}

/// <summary>Where Vigil is installed, which decides whether it may start with administrator rights without asking.</summary>
public static class Installation
{
    /// <summary>
    /// Installed for all users, under Program Files: only an administrator can change these files. Installed for
    /// one user, under %LocalAppData%\Programs, any program the user runs can, so a copy that Windows starts with
    /// administrator rights without asking would hand those rights to whatever replaced it.
    /// </summary>
    public static bool ForAllUsers { get; } = IsUnder(Environment.ProcessPath, Environment.SpecialFolder.ProgramFiles);

    private static bool IsUnder(string? path, Environment.SpecialFolder folder)
    {
        if (string.IsNullOrEmpty(path)) return false;
        string root = Environment.GetFolderPath(folder);
        if (string.IsNullOrEmpty(root)) return false;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// "Start with Windows": always the current user's Run key, so Vigil is listed under Startup apps in Task Manager
/// and in Windows' settings, and can be switched on and off there as well as here.
///
/// With administrator mode on and Vigil installed for all users, there is also a scheduled task, which starts nothing
/// by itself: a copy without administrator rights (the one started at sign-in, or one opened by hand) runs it to get a
/// copy with them without a Windows prompt every time. Installed for one user only, there is no task and Windows asks
/// each time (see <see cref="Installation"/>).
/// </summary>
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    /// <summary>Where Windows keeps what the user switched off under Startup apps.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Name = "Vigil";

    /// <summary>Passed at sign-in so the app starts in the tray without opening its window.</summary>
    public const string TrayArgument = "--tray";

    /// <summary>Passed by the task: this copy is as elevated as it will get, so it must not ask again.</summary>
    public const string FromTaskArgument = "--from-task";

    private static string Command => $"\"{Environment.ProcessPath}\" {TrayArgument}";

    /// <summary>On when the entry is there and the user has not switched it off in Task Manager.</summary>
    public static bool IsEnabled => (RunValueIsSet && !DisabledInWindows) || TaskStartsAtSignIn();

    public static void Set(bool enabled, Settings settings)
    {
        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (enabled) key.SetValue(Name, Command);
            else key.DeleteValue(Name, throwOnMissingValue: false);
        }
        // Dropping Windows' own note switches the entry back on there too.
        using (RegistryKey? approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
        {
            approved?.DeleteValue(Name, throwOnMissingValue: false);
        }

        SyncTask(settings);
    }

    /// <summary>
    /// Brings "start with Windows" and the task in line with the current mode, the install and this version. With
    /// administrator rights, it also removes a task left by an earlier version that should not be there, such as one
    /// pointing at a copy installed for one user only.
    /// </summary>
    public static void Sync(Settings settings)
    {
        if (IsEnabled) Set(true, settings);
        else SyncTask(settings);
    }

    /// <summary>
    /// The task is there exactly while administrator mode is on and Vigil is installed for all users, whether it
    /// starts with Windows or not: opened by hand, it uses the task too. It needs administrator rights to be created,
    /// changed or removed; without them it stays as it is until the next time Vigil runs with them.
    /// </summary>
    private static void SyncTask(Settings settings)
    {
        if (!Elevation.IsElevated) return;
        if (settings.RunAsAdmin && Installation.ForAllUsers) CreateTask();
        else if (TaskExists()) DeleteTask();
    }

    /// <summary>
    /// Asks the copy the task starts to open its window rather than stay in the tray. A copy without administrator
    /// rights cannot reach one with them (Windows keeps their objects from it), but the other way round works: the
    /// copy opened by hand holds this event while the task starts the other, which looks for it. Anyone could create
    /// it; all it does is open the window.
    /// </summary>
    private const string OpenWindowEvent = @"Local\Vigil.OpenWindow";

    /// <summary>The name of the mutex that keeps Vigil to one copy (Program).</summary>
    public const string SingleInstanceMutex = @"Local\Vigil";

    /// <summary>
    /// Starts a copy with administrator rights through the task, without a Windows prompt; with
    /// <paramref name="openWindow"/>, one that opens its window (or has the copy already running open it). False
    /// when there is no task to do it (administrator mode was never on with this version, or the task was removed),
    /// and always when Vigil is installed for one user only: a task left there by an earlier version is not trusted.
    /// </summary>
    public static bool StartElevated(bool openWindow)
    {
        if (!Installation.ForAllUsers) return false;
        using EventWaitHandle? ask = openWindow ? new EventWaitHandle(true, EventResetMode.ManualReset, OpenWindowEvent) : null;
        if (Schtasks($"/Run /TN \"{Name}\"") != 0) return false;
        // The new copy reads the request before it takes the mutex: once the mutex is there, the request was read
        // (or another copy was already running, and the new one has it open its window anyway).
        if (ask is not null) WaitForRunningCopy(TimeSpan.FromSeconds(15));
        return true;
    }

    /// <summary>In the copy the task started: whether the copy that ran the task wants the window open.</summary>
    public static bool WindowAsked()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(OpenWindowEvent, out EventWaitHandle? ask)) return false;
            using (ask) return ask.WaitOne(0);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or WaitHandleCannotBeOpenedException)
        {
            return false;
        }
    }

    private static void WaitForRunningCopy(TimeSpan timeout)
    {
        long until = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (Environment.TickCount64 < until)
        {
            try
            {
                if (Mutex.TryOpenExisting(SingleInstanceMutex, out Mutex? running))
                {
                    running.Dispose();
                    return;
                }
            }
            catch (UnauthorizedAccessException)
            {
                return; // there, held by a copy with rights this one does not have
            }
            Thread.Sleep(100);
        }
    }

    private static bool RunValueIsSet
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(RunKey);
            return string.Equals(key?.GetValue(Name) as string, Command, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Task Manager marks an entry it switched off with an odd first byte (3), and one left on with 2.</summary>
    private static bool DisabledInWindows
    {
        get
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
            return key?.GetValue(Name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1;
        }
    }

    private static bool TaskExists() => Schtasks($"/Query /TN \"{Name}\"") == 0;

    /// <summary>
    /// Earlier versions used the task itself to start at sign-in, which Task Manager does not list. Such a task
    /// still counts as "on", and is replaced the next time the app runs with administrator rights.
    /// </summary>
    private static bool TaskStartsAtSignIn() =>
        Schtasks($"/Query /TN \"{Name}\" /XML", out string xml) == 0 && xml.Contains("<LogonTrigger>", StringComparison.OrdinalIgnoreCase);

    private static void DeleteTask() => Schtasks($"/Delete /TN \"{Name}\" /F");

    private static void CreateTask() => RegisterTask(Name, TaskXml());

    /// <summary>The start-up task: runs this copy, with the highest rights the user has, when the app asks.</summary>
    internal static string TaskXml()
    {
        string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
        string exe = SecurityElement.Escape(Environment.ProcessPath!);
        // No trigger: the task only runs when the app asks. The XML form (unlike plain schtasks switches) lets it
        // start on battery power and run for ever. Parallel: the copy it started at sign-in is still running when
        // Vigil is opened by hand, and the new one must start to have that one open its window (it then quits).
        string xml = $"""
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Lets Vigil start with administrator rights, for the CPU temperature, without asking every time.</Description></RegistrationInfo>
              <Principals>
                <Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>7</Priority>
              </Settings>
              <Actions Context="Author"><Exec><Command>{exe}</Command><Arguments>{TrayArgument} {FromTaskArgument}</Arguments></Exec></Actions>
            </Task>
            """;
        return xml;
    }

    /// <summary>
    /// Hands a task to the Task Scheduler directly, not through a file for schtasks: a file in the temp folder could
    /// be changed by any program the user runs between being written and being read, and the task runs with
    /// administrator rights.
    /// </summary>
    internal static void RegisterTask(string name, string xml)
    {
        try
        {
            dynamic service = Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service", throwOnError: true)!)!;
            service.Connect();
            dynamic folder = service.GetFolder(@"\");
            folder.RegisterTask(name, xml, TaskCreateOrUpdate, null, null, TaskLogonInteractiveToken, null);
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or UnauthorizedAccessException
            or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            throw new InvalidOperationException($"Windows did not accept the start-up task ({e.Message}).", e);
        }
    }

    private const int TaskCreateOrUpdate = 6;
    private const int TaskLogonInteractiveToken = 3;

    private static int Schtasks(string arguments) => Schtasks(arguments, out _);

    private static int Schtasks(string arguments, out string output)
    {
        var info = new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using Process process = Process.Start(info)!;
        // Read both streams at once: reading one to the end first can block when the other fills its buffer.
        Task<string> errors = process.StandardError.ReadToEndAsync();
        output = process.StandardOutput.ReadToEnd();
        errors.Wait();
        process.WaitForExit();
        return process.ExitCode;
    }
}
