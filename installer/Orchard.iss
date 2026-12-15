; Orchard-Setup.exe: the per-user installer people download from the site and the releases page.
; Built by tools/release.ps1 (Inno Setup 6.7), which passes the version and the staged release folders:
;   ISCC.exe /DAppVersion=0.3.9 /DStageX64=artifacts\stage\win-x64 [/DStageArm64=artifacts\stage\win-arm64] /O<out> installer\Orchard.iss
; It installs exactly what install.ps1 and the in-app updater install (src/Orchard.Core/Updates/UpdatePackage.cs):
; Orchard.exe, uninstall.ps1 and the globe key driver's files in drivers\keyboard, into %LOCALAPPDATA%\Programs\Orchard.
; No administrator rights. One installer for both CPUs: Arm PCs get the Arm64 build, every other PC the x64 build.
; Command line: /VERYSILENT for a quiet install, /LAUNCH=0 to not start Orchard afterwards (used by tools/test-installer.ps1).

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z (tools/release.ps1 does).
#endif
#ifndef StageX64
  #error Pass /DStageX64=<folder of the staged win-x64 release> (tools/release.ps1 does).
#endif
; Numeric file version, x.y.z.0 (tools/release.ps1 passes it without a -preview suffix).
#ifndef FileVersion
  #define FileVersion AppVersion + ".0"
#endif

