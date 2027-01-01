# End-to-end tests: the real SpatialSwitch code against a fake SoundVolumeView with scripted outputs.
#
#   pwsh tests\run.ps1 [-Only 'text in scenario name'] [-KeepFiles]
#
# Safe to run while the real SpatialSwitch (or a game) is running: the test build (/define:TEST) has its own mutex, events
# and Run entry, never touches a real output, and runs on a separate desktop where its windows cannot be seen or take focus.
param([string]$Only, [switch]$KeepFiles)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$t = Join-Path ([IO.Path]::GetTempPath()) "SpatialSwitch-tests-$PID"
New-Item -ItemType Directory -Force $t | Out-Null
$csc = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

function Compile($out, $source, [string[]]$more) {
    $result = & $csc /nologo /warn:4 /target:winexe "/out:$t\$out" @more $source
    if ($LASTEXITCODE) { throw "compiling $out failed:`n$($result -join "`n")" }
}
Compile 'SpatialSwitchTest.exe' "$root\src\SpatialSwitch.cs" @('/define:TEST', "/win32manifest:$root\src\app.manifest", "/resource:$root\src\icon.ico,SpatialSwitch.icon.ico", '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Xml.dll')
Compile 'SoundVolumeView.exe' "$PSScriptRoot\FakeSoundVolumeView.cs"
Compile 'EndSession.exe' "$PSScriptRoot\EndSession.cs"
Set-Content "$t\game.cs" 'static class Game { static void Main() { System.Threading.Thread.Sleep(300000); } }'
Compile 'FakeGame.exe' "$t\game.cs"

Add-Type -TypeDefinition @'
using System; using System.ComponentModel; using System.Runtime.InteropServices;
public static class TestDesktop {
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct StartupInfo { public int cb; public string r, desktop, title; public int x, y, w, h, cw, ch, fill, flags; public short show, r2; public IntPtr r3, i, o, e; }
  [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public IntPtr process, thread; public int pid, tid; }
  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr d, IntPtr m, int flags, uint access, IntPtr s);
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string app, string cmd, IntPtr p, IntPtr t, bool inherit, int flags, IntPtr env, string dir, ref StartupInfo si, out ProcessInfo pi);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
  static IntPtr desktop;
  public static int Start(string command, string dir) {
    if (desktop == IntPtr.Zero) { desktop = CreateDesktop("SpatialSwitchTests", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); if (desktop == IntPtr.Zero) throw new Win32Exception(); }
    var si = new StartupInfo(); si.cb = Marshal.SizeOf(si); si.desktop = "SpatialSwitchTests"; ProcessInfo pi;
    if (!CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, dir, ref si, out pi)) throw new Win32Exception();
    CloseHandle(pi.process); CloseHandle(pi.thread); return pi.pid;
  }
}
'@

# ---- outputs: made-up endpoint IDs; the test build takes every ID for gone unless away.txt names it
$mine  = '{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}'
$new   = '{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}'
$other = '{0.0.0.00000000}.{33333333-3333-3333-3333-333333333333}'
$atmos = '{1459AC38-3875-49BF-BB59-0FE80F4D395D}'; $chip = 'Realtek(R) Audio'
function Output($id, $name, $format = $atmos, $state = 'Active', $default = 'Render') { "$id|$name|$chip|$state|$default|$format" }
$elsewhere = '{0.0.0.00000000}.{44444444-4444-4444-4444-444444444444}|Lautsprecher|Steam Streaming Speakers|Active||'
function Outputs { Set-Content "$t\devices.txt" @($args) }
function Changed { Set-Content "$t\changed.flag" '1'; [void](Until { -not (Test-Path "$t\changed.flag") }); Start-Sleep -Milliseconds 900 }   # Windows' notification
function FormatOf($id) { foreach ($l in Get-Content "$t\devices.txt") { if ($l.StartsWith($id)) { return $l.Split('|')[5] } } }
function Calls { if (Test-Path "$t\calls.txt") { Get-Content "$t\calls.txt" } }

# ---- the app
function Config($name, $itemId = '', $active = '', $restore = 'Dolby Atmos for Headphones', $extra = '') {
    if (Test-Path "$t\cfg") { Remove-Item "$t\cfg" -Recurse -Force }
    New-Item -ItemType Directory "$t\cfg" | Out-Null
    foreach ($f in 'calls.txt', 'changed.flag', 'failnext.txt', 'force.txt', 'mono.txt', 'away.txt') { if (Test-Path "$t\$f") { Remove-Item "$t\$f" } }
    $id = if ($itemId) { "<DeviceItemId>$itemId</DeviceItemId>" }
    Set-Content "$t\cfg\settings.xml" "<?xml version=`"1.0`"?><Settings><WatchedProcesses><string>FakeGame.exe</string></WatchedProcesses><DeviceId>$chip\Device\$name\Render</DeviceId>$id<ActiveFormat>$active</ActiveFormat><RestoreFormat>$restore</RestoreFormat><StartWithWindows>false</StartWithWindows><PollMs>500</PollMs><TrayHintShown>true</TrayHintShown>$extra</Settings>"
}
function Setting($name) { "$(([xml](Get-Content "$t\cfg\settings.xml" -Raw)).Settings.$name)" }
function LogLines { if (Test-Path "$t\cfg\spatialswitch.log") { Get-Content "$t\cfg\spatialswitch.log" } }
function LogCount($text) { @(LogLines | Where-Object { $_.Contains($text) }).Count }
function Logged($text) { (LogCount $text) -gt 0 }
function Until([scriptblock]$condition, $seconds = 12) {
    for ($end = (Get-Date).AddSeconds($seconds); (Get-Date) -lt $end; Start-Sleep -Milliseconds 100) { try { if (& $condition) { return $true } } catch { } }
    return $false
}
function App {
    $n = LogCount 'SoundVolumeView 2.53'
    $script:app = [TestDesktop]::Start("`"$t\SpatialSwitchTest.exe`" --tray --settings `"$t\cfg`"", $t)
    if (-not (Until { (LogCount 'SoundVolumeView 2.53') -gt $n } 30)) { throw 'the app did not start' }
    Start-Sleep -Milliseconds 900
}
function AppRuns { [bool](Get-Process -Id $script:app -ErrorAction SilentlyContinue) }
function Quit {
    (Start-Process "$t\SpatialSwitchTest.exe" -ArgumentList '--quit' -PassThru).WaitForExit(20000) | Out-Null
    if (-not (Until { -not (AppRuns) })) { throw 'the app did not quit' }
}
function Kill-App { Stop-Process -Id $script:app -Force; [void](Until { -not (AppRuns) }) }
function Game { $script:game = [TestDesktop]::Start("`"$t\FakeGame.exe`"", $t); [void](Until { Logged 'watched program detected' }); Start-Sleep -Milliseconds 700 }
function EndGame { $n = LogCount 'watched programs gone'; Stop-Process -Id $script:game -Force; [void](Until { (LogCount 'watched programs gone') -gt $n } 4); Start-Sleep -Milliseconds 900 }
function SignOut($really) { $p = [TestDesktop]::Start("`"$t\EndSession.exe`" $($script:app) $really", $t); Wait-Process -Id $p -Timeout 20 -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 700 }

# ---- scenarios
$script:passed = 0; $script:failures = @()
function Check($what, [scriptblock]$condition) {
    if (Until $condition) { $script:passed++; "  ok    $what" } else { $script:failures += "$($script:title): $what"; "  FAIL  $what" }
}
function Scenario($title, [scriptblock]$body) {
    if ($Only -and $title -notlike "*$Only*") { return }
    $script:title = $title; $before = $script:failures.Count
    $title
    try { & $body } catch { $script:failures += "${title}: $_"; "  FAIL  $_" }
    finally { Get-Process SpatialSwitchTest, FakeGame -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep -Milliseconds 200 }
    if (LogLines | Where-Object { $_ -match 'poll error|start error|ERROR:|CRASH:|failed:|notifications unavailable' }) { $script:failures += "${title}: errors in the log"; '  FAIL  errors in the log' }
    if ($script:failures.Count -gt $before) { LogLines | ForEach-Object { "        $_" }; Calls | ForEach-Object { "        > $_" } }
}

try {
    Scenario 'Game starts and closes' {
        Outputs (Output $mine 'HyperX') $elsewhere; Config 'HyperX' $mine; App
        Game; Check 'Off while it runs' { (FormatOf $mine) -eq '' }; EndGame; Check 'Atmos afterwards' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Settings from before 1.4.0 (name only)' {
        Outputs (Output $mine 'Lautsprecher') $elsewhere; Config 'Lautsprecher'; App
        Check 'endpoint ID added' { (Setting DeviceItemId) -eq $mine }; Check 'nothing switched' { -not (Calls) }; Quit
    }
    Scenario 'Output renamed while the app runs' {
        Outputs (Output $mine 'Lautsprecher') $elsewhere; Config 'Lautsprecher' $mine; App
        Outputs (Output $mine 'HyperX') $elsewhere; Changed; Check 'new name saved' { (Setting DeviceId) -eq "$chip\Device\HyperX\Render" }
        Game; Check 'Off' { (FormatOf $mine) -eq '' }; Check 'addressed by its new name' { @(Calls)[0] -like '*\HyperX\Render -> *' }; EndGame; Check 'Atmos' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Output renamed while the app was closed' {
        Outputs (Output $mine 'HyperX') $elsewhere; Config 'Lautsprecher' $mine; App
        Check 'new name saved' { (Setting DeviceId) -eq "$chip\Device\HyperX\Render" }; Game; Check 'Off' { (FormatOf $mine) -eq '' }; EndGame; Quit
    }
    Scenario 'Output renamed mid-game without a notification' {
        Outputs (Output $mine 'Lautsprecher') $elsewhere; Config 'Lautsprecher' $mine; App; Game
        Outputs (Output $mine 'HyperX' '') $elsewhere; EndGame; Check 'Atmos' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Output re-created by a driver, same name' {
        Outputs (Output $new 'HyperX') $elsewhere; Config 'HyperX' $mine; App
        Check 'new endpoint ID saved' { (Setting DeviceItemId) -eq $new }; Game; Check 'Off' { (FormatOf $new) -eq '' }; EndGame; Quit
    }
    Scenario 'Output re-created under another name, original returns later' {
        Outputs (Output $new 'Lautsprecher') $elsewhere; Config 'HyperX' $mine; App
        Check 'the only output on the adapter stands in' { (Setting DeviceSubstituteId) -eq $new }; Check 'saved choice kept' { (Setting DeviceItemId) -eq $mine -and (Setting DeviceId) -like '*\HyperX\*' }
        Game; Check 'Off on the stand-in' { (FormatOf $new) -eq '' }; EndGame; Check 'Atmos on the stand-in' { (FormatOf $new) -eq $atmos }
        Outputs (Output $new 'Lautsprecher') (Output $other 'Front' $atmos 'Active' ''); Changed; Check 'kept although a second output appeared' { (Setting DeviceSubstituteId) -eq $new }
        Outputs (Output $new 'Lautsprecher') (Output $mine 'HyperX'); Changed; Check 'original wins again' { (Setting DeviceSubstituteId) -eq '' -and (Setting DeviceItemId) -eq $mine }; Quit
    }
    Scenario 'Saved output gone, several candidates: no guess' {
        Outputs (Output $new 'A') (Output $other 'B' $atmos 'Active' ''); Config 'HyperX' $mine
        $script:app = [TestDesktop]::Start("`"$t\SpatialSwitchTest.exe`" --tray --settings `"$t\cfg`"", $t); Check 'says why' { Logged 'has several outputs' }
        Start-Sleep 2; Check 'nothing switched, choice kept' { -not (Calls) -and (Setting DeviceItemId) -eq $mine -and (Setting DeviceSubstituteId) -eq '' }; Quit
    }
    Scenario 'Headphones unplugged: wait, leave the neighbour alone' {
        Outputs (Output $mine 'HyperX') (Output $other 'Speakers' $atmos 'Active' ''); Config 'HyperX' $mine; Set-Content "$t\away.txt" $mine; App
        Outputs (Output $other 'Speakers'); Changed; Game; Start-Sleep 1; Check 'neighbour untouched' { -not (Calls) -and (Setting DeviceSubstituteId) -eq '' }
        Outputs (Output $other 'Speakers') (Output $mine 'HyperX'); Changed; Check 'plugged in mid-game: Off' { (FormatOf $mine) -eq '' }; Check 'neighbour still untouched' { (FormatOf $other) -eq $atmos }
        Outputs (Output $other 'Speakers'); Changed; EndGame
        Outputs (Output $other 'Speakers') (Output $mine 'HyperX' ''); Changed; Check 'plugged in after the game: Atmos' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Output re-created mid-game' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game
        Outputs (Output $new 'HyperX'); Changed; Check 'the new one is switched Off' { (FormatOf $new) -eq '' }; EndGame; Check 'then Atmos' { (FormatOf $new) -eq $atmos }; Quit
    }
    Scenario 'Two outputs with the same adapter and name' {
        Outputs (Output $other 'Lautsprecher' $atmos 'Active' '') (Output $mine 'Lautsprecher'); Config 'Lautsprecher' $mine; App
        Game; Check 'only the saved one switched' { (FormatOf $mine) -eq '' -and (FormatOf $other) -eq $atmos }; EndGame; Quit
    }
    Scenario 'Device query fails once, just as the game starts' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Set-Content "$t\failnext.txt" 1
        Game; Check 'Off a few seconds later' { (FormatOf $mine) -eq '' }; EndGame; Check 'Atmos afterwards' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Device query fails several times, just as the game closes' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game; Set-Content "$t\failnext.txt" 2
        EndGame; Check 'Atmos a few seconds later' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Quit during a game, killed during a game' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game; Quit; Check 'quitting switches back' { (FormatOf $mine) -eq $atmos }
        App; Check 'picked up again' { (FormatOf $mine) -eq '' }; Kill-App; Stop-Process -Id $script:game -Force; Start-Sleep 1
        App; Check 'healed at the next start' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Sign-out during a game' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game; SignOut 1
        Check 'switched back' { (FormatOf $mine) -eq $atmos }; Check 'process ended' { -not (AppRuns) }; Check 'logged' { Logged 'closing (WindowsShutDown)' }
    }
    Scenario 'Shutdown cancelled by another program' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game; SignOut 0
        Check 'carries on' { (AppRuns) -and (Logged 'carrying on') }; Check 'Off again for the running game' { (FormatOf $mine) -eq '' }; EndGame; Check 'Atmos afterwards' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Windows sets another format than requested' {
        Outputs (Output $mine 'HyperX' ''); Config 'HyperX' $mine 'DTS Headphone:X' ''; App; Set-Content "$t\force.txt" $atmos
        Game; Check 'reported as a failure' { Logged "'DTS Headphone:X' did not take effect" }; Check 'Atmos keeps its name' { -not (Setting LearnedFormats) }; EndGame; Quit
    }
    Scenario 'Mono audio blocks spatial sound after a game' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game; Set-Content "$t\mono.txt" ''; EndGame
        Check 'reason given' { Logged "Windows' mono audio is on" }; Start-Sleep 2; Check 'not hammering' { @(Calls).Count -eq 2 }
        Remove-Item "$t\mono.txt"; Check 'Atmos as soon as mono is off' { (FormatOf $mine) -eq $atmos }; Quit
    }
    Scenario 'Mono setting stored but not in effect' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX' $mine; App; Game; EndGame; Check 'no complaint when Atmos works' { (FormatOf $mine) -eq $atmos -and -not (Logged 'mono') }; Quit
    }
    Scenario 'Format with an unknown GUID' {
        Outputs (Output $mine 'HyperX' ''); Config 'HyperX' $mine 'DTS Headphone:X' ''; App
        Game; Check 'accepted' { (Logged '-> DTS Headphone:X  rc=0') -and -not (Logged 'did not take effect') }; Check 'name learned' { (Get-Content "$t\cfg\settings.xml" -Raw) -match '<Name>DTS Headphone:X</Name>' }; EndGame; Quit
    }
    Scenario 'First start' {
        Outputs (Output $mine 'HyperX') $elsewhere; Config 'HyperX'; Remove-Item "$t\cfg\settings.xml"; App
        Check 'picks the Windows default output' { (Setting DeviceItemId) -eq $mine }; Check 'adopts its format' { (Setting RestoreFormat) -eq 'Dolby Atmos for Headphones' -and (Setting RestoreFormatUnset) -eq 'false' }; Check 'nothing switched' { -not (Calls) }; Quit
    }
    Scenario 'Damaged settings file' {
        Outputs (Output $mine 'HyperX'); Config 'HyperX'; Set-Content "$t\cfg\settings.xml" '<?xml version="1.0"?><Settings><Watched'
        $script:app = [TestDesktop]::Start("`"$t\SpatialSwitchTest.exe`" --tray --settings `"$t\cfg`"", $t)
        Check 'copy kept' { (Get-Content "$t\cfg\settings.xml.bad" -Raw) -like '*<Watched*' }; Check 'starts with defaults' { (Setting DeviceItemId) -eq $mine }; Quit
        (Get-Content "$t\cfg\spatialswitch.log") -replace 'settings load failed:', 'settings load failed' | Set-Content "$t\cfg\spatialswitch.log"   # expected here
    }
}
finally {
    Get-Process SpatialSwitchTest, FakeGame -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 300
    if ($KeepFiles) { "files kept in $t" } else { Remove-Item $t -Recurse -Force -ErrorAction SilentlyContinue }
}
''
"$($script:passed) checks passed, $($script:failures.Count) failed"
$script:failures | ForEach-Object { "  $_" }
exit [int]($script:failures.Count -gt 0)
