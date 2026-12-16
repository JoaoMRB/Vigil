# Developing Vigil

## Building

You need the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0). The installer also needs Inno Setup 6
(`winget install JRSoftware.InnoSetup`).

```powershell
dotnet run --project Vigil          # run the app
.\build-installer.ps1               # writes dist\Vigil-Setup-<version>.exe and dist\Vigil-Setup.exe
```

`build-installer.ps1` publishes the app self-contained to `publish\`, so the .NET runtime ships with it, and then
builds the installer from `installer/Vigil.iss`. Close a running Vigil first: Windows locks the files it uses.

## Project layout

```
Vigil/
  Display/          the screen: serial protocol, connection, a simulated link, USB device announcements
  Render/           the drawing (SkiaSharp): views, system designs, themes, the upright layouts
  Ui/               the settings window, a page shown in WebView2
  i18n/             the texts drawn on the screen, in en, pt, es, fr, de and it
  Sensors.cs        PC sensors (LibreHardwareMonitor) and the volume (NAudio)
  Media.cs          what is playing, from Windows' media controls
  GameDetector.cs   whether a game fills the screen, and which app it is
  GameApps.cs       the apps seen as games (game-apps.json), which the window lists to mark one as no game
  Updater.cs        the daily update check and the silent install
  Settings.cs       the settings file and the start-up entry
  DataFiles.cs      the other files next to it (last game, apps seen as games, temperature history, what kept the PC busy), written the safe way
  GameSummary.cs    the summary after a game: its settings, the recorder, the numbers
  TemperatureHistory.cs  daily temperatures by power over idle (and by load), and the "hotter than normal" check
  DriveHealth.cs         the drives' health (SMART or Windows' state) every six hours, and its warnings
  DriveSpace.cs          the volumes on each drive and whether a hard disk rests, asked of Windows without waking it
  CaptureWatch.cs   whether the microphone or the camera is in use (Windows' own record of it)
  BusyProbe.cs      the CPU as Windows counts it: the whole of it, and each app's share once it is busy
  BusyWatch.cs      what keeps the PC busy in the background: when it counts, and its history (busy.json)
  Simulator.cs      --simulate and --simulate-test
  Log.cs            the log in %LocalAppData%\Vigil\logs
installer/          Inno Setup script
site/               the website: static HTML and CSS (see site/README.md)
docs/brand/         the icon and the mark, as SVG
docs/images/        the README's pictures (see below)
```

## Checking a change without a screen

```powershell
Vigil.exe --png out.png --view system --design dashboard --sample   # draw one screen to a file
Vigil.exe --sensors sensors.txt                                     # list every sensor found on this PC
Vigil.exe --drives drives.txt                                       # the drives' health: SMART (as administrator) and Windows' state
Vigil.exe --window-png out.png [--tall] [--script "js"]             # capture the settings window
Vigil.exe --simulate                                                # a pretend display in a window
Vigil.exe --simulate-test report.txt                                # the link logic, PASS or FAIL per case
Vigil.exe --update-test report.txt [--update-feed release.json]     # look for an update, download and verify it
Vigil.exe --elevation-test report.txt                               # as administrator: the user's files stay the user's
Vigil.exe --memory-test report.txt [--seconds 120]                  # memory over time, as in the tray
```

**`--memory-test`** runs what the app runs in the tray (the sensors, the views, the frames) against a pretend
display, without a window, and writes the memory every few seconds: private, working set and .NET's own heap, then
the biggest modules loaded. Run a build before and after a change side by side to compare them. The window's
browser runs in processes of its own and is not counted; it ends when the window closes.

**`--elevation-test`** must run with administrator rights. It checks that, in administrator mode, the settings,
the log and the update's download are written with the user's ordinary rights (`AsUser.cs`): it links a folder in
the temp folder to one only administrators can write to, and checks that writing, replacing and reading through the
link are refused, and that the same write without `AsUser` would have gone through. It also registers a task named
`Vigil-selftest` the way the start-up task is registered, without a file, and removes it. It leaves nothing behind.

**`--png`** takes `--view` (clock, system, weather, world, music, drives, summary or busy; drives with `--sample` takes `--drive-count N`, busy
always uses made-up apps and takes `--busy-apps N` for fewer of them), `--design`, `--theme`, `--orientation`
(landscape, landscape-flipped, portrait-right or portrait-left), `--tiles` for the Custom design's cards
(`cpu-temp,gpu-fan,...`), `--items` for the readings of the summary after a game (`cpu-temp-max,power-max,...`,
always with made-up numbers), `--capture mic,muted,cam` with `--corner top-left` for the microphone and camera
warning, and `--condition` to force a weather icon. With `--sample`, it uses made-up readings
instead of this PC's, and `--sample-names "CPU,GPU"` names their CPU and GPU.

**`--game-check report.txt [--seconds 10]`** writes, once a second, which app fills the screen as a game (and whether it
is marked as no game) and the window in front, to try the detection with a game, a video or a maximized app.

**`--busy-check report.txt [--seconds 60]`** writes, every 2 seconds, how busy the CPU is, the five busiest apps, the
app in front and whether that counts as the PC kept busy in the background, then what went into the history: to tune
the limit (15% for 20 seconds) with real use.

**`--simulate`** opens a pretend display, with buttons to pull the cable, stall the link, refuse connections, lock
the PC, put it to sleep, start a full-screen game (one of 10 seconds or more gets its summary after it) and keep the PC busy
in the background.
**`--simulate-test`** runs those cases by itself in about two minutes, along with checks of the night dimming, the
game profile, the summary after a game, what keeps the PC busy, the temperature history, the music view's turn and the turned pictures. It exits with 0 when every
case passes. Neither touches the real display, the start-up entry or the settings file.

**`--update-test`** does everything an update does except run the installer. With `--update-feed`, it reads the
release from a local JSON file shaped like GitHub's, so the check can be tried before anything is published:

```json
{ "tag_name": "v9.9.9",
  "html_url": "https://github.com/JoaoMRB/Vigil/releases/tag/v9.9.9",
  "body": "### Added\n- **Something new**",
  "assets": [{ "name": "Vigil-Setup.exe", "browser_download_url": "Vigil-Setup.exe", "digest": "sha256:<hex>" }] }
```

The same `--update-feed` with **`--window-png`** shows the update banner at the top of the settings, with `body` as
its notes. They are shown as text: the page turns headings, lists, `**bold**`, `` `code` `` and links into plain
elements and never reads them as HTML.

**`--settings-file path`** makes any of these use another settings file than yours, and **`--culture en-US`**
draws in another language than Windows'.

## The README's pictures

Every screen picture in `docs/images` comes from one command. Each one uses made-up readings, a fixed time and
English, so none of them show anything of the PC they were made on:

```powershell
Vigil.exe --window-png shot.png --settings-file sample.json --culture en-US
Vigil.exe --readme-images docs\images --window shot.png [--photo desk.png]
```

`--window` turns the settings window's capture into `app-window.webp`. `--photo` turns a photo into `hero.webp`,
1600 px wide. The photo at the top of the README is a real desk with a picture drawn by `--png --sample` put onto the
screen. Whatever photo goes there, check it first for hardware names, readings or anything else personal.

## Releasing a version

1. Raise `<Version>` in `Vigil/Vigil.csproj`. The installer and the update check both read it.
2. Move the *Unreleased* entries in `CHANGELOG.md` under the new version.
3. Run `.\build-installer.ps1`.
4. Create a GitHub release tagged `v<version>` (for example `v0.2.0`) that is **not** marked as a pre-release, and
   attach `dist\Vigil-Setup.exe` under that exact name.

The README's download link and the app's update check both look for the latest release, and GitHub skips
pre-releases when it picks that one. The update check only offers a release whose `Vigil-Setup.exe` has a SHA-256
listed by GitHub, and GitHub lists one for every uploaded file.

## Translations

Two sets of texts, both in English, Portuguese, Spanish, French, German and Italian, picked by Windows' language:

- **The screen:** `Vigil/i18n/*.json`, built into the app (`ScreenText`).
- **The settings window, the tray menu and the message boxes:** `Vigil/Ui/i18n/*.json`, one flat list of keys per
  language, next to the app. The window reads its language's file when it opens (`UiText.ForWindow`, sent to the page
  with `init`) and lets go of it when it closes; the tray keeps only the keys under `tray.` and `app.`. In the page,
  `data-i18n="key"` sets an element's text, `data-i18n-attr="aria-label=key;..."` its attributes, and `t('key', {name})`
  fills `{name}` in a text. A key missing from a language falls back to English.

To add or change a text, change `en.json` and every other language, then run:

```powershell
node tools/check-i18n.mjs
```

It fails when a language lacks a key or has one English doesn't, when a `{placeholder}` differs from English, when
the code asks for a key `en.json` doesn't have, or when a key is no longer used. Keep the labels of the three-way
buttons (when the PC is locked, during a full-screen game) under about 14 characters, or they wrap.

## Conventions

- Text files use LF line endings, except where `.gitattributes` says otherwise.
- The app writes nothing personal to its log or its diagnostics: no city, no user name, no hardware names, no
  readings. `Log.Scrub` takes the user's name out of paths.
- In administrator mode, any file work in the user's folders (`%AppData%`, `%LocalAppData%`, the temp folder)
  goes through `AsUser.Run`, so it runs with the user's ordinary rights. Anything new that reads or writes there
  must do the same.
