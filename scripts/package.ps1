# Builds the release artifacts into dist\:
#   SpatialSwitch-<version>-setup.exe      per-user installer (Inno Setup 6)
#   SpatialSwitch-<version>-portable.zip   unzip and run
#   SHA256SUMS.txt
# Both bundle NirSoft SoundVolumeView as its complete, unmodified package (see third_party\NOTICE.md).
# Used locally and by .github\workflows\build.yml.
param(
    [string]$ExpectVersion,   # fail unless the built exe has this version (CI passes the tag without the "v")
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$bin = Join-Path $root 'bin'
$dist = Join-Path $root 'dist'

# The SoundVolumeView package we tested and hand on to others. NirSoft replaces the file in place, so a mismatch normally
# means a new version: check its changes, run tests\run.ps1, try it on a real output, then update version and hash here.
# (winget-pkgs records the same hash under manifests/n/NirSoft/SoundVolumeView/2.53 for comparison.)
$svvTested = '2.53'
$svvSha256 = 'EE2C45553FB9FB31B71DB88B537C18E25C1A387A4A9009D081BDB38265C68E1F'

if (-not $SkipBuild) {
    & cmd /c "`"$root\scripts\build.cmd`""
    if ($LASTEXITCODE) { throw 'build failed' }
}

$svvZip = Join-Path $bin 'soundvolumeview-x64.zip'
if (-not (Test-Path $svvZip)) {
    & cmd /c "`"$root\scripts\get-soundvolumeview.cmd`""
    if ($LASTEXITCODE) { throw 'SoundVolumeView download failed' }
}
$hash = (Get-FileHash $svvZip -Algorithm SHA256).Hash
if ($hash -ne $svvSha256) { throw "bin\soundvolumeview-x64.zip is not the tested version $svvTested (SHA-256 $hash) - see the note at the top of this script" }
# NirSoft's license: redistribute only with all files of the package, unmodified - so take the list from the zip itself
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead($svvZip)
try { $svvFiles = @($zip.Entries | Where-Object { $_.Name } | ForEach-Object { $_.FullName }) } finally { $zip.Dispose() }
$expected = @('SoundVolumeView.exe', 'SoundVolumeView.chm', 'readme.txt')
$extra = @($svvFiles | Where-Object { $expected -notcontains $_ })
if ($extra) { throw "the SoundVolumeView package now also contains: $($extra -join ', ') - add it to installer\SpatialSwitch.iss" }
# what gets packaged is exactly what the verified zip contains, whatever bin\ held before
Expand-Archive $svvZip -DestinationPath $bin -Force

$vi = (Get-Item (Join-Path $bin 'SpatialSwitch.exe')).VersionInfo
$version = '{0}.{1}.{2}' -f $vi.FileMajorPart, $vi.FileMinorPart, $vi.FileBuildPart
if ($ExpectVersion -and $ExpectVersion -ne $version) { throw "SpatialSwitch.exe is version $version but $ExpectVersion was expected - bump AssemblyVersion in src\SpatialSwitch.cs" }
$svvVersion = (Get-Item (Join-Path $bin 'SoundVolumeView.exe')).VersionInfo.FileVersion.Trim()
Write-Host "Packaging SpatialSwitch $version with SoundVolumeView $svvVersion"

New-Item -ItemType Directory -Force $dist | Out-Null
Get-ChildItem $dist -Filter 'SpatialSwitch-*' | Remove-Item -Force
if (Test-Path (Join-Path $dist 'SHA256SUMS.txt')) { Remove-Item (Join-Path $dist 'SHA256SUMS.txt') -Force }

# portable zip
$stage = Join-Path ([IO.Path]::GetTempPath()) "SpatialSwitch-$version-portable"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory $stage | Out-Null
Copy-Item (Join-Path $bin 'SpatialSwitch.exe') $stage
foreach ($f in $svvFiles) { Copy-Item (Join-Path $bin $f) $stage }
Copy-Item (Join-Path $root 'LICENSE') (Join-Path $stage 'LICENSE.txt')
Copy-Item (Join-Path $root 'third_party\NOTICE.md') (Join-Path $stage 'THIRD-PARTY-NOTICES.md')
$portable = Join-Path $dist "SpatialSwitch-$version-portable.zip"
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $portable
Remove-Item $stage -Recurse -Force

# installer
$iscc = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) {
    if (Get-Command choco -ErrorAction SilentlyContinue) {
        & choco install innosetup -y --no-progress | Out-Host
        $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
    }
    if (-not $iscc -or -not (Test-Path $iscc)) { throw 'Inno Setup 6 not found - install it (winget install JRSoftware.InnoSetup)' }
}
& $iscc /Q "/DAppVersion=$version" (Join-Path $root 'installer\SpatialSwitch.iss')
if ($LASTEXITCODE) { throw 'installer build failed' }

# checksums
$sums = Get-ChildItem $dist -Filter "SpatialSwitch-$version-*" | Sort-Object Name | ForEach-Object {
    '{0}  {1}' -f (Get-FileHash $_.FullName -Algorithm SHA256).Hash.ToLower(), $_.Name
}
Set-Content (Join-Path $dist 'SHA256SUMS.txt') $sums
Get-ChildItem $dist | ForEach-Object { '{0,-40} {1,10:N0} bytes' -f $_.Name, $_.Length }
