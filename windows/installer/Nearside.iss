; Nearside's installer (Inno Setup 7). windows\scripts\release.ps1 builds it, once per architecture:
;   ISCC /DVersion=0.2.0 /DArch=x64|arm64 /DSource=<the app's folder> [/DSign /Snearside=<signtool command>] Nearside.iss
; For everyone on the PC, in Program Files: Windows' camera service only loads a camera from a
; folder that only administrators can change.

#ifndef Version
  #error Pass /DVersion=<version>
#endif
#ifndef Arch
  #error Pass /DArch=x64 or /DArch=arm64
#endif
#ifndef Source
  #error Pass /DSource=<the published app folder>
#endif
#ifndef Output
  #define Output "..\build\release"
#endif

[Setup]
; Never change AppId: it's how an update finds the installed copy.
AppId={{799C5799-6D48-4290-8D27-D73DEC50C003}
AppName=Nearside
AppVersion={#Version}
AppVerName=Nearside {#Version}
AppPublisher=Nearside
AppPublisherURL=https://ramiejleh.github.io/Nearside/
AppSupportURL=https://github.com/ramiejleh/Nearside/issues
AppUpdatesURL=https://github.com/ramiejleh/Nearside/releases
VersionInfoVersion={#Version}
DefaultDirName={autopf}\Nearside
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
PrivilegesRequired=admin
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
; Not on Arm PCs: the camera service there can't load an x64 camera (they get the arm64 installer).
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#endif
; Windows 10 22H2 or later. The camera (Windows 11's virtual cameras) is left out below 22000.
MinVersion=10.0.19045
OutputDir={#Output}
OutputBaseFilename=Nearside-{#Version}-{#Arch}
SetupIconFile=..\App\Assets\Nearside.ico
UninstallDisplayIcon={app}\Nearside.exe
UninstallDisplayName=Nearside
WizardStyle=modern
Compression=lzma2/max
SolidCompression=yes
; Nearside quits before an update runs this; anything still running is closed.
CloseApplications=force
RestartApplications=no
#ifdef Sign
SignTool=nearside
SignedUninstaller=yes
#endif

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Excludes: "NearsideCamera.dll"; Flags: ignoreversion recursesubdirs createallsubdirs
; The camera service may have the old one loaded: replaced at the next restart if so.
; Windows 11 only: the DLL needs MFCreateVirtualCamera, so it can't even load on Windows 10.
Source: "{#Source}\NearsideCamera.dll"; DestDir: "{app}"; Flags: ignoreversion restartreplace uninsrestartdelete; MinVersion: 10.0.22000

[Icons]
Name: "{autoprograms}\Nearside"; Filename: "{app}\Nearside.exe"

[Registry]
; nearside://open?package=<package>: a phone app in a window (the Start-menu shortcuts, other launchers).
Root: HKLM; Subkey: "Software\Classes\nearside"; ValueType: string; ValueData: "URL:Nearside"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\nearside"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKLM; Subkey: "Software\Classes\nearside\DefaultIcon"; ValueType: string; ValueData: "{app}\Nearside.exe,0"
Root: HKLM; Subkey: "Software\Classes\nearside\shell\open\command"; ValueType: string; ValueData: """{app}\Nearside.exe"" --link ""%1"""

[UninstallDelete]
; The Start-menu shortcuts to phone apps (Settings), for whoever uninstalls.
Type: filesandordirs; Name: "{userprograms}\Nearside Phone Apps"
; The "Send to" entry Nearside makes at each start (SendToPhone).
Type: files; Name: "{usersendto}\Your phone (Nearside).lnk"

[Run]
Filename: "{sys}\regsvr32.exe"; Parameters: "/s ""{app}\NearsideCamera.dll"""; Flags: runhidden waituntilterminated; StatusMsg: "Setting up Nearside Camera..."; MinVersion: 10.0.22000
Filename: "{app}\Nearside.exe"; Description: "Open Nearside"; Flags: nowait postinstall skipifsilent runasoriginaluser
; An update (WinSparkle passes /RELAUNCH): Nearside starts again by itself.
Filename: "{app}\Nearside.exe"; Flags: nowait runasoriginaluser; Check: Relaunching

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im Nearside.exe"; Flags: runhidden waituntilterminated; RunOnceId: "StopNearside"
Filename: "{sys}\regsvr32.exe"; Parameters: "/u /s ""{app}\NearsideCamera.dll"""; Flags: runhidden waituntilterminated; RunOnceId: "RemoveCamera"; MinVersion: 10.0.22000

[Code]
function Relaunching: Boolean;
var
  I: Integer;
begin
  Result := False;
  for I := 1 to ParamCount do
    if CompareText(ParamStr(I), '/RELAUNCH') = 0 then Result := True;
end;

{ The camera service lets go of the camera DLL when stopped, so an update can replace it and
  uninstalling can delete it (the service starts again when an app next opens a camera). }
procedure ReleaseCamera;
var
  Code: Integer;
begin
  if FileExists(ExpandConstant('{app}\NearsideCamera.dll')) then
  begin
    Exec(ExpandConstant('{sys}\sc.exe'), 'stop FrameServer', '', SW_HIDE, ewWaitUntilTerminated, Code);
    Sleep(1500);
  end;
end;

{ Never older over newer: an update's version and arguments come from the feed, which isn't
  signed (only the installer is), so an old signed installer mustn't be usable to downgrade. }
function InitializeSetup: Boolean;
var
  Installed: String;
  Have, Offered: Int64;
begin
  Result := True;
  if RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{799C5799-6D48-4290-8D27-D73DEC50C003}_is1',
                         'DisplayVersion', Installed)
     and StrToVersion(Installed, Have) and StrToVersion('{#Version}', Offered)
     and (ComparePackedVersion(Have, Offered) > 0) then
  begin
    SuppressibleMsgBox('Nearside ' + Installed + ' is installed, which is newer than this one ({#Version}).', mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  { Only in Program Files, whatever /DIR= says: the camera DLL must be where only administrators can write. }
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{autopf}\Nearside')) <> 0 then
  begin
    Result := 'Nearside installs only in ' + ExpandConstant('{autopf}\Nearside') + '.';
    exit;
  end;
  ReleaseCamera;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
begin
  if Step = usUninstall then ReleaseCamera;
  { Start at sign-in (Settings) is per person: this removes it for whoever uninstalls. }
  if Step = usPostUninstall then
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Nearside');
end;
