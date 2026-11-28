A redesigned window, a tray menu that does more, and real downloads: an installer and a portable zip, both with SoundVolumeView included.

## Install
- **`SpatialSwitch-1.3.0-setup.exe`**: installs for your Windows account only (no administrator rights), adds a Start menu entry and an uninstaller, and updates a running copy in place.
- **`SpatialSwitch-1.3.0-portable.zip`**: unzip anywhere and run `SpatialSwitch.exe`.

Both include NirSoft SoundVolumeView 2.53, unmodified. The files are not code-signed yet: if Windows shows *"Windows protected your PC"*, choose **More info → Run anyway**. Checksums are in `SHA256SUMS.txt`.

Coming from an older version you ran from a folder? Quit it from the tray, then install. Your settings in `%APPDATA%\SpatialSwitch` are picked up, and "Start with Windows" moves to the installed copy.

## New window
- **What you hear, at a glance.** A band at the top shows the current format in large type, the device, and what happens next. Its colour is the state: blue for a spatial format, grey for stereo, amber while a game from your list holds the format, red when something needs attention.
- **Reads like the rule it follows.** *Games and programs* → *While one runs* → *Otherwise*, instead of "active format" and "restore format".
- **Changes apply immediately.** No Save button, no way to lose changes by closing the window. Changing the format that applies right now switches at once.
- **The list shows which games are running**, and an empty list explains what to add.
- **"Add running program" is usable.** It lists programs with windows (with their titles) and has a search box, instead of every background process.
- The device list refreshes each time the window opens, so headphones plugged in later show up.
- Sharp text on 125 % / 150 % displays (DPI aware), Segoe UI, resizable window; Esc closes it, Delete removes the selected programs.
- *Open log* and *Which games to add* links at the bottom.

## Tray
- Click the icon to open the window (it used to need a double-click).
- The menu shows the current format, *Switch automatically*, and *Set spatial sound now* with every installed format, one click each.
- The icon gets an amber dot while a game holds the format, and a red dot when something needs attention.
- The "keeps running in the notification area" tip appears once, not on every close.

## Other
- `--quit` asks a running instance to quit (it switches back first); the installer and uninstaller use it.
- `scripts\package.ps1` builds the installer, the zip and checksums; a GitHub Actions workflow runs it for tagged releases.
