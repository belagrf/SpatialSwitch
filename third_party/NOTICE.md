# Third-party components

## SoundVolumeView (NirSoft)

SpatialSwitch performs the actual spatial-format switch by invoking **SoundVolumeView.exe**
(`/SetSpatial`, `/scomma`) by Nir Sofer — https://www.nirsoft.net/utils/sound_volume_view.html

SoundVolumeView is freeware. Its license (in its `readme.txt`) allows free redistribution as long as nothing
is charged for it, it is not part of a commercial product, and all files of the package are included without
modification.

- **Releases** (installer and portable zip) bundle the official x64 package — `SoundVolumeView.exe`,
  `SoundVolumeView.chm` and `readme.txt` — exactly as downloaded from nirsoft.net. `scripts\package.ps1` takes
  the file list from NirSoft's zip and refuses to build if the package ever contains a file the release would miss.
- **This repository** does not commit the binary; `scripts\get-soundvolumeview.cmd` downloads the official
  package into `bin\`.

Version 2.48 or newer is required (the `/SetSpatial` command was updated for Windows 11 25H2 in 2.48).
NirSoft binaries are not code-signed.
