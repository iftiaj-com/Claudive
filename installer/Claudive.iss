; Claudive installer (Inno Setup 6). Built by installer\build.ps1, which fills in the
; version and stages the app and speech model first. Installs for the current user only,
; so no administrator prompt is needed.

#ifndef AppVersion
  #define AppVersion "0.1.4"
#endif

[Setup]
AppId={{6F4B7D2E-2C1A-4E59-9B7E-C1A0D1E5A7B3}
AppName=Claudive
AppVersion={#AppVersion}
AppVerName=Claudive {#AppVersion}
AppPublisher=Claudive
DefaultDirName={localappdata}\Programs\Claudive
DefaultGroupName=Claudive
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=output
OutputBaseFilename=Claudive-Setup-{#AppVersion}
SetupIconFile=..\src\Claudive.App\Claudive.ico
UninstallDisplayIcon={app}\Claudive.exe
UninstallDisplayName=Claudive
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Put a Claudive shortcut on the desktop"; GroupDescription: "Shortcuts:"
Name: "startup"; Description: "Start Claudive when I sign in to Windows"; GroupDescription: "Start-up:"; Flags: unchecked

[InstallDelete]
; Moonshine was included up to 0.1.3. An update takes its files away.
Type: filesandordirs; Name: "{app}\models\sherpa-onnx-moonshine-base-en-int8"
Type: files; Name: "{app}\sherpa-onnx.dll"
Type: files; Name: "{app}\sherpa-onnx-c-api.dll"
Type: files; Name: "{app}\onnxruntime.dll"
Type: files; Name: "{app}\onnxruntime_providers_shared.dll"

[Files]
Source: "stage\app\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "stage\models\*"; DestDir: "{app}\models"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Claudive"; Filename: "{app}\Claudive.exe"
Name: "{group}\Uninstall Claudive"; Filename: "{uninstallexe}"
Name: "{userdesktop}\Claudive"; Filename: "{app}\Claudive.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Claudive"; ValueData: """{app}\Claudive.exe"""; Tasks: startup; Flags: uninsdeletevalue

[Run]
Filename: "{app}\Claudive.exe"; Description: "Start Claudive now"; Flags: nowait postinstall skipifsilent

[Code]
var
  ClaudePage: TInputOptionWizardPage;
  ClaudeFound: Boolean;

function FileInPath(const Name: String): Boolean;
var
  Paths, Dir: String;
  P: Integer;
begin
  Result := False;
  Paths := GetEnv('PATH') + ';';
  while (not Result) and (Length(Paths) > 0) do
  begin
    P := Pos(';', Paths);
    Dir := Trim(Copy(Paths, 1, P - 1));
    Delete(Paths, 1, P);
    if (Dir <> '') and FileExists(AddBackslash(Dir) + Name) then Result := True;
  end;
end;

{ Same places Claudive itself looks: PATH, then the usual Claude Code folder. }
function ClaudeInstalled: Boolean;
begin
  Result := FileInPath('claude.exe') or FileInPath('claude.cmd') or FileInPath('claude.bat')
    or FileExists(ExpandConstant('{%USERPROFILE}\.local\bin\claude.exe'));
end;

procedure InitializeWizard;
begin
  ClaudeFound := ClaudeInstalled;
  if not ClaudeFound then
  begin
    ClaudePage := CreateInputOptionPage(wpSelectTasks,
      'Claude Code', 'Claudive works through Claude Code, which is not on this PC yet.',
      'Claude Code is Anthropic''s free program that lets Claudive use your Claude plan. ' +
      'Setup can install it now from claude.ai (needs internet). You will sign in to Claude ' +
      'the first time Claudive starts.' + #13#10#13#10 +
      'You need a Claude plan (Pro or Max) to use Claudive.',
      False, False);
    ClaudePage.Add('Install Claude Code now (recommended)');
    ClaudePage.Values[0] := True;
  end;
end;

procedure InstallClaudeCode;
var
  Code: Integer;
begin
  WizardForm.StatusLabel.Caption := 'Installing Claude Code from claude.ai. This can take a minute...';
  if not Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -ExecutionPolicy Bypass -Command "irm https://claude.ai/install.ps1 | iex"',
      '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) or (not ClaudeInstalled) then
    MsgBox('Claude Code could not be installed right now. Claudive will still be installed.' + #13#10 +
      'You can install Claude Code later from https://claude.com/product/claude-code', mbInformation, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not ClaudeFound) and (ClaudePage <> nil) and ClaudePage.Values[0] then
    InstallClaudeCode;
end;

{ Claudive must be closed before its files can be removed; offer to close it. }
function InitializeUninstall: Boolean;
var
  Code: Integer;
begin
  Result := True;
  if CheckForMutexes('Claudive.SingleInstance') then
  begin
    if UninstallSilent or (MsgBox('Claudive is running. Close it and continue?', mbConfirmation, MB_YESNO) = IDYES) then
    begin
      Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM Claudive.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
      Sleep(1500);
    end
    else
      Result := False;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    Data := ExpandConstant('{localappdata}\Claudive');
    if DirExists(Data) and (not UninstallSilent) then
      if MsgBox('Also remove your Claudive settings and logs?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        DelTree(Data, True, True, True);
  end;
end;
