# SpatialSwitch

![SpatialSwitch main window](docs/screenshot.png)

A tiny Windows tray app that switches **Windows Spatial Sound** automatically: while any program you
select is running, your output device uses one spatial format (for example *Off* for a competitive
shooter with its own HRTF); when the last one exits, it switches back (for example *Dolby Atmos for
Headphones* or *Windows Sonic* for films and YouTube).

Works with any spatial format Windows knows — Dolby Atmos, Windows Sonic, DTS Headphone:X, DTS:X, … or
plain stereo — because it delegates the switch to NirSoft's SoundVolumeView, which accepts format names
and GUIDs alike.

## Install

With winget, which comes with Windows 11 and current Windows 10:

```
winget install belagrf.SpatialSwitch
```

Or download one of these from the [latest release](https://github.com/belagrf/SpatialSwitch/releases/latest):

- **`SpatialSwitch-<version>-setup.exe`**: installs for your Windows account only (no administrator rights),
  adds a Start menu entry and an uninstaller, and updates a running copy in place.
- **`SpatialSwitch-<version>-portable.zip`**: unzip anywhere and run `SpatialSwitch.exe`.

Both include NirSoft's SoundVolumeView, unmodified, as its license allows. The downloads are not code-signed
yet, so the first time Windows may show *"Windows protected your PC"*: choose **More info → Run anyway**.
Each release lists SHA-256 checksums in `SHA256SUMS.txt`.

## Use

1. **Add your games.** *Add program…* picks the game's `.exe`; *Add running program…* lists what is open
   right now (start the game first). [docs/known-games.md](docs/known-games.md) lists which games belong here.
2. **Pick the two formats.** *While one runs* is usually *Off (plain stereo)* for games with their own 3D
   audio; *Otherwise* is your everyday format. Changes apply immediately; there is no Save button.
3. **Close the window.** SpatialSwitch keeps running in the notification area. Click the icon to open it;
   right-click for *Switch automatically*, *Set spatial sound now* (any installed format, one click) and *Quit*.

The band at the top of the window always shows what you hear right now: blue for a spatial format, grey for
plain stereo, amber while a program from your list is holding the format, red when something needs attention.
The tray icon gets the same amber or red dot.

## Why this exists

Windows Spatial Sound is a property of the **output device**, not of the app. There is no per-app
spatial toggle (the per-app volume mixer only offers *output device* and *input device*), so you cannot
have, say, Atmos for your browser and stereo for a game *at the same time* on one pair of headphones.
SpatialSwitch does the next best thing: it flips the device's format on the timeline, edge-triggered, so
each program gets the format you want for as long as it runs.

Typical use: a game that ships its own binaural HRTF (Valorant, CS2, Overwatch 2's in-engine Atmos …)
should not have a second spatializer layered on top — the two smear each other's cues. Add the game,
set *While one runs* to *Off*, and keep your Atmos/Sonic/DTS for everything else without ever touching
Settings again. See [docs/known-games.md](docs/known-games.md) for which games belong on the list — and
which ones are built for Windows Spatial Sound and should be left alone.

## Features

- Watch any number of programs by executable name; the list shows which of them are running right now
- Any spatial format for both states, including *Off*
- The format lists show only what is **installed on your PC**: Windows Sonic (built in) plus every spatial
  encoder that Store packages such as Dolby Access or DTS Sound Unbound register (read from their package
  manifests — the same source the Settings app uses). You can still type any name or GUID.
- Every switch is **verified by reading the device back** — SoundVolumeView reports success even for a
  format that isn't installed, so SpatialSwitch checks the result and says so instead of pretending it worked
- Keeps track of your output device: renaming it in Windows, a driver re-creating it, unplugging and replugging are all
  noticed while SpatialSwitch runs (see [below](#how-the-output-device-is-found)); a switch missed while it was away is caught up
- First start adopts whatever format your device currently uses as the *Otherwise* format
- Edge-triggered: only acts on transitions, so manual changes are respected
- Sign-out / shutdown aware: never blocks Windows from ending the session, switches back on the way out, and carries on if
  the shutdown is cancelled
- Self-healing start: if it was not running when the last watched program exited (crash, kill, power loss) and the
  device is still on the *While one runs* format, it switches back at the next start (any other format you
  picked by hand in the meantime is left alone)
- Sign-in friendly: when started less than three minutes after boot or sign-in (Fast Startup included) it waits 15 s
  and retries until the configured device is reported, so the autostart never adopts a wrong device or format while
  the audio service is still coming up
- Crash-safe settings: written atomically; an unreadable file is kept as `settings.xml.bad` instead of being overwritten
- Loud about its state: the log says which settings file was loaded and how many programs are watched; a one-line
  start breadcrumb goes to `%TEMP%\spatialswitch-start.txt` even if the log itself cannot be written
- Sharp on high-DPI displays; single instance; "Start with Windows" (hidden in the tray)
- Lightweight: single ~300 KB executable on .NET Framework 4.8 (built into Windows), about 0.1 % of one core and 20 MB of
  RAM in the tray (measured with 240 running processes), no services, no admin rights

## Requirements

- Windows 10/11 x64, or Windows 11 on ARM64, with .NET Framework 4.8 (every current Windows has it)
- Whatever spatial format you want to switch *to* must already be installed/licensed on the device
  (Dolby Atmos for Headphones requires the Dolby Access app; Windows Sonic is built in)
- [SoundVolumeView](https://www.nirsoft.net/utils/sound_volume_view.html) 2.48 or newer next to
  `SpatialSwitch.exe` — included in the installer and the zip; only needed separately when building from source

## Build

No SDK needed — the C# compiler ships with Windows:

```
scripts\build.cmd
```

produces `bin\SpatialSwitch.exe`. `scripts\get-soundvolumeview.cmd` downloads SoundVolumeView next to it
(it is not committed here; see `third_party/NOTICE.md`). Run `bin\SpatialSwitch.exe`.

`tests\run.ps1` runs the end-to-end tests: the real code against a fake SoundVolumeView with scripted outputs. They never
touch your sound and are safe to run next to the installed SpatialSwitch. `tests\installer.ps1` tests the installer for real
and is meant for CI.

`scripts\package.ps1` builds the release files into `dist\` — the installer, the portable zip and
`SHA256SUMS.txt` — and needs [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`).
It only accepts the SoundVolumeView version whose SHA-256 it knows, so a new one is never shipped untested.
GitHub Actions (`.github/workflows/build.yml`) runs the tests and the same script on every push; pushing a tag `vX.Y.Z`
publishes the release with the notes from `docs/release-notes-vX.Y.Z.md`.

The icon (`src\icon.ico`, 16–256 px) is generated by `scripts\make-icon.ps1` — no graphics tools needed to
change it.

## Configuration

Everything is set in the window. Settings are stored in `%APPDATA%\SpatialSwitch\settings.xml`, the log in
`%APPDATA%\SpatialSwitch\spatialswitch.log` (trimmed to its newer half at 1 MB; *Open log* in the window shows it).

Command line: `SpatialSwitch.exe --tray` starts hidden (this is what the autostart entry uses);
`--settings <dir>` uses a different settings/log folder (portable use, or when `%APPDATA%` is virtualised, e.g. inside
an MSIX-packaged host — the sandboxed copy of AppData is not the one a normally started instance sees). The folder
is made absolute and carried into the "Start with Windows" entry, so the autostarted instance uses it too.
`--quit` asks a running instance to quit (it switches back first); the installer uses it before replacing files.
Launching the exe while it is already running just opens the existing instance's window.

## How the switch works

`SoundVolumeView.exe /SetSpatial "<device>" "<format or GUID>"` — an empty format means *Off*.
SpatialSwitch also uses `/scomma` to enumerate render devices and read the current spatial GUID.
Known GUIDs: `{1459AC38-3875-49BF-BB59-0FE80F4D395D}` = Dolby Atmos for Headphones,
`{B53D940C-B846-4831-9F76-D102B9B725A0}` = Windows Sonic for Headphones; unknown GUIDs are passed
through verbatim, which SoundVolumeView accepts.

## How the output device is found

`settings.xml` keeps both identities of the chosen output, because neither is permanent: Windows' endpoint ID survives a
rename but not a driver re-creating the output, the name path the other way round. SpatialSwitch looks for the endpoint ID
first, then for the exact name path, and saves whichever of the two changed. If Windows says the saved output is gone and
exactly one output is left on the same adapter, that one is used in its place. The window says so, your choice is kept, and the
original is used again when it returns. An output that is only unplugged or disabled is waited for, and SpatialSwitch
never picks between several candidates: the window then asks you to choose. Changes arrive as Windows device notifications, not by polling.

## If a spatial format does not turn on

SpatialSwitch shows a red band and writes the reason to the log. Common causes:

- **Mono audio** (Windows Settings > Accessibility > Audio) is on. Windows then refuses every spatial format on every output.
  The stored setting is not applied at every Windows start, so this can come and go between restarts; switch it on and off
  again once to be sure. SpatialSwitch says so, and switches by itself as soon as mono is off.
- The format's app (Dolby Access, DTS Sound Unbound) is missing, or the format does not suit the output.

## Limitations

- One device at a time (pick it in the window; the default render device is preselected).
- Detection latency is up to one second; programs that initialize audio in their very first second
  may need to be watched via their launcher/stub executable instead (e.g. Valorant: watch `VALORANT.exe`
  *and* `VALORANT-Win64-Shipping.exe`).
- Windows itself decides how a plain stereo stream is treated when a spatial format is active on the
  device; SpatialSwitch cannot make two apps use different formats simultaneously.

## License

MIT — see `LICENSE`. SoundVolumeView is © NirSoft, freeware, distributed under its own terms.
