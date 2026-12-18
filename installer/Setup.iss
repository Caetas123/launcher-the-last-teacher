#ifndef PublishDir
  #error PublishDir must point to the self-contained win-x64 publication.
#endif
#ifndef OutputPath
  #define OutputPath "..\artifacts"
#endif
#ifndef LauncherVersion
  #define LauncherVersion "1.0.0"
#endif
#define AppName "The Last Teacher Launcher"
#define ExeName "The Last Teacher Launcher.exe"

[Setup]
#ifdef LocalTest
AppId={{0BF3B468-352D-482B-A519-6828AACEFEF6}
#else
AppId={{CF43D51E-0860-4DC1-85A3-FD28475814B3}
#endif
AppName={#AppName}
AppVersion={#LauncherVersion}
AppPublisher=The Last Teacher
AppPublisherURL=https://github.com/Caetas123/launcher-the-last-teacher
DefaultDirName={localappdata}\Programs\TheLastTeacher
DefaultGroupName=The Last Teacher
DisableDirPage=no
DisableProgramGroupPage=yes
DisableReadyPage=no
UninstallDisplayIcon={app}\{#ExeName}
SetupIconFile=..\Desktop\Media\launcher.ico
OutputDir={#OutputPath}
OutputBaseFilename=TheLastTeacher-Setup-win-x64
Compression=lzma2/fast
SolidCompression=yes
WizardStyle=modern
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[CustomMessages]
en.StartMenu=Create shortcuts in the Start menu
ptbr.StartMenu=Criar atalhos no menu Iniciar
en.Desktop=Create shortcuts on the desktop
ptbr.Desktop=Criar atalhos na área de trabalho
en.Play=Play The Last Teacher
ptbr.Play=Jogar The Last Teacher
en.OpenLauncher=Open The Last Teacher Launcher
ptbr.OpenLauncher=Abrir o launcher do The Last Teacher
en.GameFolder=Game installation folder
ptbr.GameFolder=Pasta de instalação do jogo
en.ChooseGameFolder=Choose where the launcher will install game files.
ptbr.ChooseGameFolder=Escolha onde o launcher instalará os arquivos do jogo.
en.LocalGameFolder=The launcher will download the game to this folder on first use.
ptbr.LocalGameFolder=O launcher baixará o jogo para esta pasta no primeiro uso.
en.InvalidFolder=Choose a local game folder outside the launcher's installation directory.
ptbr.InvalidFolder=Escolha uma pasta local para o jogo fora da pasta de instalação do launcher.
en.GameLocation=Game folder:
ptbr.GameLocation=Pasta do jogo:
en.LauncherStillRunning=Close The Last Teacher Launcher, then open it again and retry the update.
ptbr.LauncherStillRunning=Feche o launcher do The Last Teacher, abra novamente e tente atualizar.

[Tasks]
Name: "startmenu"; Description: "{cm:StartMenu}"
Name: "desktop"; Description: "{cm:Desktop}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{userprograms}\The Last Teacher\The Last Teacher Launcher"; Filename: "{app}\{#ExeName}"; WorkingDir: "{app}"; Tasks: startmenu
Name: "{userprograms}\The Last Teacher\{cm:Play}"; Filename: "{app}\{#ExeName}"; Parameters: "--direct"; WorkingDir: "{app}"; Tasks: startmenu
Name: "{userdesktop}\The Last Teacher Launcher"; Filename: "{app}\{#ExeName}"; WorkingDir: "{app}"; Tasks: desktop
Name: "{userdesktop}\{cm:Play}"; Filename: "{app}\{#ExeName}"; Parameters: "--direct"; WorkingDir: "{app}"; Tasks: desktop

[Run]
Filename: "{app}\{#ExeName}"; Description: "{cm:OpenLauncher}"; Flags: nowait postinstall skipifsilent
Filename: "{app}\{#ExeName}"; WorkingDir: "{app}"; Flags: nowait skipifnotsilent; Check: IsLauncherUpdate

[UninstallDelete]
Type: files; Name: "{app}\initial-settings.txt"

[Code]
var
  GamePage: TInputDirWizardPage;

function OpenLauncherProcess(DesiredAccess: Cardinal; InheritHandle: Boolean; ProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForLauncherExit(ProcessHandle: THandle; Milliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseLauncherHandle(ProcessHandle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function LauncherUpdateProcessId(): Integer;
begin
  Result := StrToIntDef(ExpandConstant('{param:TLTUPDATE|0}'), 0);
end;

function IsLauncherUpdate(): Boolean;
begin
  Result := LauncherUpdateProcessId() > 0;
end;

function InitializeSetup(): Boolean;
var
  ProcessHandle: THandle;
begin
  Result := True;
  if not IsLauncherUpdate() then exit;
  ProcessHandle := OpenLauncherProcess($00100000, False, LauncherUpdateProcessId());
  if ProcessHandle = 0 then exit;
  try
    Result := WaitForLauncherExit(ProcessHandle, 15000) = 0;
  finally
    CloseLauncherHandle(ProcessHandle);
  end;
  if not Result then MsgBox(CustomMessage('LauncherStillRunning'), mbError, MB_OK);
end;

procedure InitializeWizard();
var
  GamePath: string;
begin
  GamePage := CreateInputDirPage(wpSelectDir, CustomMessage('GameFolder'),
    CustomMessage('ChooseGameFolder'), CustomMessage('LocalGameFolder'), False, '');
  GamePage.Add('');
  GamePath := ExpandConstant('{localappdata}\TheLastTeacher\Game');
  if ExpandConstant('{param:GAMEPATH|}') <> '' then
    GamePath := ExpandConstant('{param:GAMEPATH|}');
  GamePage.Values[0] := GamePath;
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := (PageID = GamePage.ID) and IsLauncherUpdate();
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  GamePath, LauncherPath: string;
begin
  Result := True;
  if (CurPageID <> GamePage.ID) or IsLauncherUpdate() then exit;
  GamePath := AddBackslash(GamePage.Values[0]);
  LauncherPath := AddBackslash(WizardDirValue);
  if (Length(GamePath) < 3) or (Copy(GamePath, 2, 2) <> ':\') or
     (Pos(Lowercase(LauncherPath), Lowercase(GamePath)) = 1) or
     (Pos('\thelastteacher-content\', Lowercase(GamePath)) > 0) then
  begin
    SuppressibleMsgBox(CustomMessage('InvalidFolder'), mbError, MB_OK, IDOK);
    Result := False;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo,
  MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: string): string;
begin
  Result := MemoDirInfo + NewLine + NewLine + CustomMessage('GameLocation') +
    NewLine + Space + GamePage.Values[0];
  if MemoTasksInfo <> '' then Result := Result + NewLine + NewLine + MemoTasksInfo;
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Settings: TArrayOfString;
begin
  if (CurStep <> ssPostInstall) or IsLauncherUpdate() then exit;
  SetArrayLength(Settings, 2);
  Settings[0] := GamePage.Values[0];
  if ActiveLanguage = 'ptbr' then Settings[1] := 'pt-BR' else Settings[1] := 'en';
  if not SaveStringsToUTF8File(ExpandConstant('{app}\initial-settings.txt'), Settings, False) then
    RaiseException(SysErrorMessage(DLLGetLastError));
end;
