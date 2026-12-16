using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using Vigil.Display;
using Vigil.Render;

namespace Vigil;

/// <summary>
/// Testing without the hardware. <c>--simulate</c> opens a window with a pretend display and buttons for what is
/// hard to do on purpose with the real one: pull the cable, have the link stall, lock the PC, put it to sleep.
/// <c>--simulate-test report.txt</c> runs those cases on its own and writes PASS or FAIL for each.
///
/// Both leave the real display, the start-up entry and the settings file alone, and log to logs\simulate.
/// </summary>
public static class Simulator
{
    private static string LogDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vigil", "logs", "simulate");

    public static int Run()
    {
        Log.Start(LogDirectory);
        Log.Info("simulator started");
        ApplicationConfiguration.Initialize();
        // A copy of the settings: what is changed here is never saved over the real ones.
        Settings settings = Settings.Load();
        settings.Views = [.. settings.Views];
        var link = new SimulatedLink();
        var busy = new SimulatedBusyProbe();
        // Games here last seconds: a summary after any game of 10 seconds or more, to see it.
        using var display = new DisplayService(settings, () => link, link.FullScreen, new BusyWatch(busy, keepFiles: false))
        {
            MinGameLength = TimeSpan.FromSeconds(10), KeepFiles = false
        };
        using var form = new SimulatorForm(settings, display, link, busy);
        display.Start();
        Application.Run(form);
        return 0;
    }

    /// <summary>Runs every case against the pretend display. Returns 0 when all of them pass.</summary>
    public static int Test(string reportPath)
    {
        string logs = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, "simulate-log");
        if (Directory.Exists(logs)) Directory.Delete(logs, recursive: true);
        Log.Start(logs);

        var report = new List<string> { $"Vigil simulator test, {DateTime.Now:yyyy-MM-dd HH:mm:ss}", "" };
        bool allPassed = true;
        // Never saved. No summary after games until its own cases: the others expect the usual view at once.
        var settings = new Settings { Brightness = 60, LockScreen = "dim", GameSummary = new GameSummarySettings { On = false } };
        var link = new SimulatedLink();
        // Busy here once it lasts 2.5 s, over 1.5 s after; the CPU is read at every tick of the loop.
        var busy = new SimulatedBusyProbe();
        var busyWatch = new BusyWatch(busy, keepFiles: false) { Hold = TimeSpan.FromSeconds(2.5), Release = TimeSpan.FromSeconds(1.5) };
        var display = new DisplayService(settings, () => link, link.FullScreen, busyWatch)
        {
            GameHoldMs = 1000, MinGameLength = TimeSpan.FromSeconds(3), KeepFiles = false, BusySampleMs = 500
        };
        display.Start();

