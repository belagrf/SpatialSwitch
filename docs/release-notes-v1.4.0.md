SpatialSwitch no longer loses your output device when its name changes.

## Output device
- **Renaming the output in Windows no longer breaks switching**, whether SpatialSwitch is running or not. Until now the output was remembered by its name only, so a rename ended in "Output device not found".
- **Changes are noticed while it runs**: outputs that appear, disappear or get renamed, without a restart and without extra polling.
- **A missed switch is caught up.** If the output is unplugged when a game starts or closes, the right format is applied when it returns.
- **Re-created outputs are found again**, for example after a driver update. If the name changed too, the only output left on the same adapter is used in its place; the window says so, and the original is used again if it returns.
- **No wrong guesses.** An output that is only unplugged or disabled is waited for, and with several candidates the window asks you to choose.
- Two outputs with the same adapter and name are told apart.
- A missing output is shown by its readable name.

## Also fixed
- **After a cancelled shutdown or sign-out** SpatialSwitch kept running without its tray icon and no longer switched. It now carries on, and a game that is still running gets its format back.
- **A failed device query** just as a game starts or closes no longer costs the switch; it is repeated after a few seconds.
- **If Windows ends up on another format than requested**, that is reported. Before, it counted as success and the format was remembered under the wrong name.
- Uninstalling no longer closes SpatialSwitch before you have confirmed, and a silent update (`winget upgrade`) no longer opens the window if SpatialSwitch was not running.
- Readable in Windows' contrast themes.
- Unexpected errors go to the log instead of an error box.

## Lighter
- Less than half the CPU use in the tray (about 0.1 % of one core), and the window opens about half a second faster.

Existing settings are taken over automatically: start this version once while the saved output is present and has the name SpatialSwitch knows.
