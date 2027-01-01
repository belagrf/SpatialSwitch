; SpatialSwitch installer (Inno Setup 6). Built by scripts\package.ps1, which passes /DAppVersion=x.y.z.
;
; Per-user install into %LOCALAPPDATA%\Programs\SpatialSwitch: no administrator rights, no UAC prompt.
; SoundVolumeView is bundled as NirSoft's complete, unmodified package (see third_party\NOTICE.md).
; A running SpatialSwitch is asked to quit (--quit, it restores the spatial format) before files are replaced, and is
; started again afterwards. "Start with Windows" stays SpatialSwitch's own setting; uninstall removes its Run entry.

#define AppName "SpatialSwitch"
#define AppExe "SpatialSwitch.exe"
#define Bin AddBackslash(SourcePath) + "..\bin"
#ifndef AppVersion
  #define AppVersion GetVersionNumbersString(Bin + "\" + AppExe)
#endif

[Setup]
AppId={{6F941681-B5AB-408E-ACF5-1CEA29D0DAA4}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=belagrf
AppPublisherURL=https://github.com/belagrf/SpatialSwitch
AppSupportURL=https://github.com/belagrf/SpatialSwitch/issues
AppUpdatesURL=https://github.com/belagrf/SpatialSwitch/releases
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\{#AppName}
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
DisableProgramGroupPage=yes
DisableDirPage=auto
DisableReadyPage=yes
CloseApplications=no
OutputDir={#SourcePath}..\dist
OutputBaseFilename=SpatialSwitch-{#AppVersion}-setup
SetupIconFile={#SourcePath}..\src\icon.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
ShowLanguageDialog=no
LanguageDetectionMethod=uilanguage

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "de"; MessagesFile: "compiler:Languages\German.isl"

[CustomMessages]
en.StartApp=Start SpatialSwitch
de.StartApp=SpatialSwitch starten
en.DeleteSettings=Also delete your SpatialSwitch settings and log?
de.DeleteSettings=Auch die Einstellungen und das Protokoll von SpatialSwitch löschen?

[Files]
Source: "{#Bin}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Bin}\SoundVolumeView.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Bin}\SoundVolumeView.chm"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Bin}\readme.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#SourcePath}..\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion
Source: "{#SourcePath}..\third_party\NOTICE.md"; DestDir: "{app}"; DestName: "THIRD-PARTY-NOTICES.md"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"

[Run]
; first install: open the window so the program list can be filled in. Not for a silent update (winget upgrade) of a copy that
; was not running: nobody asked for a window then
Filename: "{app}\{#AppExe}"; Description: "{cm:StartApp}"; Flags: nowait postinstall; Check: OfferStart
; update of a running copy: bring it back the way it was, in the tray
Filename: "{app}\{#AppExe}"; Parameters: "--tray"; Flags: nowait; Check: WasRunning

[UninstallDelete]
; log written next to the exe when the settings folder was not writable
Type: files; Name: "{app}\spatialswitch.log"

[Code]
var
  AppWasRunning, WasInstalled: Boolean;

function WasRunning: Boolean;
begin
  Result := AppWasRunning;
end;

function OfferStart: Boolean;
begin
  Result := not AppWasRunning and not (WizardSilent and WasInstalled);
end;

{ Asks a running SpatialSwitch (any copy - only named kernel objects are used) to quit and waits until it has. }
procedure QuitRunning(const Exe: String);
var
  Code: Integer;
begin
  if FileExists(Exe) then
    Exec(Exe, '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  WasInstalled := RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F941681-B5AB-408E-ACF5-1CEA29D0DAA4}_is1');
  AppWasRunning := CheckForMutexes('SpatialSwitch_SingleInstance');
  if AppWasRunning then
  begin
    ExtractTemporaryFile('{#AppExe}');
    QuitRunning(ExpandConstant('{tmp}\{#AppExe}'));
  end;
  Result := '';
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, Cmd, Data: String;
begin
  { not in InitializeUninstall: that runs before "are you sure?", and answering No must leave the app running }
  if CurUninstallStep = usUninstall then QuitRunning(ExpandConstant('{app}\{#AppExe}'));
  if CurUninstallStep <> usPostUninstall then Exit;
  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  { the app writes its own Run entry; remove it only if it points at this installation }
  if RegQueryStringValue(HKCU, RunKey, '{#AppName}', Cmd) and (Pos(Lowercase(ExpandConstant('{app}')), Lowercase(Cmd)) > 0) then
    RegDeleteValue(HKCU, RunKey, '{#AppName}');
  Data := ExpandConstant('{userappdata}\{#AppName}');
  if (not UninstallSilent) and DirExists(Data) then
    if MsgBox(CustomMessage('DeleteSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(Data, True, True, True);
end;
