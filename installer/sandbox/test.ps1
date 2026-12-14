# Выполняется ВНУТРИ Песочницы Windows (см. prepare.ps1). На обычном компьютере сразу выходит.
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Только для Песочницы Windows' }
$ErrorActionPreference = 'Continue'
$log = 'C:\out\result.txt'
function Say($s) { $s | Out-File $log -Append -Encoding utf8 }
function Test($name, [scriptblock]$body) {
    try { $r = & $body; if (@($r)[-1] -is [bool] -and @($r)[-1]) { Say "  ok    $name" } else { Say "  FAIL  $name : $r" } }
    catch { Say "  FAIL  $name : $_" }
}
# «условие | Ok 'пояснение'»: да — $true, нет — пояснение. Писать «условие -or 'текст'» нельзя: непустой текст в PowerShell — тоже «да».
function Ok($why) { process { if ($_ -is [bool] -and $_) { $true } else { "$why" } } }
$app = 'C:\Program Files\WinStyler'
if ((1 -eq 2 | Ok 'нет') -is [bool] -or (1 -eq 1 | Ok 'нет') -isnot [bool]) { throw 'проверки в этом сценарии сломаны' }
$oldDir = "$env:LOCALAPPDATA\Programs\WinStyler"
$id = '{6F1C2B7A-4E3D-4B8E-9C1A-57A0D3E2B9F4}_is1'
$hkcu = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$id"
$hklm = "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\$id"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$settings = "$env:APPDATA\WinStyler\settings.json"
function RunValue { (Get-ItemProperty $run -ErrorAction SilentlyContinue).WinStyler }
function Setup($file, $params) { $p = Start-Process $file -ArgumentList (@('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') + $params) -PassThru; if (-not $p.WaitForExit(240000)) { $p.Kill(); return 'timeout' }; $p.ExitCode }
function Closed { for ($i = 0; $i -lt 100 -and (Get-Process WinStyler -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 200 }; -not (Get-Process WinStyler -ErrorAction SilentlyContinue) }

Say "Windows $([Environment]::OSVersion.Version), $(Get-Date)"
Say ('Права этого сценария: ' + ((whoami /groups /fo csv | ConvertFrom-Csv -Header a, b, c, d | Where-Object { $_.c -like 'S-1-16-*' }).c))
$pol = Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System'
Say "UAC: EnableLUA=$($pol.EnableLUA) ConsentPromptBehaviorAdmin=$($pol.ConsentPromptBehaviorAdmin)"

Say 'Старая версия'
Test 'ставится в папку пользователя и запускается' {
    $c = Setup 'C:\in\old.exe' @('/TASKS=autostart'); Start-Sleep 6
    ($c -eq 0 -and (Test-Path "$oldDir\WinStyler.exe") -and (Test-Path $hkcu) -and [bool](Get-Process WinStyler -ErrorAction SilentlyContinue)) | Ok "код $c"
}
Test 'настройки созданы' { (Test-Path $settings) | Ok 'нет settings.json' }
$mark = "$env:APPDATA\WinStyler\sandbox-mark.txt"; 'mark' | Out-File $mark

Say 'Прерванная установка'
Test 'установщик убит на середине — старая версия цела' {
    $p = Start-Process 'C:\in\new.exe' -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES' -PassThru
    for ($i = 0; $i -lt 300 -and -not (Test-Path "$app\*.dll"); $i++) { Start-Sleep -Milliseconds 100 }
    $half = @(Get-ChildItem $app -ErrorAction SilentlyContinue).Count
    Get-Process | Where-Object { $_.Name -like 'new*' } | Stop-Process -Force; Start-Sleep 2
    ($half -gt 0 -and (Test-Path "$oldDir\WinStyler.exe") -and (Test-Path $hkcu) -and (Test-Path $settings)) | Ok "файлов новой: $half"
}

Say 'Новая версия поверх старой'
Test 'другую папку установщик не принимает' { $c = Setup 'C:\in\new.exe' @('/DIR=C:\Users\Public\WinStyler'); ($c -ne 0 -and -not (Test-Path 'C:\Users\Public\WinStyler\WinStyler.exe')) | Ok "код $c" }
Test 'ставится в Program Files' { $c = Setup 'C:\in\new.exe' @('/TASKS=autostart'); Start-Sleep 6; ($c -eq 0 -and (Test-Path "$app\WinStyler.exe") -and (Test-Path "$app\WinStyler.Admin.exe") -and (Test-Path $hklm)) | Ok "код $c" }
Test 'старая копия удалена' { (-not (Test-Path "$oldDir\WinStyler.exe") -and -not (Test-Path $hkcu)) | Ok "папка: $(Test-Path $oldDir), запись: $(Test-Path $hkcu)" }
Test 'настройки на месте' { ((Test-Path $settings) -and (Test-Path $mark)) | Ok 'пропали' }
Test 'автозапуск указывает на новую' { $v = RunValue; ($v -like "*$app\WinStyler.exe*") | Ok "значение: $v" }
Test 'работает одна новая копия' { $p = @(Get-Process WinStyler -ErrorAction SilentlyContinue); ($p.Count -eq 1 -and $p[0].Path -eq "$app\WinStyler.exe") | Ok "$($p.Path)" }

Say 'Защита папки'
Say ('C:\ ' + (Get-Acl 'C:\').Sddl); Say ('WinStyler ' + (Get-Acl $app).Sddl)
$pass = ConvertTo-SecureString 'Test-12345!' -AsPlainText -Force
function AsPlain($cmd) {
    $cmd | Out-File 'C:\plain\t.ps1' -Encoding utf8
    Start-Process powershell.exe -Credential (New-Object PSCredential 'plain', $pass) -WorkingDirectory 'C:\plain' -ArgumentList '-NoProfile -ExecutionPolicy Bypass -File C:\plain\t.ps1' -Wait
}
Remove-LocalUser plain -ErrorAction SilentlyContinue; Remove-Item 'C:\plain', 'C:\Program Files\WinStylerTest' -Recurse -Force -ErrorAction SilentlyContinue
New-LocalUser plain -Password $pass | Out-Null; Add-LocalGroupMember Users plain -ErrorAction SilentlyContinue
New-Item -ItemType Directory 'C:\plain' -Force | Out-Null; icacls 'C:\plain' /grant 'plain:(OI)(CI)F' | Out-Null
Test 'обычный пользователь не может подменить, переименовать и добавить файл' {
    $cmd = "`$r = foreach (`$a in { [IO.File]::WriteAllText('$app\WinStyler.Admin.exe', 'x') }, { Rename-Item '$app\WinStyler.dll' x.dll -ErrorAction Stop }, { [IO.File]::WriteAllText('$app\version.dll', 'x') }, { Rename-Item '$app' Evil -ErrorAction Stop }) { try { & `$a; 'CHANGED' } catch { 'denied' } }; `$r -join ',' | Out-File C:\plain\r.txt"
    AsPlain $cmd
    $r = (Get-Content 'C:\plain\r.txt' -ErrorAction SilentlyContinue); ($r -eq 'denied,denied,denied,denied') | Ok "итог: $r"
}

Say 'Настоящий помощник'
$t = 'C:\Program Files\WinStylerTest'
Copy-Item 'C:\in\driver' $t -Recurse; Copy-Item 'C:\in\WinStyler.Admin.exe' $t; Rename-Item "$t\securitytest.exe" 'WinStyler.exe'
icacls $t /setowner '*S-1-5-32-544' /T /C /Q | Out-Null; icacls $t /reset /T /C /Q | Out-Null
function Real([string[]]$ops, [switch]$Yes, [switch]$No) {
    $p = Start-Process "$t\WinStyler.exe" -ArgumentList (@('real') + $ops) -PassThru -RedirectStandardOutput 'C:\plain\real.txt' -WindowStyle Hidden
    if ($Yes -or $No) {
        Add-Type -Name W -Namespace T -MemberDefinition '[DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindowW(string c,string t); [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h,uint m,IntPtr w,IntPtr l);' -ErrorAction SilentlyContinue
        for ($i = 0; $i -lt 150 -and ($h = [T.W]::FindWindowW('#32770', 'WinStyler')) -eq [IntPtr]::Zero; $i++) { Start-Sleep -Milliseconds 200 }
        Say "    окно подтверждения: $($h -ne [IntPtr]::Zero)"
        [void][T.W]::PostMessageW($h, 0x111, [IntPtr]$(if ($Yes) { 6 } else { 7 }), [IntPtr]::Zero)
    }
    if (-not $p.WaitForExit(600000)) { $p.Kill() }
    $r = (Get-Content 'C:\plain\real.txt' -Encoding UTF8) -join "`n"; Say ("    " + $r.Replace("`n", "`n    ")); $r
}
Test 'служба и настройки меняются' { $r = Real @('Service=DiagTrack=disabled;stopped', 'Tweak=edge-background=on', 'Tweak=web-search=on'); ($r -like '*WHY ok*' -and ([regex]::Matches($r, 'ok=True')).Count -eq 3) | Ok 'см. выше' }
Test 'настройка попала к этому пользователю' { (Get-ItemProperty 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -ErrorAction SilentlyContinue).DisableSearchBoxSuggestions -eq 1 }
Test 'и возвращаются' { $r = Real @('Service=DiagTrack=auto;running', 'Tweak=edge-background=raw:-,-', 'Tweak=web-search=raw:-'); (([regex]::Matches($r, 'ok=True')).Count -eq 3) | Ok 'см. выше' }
Test 'запрещённое не выполняется' { $r = Real @('Service=WinDefend=disabled;stopped', 'Startup=HKLM|no-such=off'); ($r -like '*WHY ok*' -and ([regex]::Matches($r, 'ok=False')).Count -eq 2 -and $r -like '*нужна для защиты*' -and $r -notlike '*неожиданно*') | Ok 'см. выше' }
Test 'RemoteRegistry: «Нет» в окне помощника' { $r = Real @('Service=RemoteRegistry=manual;stopped') -No; ($r -like '*cancelled=True*') | Ok 'см. выше' }
Test 'RemoteRegistry: «Да» в окне помощника' { $r = Real @('Service=RemoteRegistry=manual;stopped') -Yes; ($r -like '*ok=True*') | Ok 'см. выше' }
Test 'выключить RemoteRegistry обратно — без вопросов' { $r = Real @('Service=RemoteRegistry=disabled;stopped'); ($r -like '*ok=True*') | Ok 'см. выше' }
Test 'системная очистка' { $r = Real @('Clean=system-temp', 'Clean=system-logs'); (([regex]::Matches($r, 'ok=True')).Count -eq 2) | Ok 'см. выше' }
Test 'DISM: компонент выключается (в Песочнице может не поддерживаться)' { $r = Real @('Feature=WorkFolders-Client=off'); ($r -like '*ok=True*') | Ok 'см. выше' }
Test 'временных папок помощника не осталось' { $n = @(Get-ChildItem 'C:\Windows\Temp' -Filter 'WinStyler-*').Count; ($n -eq 0) | Ok "осталось $n" }
Test 'точка восстановления (в Песочнице может не поддерживаться)' { $r = Real @('RestorePoint='); ($r -like '*ok=True*') | Ok 'см. выше' }
Test 'из незащищённой папки помощник не запускается' {
    Copy-Item $t 'C:\plain\copy' -Recurse
    $p = Start-Process 'C:\plain\copy\WinStyler.Admin.exe' -ArgumentList ('WinStyler.Admin.' + ('a' * 32)) -Verb RunAs -PassThru -Wait; ($p.ExitCode -eq 2) | Ok "код $($p.ExitCode)"
}
Test 'одна запись на изменение — обычному пользователю журнал не стереть' {
    $cmd = "`$r = try { Clear-EventLog -LogName Application -ErrorAction Stop; 'CLEARED' } catch { 'denied' }; `$r | Out-File C:\plain\l.txt"
    AsPlain $cmd
    $r = Get-Content 'C:\plain\l.txt'; ($r -eq 'denied') | Ok "итог: $r"
}
Say 'Журнал безопасности:'
Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinStyler' } -ErrorAction SilentlyContinue | Sort-Object RecordId | ForEach-Object { Say ("    {0} {1} {2}" -f $_.Id, $_.LevelDisplayName, $_.Message) }

Say 'Недоделанный переход: старая версия появилась снова'
Test 'новая при запуске сама её убирает' {
    Get-Process WinStyler -ErrorAction SilentlyContinue | Where-Object Path -like "$app*" | ForEach-Object { & "$app\WinStyler.exe" --exit }; [void](Closed)
    $c = Setup 'C:\in\old.exe' @('/TASKS='); Start-Sleep 4; & "$oldDir\WinStyler.exe" --exit; [void](Closed)
    Start-Process "$app\WinStyler.exe"
    for ($i = 0; $i -lt 60 -and (Test-Path $hkcu); $i++) { Start-Sleep 1 }; Start-Sleep 3
    (-not (Test-Path $hkcu) -and -not (Test-Path "$oldDir\WinStyler.exe") -and (Get-Process WinStyler).Path -eq "$app\WinStyler.exe") | Ok "запись: $(Test-Path $hkcu)"
}

Say 'Удаление'
Test 'удаляется начисто, настройки остаются' {
    $c = Setup "$app\unins000.exe" @(); for ($i = 0; $i -lt 60 -and (Test-Path $hklm); $i++) { Start-Sleep 1 }; Start-Sleep 2
    (-not (Test-Path "$app\WinStyler.exe") -and -not (Test-Path $hklm) -and -not (RunValue) -and (Test-Path $settings) -and -not (Get-Process WinStyler -ErrorAction SilentlyContinue)) | Ok "код $c, автозапуск: $(RunValue)"
}
Say 'КОНЕЦ'