        void Check(string name, Func<bool> done, int timeoutMs)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.ElapsedMilliseconds < timeoutMs) Thread.Sleep(25);
            bool passed = done();
            allPassed &= passed;
            report.Add($"{(passed ? "PASS" : "FAIL")}  {name,-52} {clock.ElapsedMilliseconds,6} ms   " +
                $"status {display.Status}, backlight {link.Brightness}, screen {(link.ScreenOn ? "on" : "off")}");
        }

        bool Connected() => display.Status == DisplayStatus.Connected && link.IsOpen;

        // Every status the display went through, to catch an Error that comes and goes between two checks.
        var seen = new System.Collections.Concurrent.ConcurrentQueue<DisplayStatus>();
        display.StatusChanged += () => seen.Enqueue(display.Status);
        void NoErrorSince(string name)
        {
            bool passed = !seen.Contains(DisplayStatus.Error);
            allPassed &= passed;
            report.Add($"{(passed ? "PASS" : "FAIL")}  {name,-52}          went through {string.Join(", ", seen)}");
        }

        try
        {
            Check("connects and sends the whole picture", () => Connected() && link.FullFrames >= 1, 5000);

            display.SetLocked(true);
            Check("locked, dim: backlight goes down to 8", () => link.Brightness == 8 && link.ScreenOn, 3000);

            settings.LockScreen = "off";
            display.ApplySettings();
            Check("locked, turn off: the screen goes off", () => !link.ScreenOn, 3000);

            int full = link.FullFrames;
            display.SetLocked(false);
            Check("unlocked: on again, own brightness, whole picture", () => link.ScreenOn && link.Brightness == 60 && link.FullFrames > full, 3000);
            settings.LockScreen = "dim";

            // A night that covers now, then the same night switched off.
            DateTime now = DateTime.Now;
            settings.NightStart = now.AddMinutes(-5).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            settings.NightEnd = now.AddMinutes(5).ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture);
            settings.NightBrightness = 20;
            settings.NightDim = true;
            display.ApplySettings();
            Check("night: backlight goes down to the night's", () => link.Brightness == 20, 3000);
            display.SetLocked(true);
            Check("night and locked, dim: the lower of the two", () => link.Brightness == 8, 3000);
            display.SetLocked(false);
            settings.NightDim = false;
            display.ApplySettings();
            Check("night off: back to its own brightness", () => link.Brightness == 60, 3000);

            // Turned screens: every pixel the panel gets comes from the right pixel of the upright picture.
            foreach ((string orientation, Func<int, int, (int X, int Y)> source) in new (string, Func<int, int, (int, int)>)[]
            {
                ("portrait-left", (x, y) => (y, 479 - x)),
                ("portrait-right", (x, y) => (319 - y, x)),
                ("landscape-flipped", (x, y) => (479 - x, 319 - y))
            })
            {
                settings.Orientation = orientation;
                (ScreenView view, RenderOptions options, ScreenData data) = display.Frame(DateTime.Now);
                using var renderer = new ScreenRenderer();
                renderer.Draw(DateTime.Now, options, ScreenView.Clock, data);
                int width = renderer.Bitmap.Width;
                var upright = new ushort[width * renderer.Bitmap.Height];
                TuringProtocol.RgbaToRgb565(renderer.Bitmap.GetPixelSpan(), upright);
                var panel = new ushort[TuringProtocol.ScreenWidth * TuringProtocol.ScreenHeight];
                renderer.CopyRgb565(panel);
                int wrong = 0;
                for (int y = 0; y < TuringProtocol.ScreenHeight; y++)
                {
                    for (int x = 0; x < TuringProtocol.ScreenWidth; x++)
                    {
                        (int sx, int sy) = source(x, y);
                        if (panel[y * TuringProtocol.ScreenWidth + x] != upright[sy * width + sx]) wrong++;
                    }
                }
                Check($"{orientation}: {width}x{renderer.Bitmap.Height}, turned pixel for pixel", () => wrong == 0, 0);
            }
            settings.Orientation = "landscape";

            // The ACPI stand-in: a zone that never moves while the load swings is not used; one that follows is.
            static bool StuckAfter(Func<int, float> zone)
            {
                var check = new CpuTemperature.StuckCheck();
                DateTime start = DateTime.Now;
                bool stuck = false;
                for (int i = 0; i <= 33; i++) // every 10 seconds, five and a half minutes
                {
                    float load = i % 2 == 0 ? 10 : 90;
                    stuck |= check.Add(start.AddSeconds(i * 10), zone(i), load);
                }
                return stuck;
            }
            bool flat = StuckAfter(_ => 27.8f);
            bool follows = StuckAfter(i => 40 + i % 2 * 6);
            Check("ACPI zone: a stuck one is dropped, a moving one kept", () => flat && !follows, 0);

            // The music view takes its turn only while something plays.
            var musicOnly = new Settings { Views = ["music"] };
            NowPlaying paused = NowPlaying.Sample with { Playing = false };
            ScreenView playingView = DisplayService.ViewFor(musicOnly, DateTime.Now, ScreenData.Empty with { Music = NowPlaying.Sample });
            ScreenView pausedView = DisplayService.ViewFor(musicOnly, DateTime.Now, ScreenData.Empty with { Music = paused });
            Check("music: shown while playing, the clock when paused",
                () => playingView == ScreenView.Music && pausedView == ScreenView.Clock, 0);

            // A view kept on the screen from the window, whatever the turn; let go when it is switched off.
            var both = new Settings { Views = ["clock", "system"], ViewSeconds = 10 };
            DateTime clockTurn = DateTime.UnixEpoch; // slot 0: the clock's turn
            bool heldWins = DisplayService.ViewFor(both, clockTurn, ScreenData.Empty, ScreenView.System) == ScreenView.System;
            bool notReady = DisplayService.ViewFor(both, clockTurn, ScreenData.Empty, ScreenView.Weather) == ScreenView.Clock;
            Check("held view: stays whatever the turn, passed over when it has nothing", () => heldWins && notReady, 0);
            var next = DisplayService.NextView(both, clockTurn.AddSeconds(4), ScreenData.Empty);
            Check("next view: the system in 6 s", () => next is (ScreenView.System, 6), 0);
            display.HeldView = ScreenView.System;
            settings.Views = ["clock"];
            display.ApplySettings();
            Check("held view switched off: the views take turns again", () => display.HeldView is null, 0);

            // The screen turned off from the window, and back on.
            display.ScreenOff = true;
            Check("screen off from the window", () => !link.ScreenOn && link.IsOpen, 3000);
            display.ScreenOff = false;
            Check("screen on again from the window", () => link.ScreenOn, 3000);

            // A full-screen game, with the usual view the clock and the system view set for games.
            ScreenView Showing() => display.Frame(DateTime.Now).View;
            settings.GameView = "system";
            display.ApplySettings();
            link.GameFullScreen = true;
            Thread.Sleep(500);
            Check("game, briefly (Alt+Tab): still the usual view", () => Showing() == ScreenView.Clock, 0);
            Check("game: the system view after the hold", () => display.Gaming && Showing() == ScreenView.System, 3000);
            // The System view is off (only the clock takes turns): the sensors go on for the game all the same.
            int polls = 0;
            display.Sensors.Polled += _ => Interlocked.Increment(ref polls);
            Check("game, System view off: the sensors are read for it", () => Volatile.Read(ref polls) >= 2 &&
                display.Frame(DateTime.Now) is { View: ScreenView.System, Data.System: { CpuLoad: not null } or { RamUsedGb: not null } }, 10000);
            link.GameFullScreen = false;
            Check("game over: the usual view after the hold", () => !display.Gaming && Showing() == ScreenView.Clock, 3000);
            link.GameFullScreen = true;
            Check("game again", () => display.Gaming, 3000);
            // The lock screen fills the monitor like a borderless game: locked, there is no game.
            display.SetLocked(true);
            Check("PC locked: the game is over", () => !display.Gaming, 3000);
            Thread.Sleep(1500); // past the hold, still full screen
            Check("locked, the screen still full: no game", () => !display.Gaming, 0);
            display.SetLocked(false);
            Check("unlocked, the game still full screen: a game again", () => display.Gaming, 3000);
            // An app that fills the screen but is no game (a video player), once marked as such: the game is over at
            // once, and the app starts none while it stays full screen. Unmarked, it is a game again.
            Check("the game's app: seen as a game", () => display.CurrentGame?.Id == link.Game.Id &&
                display.GameApps.All.FirstOrDefault()?.Id == link.Game.Id, 0);
            settings.NotGames = [link.Game.Id];
            display.ApplySettings();
            Check("marked as no game: the game is over", () => !display.Gaming && display.CurrentGame is null, 1500);
            Thread.Sleep(1500); // past the hold, still full screen
            Check("no game, still full screen: no game", () => !display.Gaming, 0);
            Check("no game: still in the apps seen", () => display.GameApps.All.Any(a => a.Id == link.Game.Id), 0);
            settings.NotGames = [];
            display.ApplySettings();
            Check("unmarked: a game again", () => display.Gaming, 3000);
            settings.GameView = "off";
            display.ApplySettings();
            Check("games set to the usual views: at once", () => !display.Gaming, 1500);
            link.GameFullScreen = false;

            // The summary after a game, with the screen left to the usual views while it runs. The sensors go on
            // for it although no view shows them.
            Thread.Sleep(1500); // that game over
            settings.GameSummary = new GameSummarySettings { Seconds = 10 };
            display.ApplySettings();
            link.GameFullScreen = true;
            Thread.Sleep(5000); // past the hold, and longer than the shortest game summed up
            Check("summary on, games left to the usual views: the usual view", () => !display.Gaming && Showing() == ScreenView.Clock, 0);
            link.GameFullScreen = false;
            Check("game over: its summary, with readings", () =>
                display.Frame(DateTime.Now) is { View: ScreenView.GameSummary, Data.Game: { } game } &&
                game.Length.TotalSeconds >= 3 && (game.CpuLoadAvg is not null || game.CpuTempMax is not null), 3000);
            Check("summary: stays for its seconds", () => display.ShowingSummary, 0);
            Check("summary: of the game's app", () => display.LastGame?.App?.Id == link.Game.Id, 0);
            link.GameFullScreen = true;
            Check("a new game: the summary goes", () => !display.ShowingSummary && Showing() == ScreenView.Clock, 3000);
            link.GameFullScreen = false;
            Thread.Sleep(2500); // a game of about a second: too short
            Check("a short game: no summary", () => !display.ShowingSummary && Showing() == ScreenView.Clock, 0);
            // A summary goes with its app once that is marked as no game; marked mid-game, the app gets none.
            display.ShowLastGame();
            Check("the last game on the screen again", () => display.ShowingSummary, 1500);
            settings.NotGames = [link.Game.Id];
            display.ApplySettings();
            Check("its app marked as no game: the summary goes", () => !display.ShowingSummary && display.LastGame is null, 1500);
            settings.NotGames = [];
            display.ApplySettings();
            link.GameFullScreen = true;
            Thread.Sleep(5000); // past the hold, and longer than the shortest game summed up
            Check("a game long enough for a summary", () => display.CurrentGame is not null, 0);
            settings.NotGames = [link.Game.Id];
            display.ApplySettings();
            Check("marked as no game mid-game: over", () => display.CurrentGame is null, 1500);
            link.GameFullScreen = false;
            Thread.Sleep(2500); // past the hold
            Check("marked as no game mid-game: no summary", () => !display.ShowingSummary && display.LastGame is null, 0);
            settings.NotGames = [];
            display.ApplySettings();
            settings.GameSummary = new GameSummarySettings { On = false };
            display.ApplySettings();

            // What keeps the PC busy in the background. Only the clock takes turns here; each view gets 3 s.
            {
                static AppLoad Load(string id, float share) => SimulatedBusyProbe.Load(id, share);
                BusyNow? OnScreen() => display.Frame(DateTime.Now).Data.Busy;
                IReadOnlyList<BusyEpisode> History() => display.Busy.History;
                settings.ViewSeconds = 3;
                display.ApplySettings();
                // What the pretend PC's antivirus file calls itself; the screen says it in plain words.
                busy.Names["msmpeng"] = "Antimalware Service Executable";

                int reads = busy.AppReads;
                Thread.Sleep(2500);
                Check("calm: the apps are never read", () => busy.AppReads == reads && display.Busy.Current is null, 0);

                busy.Loads = [Load("tiworker", 0.30f)];
                Thread.Sleep(400); // one sample at most
                busy.Loads = [];
                Thread.Sleep(2500);
                Check("a short spike: nothing, and no history", () => display.Busy.Current is null && History().Count == 0 &&
                    Showing() == ScreenView.Clock, 0);

                busy.Front = "handbrake";
                busy.Loads = [Load("handbrake", 0.60f), Load("tiworker", 0.05f)];
                Thread.Sleep(4000);
                Check("busy in front: nothing", () => display.Busy.Current is null && Showing() == ScreenView.Clock, 0);

                busy.Loads = [Load("handbrake", 0.60f), Load("msmpeng", 0.10f), Load("tiworker", 0.25f)];
                Check("busy in the background: on the screen at once", () => Showing() == ScreenView.Busy, 5000);
                Check("busy: the apps in the background, the busiest first", () =>
                    OnScreen() is { Apps: [{ Id: "tiworker" }, { Id: "msmpeng" }], Total: > 0.9f }, 0);
                Check("busy: named as their files say, Windows' own work in plain words", () =>
                    OnScreen() is { Apps: [_, { Name: "Antimalware Service Executable" } defender] } &&
                    display.Text.BusyAppName(defender) is var plain && plain != defender.Name && !plain.StartsWith("SCREEN.", StringComparison.Ordinal) &&
                    new[] { "tiworker", "searchindexer", "compattelrunner", "system", "memory compression" }
                        .All(id => !display.Text.BusyAppName(new BusyApp(id, id, 0)).StartsWith("SCREEN.", StringComparison.Ordinal)), 0);
                Check("after its first turn: the clock's turn", () => Showing() == ScreenView.Clock, 6000);
                Check("then its own turn again", () => Showing() == ScreenView.Busy &&
                    DisplayService.ReadyViews(settings, display.Frame(DateTime.Now).Data) is [ScreenView.Clock, ScreenView.Busy], 6000);

                settings.Busy = new BusySettings { Ignore = ["tiworker"] };
                display.ApplySettings();
                Check("its app left out: over, into the history", () => display.Busy.Current is null && History().Count == 1, 4000);
                Check("the history: its busiest app, its times", () => History()[0] is { During: null, Apps: [{ Id: "tiworker", Share: > 0.15f }, ..] } h &&
                    h.End - h.Start > TimeSpan.FromSeconds(4) && !h.Apps.Any(a => a.Id == "handbrake") &&
                    h.Apps.Any(a => a.Name == "Antimalware Service Executable"), 0);
                settings.Busy = new BusySettings();
                display.ApplySettings();
                busy.Front = null;

                display.SetLocked(true);
                Check("locked: measured, never on the screen", () => display.Busy.Current is not null && OnScreen() is null, 5000);
                display.SetLocked(false);
                Check("unlocked: on the screen at once", () => Showing() == ScreenView.Busy, 2000);
                busy.Loads = [];
                Check("calm again: over after a moment, into the history", () => display.Busy.Current is null && History().Count == 2, 4000);

                // A game: the game itself is left out, also from the other monitor (another app in front).
                settings.GameView = "system";
                display.ApplySettings();
                link.GameFullScreen = true;
                Check("a game for the busy cases", () => display.Gaming, 3000);
                busy.Front = "discord";
                busy.Loads = [Load(link.Game.Id, 0.70f), Load("tiworker", 0.22f)];
                Check("during a game: measured, never on the screen", () => display.Busy.Current is { Apps: [{ Id: "tiworker" }] } &&
                    OnScreen() is null && Showing() == ScreenView.System, 5000);
                busy.Loads = [Load(link.Game.Id, 0.70f)];
                Check("during a game: into the history, with the game's name", () => History().Count == 3 &&
                    History()[0] is { During: { Game: true } during, Apps: [{ Id: "tiworker" }] } && during.Name == link.Game.Name, 4000);
                link.GameFullScreen = false;
                Check("that game over", () => !display.Gaming, 3000);

                // A film full screen, in an app marked as no game: no game, and no panel over it either.
                settings.NotGames = [link.Game.Id];
                settings.GameView = "off";
                display.ApplySettings();
                link.GameFullScreen = true;
                busy.Loads = [Load("tiworker", 0.30f)];
                Check("a film full screen: measured, never on the screen", () => display.Busy.Current is not null && OnScreen() is null &&
                    !display.Gaming, 5000);
                link.GameFullScreen = false;
                Check("the film over, still busy: on the screen at once", () => Showing() == ScreenView.Busy, 2000);
                busy.Loads = [];
                Check("the film: in the history as a video", () => History().Count == 4 && History()[0].During is { Game: false }, 4000);
                settings.NotGames = [];
                busy.Front = null;

                // Busy, but spread thin over many apps, none with 1%: the busiest are named all the same.
                busy.Loads = [.. Enumerable.Range(1, 20).Select(i => Load($"app{i}", 0.008f))];
                Check("spread thin over many apps: three of them named", () => display.Busy.Current is { Apps.Count: 3 } &&
                    Showing() == ScreenView.Busy, 5000);
                busy.Loads = [];
                Check("spread thin: over, into the history with its apps", () => display.Busy.Current is null && History().Count == 5 &&
                    History()[0].Apps.Count == 3, 4000);

                settings.Busy = new BusySettings { On = false };
                display.ApplySettings();
                reads = busy.AppReads;
                busy.Loads = [Load("tiworker", 0.40f)];
                Thread.Sleep(4000);
                Check("switched off: nothing, nothing read", () => display.Busy.Current is null && OnScreen() is null &&
                    busy.AppReads == reads && History().Count == 5, 0);
                busy.Loads = [];
                settings.Busy = new BusySettings();
                settings.ViewSeconds = 20;
                display.ApplySettings();

                // The history as busy.json keeps it (the same JSON as DataFiles), read back after a restart.
                string json = System.Text.Json.JsonSerializer.Serialize(History().ToList());
                List<BusyEpisode>? back = System.Text.Json.JsonSerializer.Deserialize<List<BusyEpisode>>(json);
                Check("busy history: written and read back whole", () => back is { Count: 5 } && back.Zip(History()).All(p =>
                    p.First.Start == p.Second.Start && p.First.End == p.Second.End && p.First.During == p.Second.During &&
                    p.First.Apps.SequenceEqual(p.Second.Apps)), 0);
                Check("busy history: what filled the screen kept", () => back!.Any(e => e.During is { Game: true }) && back!.Any(e => e.During is { Game: false }), 0);
            }

            seen.Clear();
            link.Plugged = false;
            display.DevicesChanged();
            Check("cable pulled: noticed at once", () => display.Status == DisplayStatus.NotFound, 2000);

            link.Plugged = true;
            display.DevicesChanged();
            Check("cable back: connects at once", Connected, 3000);
            NoErrorSince("cable out and in: no error on the way");

            // No device announcement: a write fails while the port is still listed.

            // The camera: Windows' usage record is learnt to work or not from what the audio service says.
            {
                var watch = new CaptureWatch { KeepFiles = false };
                int changes = 0;
                watch.CameraSeenChanged += () => changes++;
                bool unknownShows = watch.RecordWorks is null && watch.CameraSeen;
                for (int i = 0; i < 4; i++) watch.LearnRecord(recording: true, recorded: false);
                bool notYet = watch.CameraSeen;
                watch.LearnRecord(recording: true, recorded: false);
                Check("camera: shown until known, hidden after 10 s of recording the record misses",
                    () => unknownShows && notYet && !watch.CameraSeen && watch.RecordWorks == false && changes == 1, 0);
                watch.LearnRecord(recording: false, recorded: true);
                Check("camera: the record seen working, shown again", () => watch.CameraSeen && watch.RecordWorks == true && changes == 2, 0);
                for (int i = 0; i < 3; i++) watch.LearnRecord(recording: true, recorded: false);
                watch.LearnRecord(recording: false, recorded: false);
                for (int i = 0; i < 3; i++) watch.LearnRecord(recording: true, recorded: false);
                Check("camera: gaps in the recording start the count over", () => watch.RecordWorks == true, 0);
            }

            // The temperature history, by degrees per watt over idle: a warmer room is not a warning, dust is; a
            // cleaning starts it over; a part without a power reading is followed by load.
            {
                var history = new TemperatureHistory(keep: false);
                HotterThanNormal? warned = null;
                int warnings = 0;
                history.Hotter += h => { warned = h; warnings++; };
                var day0 = new DateTime(2026, 1, 1, 8, 0, 0);
                // A day: 40 readings at rest (20 W) and 60 under load (80 W), 11 minutes apart (the history saves and
                // checks every ten). At rest the CPU sits 10° over the room; under load it rises perWatt° per watt more.
                void Day(int d, double room, double perWatt, double fan = 1000)
                {
                    for (int i = 0; i < 100; i++)
                    {
                        bool idle = i % 5 < 2;
                        double temp = room + 10 + (idle ? 0 : perWatt * 60);
                        history.Add(new SystemSnapshot
                        {
                            CpuTemp = (float)temp, CpuLoad = idle ? 3 : 45, CpuPowerW = idle ? 20 : 80, CpuFanRpm = (float)(idle ? 600 : fan)
                        }, day0.AddDays(d).AddMinutes(i * 11));
                    }
                }
                for (int d = 0; d < 30; d++) Day(d, room: 22, perWatt: 0.3);
                Check("history: a month as usual, no warning", () => warnings == 0 && history.Report(day0.AddDays(30)).Cpu is { Degrees: < 0.5 and > -0.5 }, 0);
                for (int d = 30; d < 37; d++) Day(d, room: 32, perWatt: 0.3);
                Check("history: a week 10° warmer in the room, no warning (by load it would be +10°)",
                    () => warnings == 0 && history.Report(day0.AddDays(37)).Cpu is { Degrees: < 0.5 and > -0.5 }, 0);
                for (int d = 37; d < 44; d++) Day(d, room: 22, perWatt: 0.45, fan: 1200);
                Check("history: dust (0.30 to 0.45 °C/W, 9° at 60 W over idle), one warning, the fan 20% faster",
                    () => warnings == 1 && warned is { Part: "cpu", Degrees: >= 8, PerWattBefore: > 0.29 and < 0.31 } &&
                        history.Report(day0.AddDays(44)).Cpu is { PerWattNow: > 0.44 and < 0.46, FanPercent: > 19 and < 21 }, 0);
                history.MarkCleaned(day0.AddDays(44));
                for (int d = 44; d < 58; d++) Day(d, room: 22, perWatt: 0.3);
                Check("history: after a cleaning, compared with itself again", () => warnings == 1 && history.Report(day0.AddDays(58)).Cpu is { Degrees: < 0.5 and > -0.5 }, 0);
                HistoryReport months = history.Report(day0.AddDays(58));
                Check("history: charted as the rise over idle at the usual power (80-90 W)",
                    () => months.CpuMethod is { Method: "power", From: 80, To: 90 } && months.Months[^3].Cpu is null && months.Months[^2].Cpu is > 17.9 and < 18.1, 0);
                history.Clear();
                Check("history: deleted, nothing left", () => history.Report(day0).Days == 0, 0);

                // No power reading (the CPU without administrator mode): by load, the temperature itself.
                var byLoad = new TemperatureHistory(keep: false);
                for (int d = 0; d < 20; d++)
                {
                    for (int i = 0; i < 100; i++)
                        byLoad.Add(new SystemSnapshot { CpuTemp = d < 14 ? 45 : 56, CpuLoad = 15 }, day0.Date.AddDays(d).AddMinutes(i * 11));
                }
                HistoryReport load = byLoad.Report(day0.AddDays(20));
                Check("history: no power reading, followed by load", () => load.CpuMethod is { Method: "load", From: 10 } && load.Cpu is { Degrees: > 10.9 and < 11.1, PerWattNow: null }, 0);
            }

            // Drive health: each worsening is told once; a drive already failing when first seen is told about too.
            {
                var drives = new DriveHealth(() => null, keep: false);
                var said = new List<string>();
                drives.Worse += w => said.Add($"{w.Drive.Id}:{w.Reason}");
                DateTime at = new(2026, 1, 1);
                DriveHealthInfo Ssd(int life, DriveState state = DriveState.Good) =>
                    new("ssd1", "Sample SSD", "nvme", state, life, 54000, 10000, new Dictionary<string, long>(), "smart");
                DriveHealthInfo Hdd(DriveState state, long reallocated = 0) =>
                    new("hdd1", "Sample HDD", "hdd", state, 100 - (int)Math.Min(40, reallocated / 2), null, 40000,
                        new Dictionary<string, long> { ["reallocated"] = reallocated }, "smart", LifeEstimated: true);
                drives.Update([Ssd(82), Hdd(DriveState.Good)], at);
                Check("drives: all good, no warning", () => said.Count == 0 && drives.Latest.Count == 2, 0);
                drives.Update([Ssd(18), Hdd(DriveState.Good)], at);
                drives.Update([Ssd(17), Hdd(DriveState.Good)], at);
                Check("drives: an SSD under 20% of life, told once", () => said.SequenceEqual(["ssd1:life20"]), 0);
                drives.Update([Ssd(9), Hdd(DriveState.Caution, 12)], at);
                drives.Update([Ssd(9), Hdd(DriveState.Unknown)], at);
                drives.Update([Ssd(9), Hdd(DriveState.Caution, 14)], at);
                Check("drives: under 10%, and a disk to caution, each once (an unknown reading changes nothing)",
                    () => said.SequenceEqual(["ssd1:life20", "ssd1:life10", "hdd1:caution"]), 0);
                drives.Update([Ssd(9), Hdd(DriveState.Bad, 300)], at);
                drives.Update([Ssd(8, DriveState.Caution), Hdd(DriveState.Bad, 310), new("new1", "New", "ssd", DriveState.Caution, 50, null, null, new Dictionary<string, long>(), "smart")], at);
                Check("drives: caution to bad, and a drive first seen already failing, told",
                    () => said.Skip(3).SequenceEqual(["hdd1:bad", "ssd1:caution", "new1:caution"]), 0);
                IReadOnlyList<DriveHealthInfo> merged = DriveHealth.Merge(
                    [Ssd(80)],
                    [new("other-id", "Sample SSD", "nvme", DriveState.Good, null, null, null, new Dictionary<string, long>(), "windows"),
                     new("usb1", "USB Box", "unknown", DriveState.Unknown, null, null, null, new Dictionary<string, long>(), "windows")]);
                Check("drives: every drive shows, SMART where it is given, Windows' state for the rest",
                    () => merged.Count == 2 && merged[0].Source == "smart" && merged[1] is { Name: "USB Box", Source: "windows" }, 0);
                // The verdict from the counters, as LibreHardwareHub judges them: a hard disk the reader gives no state
                // for (unknown) with 48 sectors reallocated is caution, its life estimated at 76%; an attribute under
                // its threshold is bad; CRC errors only explain (the cable).
                SmartValue[] seagate = [new(0x03, 96, 0, 0), new(0x05, 100, 10, 48), new(0x09, 54, 0, 40240), new(0x0A, 100, 97, 0), new(0xC7, 200, 0, 3)];
                var (hddState, hddFindings, hddLife) = DriveHealth.Evaluate(DriveState.Unknown, DriveHealth.Spins(seagate), seagate, null);
                Check("drives: a hard disk with 48 sectors reallocated is caution, 76% estimated, the cable's errors only noted",
                    () => hddState == DriveState.Caution && hddLife == 76 && hddFindings["reallocated"] == 48 && hddFindings["crc"] == 3 &&
                        DriveHealth.PowerOnHours(seagate) == 40240, 0);
                SmartValue[] failing = [new(0x03, 96, 0, 0), new(0x05, 5, 10, 2000), new(0x0A, 100, 97, 0)];
                var (failState, failFindings, failLife) = DriveHealth.Evaluate(DriveState.Good, true, failing, null);
                Check("drives: an attribute under its threshold is bad, life at most 50%",
                    () => failState == DriveState.Bad && failFindings["belowThreshold"] == 1 && failLife <= 50, 0);
                var (cleanState, cleanFindings, _) = DriveHealth.Evaluate(DriveState.Unknown, true, [new(0x03, 96, 0, 0), new(0x0A, 100, 97, 0)], null);
                Check("drives: a clean hard disk is good", () => cleanState == DriveState.Good && cleanFindings.Count == 0, 0);

                // The Drives view: its layout follows how many drives there are; the ones not good come first; more
                // than fit take turns, page by page.
                Check("drives view: one big, two in rows, four in a grid, more in a list (upright: rows up to four)",
                    () => DrivesLayout.For(1, false).Mode == "big" && DrivesLayout.For(2, false).Mode == "rows" &&
                        DrivesLayout.For(3, false).Mode == "grid" && DrivesLayout.For(4, false).Mode == "grid" &&
                        DrivesLayout.For(5, false).Mode == "list" && DrivesLayout.For(4, true).Mode == "rows" && DrivesLayout.For(5, true).Mode == "list", 0);
                IReadOnlyList<DriveCard> cards = DriveCard.Build(
                    [new("a", "Good SSD", "nvme", DriveState.Good, 90, null, null, new Dictionary<string, long>(), "smart", Disk: 0),
                     new("b", "Old HDD", "hdd", DriveState.Caution, 46, null, null, new Dictionary<string, long>(), "smart", LifeEstimated: true, Disk: 1)],
                    [new DriveVolume('C', "", 0, 1000, 600), new DriveVolume('D', "", 0, 1000, 400), new DriveVolume('E', "", 1, 2000, 1500),
                     new DriveVolume('G', "", 2, 500, 250)],
                    n => $"Disk {n}");
                Check("drives view: the failing drive first, volumes added up by drive, a drive only a volume tells of still shown",
                    () => cards.Count == 3 && cards[0].Name == "Old HDD" && cards[1] is { Name: "Good SSD", Letters: "C: D:", UsedBytes: 1000, TotalBytes: 2000 } &&
                        cards[2].Name == "Disk 2", 0);
                IReadOnlyList<DriveCard> twelve = DriveSamples.Make(12);
                DrivesLayout list = DrivesLayout.For(12, false);
                Check("drives view: twelve drives in pages of seven, the second page the other five",
                    () => DrivesLayout.Page(twelve, list, DateTime.UnixEpoch).Count == 7 &&
                        DrivesLayout.Page(twelve, list, DateTime.UnixEpoch.AddSeconds(DrivesLayout.PageSeconds)).Count == 5, 0);
                var withDrives = new Settings { Views = ["clock", "drives"] };
                Check("drives view: takes its turn once there are drives, skipped before",
                    () => DisplayService.ReadyViews(withDrives, ScreenData.Empty with { Drives = cards }).Contains(ScreenView.Drives) &&
                        !DisplayService.ReadyViews(withDrives, ScreenData.Empty).Contains(ScreenView.Drives), 0);
                Check("drives: read on their own only while something uses them",
                    () => !DisplayService.DrivesWanted(new Settings { DriveWarning = false, Views = ["clock", "system"] }) &&
                        DisplayService.DrivesWanted(new Settings { DriveWarning = true, Views = ["clock"] }) &&
                        DisplayService.DrivesWanted(new Settings { DriveWarning = false, Views = ["drives"] }) &&
                        DisplayService.DrivesWanted(new Settings { DriveWarning = false, Views = ["system"], SystemDesign = "custom", CustomTiles = ["cpu-temp", "drive-health"] }) &&
                        !DisplayService.DrivesWanted(new Settings { DriveWarning = false, Views = ["clock"], SystemDesign = "custom", CustomTiles = ["drive-health"] }), 0);
                var scheduled = new DriveHealth(() => [], keep: false);
                scheduled.SetScheduled(true);
                bool on = scheduled.Scheduled;
                scheduled.SetScheduled(false);
                Check("drives: the readings stop when nothing uses them", () => on && !scheduled.Scheduled, 0);
                // A worn hard disk: told once, not again when a Windows-only reading comes between; then told again only
                // when its health drops five points more.
                var worn = new DriveHealth(() => [], keep: false);
                var heard = new List<DriveWarning>();
                worn.Worse += heard.Add;
                DriveHealthInfo WornHdd(DriveState state, int? health, string source) =>
                    new("S1", "Old HDD", "hdd", state, health, null, null, new Dictionary<string, long>(), source, LifeEstimated: true);
                DateTime week = new(2026, 12, 3);
                worn.Update([WornHdd(DriveState.Caution, 46, "smart")], week);
                worn.Update([WornHdd(DriveState.Good, null, "windows")], week.AddHours(1));
                worn.Update([WornHdd(DriveState.Caution, 44, "smart")], week.AddDays(2));
                int beforeDrop = heard.Count;
                worn.Update([WornHdd(DriveState.Caution, 41, "smart")], week.AddDays(7));
                Check("drives: a worn disk told once, then again only when its health drops 5 points, from when",
                    () => beforeDrop == 1 && heard.Count == 2 && heard[1] is { Reason: "drop", From: 46, Drive.Life: 41 } && heard[1].Since == week, 0);
                DateTime noon = new(2026, 12, 10, 12, 0, 0);
                Check("drives: a reading kept from before waits out its six hours; none, or an old one, is read shortly",
                    () => DriveHealth.FirstDue(noon.AddHours(-1), noon) == TimeSpan.FromHours(5) &&
                        DriveHealth.FirstDue(null, noon) == TimeSpan.FromSeconds(15) &&
                        DriveHealth.FirstDue(noon.AddHours(-7), noon) == TimeSpan.FromSeconds(15) &&
                        DriveHealth.FirstDue(noon.AddHours(1), noon) == TimeSpan.FromSeconds(15), 0);
                Check("drives: the last reading survives a restart (kept as JSON)",
                    () => System.Text.Json.JsonSerializer.Deserialize<DriveHealthData>(System.Text.Json.JsonSerializer.Serialize(
                        new DriveHealthData { ReadAt = noon, Drives = [WornHdd(DriveState.Caution, 46, "smart") with { Findings = new Dictionary<string, long> { ["05"] = 48 } }] }))
                        is { ReadAt: { } r, Drives: [{ Name: "Old HDD", State: DriveState.Caution, Life: 46, LifeEstimated: true } d] } && r == noon && d.Findings["05"] == 48, 0);
            }
            seen.Clear();
            link.Plugged = false;
            Check("pulled, unannounced: NotFound after the write fails", () => display.Status == DisplayStatus.NotFound, 3000);
            link.Plugged = true;
            display.DevicesChanged();
            Check("cable back again: connects at once", Connected, 3000);
            NoErrorSince("unannounced pull: no error on the way");

            link.Stalled = true;
            Check("link stalls: reported as an error", () => display.Status == DisplayStatus.Error, 5000);
            link.Stalled = false;
            Check("stall clears: connects again after 1 s", Connected, 4000);

            int connects = link.ConnectTimes.Count;
            display.Sleep();
            Check("PC sleeps: screen off and port let go", () => !link.ScreenOn && !link.IsOpen, 500);
            Check("asleep: status says so", () => display.Status == DisplayStatus.Asleep, 500);
            Thread.Sleep(2500);
            Check("asleep: no attempt to connect", () => link.ConnectTimes.Count == connects, 0);
            display.WakeUp();
            Check("PC wakes: connects at once", Connected, 3000);

            // Connecting fails again and again: the waits between attempts grow.
            link.RefuseConnect = true;
            link.Plugged = false;
            display.DevicesChanged();
            Check("cable pulled again", () => display.Status == DisplayStatus.NotFound, 2000);
            int before = link.ConnectTimes.Count;
            link.Plugged = true;
            display.DevicesChanged();
            Check("refused four times", () => link.ConnectTimes.Count >= before + 4, 10000);
            long[] times = [.. link.ConnectTimes.Skip(before).Take(4)];
            long[] gaps = [.. times.Zip(times.Skip(1), (a, b) => b - a)];
            int[] expected = [1000, 2000, 5000];
            bool growing = gaps.Length == 3 && gaps.Zip(expected, (gap, want) => Math.Abs(gap - want) < 400).All(ok => ok);
            allPassed &= growing;
            report.Add($"{(growing ? "PASS" : "FAIL")}  {"waits grow: about 1 s, 2 s, 5 s",-52}          gaps {string.Join(", ", gaps.Select(g => $"{g} ms"))}");

            link.RefuseConnect = false;
            display.DevicesChanged(); // a device announcement cuts the 10-second wait short
            Check("device announcement cuts the wait short", Connected, 3000);
        }
        finally
        {
            display.Dispose();
        }

        report.Add("");
        report.Add(allPassed ? "All passed." : "Some failed.");
        report.Add($"Log: {Log.Scrub(logs)}");
        File.WriteAllLines(reportPath, report);
        return allPassed ? 0 : 1;
    }
}

