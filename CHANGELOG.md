# Changelog

All notable changes to Vigil are listed here. Versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- *Apps seen as games*, in the *Games* card: every app that has filled the screen as a game, by its name, with when it
  last did. A streaming app, a video player or anything else that is no game can be switched off there: it no longer
  changes the screen nor gets a summary, and Vigil keeps following a real game on the other monitor while it plays.
  Switched off in the middle of a "game", that ends at once, without a summary, and the last game's summary goes too
  when it was that app's. The summary in the window now names the app it was of. *--game-check* says which app fills
  the screen, and whether it is marked as no game.
- *What keeps the PC busy*: when apps in the background keep the CPU busy (over 15% for 20 seconds), the screen shows
  which, up to three with their share of the CPU and a bar, the whole CPU and how long it has lasted. Windows' own
  work goes by plain names (*Windows antivirus*, *Windows Update*, *Search indexing*...), a svchost by the service it
  runs, any other app by its own name, also a service Vigil can't open without administrator mode. It comes up at
  once, then takes its turn among the views while it lasts, in the system design's colours. The app in front doesn't
  count, nor apps switched off in the *Screen* tab. Never on the screen during a game or a full-screen video, nor
  while locked; what weighed then still goes into the new *What kept the PC busy* history in the *Health* tab, with
  the game's name. On by default; nothing leaves the PC. It costs one reading of the whole CPU every 2 seconds, and
  a list of the processes only while it is busy. *--busy-check* writes what it sees, to try it.

### Changed
- The summary after a game and the *Drives* view take the system design's colours, as the *System* view does: the
  title and the bars in the design's accent (your own colour when you chose one), names and numbers in solid text.
  Before, they kept the theme's own accent and the clock's gradient, gold and fading greys on Obsidian Platinum next
  to a design set to white.

### Fixed
- The lock screen is no longer taken for a game. It fills the monitor like a borderless game, and its window stays
  open, hidden, after unlocking, so a PC left locked could end with a summary of hours of a "game" nobody played.
  Locking the PC now ends a game, and a window Windows keeps hidden (cloaked) never counts as one.

## [0.5.2] - 2026-12-11

### Added
- Drive health, in the *Health* tab: every drive with its state (good, caution, bad), judged from its own SMART
  data with the same rules as LibreHardwareHub, an SSD's life left (a hard disk's health, estimated from its
  counters), how much was written to it, and the hours it has run. When a drive is not good, the findings that tell
  why: sectors reallocated, pending or lost, read errors it could not fix, an attribute past the maker's limit, an
  NVMe drive's media errors. Transfer (CRC) errors are noted apart, as they are usually the cable.
  A notification comes when a drive goes to caution or bad, and when an SSD has under 20% and then under 10% of its
  life left, each once. After that, a hard disk already in caution is told about again only when its estimated
  health drops 5 points more, with from what, to what and since when. A reading of Windows' own state (without
  administrator mode) never undoes what was told, so the same warning does not come back after one.
  The drives are read on their own only while something uses them (the Drives view, the
  Custom card, the warnings): every six hours. The last reading is kept, so after a restart it shows at once and the
  drives are read again only once it is six hours old. Otherwise only with the card's *Read now*
  button; opening the tab reads nothing. A hard disk that is resting
  is never woken up to be read: Vigil asks Windows whether it spins first, and keeps its last reading if not. The
  SMART data needs administrator mode; without it, Windows' own state of each drive is shown.
- A *Drive health* card for the Custom design: the drive doing worst, with an SSD's life left.
- A *Drives* view for the screen: every drive with how full its volumes are, its life or health, its temperature and
  its state, in the alert colour when it is not good. It lays itself out for how many drives there are: one in big
  figures, two in rows, three or four in a grid, more in a list, and pages that take turns past seven (eight
  upright). Drives that are not good always come first. The space is read every minute and the health every five
  minutes, without waking a resting hard disk.

### Changed
- The window's preview is as bright as the screen: it dims with the brightness slider while it moves, and with the
  night brightness while that is on.
- Vigil reads only what something uses. The designs that show the disk's temperature read only the system disk,
  not every drive, and never while it rests. The temperature history learns only while its warning is on, and no
  longer keeps the GPU's sensors running for itself when nothing else needs them.
- With *During a game: System* and no System view among the views, the sensors now start with the game instead of
  running all along waiting for one. They are most of the memory Vigil takes: about 44 MB down to 19 MB while the
  screen shows only the clock.
- Closing the settings window gives its memory back to Windows a few seconds later, instead of keeping it reserved
  for the next time it opens.
