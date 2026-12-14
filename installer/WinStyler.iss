; Установщик WinStyler (Inno Setup 6). Собирается скриптом installer\build.ps1:
;   ISCC /DMyVersion=0.7.1 /DSourceDir=...\build\app WinStyler.iss
; Ставится в C:\Program Files\WinStyler: там файлы программы не может подменить обычная программа, а с ними работает
; помощник администратора. Сам установщик работает с правами администратора, поэтому в папки и реестр пользователя не пишет
; и файлы оттуда не запускает — это делает WinStyler.exe --migrate, запущенный от имени пользователя.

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
DefaultDirName={commonpf64}\{#MyAppName}
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
DisableDirPage=yes
UsePreviousAppDir=no
PrivilegesRequired=admin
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
ru.SettingsLeft=Настройки WinStyler (Dock, «Пуск», оформление) остались в папке%n%1%n%nЕсли они больше не нужны, удалите её.
en.SettingsLeft=WinStyler settings (Dock, Start, appearance) are still in%n%1%n%nDelete this folder if you no longer need them.
ru.Finishing=Переносим автозапуск и убираем старую версию…
en.Finishing=Moving startup settings and removing the old version…
ru.WrongDir=WinStyler ставится только в %1: там его файлы защищены от подмены.
en.WrongDir=WinStyler can only be installed to %1, where its files are protected from tampering.
ru.Busy=WinStyler сейчас меняет настройки Windows. Дождитесь окончания и запустите установку снова.
en.Busy=WinStyler is changing Windows settings right now. Wait until it finishes and run Setup again.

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
; Источник журнала безопасности («Просмотр событий» → «Приложение»).
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\WinStyler"; ValueType: expandsz; ValueName: "EventMessageFile"; ValueData: "%SystemRoot%\System32\EventCreate.exe"; Flags: uninsdeletekey
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Services\EventLog\Application\WinStyler"; ValueType: dword; ValueName: "TypesSupported"; ValueData: "7"

[Run]
; Права — как у самой Program Files, хозяин — администраторы: если папка осталась от чего-то другого или UAC выключен, они бывают иными.
Filename: "{sys}\icacls.exe"; Parameters: """{app}"" /setowner *S-1-5-32-544 /T /C /Q"; StatusMsg: "{cm:Finishing}"; Flags: runhidden waituntilterminated
Filename: "{sys}\icacls.exe"; Parameters: """{app}"" /reset /T /C /Q"; StatusMsg: "{cm:Finishing}"; Flags: runhidden waituntilterminated
; Автозапуск и старая копия — дела пользователя, их делает сама программа с его правами.
Filename: "{app}\{#MyAppExe}"; Parameters: "--migrate --autostart"; StatusMsg: "{cm:Finishing}"; Flags: runasoriginaluser waituntilterminated; Tasks: autostart
Filename: "{app}\{#MyAppExe}"; Parameters: "--migrate"; StatusMsg: "{cm:Finishing}"; Flags: runasoriginaluser waituntilterminated; Tasks: not autostart
Filename: "{app}\{#MyAppExe}"; Description: "{cm:Launch}"; Flags: nowait postinstall skipifsilent runasoriginaluser
; Тихое обновление — перезапускаем сами.
Filename: "{app}\{#MyAppExe}"; Flags: nowait runasoriginaluser; Check: WizardSilent

[Code]
const
  AppMutex = 'WinStyler.SingleInstance';
  HelperMutex = 'WinStyler.Admin.Busy';
  RunKey = 'Software\Microsoft\Windows\CurrentVersion\Run';
  EVENT_MODIFY_STATE = 2;

function OpenEvent(Access: DWORD; Inherit: BOOL; Name: String): THandle;
  external 'OpenEventW@kernel32.dll stdcall';
function SetEvent(H: THandle): BOOL;
  external 'SetEvent@kernel32.dll stdcall';
function CloseHandle(H: THandle): BOOL;
  external 'CloseHandle@kernel32.dll stdcall';

function Signal(Name: String): Boolean;
var
  H: THandle;
begin
  H := OpenEvent(EVENT_MODIFY_STATE, False, Name);
  Result := H <> 0;
  if Result then
  begin
    SetEvent(H);
    CloseHandle(H);
  end;
end;

function WaitClosed(Tenths: Integer): Boolean;
var
  I: Integer;
begin
  Result := True;
  for I := 1 to Tenths do
  begin
    if not CheckForMutexes(AppMutex) then
    begin
      { Замок отпускается чуть раньше, чем процесс исчезает: даём ему закрыться, иначе папка останется занятой. }
      Sleep(1500);
      Exit;
    end;
    Sleep(100);
  end;
  Result := False;
end;

{ Аккуратно закрыть работающий WinStyler (откуда бы он ни был запущен): он сам вернёт панель задач Windows. }
procedure CloseWinStyler(Installing: Boolean);
var
  Code: Integer;
begin
  if not CheckForMutexes(AppMutex) then Exit;
  if Signal('WinStyler.Exit') then
    if WaitClosed(100) then Exit;
  { До v0.12 просьбу надо было записать в файл в папке пользователя. Пишем его с правами пользователя, а не администратора:
    иначе подложенная там ссылка направила бы запись в чужой файл. Деинсталлятор старых версий не встречает. }
  if Installing then
    if ExecAsOriginalUser(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -Command "[IO.File]::WriteAllText($env:APPDATA + ''\WinStyler\request.txt'', ''exit''); [void][Threading.EventWaitHandle]::OpenExisting(''WinStyler.OpenSettings'').Set()"',
      ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code) then
      if WaitClosed(100) then Exit;
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM WinStyler.exe /F', ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, Code);
  Sleep(500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Dir: String;
begin
  Result := '';
  { Папку можно передать и ключом /DIR — другую не принимаем. }
  Dir := ExpandConstant('{commonpf64}\{#MyAppName}');
  if CompareText(RemoveBackslash(ExpandConstant('{app}')), Dir) <> 0 then
    Result := FmtMessage(CustomMessage('WrongDir'), [Dir])
  else if CheckForMutexes(HelperMutex) then
    Result := CustomMessage('Busy')
  else
    CloseWinStyler(True);
end;

function InitializeUninstall(): Boolean;
begin
  Result := not CheckForMutexes(HelperMutex);
  if Result then
    CloseWinStyler(False)
  else
    SuppressibleMsgBox(CustomMessage('Busy'), mbError, MB_OK, IDOK);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Dir, Run: String;
begin
  if CurUninstallStep <> usPostUninstall then Exit;
  { Автозапуск этой копии. Чужое значение (например, копии разработчика) не трогаем. }
  if RegQueryStringValue(HKCU, RunKey, 'WinStyler', Run) then
    if Pos(Lowercase(ExpandConstant('{app}\')), Lowercase(Run)) > 0 then
      RegDeleteValue(HKCU, RunKey, 'WinStyler');
  { Папку пользователя с правами администратора не удаляем: в ней может оказаться ссылка на чужие файлы. }
  Dir := ExpandConstant('{userappdata}\WinStyler');
  if not UninstallSilent and DirExists(Dir) then
    MsgBox(FmtMessage(CustomMessage('SettingsLeft'), [Dir]), mbInformation, MB_OK);
end;
