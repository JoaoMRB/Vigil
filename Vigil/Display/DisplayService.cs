using System.Globalization;
using Vigil.Render;

namespace Vigil.Display;

public enum DisplayStatus
{
    /// <summary>The display is not plugged in.</summary>
    NotFound,
    Connecting,
    Connected,
    /// <summary>Another program has the display's port open.</summary>
    Busy,
    Error,
    /// <summary>The PC is asleep: the port was let go on purpose.</summary>
    Asleep
}

/// <summary>
/// Background loop that owns the display: finds it, connects, draws one frame per second and sends only the
/// pixels that changed, and reconnects by itself after any failure: at once when the cable comes back, then less
/// and less often while it keeps failing. It also follows the PC: the screen turns off before the PC sleeps, dims
/// (or turns off) while it is locked, and comes back by itself.
/// </summary>
public sealed class DisplayService : IDisposable
{
    /// <summary>Waits between attempts while connecting keeps failing: quick at first, then calmer.</summary>
    private static readonly int[] RetryMs = [1000, 2000, 5000, 10000, 30000];
    /// <summary>With no display plugged in, a look now and then in case a device announcement was missed.</summary>
    private const int NotFoundCheckMs = 10000;
    /// <summary>How long a port may stay in Windows' list after its cable was pulled.</summary>
    private const int UnplugGraceMs = 1000;
    /// <summary>
    /// The whole picture is sent again this often. Only what changes is sent otherwise, so a byte lost on the way
    /// would leave a damaged band on the screen for good.
    /// </summary>
    private const long FullRedrawMs = 5 * 60 * 1000;

    /// <summary>
    /// How often the loop asks for a collection of the youngest objects. The app keeps about 2 MB alive but makes a
    /// few MB of short-lived garbage a minute (frames, text, sensor readings), and on its own .NET lets around 11 MB
    /// pile up before it collects: measured with --memory-test, collecting every 30 s keeps the app about 6 MB
    /// smaller, for well under a millisecond each time.
    /// </summary>
    private const long CollectMs = 30 * 1000;
    /// <summary>Backlight while the PC is locked and the screen is set to dim (at most the user's own level).</summary>
    private const int DimBrightness = 8;
    /// <summary>How long the PC's sleep waits for the screen to be turned off.</summary>
    private const int SleepWaitMs = 2000;

    private readonly Settings _settings;
    private readonly CancellationTokenSource _stop = new();
    private readonly Thread _thread;
    private readonly Func<IDisplayLink> _newLink;
    private readonly ScreenText _text = ScreenText.ForCurrentCulture();
    private volatile bool _settingsChanged;
    private volatile bool _locked;
    private volatile bool _asleep;
    private volatile bool _devicesChanged;
    /// <summary>Wakes the loop early: the PC is going to sleep or waking up, was locked or unlocked, or a USB device came or went.</summary>
    private readonly AutoResetEvent _wake = new(false);
    /// <summary>Set by the loop once the screen is off and the port closed, so the PC can go to sleep.</summary>
    private readonly ManualResetEventSlim _readyToSleep = new(true);

    private readonly Func<FullScreenState> _fullScreen;
    /// <summary>What filled the PC's screen at the last look, game or not; nothing while locked.</summary>
    private volatile FullScreenState _screen = FullScreenState.None;
    /// <summary>
    /// A game fills the PC's screen, held as <see cref="GameHoldMs"/> says. Followed while the screen changes for
    /// games or sums them up afterwards; <see cref="Gaming"/> is whether the screen changes now.
    /// </summary>
    private volatile bool _inGame;
    /// <summary>The app filling the screen during the game.</summary>
    private volatile GameApp? _gameApp;
    /// <summary>When the full-screen state started to differ from <see cref="_inGame"/> (Environment.TickCount64), or -1.</summary>
    private long _gameChangeSince = -1;
    /// <summary>The game being summed up. Only the display thread touches it.</summary>
    private GameRecorder? _recorder;
    /// <summary>The last game's summary, and until when (Environment.TickCount64) the screen shows it.</summary>
    private volatile GameSummary? _summary;
    private long _summaryUntil;
    /// <summary>The sensors the summary reads, whatever the system design shows.</summary>
    private const SensorNeeds SummaryNeeds = SensorNeeds.Cpu | SensorNeeds.Gpu | SensorNeeds.Memory;
    /// <summary>The temperature history learns from the CPU and the GPU (temperature, load, power) whenever the sensors run.</summary>
    private const SensorNeeds HistoryNeeds = SensorNeeds.Cpu | SensorNeeds.Gpu;