- "Hotter than normal" no longer mistakes a warm room for dust. It now compares how many degrees a part rises over
  its own idle that day for each watt it draws over idle power: its thermal resistance. A summer afternoon lifts idle
  and load alike, and a heavier game draws more watts, and both cancel out. The warning gives the degrees per watt
  before and now, and how much faster the fan turns at the same power. Where the power can't be read (the CPU
  without administrator mode), it compares at the same load, as before. The history starts over once, since it is
  kept in a new shape.

### Fixed
- The history said "1 days" on its first day.
- On a monitor without a taskbar, an app maximized there covers the whole monitor, and Vigil took it for a game: the
  screen switched to the game view and back each time such a window came to the front, and a long stretch of work
  could even end with a "game" summary. A maximized window with its title bar no longer counts; borderless games,
  exclusive full-screen games and full-screen videos still do.
- With two monitors, using the other one during a game (a chat, a browser) no longer ends the game after five
  seconds: it goes on while the game's window is open, not minimized and filling its monitor, so the summary covers
  the whole game instead of its last piece. *--game-check* now describes the window in front.

## [0.5.1] - 2026-12-09

### Fixed
- The microphone warning did not show on recent Windows 11 builds, which no longer keep the record of which app uses
  the microphone where an app can read it. Vigil now asks Windows' audio service whether any app is recording from
  a microphone, which works on every version. The camera has no such way. Which build changed it is not known, so
  Vigil finds out on each PC: once an app has recorded for ten seconds without the record showing it, the camera's
  switch is left out, with a note that says why, and the finding is kept for next time. Should the record show an
  app again, the switch comes back.

## [0.5.0] - 2026-12-09

### Added
- A summary after a game. Once a game of 10 minutes or more is over, the screen shows for 20 seconds how long it
  lasted, up to four readings you pick (the highest or average CPU and GPU temperatures and loads, the highest
  power, memory or video memory, the time a temperature spent past its limit) and when it ran. A temperature that
  reached its limit takes the alert colour. In a new *Games* card of the settings window, with a preview, you can
  switch it off, pick the readings, and choose how long it stays (10 to 60 seconds) and the shortest game it follows
  (5 to 30 minutes). It works whatever the screen shows during the game: the sensors it needs are read only while a
  game runs, when no view shows them otherwise. A full-screen video counts as a game, as it already did for the game
  view.
- The last game's summary in the settings window. The *Games* card shows the last game summed up, with when it
  ended, in place of the made-up numbers, and *Show on the screen* puts it on the screen again for its seconds. It is
  kept in `%AppData%Vigillast-game.json`, so it survives a restart.
- A warning on the screen while the microphone or the camera is in use: a small *MIC* or *CAM* pill in the alert
  colour, in the corner you choose. A microphone muted in Windows shows struck through, in a quiet colour. It reads
  what Windows itself records for its privacy indicator, every two seconds, and can be switched off for each.
- A temperature history, under *Health*. Vigil learns how warm the CPU and the GPU usually run at each load, from the
  readings it takes anyway (a day keeps only sums and counts by ten load bands: about 100 KB a year, two years kept,
  in `%AppData%Vigil	emperature-history.json`). A chart shows the last twelve months at each part's usual load,
  with a tip for each month and a table. When a part runs 8 °C or more warmer than in the two months before, at the
  same load and for a week, a notification says so, at most once a week; a room warmed by the summer does not get
  there. *I cleaned the PC* marks the day and compares from then on with the PC after the cleaning; *Delete the
  history*, with its size, asks once more and deletes it.
- A guide on the first run, in three steps: plug the screen in, choose the views, pick a theme. The first step
  follows the screen's status as it changes, and says what to try when it is not found (a cable that carries data,
  another port) or held by another program. While the screen cannot be reached, a *Help* button by the status opens
  it again. The window opens by itself on the first run, however Vigil was started.
- Concrete, a theme in one flat concrete grey with graphite text: no glass and no glow, and the only colour is the
  deep red of a reading in alert.
- Monolith, a system design with one huge number at a time: the CPU, the GPU, memory and the download take turns
  every ten seconds, with a hairline for the load and one quiet line under it. A reading past its limit stays on
  the screen until it is back under.

### Changed
- The settings window has four tabs: *Screen* (the views, games, the microphone and camera warning, weather and
  world clocks), *Look* (theme, font, the system design), *Health* (alerts and the temperature history) and *System*.
  The preview and the quick controls stay on the left, whatever the tab.
- The settings window shows a view's own settings only while that view is on: System screen and Alerts with the
  System view (or when a game brings it up), Weather and World clocks with theirs. With only the clock on, the window
  is down to Views, Games, Appearance and System. The approximate CPU temperature and Diagnostics are under
  *Advanced*, at the end, closed until opened. The README's pictures are drawn again in Dark Glass, the default
  theme, with one of the summary after a game.
