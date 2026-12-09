; Per-user installer for OpenUsage for Windows. Built by `script/windows.ps1 installer`,
; which passes AppVersion, SourceExe and OutputDir.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\..\dist\windows\win-x64\OpenUsage.exe"
#endif
#ifndef OutputDir
  #define OutputDir "..\..\dist\windows"
#endif

[Setup]
AppId={{8C3F2B6E-4E0B-4C59-9A0B-6F1D2E7A5B31}
AppName=OpenUsage
AppVersion={#AppVersion}
AppVerName=OpenUsage {#AppVersion}
AppPublisher=OpenUsage
DefaultDirName={localappdata}\Programs\OpenUsage
DefaultGroupName=OpenUsage
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
OutputDir={#OutputDir}
OutputBaseFilename=OpenUsage-Setup-x64
SetupIconFile=..\OpenUsage.Windows\Assets\OpenUsage.ico
UninstallDisplayIcon={app}\OpenUsage.exe
UninstallDisplayName=OpenUsage
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
; The window only hides on WM_CLOSE, so PrepareToInstall stops the running app instead.
CloseApplications=no
RestartApplications=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ptbr.StartupTask=Iniciar o OpenUsage com o Windows
en.StartupTask=Launch OpenUsage at sign-in

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "OpenUsage.exe"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\OpenUsage"; Filename: "{app}\OpenUsage.exe"
Name: "{autodesktop}\OpenUsage"; Filename: "{app}\OpenUsage.exe"; Tasks: desktopicon

[Registry]
; Same value the app's Launch At Sign-In switch writes, so both stay in sync.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "OpenUsage.Windows"; ValueData: """{app}\OpenUsage.exe"" --background"; Tasks: startup; Check: KeepsStartup; Flags: uninsdeletevalue
; On a fresh install, clear a "Disabled" left in Settings → Apps → Startup so the entry above runs.
; Updates leave it alone, so a user who turned startup off keeps it off.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"; ValueName: "OpenUsage.Windows"; ValueType: none; Tasks: startup; Check: IsFreshInstall; Flags: deletevalue uninsdeletevalue

[Run]
Filename: "{app}\OpenUsage.exe"; Parameters: "{code:LaunchArgs}"; Description: "{cm:LaunchProgram,OpenUsage}"; Flags: nowait postinstall

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/im OpenUsage.exe /f"; Flags: runhidden; RunOnceId: "StopOpenUsage"

[Code]
const RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
var FreshInstall: Boolean;

function InitializeSetup(): Boolean;
begin
  FreshInstall := not RegKeyExists(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{8C3F2B6E-4E0B-4C59-9A0B-6F1D2E7A5B31}_is1');
  Result := True;
end;

function IsFreshInstall(): Boolean;
begin
  Result := FreshInstall;
end;

{ Updates only repoint an existing entry; they never re-add one the user removed in the app. }
function KeepsStartup(): Boolean;
begin
  Result := FreshInstall or RegValueExists(HKCU, RunKey, 'OpenUsage.Windows');
end;

function LaunchArgs(Param: String): String;
begin
  if WizardSilent then Result := '--background' else Result := '';
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/im OpenUsage.exe /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
  Result := '';
end;