    /// <param name="newLink">The display to drive. The real one over USB unless given (the simulator passes its own).</param>
    /// <param name="fullScreen">What fills the PC's screen. Windows is asked unless given (the simulator pretends).</param>
    /// <param name="busy">What keeps the PC busy. Windows' CPU unless given (the simulator pretends).</param>
    public DisplayService(Settings settings, Func<IDisplayLink>? newLink = null, Func<FullScreenState>? fullScreen = null, BusyWatch? busy = null)
    {
        _settings = settings;
        _newLink = newLink ?? (() => new DisplayLink());
        _fullScreen = fullScreen ?? (() => GameDetector.Check(IsGame));
        _busy = busy;
        ConfigureSources();
        _thread = new Thread(Run) { IsBackground = true, Name = "Display" };
        // Every reading the sensors take goes into the history, whatever asked for it.
        Sensors.Polled += snapshot =>
        {
            // The history only learns for its warning: with that off, nothing is kept.
            if (_settings.HotterWarning) History.Add(snapshot, DateTime.Now);
        };
    }

    /// <summary>The PC's sensors. They are only polled while the system view is on.</summary>
    public SystemSensors Sensors { get; } = new();

    /// <summary>How warm the CPU and the GPU usually run, learnt over the months.</summary>
    public TemperatureHistory History => LazyInitializer.EnsureInitialized(ref _history, () => new TemperatureHistory(KeepFiles));

    private TemperatureHistory? _history;

    /// <summary>The drives' health, read now and then (see <see cref="DriveHealth"/>); the screen's card shows the latest.</summary>
    public DriveHealth Drives => LazyInitializer.EnsureInitialized(ref _drives, () =>
    {
        var drives = new DriveHealth(() => Sensors.ReadDrives(), KeepFiles);
        drives.Changed += () => Sensors.Drives = drives.Latest;
        Sensors.Drives = drives.Latest; // the reading kept from before, until the next
        return drives;
    });

    private DriveHealth? _drives;

    /// <summary>What keeps the PC busy in the background, and what kept it busy (the Health tab's history).</summary>
    public BusyWatch Busy => LazyInitializer.EnsureInitialized(ref _busy, () => new BusyWatch(new WindowsBusyProbe(), KeepFiles));

    private BusyWatch? _busy;

    /// <summary>How often the CPU is read for <see cref="Busy"/>: a whole-CPU reading, and only once that is busy, the apps'.</summary>
    public int BusySampleMs { get; init; } = 2000;

    private long _nextBusySample;
    private bool _busyWasOn;
    /// <summary>The start of what keeps the PC busy that last came up on the screen at once; its first turn ends at <see cref="_busyTurnUntil"/>.</summary>
    private DateTime? _busyShown;
    private long _busyTurnUntil;

    /// <summary>The weather. Only fetched while the weather view is on and a city is chosen.</summary>
    public WeatherService Weather { get; } = new();

    /// <summary>What is playing. Only read while the music view is on.</summary>
    public MediaService Media { get; } = new();

    /// <summary>Whether an app uses the microphone or the camera. Only watched while the warning is on.</summary>
    public CaptureWatch Capture { get; } = new();

    /// <summary>Language of the texts drawn on the screen.</summary>
    public string Language => _text.Language;

    /// <summary>The texts drawn on the screen, in the Windows language.</summary>
    public ScreenText Text => _text;

    public DisplayStatus Status { get; private set; } = DisplayStatus.NotFound;
    /// <summary>Detail for the status: the model and port when connected, the error text otherwise.</summary>
    public string Detail { get; private set; } = "";

    /// <summary>
    /// A game has filled the PC's screen for <see cref="GameHoldMs"/>, so the screen shows
    /// <see cref="Settings.GameView"/>. It goes back to the usual views once the game has been out of full screen as long.
    /// </summary>
    public bool Gaming => _inGame && _settings.GameView != "off";

    /// <summary>The app filling the screen as a game now (held as <see cref="GameHoldMs"/> says), whatever the screen shows for it.</summary>
    public GameApp? CurrentGame => _inGame ? _gameApp : null;

    /// <summary>Whether an app counts as a game, by <see cref="GameApp.Id"/>: not when the user said it is none.</summary>
    public bool IsGame(string id) => !_settings.NotGames.Contains(id);

    /// <summary>The apps seen filling the screen as games, for the window's list.</summary>
    public GameApps GameApps => LazyInitializer.EnsureInitialized(ref _gameApps, () => new GameApps(KeepFiles, IsGame));

    private GameApps? _gameApps;

    /// <summary>Raised on the display thread when a game starts or ends, or another app takes its place.</summary>
    public event Action? CurrentGameChanged;

    /// <summary>How long a game must be in full screen, or out of it, before the screen follows. Alt+Tab is shorter.</summary>
    public int GameHoldMs { get; init; } = 5000;