- The screen updates more smoothly: only the rows that changed are sent, each band as wide as its own changes.
  Before, a number at the top and another at the bottom sent everything in between every second, and the panel
  could be seen redrawing it from top to bottom.

## [0.4.0] - 2026-11-20

### Changed
- Vigil takes about 25 times less CPU to read the sensors. An NVIDIA card is read straight through the driver's NVML
  for just what the screen shows: the library read much more on every update (PCIe traffic, every Direct3D
  engine...), about 30 ms of CPU every two seconds on an RTX 3070 Ti. Only the sensors the chosen design shows are
  read (the drives' and the motherboard's only when a design shows them), the drives every 30 seconds instead of
  every two, and nothing at all while nothing shows them: no screen plugged in (or one turned off, or locked down to
  the time) and the window closed. They go on the moment the screen or the window is back.
- In administrator mode, installed for all users, opening Vigil yourself no longer brings up a Windows prompt: it
  starts through the same task as at sign-in, and opens its window (or has the copy already in the tray open it).
  The task is now kept while administrator mode is on, whether Vigil starts with Windows or not.
- Dark Glass is the default theme and comes first in the list, in Vigil's own graphite and silver: its accent is
  silver instead of AuraTime's gold. The themes that came from AuraTime are still there. A theme you chose before
  stays as it is.

### Added
- Alerts with a limit for each part, set once for every design: the CPU (90° to start with), the GPU (83°) and the
  drive (65°), where there was one temperature for all three per design. Memory, video memory and the system drive
  can count as nearly full too (90%, 95%, 90%). A card in alert gets its border in the alert colour in Custom and
  Dashboard, which can be switched off. A reading only leaves the alert a little under its limit, so one that hovers
  around it no longer flicks the colour every second. A limit set per design before is let go.
- Five more readings for the Custom design's cards: the busiest core (one core can be flat out while the average
  looks calm), the hottest core, the total power of the CPU and the GPU, the free space on the system drive, and how
  long the PC has been on. None of them costs the PC anything more to read.
- Geist Mono, a fifth clock font. Every digit is as wide as the others, so the time and the readings don't shift
  sideways as they change. A "°" sits next to its number, not a digit's width away.

### Fixed
- A crash or a power cut while Vigil saved its settings could leave the file cut off, and Vigil would then start
  over from the defaults. The settings are now written to a file of their own first and only then put in place, so
  the old ones stay whole until the new ones are complete.
- In administrator mode, installed for all users, the settings window stayed black and Edge said it couldn't read
  and write to its data directory. Its browser runs with your ordinary rights even then, so it couldn't use the
  cache in the install folder; the cache is now in your own folder (`%LocalAppData%\Vigil\WebView2`), as in every
  other case.

## [0.3.0] - 2026-11-17

### Changed
- Vigil uses about 5 MB less memory in the tray: it clears its short-lived garbage every 30 seconds instead of
  letting about 11 MB pile up first, and reuses the buffer it sends each part of a picture to the screen in.

### Added
- The settings window, the tray menu and its notifications in Portuguese, Spanish, French, German and Italian, as
  well as English, following Windows' language like the screen. The texts are read when the window opens and let go
  when it closes, so they take no memory while Vigil sits in the tray.
- `--memory-test`, for developers: the memory the app takes over time, as it runs in the tray.
- `tools/check-i18n.mjs`, for developers: checks that every language has every text, with the same placeholders.

## [0.2.0] - 2026-11-17

### Added
- A banner at the top of the settings window when a newer version is available: what changed in it (the release's
  own notes, shown as plain text), a link to the release on GitHub, and an *Update* button that does what the tray's
  does. *Later* hides it until the window is opened again.

## [0.1.0] - 2026-11-17

