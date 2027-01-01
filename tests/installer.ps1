# Installs, updates and uninstalls dist\SpatialSwitch-*-setup.exe for real. Meant for CI: it quits a running SpatialSwitch and
# ends by removing the installed copy and its settings, so it refuses to run where SpatialSwitch is already in use.
$ErrorActionPreference = 'Stop'
$setup = (Get-ChildItem (Join-Path (Split-Path -Parent $PSScriptRoot) 'dist') -Filter 'SpatialSwitch-*-setup.exe' | Select-Object -First 1).FullName
if (-not $setup) { throw 'no installer in dist\ - run scripts\package.ps1' }
$app = Join-Path $env:LOCALAPPDATA 'Programs\SpatialSwitch'; $data = Join-Path $env:APPDATA 'SpatialSwitch'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'; $link = Join-Path $env:APPDATA 'Microsoft\Windows\Start Menu\Programs\SpatialSwitch.lnk'
if ((Get-Process SpatialSwitch -ErrorAction SilentlyContinue) -or (Test-Path $app) -or (Test-Path $data)) { throw 'SpatialSwitch is installed or has been used here - not touching it' }

function Silent($file) { $p = Start-Process $file -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES' -PassThru; if (-not $p.WaitForExit(120000)) { throw "$file did not finish" }; if ($p.ExitCode) { throw "$file failed with $($p.ExitCode)" } }
function App { Get-CimInstance Win32_Process -Filter "Name='SpatialSwitch.exe'" }
function Check($what, [scriptblock]$condition) {
    for ($end = (Get-Date).AddSeconds(20); (Get-Date) -lt $end; Start-Sleep -Milliseconds 250) { if (& $condition) { "ok    $what"; return } }
    if (Test-Path "$data\spatialswitch.log") { Get-Content "$data\spatialswitch.log" }
    throw "FAILED: $what"
}

Silent $setup
Check 'installed with SoundVolumeView, license and notices' { -not (@('SpatialSwitch.exe', 'SoundVolumeView.exe', 'SoundVolumeView.chm', 'readme.txt', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.md') | Where-Object { -not (Test-Path "$app\$_") }) }
Check 'started, with the window' { (App) -and (App).CommandLine -notlike '*--tray*' }
Check 'Start menu entry and autostart' { (Test-Path $link) -and (Get-ItemProperty $run).SpatialSwitch -like "*$app*--tray*" }
Start-Sleep 5; $first = (App).ProcessId

Silent $setup
Check 'update while running: restarted in the tray' { (App) -and (App).ProcessId -ne $first -and (App).CommandLine -like '*--tray*' }
Start-Sleep 5; Start-Process "$app\SpatialSwitch.exe" -ArgumentList '--quit'
Check '--quit ends it' { -not (App) }
Check 'log shows clean starts and stops, no errors' { $l = Get-Content "$data\spatialswitch.log"; @($l -match '  start v').Count -eq 2 -and @($l -match '  stop$').Count -eq 2 -and -not ($l -match 'poll error|start error|ERROR:|CRASH:|failed:') }

Silent $setup
Start-Sleep 5; Check 'silent update while not running opens nothing' { -not (App) }

Start-Process "$app\SpatialSwitch.exe" -ArgumentList '--tray'; Check 'started again' { App }; Start-Sleep 5
Silent "$app\unins000.exe"
Check 'uninstalled: app, files, Start menu entry and autostart gone' { -not (App) -and -not (Test-Path $app) -and -not (Test-Path $link) -and -not (Get-ItemProperty $run).SpatialSwitch }
Check 'settings folder kept by a silent uninstall' { Test-Path "$data\spatialswitch.log" }   # no settings.xml where there is no sound output
Remove-Item $data -Recurse -Force
