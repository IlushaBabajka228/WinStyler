; Установщик WinStyler (Inno Setup 6). Собирается скриптом installer\build.ps1:
;   ISCC /DMyVersion=0.7.1 /DSourceDir=...\build\app WinStyler.iss
; Ставится в папку пользователя — права администратора не нужны.

#ifndef MyVersion
  #define MyVersion "0.0.0"
#endif
#ifndef SourceDir
  #define SourceDir "build\app"
#endif

#define MyAppName "WinStyler"
#define MyAppExe "WinStyler.exe"

[Setup]
AppId={{6F1C2B7A-4E3D-4B8E-9C1A-57A0D3E2B9F4}
AppName={#MyAppName}
AppVersion={#MyVersion}
AppVerName={#MyAppName} {#MyVersion}
AppPublisher=WinStyler
AppPublisherURL=https://github.com/IlushaBabajka228/WinStyler
VersionInfoVersion={#MyVersion}
DefaultDirName={autopf}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=out
OutputBaseFilename=WinStyler-Setup-{#MyVersion}
SetupIconFile=..\src\WinStyler\WinStyler.ico
UninstallDisplayIcon={app}\{#MyAppExe}
UninstallDisplayName={#MyAppName}
WizardStyle=modern
Compression=lzma2/ultra64
SolidCompression=yes
ShowLanguageDialog=auto
CloseApplications=no

[Languages]
Name: "ru"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
ru.AutoStart=Запускать WinStyler вместе с Windows
en.AutoStart=Start WinStyler with Windows
ru.Launch=Запустить WinStyler
en.Launch=Launch WinStyler
ru.RemoveSettings=Удалить и настройки WinStyler (Dock, «Пуск», оформление)?%n%nЕсли собираетесь поставить WinStyler снова — нажмите «Нет».
en.RemoveSettings=Also delete WinStyler settings (Dock, Start, appearance)?%n%nIf you plan to install WinStyler again, choose No.

[Tasks]
Name: "autostart"; Description: "{cm:AutoStart}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
; Старые файлы прошлой версии (если что-то переименовали) — ставим начисто.
Type: filesandordirs; Name: "{app}\*"

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExe}"; Tasks: desktopicon

[Registry]
; Тот же ключ, что пишет сама программа (Настройки → О программе → автозапуск).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "WinStyler"; ValueData: """{app}\{#MyAppExe}"""; Tasks: autostart; Flags: uninsdeletevalue
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueName: "WinStyler"; Flags: uninsdeletevalue dontcreatekey

[Run]
Filename: "{app}\{#MyAppExe}"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent
; Тихое обновление — перезапускаем сами.
Filename: "{app}\{#MyAppExe}"; Flags: nowait runasoriginaluser; Check: WizardSilent

[Code]
const
  AppMutex = 'WinStyler.SingleInstance';
  EVENT_MODIFY_STATE = 2;

function OpenEvent(Access: DWORD; Inherit: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(H: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(H: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

{ Аккуратно закрыть работающий WinStyler (откуда бы он ни был запущен): он сам вернёт панель задач Windows.
  Так же делает «WinStyler.exe --exit»: пишем просьбу в request.txt и будим программу событием. }
procedure CloseWinStyler();
var
  Code, I: Integer;
  H: THandle;
begin
  if not CheckForMutexes(AppMutex) then Exit;
  ForceDirectories(ExpandConstant('{userappdata}\WinStyler'));
  SaveStringToFile(ExpandConstant('{userappdata}\WinStyler\request.txt'), 'exit', False);
  H := OpenEvent(EVENT_MODIFY_STATE, False, 'WinStyler.OpenSettings');
  if H <> 0 then
  begin
    SetEvent(H);
    CloseHandle(H);
  end;
  for I := 1 to 50 do
  begin
    if not CheckForMutexes(AppMutex) then
    begin
      { Замок отпускается чуть раньше, чем процесс исчезает: даём ему закрыться, иначе папка останется занятой. }
      Sleep(1500);
      Exit;
    end;
    Sleep(200);
  end;
  { Старая версия без команды «exit» — закрываем принудительно. }
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM WinStyler.exe /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  CloseWinStyler();
  Result := '';
end;

function InitializeUninstall(): Boolean;
begin
  CloseWinStyler();
  Result := True;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Dir: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  Dir := ExpandConstant('{userappdata}\WinStyler');
  if UninstallSilent or not DirExists(Dir) then Exit;
  if MsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    DelTree(Dir, True, True, True);
end;