/// <summary>The pretend display, with the controls to put it through its paces.</summary>
internal sealed class SimulatorForm : Form
{
    private const int W = TuringProtocol.ScreenWidth;
    private const int H = TuringProtocol.ScreenHeight;

    private readonly Settings _settings;
    private readonly DisplayService _display;
    private readonly SimulatedLink _link;
    private readonly Bitmap _bitmap = new(W, H, PixelFormat.Format16bppRgb565);
    private readonly ushort[] _pixels = new ushort[W * H];
    private readonly byte[] _bytes = new byte[W * H * 2];
    private readonly PictureBox _screen = new() { Size = new Size(W, H), Margin = new Padding(0, 0, 0, 12) };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.Gainsboro };
    private readonly Label _stats = new() { AutoSize = true, ForeColor = Color.Gray };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly Icon _icon;
    private MainForm? _window;

    public SimulatorForm(Settings settings, DisplayService display, SimulatedLink link, SimulatedBusyProbe busy)
    {
        _settings = settings;
        _display = display;
        _link = link;
        using (Stream stream = typeof(SimulatorForm).Assembly.GetManifestResourceStream("app.ico")!) _icon = new Icon(stream);

        Text = "Vigil simulator";
        Icon = _icon;
        BackColor = Color.FromArgb(10, 10, 10);
        ForeColor = Color.White;
        Font = new Font("Segoe UI", 9.5f);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(16);

        _screen.Paint += PaintScreen;

        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = true, MaximumSize = new Size(W, 0), Margin = new Padding(0, 12, 0, 0) };
        buttons.Controls.AddRange([
            Toggle("Pull the cable", "Plug the cable in", on => { _link.Plugged = !on; _display.DevicesChanged(); }),
            Toggle("Stall the link", "Unstall the link", on => _link.Stalled = on),
            Toggle("Refuse to connect", "Accept connections", on => _link.RefuseConnect = on),
            Toggle("Lock the PC", "Unlock the PC", on => _display.SetLocked(on)),
            Toggle("Sleep", "Wake up", on => { if (on) Task.Run(_display.Sleep); else _display.WakeUp(); }),
            Toggle("Start a full-screen game", "Leave the game", on => _link.GameFullScreen = on),
            Toggle("Busy in the background", "Calm again", on => busy.Loads = on
                ? [new("msmpeng", "msmpeng", "MsMpEng", 0.24f), new("tiworker", "tiworker", "TiWorker", 0.12f), new("chrome", "chrome", "Google Chrome", 0.05f)]
                : []),
            Button("Settings…", (_, _) => OpenSettings())
        ]);

        var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        layout.Controls.AddRange([_screen, _status, _stats, buttons]);
        Controls.Add(layout);

        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
    }

    private Button Button(string text, EventHandler click)
    {
        var button = new Button
        {
            Text = text, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(28, 28, 30),
            ForeColor = Color.White, Margin = new Padding(0, 0, 8, 8), Padding = new Padding(6, 2, 6, 2)
        };
        button.FlatAppearance.BorderColor = Color.FromArgb(60, 60, 64);
        button.Click += click;
        return button;
    }

    /// <summary>A button that flips between two states; <paramref name="changed"/> gets the new one.</summary>
    private Button Toggle(string offText, string onText, Action<bool> changed)
    {
        bool on = false;
        Button? button = null;
        button = Button(offText, (_, _) =>
        {
            on = !on;
            button!.Text = on ? onText : offText;
            button.BackColor = on ? Color.FromArgb(90, 60, 10) : Color.FromArgb(28, 28, 30);
            changed(on);
        });
        return button;
    }

    private void OpenSettings()
    {
        if (_window is null)
        {
            _window = new MainForm(_settings, _display, _icon);
            _window.FormClosed += (_, _) => _window = null;
            _window.Show();
        }
        _window.Activate();
    }

    private new void Refresh()
    {
        _status.Text = $"{_display.Status}{(_display.Detail.Length > 0 ? $": {_display.Detail}" : "")}";
        _stats.Text = $"Backlight {_link.Brightness}%, screen {(_link.ScreenOn ? "on" : "off")} · " +
            $"{_link.Updates} updates, {_link.FullFrames} whole pictures, {_link.Bytes / 1024} KB · {_link.ConnectTimes.Count} connections";

        _link.CopyPixels(_pixels);
        Buffer.BlockCopy(_pixels, 0, _bytes, 0, _bytes.Length);
        BitmapData data = _bitmap.LockBits(new Rectangle(0, 0, W, H), ImageLockMode.WriteOnly, PixelFormat.Format16bppRgb565);
        try
        {
            for (int y = 0; y < H; y++) Marshal.Copy(_bytes, y * W * 2, data.Scan0 + y * data.Stride, W * 2);
        }
        finally
        {
            _bitmap.UnlockBits(data);
        }
        _screen.Invalidate();
    }

    /// <summary>The picture, darkened like the backlight would, or black when the panel is off.</summary>
    private void PaintScreen(object? sender, PaintEventArgs e)
    {
        if (!_link.ScreenOn || !_link.IsOpen)
        {
            e.Graphics.Clear(Color.Black);
            return;
        }
        e.Graphics.DrawImageUnscaled(_bitmap, 0, 0);
        int shade = (int)(235 * (1 - _link.Brightness / 100.0));
        if (shade > 0)
        {
            using var dark = new SolidBrush(Color.FromArgb(shade, 0, 0, 0));
            e.Graphics.FillRectangle(dark, 0, 0, W, H);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _window?.Dispose();
            _bitmap.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