    /// <summary>
    /// The shortest game that gets a summary. <see cref="GameSummarySettings.MinMinutes"/> unless given (the
    /// simulator's games last seconds).
    /// </summary>
    public TimeSpan? MinGameLength { get; init; }

    /// <summary>The last game's summary and the temperature history are kept in files. Not by the simulator, which leaves no trace.</summary>
    public bool KeepFiles
    {
        get => _keepFiles;
        init
        {
            _keepFiles = value;
            Capture.KeepFiles = value;
        }
    }

    private readonly bool _keepFiles = true;

    private const string LastGameFile = "last-game.json";

    /// <summary>The summary of the last game long enough for one, whenever it was: shown in the window.</summary>
    public GameSummary? LastGame
    {
        get
        {
            // Read from its file the first time it is asked for, whether the display runs or not (the window's
            // capture never starts it).
            if (!_lastGameRead)
            {
                _lastGame ??= KeepFiles ? DataFiles.Read<GameSummary>(LastGameFile) : null;
                _lastGameRead = true;
            }
            return _lastGame;
        }
        private set
        {
            _lastGame = value;
            _lastGameRead = true;
        }
    }

    private volatile GameSummary? _lastGame;
    private volatile bool _lastGameRead;

    /// <summary>Raised when a game is over and summed up (on the display thread), or its summary is let go as no game's.</summary>
    public event Action? LastGameChanged;

    /// <summary>The last game was no game: its summary leaves the screen, the window and its file.</summary>
    private void ForgetLastGame()
    {
        if (ReferenceEquals(_summary, LastGame)) Interlocked.Exchange(ref _summaryUntil, 0);
        LastGame = null;
        if (KeepFiles) DataFiles.Delete(LastGameFile);
        LastGameChanged?.Invoke();
    }

    /// <summary>Puts the last game's summary on the screen again, for its seconds.</summary>
    public void ShowLastGame()
    {
        if (LastGame is null) return;
        _summary = LastGame;
        Interlocked.Exchange(ref _summaryUntil, Environment.TickCount64 + _settings.GameSummary.Seconds * 1000L);
        _wake.Set();
    }

    /// <summary>The screen shows the summary of the game that just ended.</summary>
    public bool ShowingSummary =>
        _summary is not null && _settings.GameSummary.On && Environment.TickCount64 < Interlocked.Read(ref _summaryUntil);

    /// <summary>The view kept on the screen instead of taking turns, as an int (-1 for none) so it can be volatile.</summary>
    private volatile int _held = -1;

    /// <summary>
    /// A view chosen in the window to stay on the screen, instead of the views taking turns. Not saved: the views
    /// take turns again when Vigil restarts. A held view that has nothing to show (no weather yet) is passed over.
    /// </summary>
    public ScreenView? HeldView
    {
        get => _held < 0 ? null : (ScreenView)_held;
        set
        {
            _held = value is { } view ? (int)view : -1;
            _wake.Set();
        }
    }

    private volatile bool _screenOff;

    /// <summary>The screen turned off from the window, until it is turned back on. Not saved either.</summary>
    public bool ScreenOff
    {
        get => _screenOff;
        set
        {
            if (_screenOff == value) return;
            _screenOff = value;
            UpdateSensorPause();
            _wake.Set();
        }
    }

    /// <summary>Raised on the display thread whenever <see cref="Status"/> changes.</summary>
    public event Action? StatusChanged;

    public void Start()
    {
        _thread.Start();
        _started = true;
        Drives.SetScheduled(DrivesWanted(_settings));
    }

    /// <summary>Call after changing the settings: the next frame uses them.</summary>
    public void ApplySettings()
    {
        // A held view that was switched off lets the others take turns again.
        if (HeldView is { } held && !_settings.Views.Contains(ViewId(held))) HeldView = null;
        // The last game's summary goes with its app, once that is marked as no game.
        if (LastGame is { App: { } app } && !IsGame(app.Id)) ForgetLastGame();
        ConfigureSources();
        _settingsChanged = true;
    }

    /// <summary>
    /// The PC is about to sleep or hibernate: turn the screen off and let go of the port. Waits a moment for it,
    /// since the USB link is gone once the PC is asleep and the screen would stay lit all night.
    /// </summary>
    public void Sleep()
    {
        if (_asleep) return;
        _readyToSleep.Reset();
        _asleep = true;
        _wake.Set();
        if (!_readyToSleep.Wait(SleepWaitMs)) Log.Warn("display: did not turn off before sleep");
    }

    /// <summary>The PC woke up: connect again straight away rather than wait for a write to fail.</summary>
    public void WakeUp()
    {
        if (!_asleep) return;
        _asleep = false;
        _wake.Set();
    }