### Changed
- The Windows app of [AuraTime](https://github.com/JoaoMRB/AuraTime) is now **Vigil**, with a repository of its own.
- Vigil installs as a separate app: the AuraTime app can be uninstalled afterwards.
- "Start with Windows" is now listed under Startup apps in Task Manager in administrator mode too, and can be
  switched on and off there. The app shows it as off when Windows has it switched off.
- The tray icon's menu is dark, in the colours of the settings window, instead of the system's.
- The installer asks whether to install for you only or for all users. Administrator mode starts without a Windows
  prompt only when Vigil is installed for all users, under Program Files. Installed for you only, Windows asks each
  time Vigil starts: any program could change those files, so a copy started with administrator rights without a
  prompt could have been replaced. A start-up task left by an earlier version for such a copy is removed and no
  longer used. Running the installer again for all users removes the copy installed for you only.
- An update checks the downloaded installer once more just before it runs, and keeps it locked until then, so it
  can't be swapped after the check.
- In administrator mode, Vigil writes its settings, its log and the update's download with your ordinary rights.
  A program that swapped one of those folders for a link to a folder of Windows can no longer get Vigil to change
  Windows' files. The settings window's browser keeps its cache in the install folder, and the start-up task is
  registered without a temporary file. *Get PawnIO* opens the browser as you, not as administrator.

### Added
- Quick controls under the preview: keep one view on the screen instead of the views taking turns (with the next
  view and when it comes), the brightness (moved there from Appearance, with a note while the night's is lower), and
  a switch to turn the screen off for now. None of these is saved: Vigil starts with the views taking turns and the
  screen on.
- The first time it runs, Vigil copies the settings from `%AppData%\AuraTime`, so you don't have to set it up again.
- Vigil has its own icon: a screen with a lined eye in it. The Dashboard design shows it in place of AuraTime's clock,
  and the settings window next to the name.
- The screen follows the PC: it dims to just the time while the PC is locked (or turns off, or keeps going, as set
  under System), turns off before the PC sleeps, and comes back by itself on wake-up, without waiting for an error.
- A guide to the CPU temperature in the settings window. It shows when a view needs the temperature and doesn't get
  it, says what is missing (the mode, administrator rights or the PawnIO driver), and has a button for each step and
  a tick as each one is done. *Check again* finds a newly installed driver without restarting. The Custom design's
  cards say what is missing too.
- *Approximate CPU temperature* under System, off by default: without the driver, the motherboard's ACPI thermal
  zone stands in, marked `~`. A zone that stays put for five minutes while the CPU load swings is dropped.
- *How the screen stands* under Appearance: landscape, upside down, or upright turned either way. Upright, the
  clock stacks the hours over the minutes, and the weather, world clocks and now playing views have layouts of their
  own. The preview in the window stands the same way. So do the seven system designs: the CPU over the GPU, the
  meters and charts as wide as the screen, and the Custom design's cards two across.
- Updates: once a day Vigil asks GitHub for the latest release. A newer one shows in the tray, with a notification.
  Choosing it downloads the installer, checks it against the SHA-256 GitHub lists, and installs it silently, and then
  Vigil starts again. You can switch the check off with *Check for updates* under System.
- A *Custom* system design: six cards, and you pick what each one shows. Besides the readings the other designs
  use, it can show the CPU and GPU clocks, their power, and their fans (the CPU fan in administrator mode).
- A *Now playing* view: the cover, title, artist, album and progress of what plays, from Windows' media controls
  (Spotify, browsers, the Media Player and others). It takes its turn only while something plays. Titles in other
  scripts, such as Japanese or Cyrillic, are drawn with a Windows font that has them.
- Vigil now needs Windows 10 version 2004 or later, for the media API.
- *During a full-screen game* under Views: after 5 seconds of a game or video filling the PC's screen, the display
  shows the system view (or the clock), and goes back to your views 5 seconds after you leave it.
- *Dim at night* under Appearance: the backlight goes down between two times, such as 22:00 to 07:00. While the PC is
  locked, the lower of the two brightness levels applies.
- The display is found the moment its cable goes in, and a pulled cable is noticed at once instead of after a
  failed write, and shown as not found rather than as an error, even in the moment Windows still lists its port.
  While the PC sleeps the status reads "Paused while the PC sleeps". When connecting keeps failing, Vigil tries again after 1, 2, 5, 10 and then every 30 seconds, rather
  than every 5. Every 5 minutes the whole picture is sent again, so a byte lost on the way cannot leave a damaged
  band on the screen for good.
- *Diagnostics → Copy* in the System settings: a report for bug reports, with the versions, the display's state, the
  settings and the end of the log. No city, user name, hardware names or readings.
- `--simulate` and `--simulate-test`: a pretend display, to try the cable, a stalled link, locking and sleeping
  without the hardware, by hand or as an automatic check.
- A log of what the app did and the errors it met, in `%LocalAppData%\Vigil\logs`. It stays on the PC, holds no
  personal data, and keeps itself small.
- A website for the app in English, Portuguese, Spanish and French, in `site/`.

### Fixed
- Vigil no longer logs an error each time it quits.

## AuraTime app 0.1.0

The last version under the AuraTime name. It added:
- the clock, system, weather and world clock views, which can take turns on the screen
- six system designs, each with colours you can change
- CPU temperature in administrator mode, with the PawnIO driver
- the settings window, shown in WebView2
- the installer
