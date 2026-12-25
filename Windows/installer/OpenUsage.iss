; Per-user installer for OpenUsage for Windows. Built by `script/windows.ps1 installer`,
; which passes AppVersion, SourceExe and OutputDir.
#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef SourceExe
  #define SourceExe "..\..\dist\windows\win-x64\OpenUsage.exe"
#endif
#ifndef SourceCliExe
  #define SourceCliExe "..\..\dist\windows\win-x64\bin\openusage.exe"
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
ChangesEnvironment=yes

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ptbr.StartupTask=Iniciar o OpenUsage com o Windows
en.StartupTask=Launch OpenUsage at sign-in
ptbr.AddToPathTask=Adicionar o comando openusage ao PATH do usuário
en.AddToPathTask=Add openusage command to user PATH
ptbr.StillRunning=O OpenUsage ainda está aberto. Clique com o botão direito no ícone perto do relógio, escolha Sair e tente de novo.
en.StillRunning=OpenUsage is still running. Right-click its icon near the clock, choose Exit, and try again.

[Tasks]
Name: "startup"; Description: "{cm:StartupTask}"
Name: "addtopath"; Description: "{cm:AddToPathTask}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "OpenUsage.exe"; Flags: ignoreversion
Source: "{#SourceCliExe}"; DestDir: "{app}\bin"; DestName: "openusage.exe"; Flags: ignoreversion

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
const
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  { Same name as the single-instance mutex in Program.cs. }
  AppMutexName = 'Local\OpenUsage.Windows';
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

{ Portable copies keep their download name (OpenUsage-windows-x64-v0.2.14.exe) and hold the app's
  single-instance mutex, so the installed app could not start until they exit too. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var Code, Attempt: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/im OpenUsage.exe /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/fi "IMAGENAME eq OpenUsage-windows-*" /f', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
  Attempt := 0;
  while CheckForMutexes(AppMutexName) and (Attempt < 20) do
  begin
    Sleep(250);
    Attempt := Attempt + 1;
  end;
  if CheckForMutexes(AppMutexName) then
    Result := CustomMessage('StillRunning')
  else
    Result := '';
end;

function NormalizePathSegment(const Value: String): String;
begin
  Result := Trim(Value);
  while (Length(Result) > 1) and (Result[Length(Result)] = '\') do
    Delete(Result, Length(Result), 1);
  Result := Lowercase(Result);
end;

procedure AddBinToUserPath();
var
  BinDir, NormBin, OldPath, Remaining, Entry: String;
  SepPos: Integer;
begin
  BinDir := ExpandConstant('{app}\bin');
  NormBin := NormalizePathSegment(BinDir);
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', OldPath) then
    OldPath := '';

  Remaining := OldPath;
  while Remaining <> '' do
  begin
    SepPos := Pos(';', Remaining);
    if SepPos = 0 then
    begin
      Entry := Remaining;
      Remaining := '';
    end
    else
    begin
      Entry := Copy(Remaining, 1, SepPos - 1);
      Delete(Remaining, 1, SepPos);
    end;
    if NormalizePathSegment(Entry) = NormBin then
      Exit;
  end;

  if (OldPath <> '') and (OldPath[Length(OldPath)] <> ';') then
    OldPath := OldPath + ';';
  RegWriteExpandStringValue(HKCU, 'Environment', 'Path', OldPath + BinDir);
end;

procedure RemoveBinFromUserPath();
var
  BinDir, NormBin, OldPath, Remaining, Entry, NewPath: String;
  SepPos: Integer;
begin
  if not RegQueryStringValue(HKCU, 'Environment', 'Path', OldPath) then
    Exit;

  BinDir := ExpandConstant('{app}\bin');
  NormBin := NormalizePathSegment(BinDir);
  Remaining := OldPath;
  NewPath := '';

  while Remaining <> '' do
  begin
    SepPos := Pos(';', Remaining);
    if SepPos = 0 then
    begin
      Entry := Remaining;
      Remaining := '';
    end
    else
    begin
      Entry := Copy(Remaining, 1, SepPos - 1);
      Delete(Remaining, 1, SepPos);
    end;
    if (Trim(Entry) <> '') and (NormalizePathSegment(Entry) <> NormBin) then
    begin
      if NewPath <> '' then
        NewPath := NewPath + ';';
      NewPath := NewPath + Entry;
    end;
  end;

  if NewPath <> OldPath then
    RegWriteExpandStringValue(HKCU, 'Environment', 'Path', NewPath);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    AddBinToUserPath();
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RemoveBinFromUserPath();
end;