    /// <summary>A USB device was plugged in or pulled out: look for the display now.</summary>
    public void DevicesChanged()
    {
        _devicesChanged = true;
        _wake.Set();
    }

    /// <summary>The session was locked or unlocked: the next frame follows <see cref="Settings.LockScreen"/>.</summary>
    public void SetLocked(bool locked)
    {
        if (_locked == locked) return;
        _locked = locked;
        UpdateSensorPause();
        _wake.Set();
    }

    private int _windows;

    /// <summary>The settings window opened: its preview shows the sensors, whether the screen is there or not.</summary>
    public void WindowOpened()
    {
        Interlocked.Increment(ref _windows);
        UpdateSensorPause();
    }

    /// <summary>The settings window closed.</summary>
    public void WindowClosed()
    {
        Interlocked.Decrement(ref _windows);
        UpdateSensorPause();
    }

    /// <summary>
    /// The sensors are read only while something shows them: the window's preview, or the screen when it is
    /// connected, on, and not locked down to the time. Otherwise they rest, and the last reading is kept.
    /// </summary>
    private void UpdateSensorPause()
    {
        bool screenShows = Status == DisplayStatus.Connected && !_screenOff && !(_locked && _settings.LockScreen != "keep");
        Sensors.Paused = Volatile.Read(ref _windows) == 0 && !screenShows;
        Capture.Paused = Sensors.Paused;
    }