[Setup]
; Never change the AppId: installed copies would get a second entry in Settings, Apps. The updater keeps this entry's
; version current (UpdatePackage.UninstallKey).
AppId={{30894144-5E9D-4BB0-9970-656284A9BB99}
AppName=Orchard
AppVersion={#AppVersion}
AppVerName=Orchard {#AppVersion}
; Publisher and copyright: the same as Company and Copyright in Directory.Build.props and UpdatePackage.Publisher, so
; Setup, Orchard.exe and Settings, Apps all name the same publisher (tests/Orchard.Core.Tests/UpdateTests.cs checks).
AppPublisher=A Major
AppPublisherURL=https://orchard.jiaweing.com
AppSupportURL=https://github.com/jiaweing/orchard/issues
AppUpdatesURL=https://github.com/jiaweing/orchard/releases
AppCopyright=Copyright (c) 2026 Jia Wei Ng. MIT License.
; Properties > Details: the same versions as Orchard.exe (file 0.5.6.0, product 0.5.6).
VersionInfoVersion={#FileVersion}
VersionInfoTextVersion={#FileVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription=Orchard Setup
VersionInfoProductName=Orchard
VersionInfoCompany=A Major
VersionInfoCopyright=Copyright (c) 2026 Jia Wei Ng. MIT License.
; Per user, the same folder install.ps1 used, so the updater and existing installs keep working.
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Orchard
UsePreviousAppDir=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
; Three screens: Welcome (sidebar art, one Install button), Installing, Finish (sidebar art).
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible or arm64
ArchitecturesInstallIn64BitMode=x64compatible or arm64
; Black and white, follows the Windows light or dark setting.
WizardStyle=modern dynamic
WizardSizePercent=100
WizardSmallImageFile=images\small-55.png,images\small-69.png,images\small-83.png,images\small-110.png,images\small-138.png
WizardSmallImageFileDynamicDark=images\small-dark-55.png,images\small-dark-69.png,images\small-dark-83.png,images\small-dark-110.png,images\small-dark-138.png
; Art by tools/logo/make-installer-art.ts, in brand kit colours only. Sidebar on the Welcome and Finish pages, drawn
; at each size Inno asks for so it is never stretched; the small mark in the top corner keeps one keycap of clear space.
WizardImageFile=images\wizard-164.png,images\wizard-192.png,images\wizard-246.png,images\wizard-273.png,images\wizard-328.png
WizardImageFileDynamicDark=images\wizard-dark-164.png,images\wizard-dark-192.png,images\wizard-dark-246.png,images\wizard-dark-273.png,images\wizard-dark-328.png
WizardImageStretch=no
SetupIconFile=..\src\Orchard\Assets\orchard.ico
UninstallDisplayIcon={app}\Orchard.exe
UninstallDisplayName=Orchard
OutputBaseFilename=Orchard-Setup
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
; Orchard is asked to exit by the code below (it holds keys, so it must let go of them first), not by Restart Manager.
CloseApplications=no
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel1=Install Orchard
WelcomeLabel2=Orchard makes Apple keyboards, trackpads and the Magic Mouse work properly on Windows.
FinishedHeadingLabel=Orchard is installed
FinishedLabelNoIcons=Orchard is in the tray, next to the clock.
FinishedLabel=Orchard is in the tray, next to the clock.
ClickFinish=
; The Welcome page's button says Install (there is no Ready page), so its last line must not say Next.
ClickNext=Click Install to continue, or Cancel to exit Setup.

[InstallDelete]
; Driver files from an older version: the folder is replaced as a whole, as install.ps1 and the updater do.
Type: filesandordirs; Name: "{app}\drivers\keyboard"
Type: files; Name: "{app}\Orchard.exe.old"

[Files]
; The keyboard at the foot of the Installing page (progress-bar.iss). Setup reads them from itself, never installs them;
; stored uncompressed so reading one does not unpack the solid archive in front of it.
Source: "images\keys-*.png"; Flags: dontcopy nocompression
#ifdef StageArm64
Source: "{#StageArm64}\Orchard.exe"; DestDir: "{app}"; Check: IsArm64; Flags: ignoreversion
Source: "{#StageArm64}\drivers\keyboard\*"; DestDir: "{app}\drivers\keyboard"; Check: IsArm64; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#StageX64}\Orchard.exe"; DestDir: "{app}"; Check: not IsArm64; Flags: ignoreversion solidbreak
Source: "{#StageX64}\drivers\keyboard\*"; DestDir: "{app}\drivers\keyboard"; Check: not IsArm64; Flags: ignoreversion recursesubdirs createallsubdirs
#else
Source: "{#StageX64}\Orchard.exe"; DestDir: "{app}"; Check: not IsArm64; Flags: ignoreversion
Source: "{#StageX64}\drivers\keyboard\*"; DestDir: "{app}\drivers\keyboard"; Check: not IsArm64; Flags: ignoreversion recursesubdirs createallsubdirs
#endif
Source: "{#StageX64}\uninstall.ps1"; DestDir: "{app}"; Flags: ignoreversion solidbreak
Source: "{#StageX64}\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
; The same Start menu shortcut install.ps1 made, so a reinstall replaces it instead of adding a second one.
Name: "{userprograms}\Orchard"; Filename: "{app}\Orchard.exe"; WorkingDir: "{app}"; Comment: "Apple Magic Keyboard, Trackpad and Mouse support"

[Registry]
; Orchard writes its own "start at sign-in" value; remove it with the app.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "Orchard"; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Orchard.exe"; Description: "Open Orchard"; WorkingDir: "{app}"; Flags: nowait postinstall; Check: ShouldLaunch

[UninstallDelete]
; Settings and updates that were downloaded and not installed yet, as uninstall.ps1 removes them.
Type: filesandordirs; Name: "{userappdata}\Orchard"
Type: filesandordirs; Name: "{localappdata}\Orchard\updates"
Type: files; Name: "{app}\Orchard.exe.old"
Type: dirifempty; Name: "{app}\drivers"
Type: dirifempty; Name: "{app}"

[Code]
const
  EVENT_MODIFY_STATE = $0002;
  SYNCHRONIZE = $00100000;
  QuitEventName = 'Local\Orchard.Quit';
  InstanceMutexName = 'Local\Orchard.SingleInstance';
  ElevatedTaskName = 'Orchard start as administrator';

function OpenEvent(DesiredAccess: DWORD; InheritHandle: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(Handle: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function ShouldLaunch: Boolean;
begin
  Result := ExpandConstant('{param:LAUNCH|1}') <> '0';
end;

function OrchardRunning: Boolean;
begin
  Result := CheckForMutexes(InstanceMutexName);
end;

procedure WaitForOrchardToExit(Milliseconds: Integer);
var
  Waited: Integer;
begin
  Waited := 0;
  while OrchardRunning and (Waited < Milliseconds) do
  begin
    Sleep(250);
    Waited := Waited + 250;
  end;
end;

{ Ask a running Orchard (0.3.9 and later) to exit as from its tray menu, so it lets go of every key it holds. Older
  versions do not listen for the request and a copy that hangs does not answer it: those are ended as install.ps1
  ended them. A copy that runs as administrator answers the request too (the event is shared with the user). }
procedure CloseOrchard;
var
  Handle: THandle;
  ResultCode: Integer;
begin
  if not OrchardRunning then
    exit;
  Handle := OpenEvent(EVENT_MODIFY_STATE or SYNCHRONIZE, False, QuitEventName);
  if Handle <> 0 then
  begin
    Log('Asking the running Orchard to quit.');
    SetEvent(Handle);
    CloseHandle(Handle);
    WaitForOrchardToExit(8000);
    if not OrchardRunning then
      Log('Orchard quit.');
  end;
  if OrchardRunning then
  begin
    Log('Ending Orchard (it did not answer the quit request).');
    Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Orchard.exe', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
    WaitForOrchardToExit(5000);
  end;
  { Windows can hold the exe for a moment after the process ends. }
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseOrchard;
  if OrchardRunning then
    Result := 'Orchard is still running and could not be closed. Quit it from its tray icon (right-click, Quit), then click Back and Install to try again.'
  else
    Result := '';
end;

function ElevatedTaskExists: Boolean;
var
  ResultCode: Integer;
  Settings: AnsiString;
begin
  Result := Exec(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN "' + ElevatedTaskName + '"', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  { The task may not be readable without administrator rights: the setting says whether Orchard made one. }
  if not Result and LoadStringFromFile(ExpandConstant('{userappdata}\Orchard\settings.json'), Settings) then
    Result := Pos('"startasadmin": true', Lowercase(String(Settings))) > 0;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
begin
  if CurUninstallStep <> usUninstall then
    exit;
  { "Also work in admin windows" made a logon task that starts Orchard as administrator. Removing it needs
    administrator rights, so Windows asks once, as uninstall.ps1 does. }
  if ElevatedTaskExists then
  begin
    if not ShellExec('runas', ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "' + ElevatedTaskName + '" /F', '', SW_HIDE, ewWaitUntilTerminated, ResultCode) then
      MsgBox('The task "' + ElevatedTaskName + '" was not removed. Delete it in Task Scheduler.', mbInformation, MB_OK);
  end;
  CloseOrchard;
end;

#include "progress-bar.iss"