    private int _disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1) return;
        _stop.Cancel();
        _wake.Set();
        if (_thread.IsAlive) _thread.Join(3000);
        Sensors.Dispose();
        Weather.Dispose();
        Media.Dispose();
        Capture.Dispose();
        _history?.Dispose();
        _drives?.Dispose();
        _busy?.Dispose();
        _stop.Dispose();
        _wake.Dispose();
        _readyToSleep.Dispose();
    }

    /// <summary>What to draw now: the view whose turn it is, its options and its data.</summary>
    public (ScreenView View, RenderOptions Options, ScreenData Data) Frame(DateTime now)
    {
        Settings s = _settings;
        GameSummary? summary = ShowingSummary ? _summary : null;
        var data = new ScreenData(
            Sensors.Latest,
            Weather.Latest,
            s.Views.Contains("world") ? WorldClocks.Rows(s.WorldClocks, now, s.Use24h) : [],
            Media.Latest,
            summary,
            s.Capture.Mic || s.Capture.Camera ? Capture.Latest : null,
            s.Views.Contains("drives") ? DriveCards(now) : null,
            BusyToShow());
        Theme theme = Themes.Resolve(s.Theme);
        SystemStyle style = SystemDesigns.Resolve(theme, s.SystemDesign, s.Designs.GetValueOrDefault(s.SystemDesign), s.CustomTiles, s.Alerts.Outline);
        var options = new RenderOptions(theme, ClockFonts.Resolve(s.Font), s.Use24h, CultureInfo.CurrentCulture, _text, style, s.Orientation,
            s.GameSummary.Items, s.Capture.Corner);
        // A new game comes before the last one's summary; the summary before the usual views. What keeps the PC busy
        // comes up at once for a turn, then takes its turns among them.
        ScreenView view = Gaming
            ? s.GameView == "system" ? ScreenView.System : ScreenView.Clock
            : summary is not null ? ScreenView.GameSummary
            : BusyFirstTurn(s, data.Busy) ? ScreenView.Busy
            : ViewFor(s, now, data, HeldView);
        return (view, options, data);
    }

    /// <summary>
    /// What keeps the PC busy has just come up (or could not be shown until now: a game's summary, a film): its first
    /// turn, at once, of <see cref="Settings.ViewSeconds"/>. A view held in the window stays.
    /// </summary>
    private bool BusyFirstTurn(Settings s, BusyNow? busy)
    {
        if (busy is null || HeldView is not null) return false;
        lock (_busyTurnLock)
        {
            long tick = Environment.TickCount64;
            if (_busyShown != busy.Start)
            {
                _busyShown = busy.Start;
                _busyTurnUntil = tick + Math.Max(1, s.ViewSeconds) * 1000L;
            }
            return tick < _busyTurnUntil;
        }
    }

    /// <summary>The display thread and the window's preview both ask for frames.</summary>
    private readonly object _busyTurnLock = new();

    private IReadOnlyList<DriveVolume> _volumes = [];
    private DateTime _volumesAt;
    private int _readingVolumes;

    /// <summary>
    /// The Drives view's cards. The volumes' space is asked of Windows every minute, the drives' health and temperature
    /// every five (resting hard disks are not woken: DriveHealth), both off this thread.
    /// </summary>
    private IReadOnlyList<DriveCard> DriveCards(DateTime now)
    {
        if ((now - _volumesAt).Duration() >= TimeSpan.FromMinutes(1) && Interlocked.Exchange(ref _readingVolumes, 1) == 0)
        {
            _volumesAt = now;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    _volumes = DriveSpace.ReadVolumes();
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    Log.Warn("drive space", e);
                }
                finally
                {
                    Volatile.Write(ref _readingVolumes, 0);
                }
            });
            Drives.RefreshIfOlder(TimeSpan.FromMinutes(5));
        }
        return DriveCard.Build(Drives.Latest, _volumes, _text.DriveName);
    }

    /// <summary>The id a view has in the settings ("clock", "system"...).</summary>
    public static string ViewId(ScreenView view) => view.ToString().ToLowerInvariant();

    /// <summary>
    /// Follows full-screen games, with a hold either way so a quick Alt+Tab does not flip the screen: while the
    /// screen changes for games, or sums them up once they are over. The game's own times are when it filled the
    /// screen and when it left it, not the ends of the holds.
    /// </summary>
    private void UpdateGaming()
    {
        bool games = _settings.GameView != "off" || _settings.GameSummary.On;
        // Nobody plays at the lock screen, which fills the monitor like a borderless game: a lock ends the game. The
        // busy panel needs to know as well, so a film is never covered, with the games' features off or not.
        _screen = _locked || !(games || _settings.Busy.On) ? FullScreenState.None : _fullScreen();
        if (!games)
        {
            if (_inGame) StopGame("switched off"); // mid-game: no summary
            _gameChangeSince = -1;
            return;
        }
        // An app marked as no game while it filled the screen (a video player): over at once, and no summary of it.
        if (_inGame && _gameApp is { } playing && !IsGame(playing.Id))
        {
            StopGame($"{playing.Id} is no game");
            _gameChangeSince = -1;
            return;
        }
        GameApp? app = _screen.Game;
        if (app is not null && !IsGame(app.Id)) app = null; // Windows' detector passes them over; a pretend one may not
        bool full = app is not null;
        if (full == _inGame)
        {
            _gameChangeSince = -1;
            // Another app took the game's place without leaving the screen (on the other monitor, say).
            if (app is not null && app.Id != _gameApp?.Id) StartPlaying(app, DateTime.Now);
            return;
        }
        long now = Environment.TickCount64;
        if (_gameChangeSince < 0) _gameChangeSince = now;
        if (now - _gameChangeSince < GameHoldMs) return;
        DateTime changedAt = DateTime.Now - TimeSpan.FromMilliseconds(now - _gameChangeSince);
        _inGame = full;
        _gameChangeSince = -1;
        if (app is not null)
        {
            _recorder = _settings.GameSummary.On ? new GameRecorder(changedAt, app) : null;
            Interlocked.Exchange(ref _summaryUntil, 0); // a new game ends the last one's summary
            StartPlaying(app, changedAt);
        }
        else
        {
            EndGame(changedAt);
            _gameApp = null;
            CurrentGameChanged?.Invoke();
        }
        ConfigureSensors();
        Log.Info(app is not null ? $"full-screen game ({app.Id}): showing {_settings.GameView}" : "full-screen game: over");
    }

    /// <summary>The app now filling the screen as a game: kept for the window's list of apps seen as games.</summary>
    private void StartPlaying(GameApp app, DateTime at)
    {
        _gameApp = app;
        GameApps.Seen(app, at);
        CurrentGameChanged?.Invoke();
    }

    /// <summary>The game ends at once, without its summary.</summary>
    private void StopGame(string why)
    {
        _inGame = false;
        _recorder = null;
        _gameApp = null;
        ConfigureSensors();
        CurrentGameChanged?.Invoke();
        Log.Info($"full-screen game: over, {why}");
    }

    /// <summary>The game is over: its summary goes on the screen, when it was long enough and the sensors saw it.</summary>
    private void EndGame(DateTime end)
    {
        GameRecorder? recorder = _recorder;
        _recorder = null;
        GameSummarySettings options = _settings.GameSummary;
        if (recorder is null || !options.On || recorder.Samples == 0) return;
        TimeSpan length = end - recorder.Start;
        if (length < (MinGameLength ?? TimeSpan.FromMinutes(options.MinMinutes))) return;
        _summary = LastGame = recorder.Finish(end, Sensors.Limits);
        if (KeepFiles) DataFiles.Write(LastGameFile, LastGame);
        LastGameChanged?.Invoke();
        Interlocked.Exchange(ref _summaryUntil, Environment.TickCount64 + options.Seconds * 1000L);
        Log.Info($"full-screen game: summary of {length:h\\:mm\\:ss}, {recorder.Samples} readings");
    }

    /// <summary>
    /// Reads the CPU for <see cref="Busy"/> every <see cref="BusySampleMs"/>, also while the screen is off or a game
    /// fills the PC's screen: what weighs then goes into the history, marked with what filled the screen. The game,
    /// or the app playing full screen, is left out as the app in front is.
    /// </summary>
    private void SampleBusy()
    {
        BusySettings options = _settings.Busy;
        if (!options.On)
        {
            if (_busyWasOn) Busy.Stop();
            _busyWasOn = false;
            return;
        }
        _busyWasOn = true;
        long tick = Environment.TickCount64;
        if (tick < _nextBusySample) return;
        // A little early is fine: the loop's ticks are aligned to the seconds, and it should not slip to every third.
        _nextBusySample = tick + BusySampleMs - Math.Min(250, BusySampleMs / 4);

        FullScreenState screen = _screen;
        GameApp? game = _inGame ? _gameApp : null;
        List<string> leaveOut = [.. options.Ignore];
        if (game is not null) leaveOut.Add(game.Id);
        if (screen.Filling is { } filling) leaveOut.Add(filling.Id);
        BusyDuring? during = game is not null ? new BusyDuring(game.Name, true)
            : screen.Filling is { } app ? new BusyDuring(app.Name, IsGame(app.Id))
            : null;
        try
        {
            Busy.Sample(DateTime.Now, new BusyContext(leaveOut, during));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Never worth losing the screen over: try again at the next sample.
            Log.Warn("busy", e);
        }
    }

    /// <summary>
    /// What keeps the PC busy, when the screen may show it: never while anything fills the PC's screen (a game, a
    /// film in an app marked as no game) or while it is locked.
    /// </summary>
    private BusyNow? BusyToShow() =>
        _settings.Busy.On && !_locked && !_inGame && _screen.Filling is null && _screen.Game is null ? Busy.Current : null;

    /// <summary>
    /// The views take turns, each for <see cref="Settings.ViewSeconds"/>. A view with nothing to show yet (no
    /// weather reading, no world clock) is skipped. A held view stays, as long as it is ready.
    /// </summary>
    public static ScreenView ViewFor(Settings settings, DateTime now, ScreenData data, ScreenView? held = null)
    {
        List<ScreenView> ready = ReadyViews(settings, data);
        if (held is { } h && ready.Contains(h)) return h;
        if (ready.Count == 0) return ScreenView.Clock;
        long slot = (long)(now - DateTime.UnixEpoch).TotalSeconds / Math.Max(1, settings.ViewSeconds);
        return ready[(int)(slot % ready.Count)];
    }

    /// <summary>The view whose turn comes next, and in how many seconds; null when there is no other to turn to.</summary>
    public static (ScreenView View, int InSeconds)? NextView(Settings settings, DateTime now, ScreenData data)
    {
        List<ScreenView> ready = ReadyViews(settings, data);
        if (ready.Count < 2) return null;
        int perView = Math.Max(1, settings.ViewSeconds);
        long seconds = (long)(now - DateTime.UnixEpoch).TotalSeconds;
        long slot = seconds / perView;
        return (ready[(int)((slot + 1) % ready.Count)], perView - (int)(seconds % perView));
    }

    /// <summary>The views switched on that have something to show, in their order.</summary>
    public static List<ScreenView> ReadyViews(Settings settings, ScreenData data)
    {
        var ready = new List<ScreenView>();
        foreach (string id in settings.Views)
        {
            switch (id)
            {
                case "clock": ready.Add(ScreenView.Clock); break;
                case "system": ready.Add(ScreenView.System); break;
                case "weather" when data.Weather is not null: ready.Add(ScreenView.Weather); break;
                case "world" when data.WorldClocks.Count > 0: ready.Add(ScreenView.World); break;
                case "music" when data.Music is { Playing: true }: ready.Add(ScreenView.Music); break;
                case "drives" when data.Drives is { Count: > 0 }: ready.Add(ScreenView.Drives); break;
            }
        }
        // Not a view to choose: it takes its turns while the PC is busy, after the others.
        if (data.Busy is not null) ready.Add(ScreenView.Busy);
        return ready;
    }

    private volatile bool _started;

    /// <summary>
    /// Whether anything uses the drives' health: the Drives view, the Custom design's drive card while the system view
    /// shows, or the warnings. Without any, they are only read when the window asks (its Read button).
    /// </summary>
    public static bool DrivesWanted(Settings s) =>
        s.DriveWarning || s.Views.Contains("drives") ||
        (s.Views.Contains("system") || s.GameView == "system") && s.SystemDesign == "custom" && s.CustomTiles.Contains("drive-health");

    private void ConfigureSources()
    {
        Sensors.AdminWanted = _settings.RunAsAdmin;
        Sensors.Approximate = _settings.ApproxCpuTemp;
        Sensors.Limits = _settings.Alerts;
        ConfigureSensors();
        Weather.Configure(_settings.Views.Contains("weather"), _settings.WeatherCity);
        Media.SetEnabled(_settings.Views.Contains("music"));
        Capture.Configure(_settings.Capture.Mic, _settings.Capture.Camera);
        if (_started) Drives.SetScheduled(DrivesWanted(_settings));
    }

    /// <summary>
    /// The sensors run while the system view can show, and during a game that will be summed up: then they also
    /// read what the summary needs, whatever the design shows.
    /// </summary>
    private void ConfigureSensors()
    {
        bool summing = _inGame && _settings.GameSummary.On;
        Sensors.Needs = SystemDesigns.Needs(_settings.SystemDesign, _settings.CustomTiles) | (summing ? SummaryNeeds : SensorNeeds.None)
            | (_settings.HotterWarning ? HistoryNeeds : SensorNeeds.None);
        UpdateSensorPause();
        // For a game shown as the system view, the sensors start with the game (it is held 5 s first, time enough for
        // their first reading), not all along waiting for one: they are most of the memory Vigil takes.
        Sensors.SetEnabled(_settings.Views.Contains("system") || _inGame && _settings.GameView == "system" || summing);
    }

    private void Run()
    {
        CancellationToken cancel = _stop.Token;
        using var renderer = new ScreenRenderer();
        using IDisplayLink link = _newLink();
        int failures = 0;

        while (!cancel.IsCancellationRequested)
        {
            bool plugged = true;
            if (_asleep)
            {
                _readyToSleep.Set();
                SetStatus(DisplayStatus.Asleep, "");
                WaitHandle.WaitAny([cancel.WaitHandle, _wake]);
                continue;
            }
            _devicesChanged = false;
            if (link.FindPortName() is null)
            {
                plugged = false;
                failures = 0; // a display plugged in later is tried at once
                SetStatus(DisplayStatus.NotFound, "");
            }
            else
            {
                try
                {
                    SetStatus(DisplayStatus.Connecting, "");
                    link.Connect(_settings.Brightness, _settings.FlowControl, cancel);
                    SetStatus(DisplayStatus.Connected, $"{link.Model} ({link.PortName})");
                    failures = 0;
                    SendLoop(renderer, link, cancel);
                }
                catch (OperationCanceledException)
                {
                }
                catch (UnauthorizedAccessException e)
                {
                    failures++;
                    SetStatus(DisplayStatus.Busy, e.Message);
                }
                catch (Exception e) when (e is IOException or TimeoutException or InvalidOperationException)
                {
                    // A link that was working and broke may be a pulled cable whose port is still listed; a link
                    // that never got going is judged at once, so the waits between attempts stay as they are.
                    bool gone = e is FileNotFoundException ||
                        (Status == DisplayStatus.Connected ? PortGone(link, cancel) : link.FindPortName() is null);
                    if (gone)
                    {
                        // The cable was pulled: not a failure, just wait for it to come back.
                        plugged = false;
                        failures = 0;
                        SetStatus(DisplayStatus.NotFound, "");
                    }
                    else
                    {
                        failures++;
                        SetStatus(DisplayStatus.Error, e.Message);
                    }
                }
                catch (Exception e) when (e is not OutOfMemoryException)
                {
                    // Nothing else is expected here, but this thread is the whole app: whatever it was, write it
                    // down and try again rather than end the process.
                    failures++;
                    Log.Error("display", e);
                    SetStatus(DisplayStatus.Error, e.Message);
                }
                link.Close();
            }
            if (_asleep) continue; // let go of the port and say so before waiting
            // A device announcement while failing (the cable back in) cuts the wait short; so does the PC waking.
            int wait = plugged ? RetryMs[Math.Clamp(failures - 1, 0, RetryMs.Length - 1)] : NotFoundCheckMs;
            WaitHandle.WaitAny([cancel.WaitHandle, _wake], wait);
        }
    }

    /// <summary>One frame per second, aligned to the clock.</summary>
    private void SendLoop(ScreenRenderer renderer, IDisplayLink link, CancellationToken cancel)
    {
        const int pixels = TuringProtocol.ScreenWidth * TuringProtocol.ScreenHeight;
        var current = new ushort[pixels];
        ushort[]? previous = null;
        var changed = new List<Rect>();
        int brightness = _settings.Brightness;
        bool screenOn = true;
        bool atNight = false;
        long nextFullRedraw = Environment.TickCount64 + FullRedrawMs;
        long nextCollect = Environment.TickCount64 + CollectMs;

        while (!cancel.IsCancellationRequested)
        {
            if (_asleep)
            {
                // Off before the PC sleeps; the port is closed by Run, and the next connection starts afresh.
                link.SetScreen(false);
                Log.Info("display: off for sleep");
                return;
            }

            // A USB device came or went: if it was the display, stop now rather than wait for a write to time out.
            if (_devicesChanged)
            {
                _devicesChanged = false;
                if (PortGone(link, cancel)) throw new IOException("The display was unplugged.");
            }

            string lockMode = _locked ? _settings.LockScreen : "keep";
            bool wantOn = lockMode != "off" && !_screenOff;
            if (wantOn != screenOn)
            {
                link.SetScreen(wantOn);
                screenOn = wantOn;
                Log.Info(wantOn ? "display: on" : _screenOff ? "display: off, turned off in the window" : "display: off while locked");
                if (wantOn)
                {
                    brightness = -1; // set again below
                    previous = null; // send the whole picture: the panel may have dropped it
                }
            }
            if (!screenOn)
            {
                // Off while locked: the game still ends with the lock, not when the PC is unlocked. What keeps the PC
                // busy meanwhile (at night, say) still goes into the history.
                if (_locked) UpdateGaming();
                SampleBusy();
                WaitHandle.WaitAny([cancel.WaitHandle, _wake], 1000);
                continue;
            }

            UpdateGaming();
            SampleBusy();
            DateTime now = DateTime.Now;
            _recorder?.Add(Sensors.Latest, now);
            // The lowest of what applies: the user's brightness, the night's, and the locked screen's.
            bool night = _settings.IsNight(now);
            if (night != atNight)
            {
                atNight = night;
                Log.Info(night ? "display: night brightness" : "display: day brightness");
            }
            int wanted = _settings.Brightness;
            if (night) wanted = Math.Min(wanted, _settings.NightBrightness);
            if (lockMode == "dim") wanted = Math.Min(wanted, DimBrightness);
            if (_settingsChanged || brightness != wanted)
            {
                _settingsChanged = false;
                if (brightness != wanted)
                {
                    brightness = wanted;
                    link.SetBrightness(brightness);
                }
            }

            if (Environment.TickCount64 >= nextFullRedraw)
            {
                previous = null;
                nextFullRedraw = Environment.TickCount64 + FullRedrawMs;
            }

            (ScreenView view, RenderOptions options, ScreenData data) = Frame(now);
            // Locked and dimmed: only the time, nothing about the PC or where you are.
            if (lockMode == "dim")
            {
                view = ScreenView.Clock;
                data = data with { Capture = null };
            }
            renderer.Draw(now, options, view, data);
            renderer.CopyRgb565(current);
            TuringProtocol.DiffRects(previous, current, TuringProtocol.ScreenWidth, TuringProtocol.ScreenHeight, changed);
            foreach (Rect rect in changed)
            {
                link.SendBitmap(current, rect);
            }
            previous ??= new ushort[pixels];
            current.CopyTo(previous, 0);

            if (Environment.TickCount64 >= nextCollect)
            {
                nextCollect = Environment.TickCount64 + CollectMs;
                GC.Collect(0, GCCollectionMode.Forced, blocking: true, compacting: false);
            }

            WaitHandle.WaitAny([cancel.WaitHandle, _wake], 1000 - DateTime.Now.Millisecond);
        }
    }

    /// <summary>
    /// Whether the display's port is gone. After the cable is pulled, Windows keeps the port in its list for a
    /// moment, and a write or an open fails before it drops out; so a port still listed is looked at again for up
    /// to <see cref="UnplugGraceMs"/> before it counts as there. Opening a port that is gone fails with "Could not
    /// find file", which the caller takes as unplugged straight away.
    /// </summary>
    private static bool PortGone(IDisplayLink link, CancellationToken cancel)
    {
        string port = link.PortName;
        long deadline = Environment.TickCount64 + UnplugGraceMs;
        while (true)
        {
            string? found = link.FindPortName();
            if (found is null || (port.Length > 0 && !string.Equals(found, port, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
            if (Environment.TickCount64 >= deadline || cancel.WaitHandle.WaitOne(100)) return false;
        }
    }

    private void SetStatus(DisplayStatus status, string detail)
    {
        if (Status == status && Detail == detail) return;
        Status = status;
        Detail = detail;
        string line = detail.Length > 0 ? $"display: {status} ({detail})" : $"display: {status}";
        if (status is DisplayStatus.Busy or DisplayStatus.Error) Log.Warn(line);
        else Log.Info(line);
        UpdateSensorPause();
        StatusChanged?.Invoke();
    }
}
