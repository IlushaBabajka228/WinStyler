# Выполняется ВНУТРИ Песочницы Windows с включённым UAC (EnableLUA=1 и перезапуск Песочницы). Кнопки в окнах UAC нажимает человек.
if ($env:USERNAME -ne 'WDAGUtilityAccount') { throw 'Только для Песочницы Windows' }
Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object { $_.ProcessId -ne $PID -and $_.CommandLine -like '*test.ps1*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force }
Get-Process new -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Add-Type -AssemblyName System.Windows.Forms
$o = 'C:\out\uac3.txt'; Remove-Item $o -ErrorAction SilentlyContinue
function S($x) { $x | Out-File $o -Append -Encoding utf8 }
function Ok($why) { process { if ($_ -is [bool] -and $_) { $true } else { "$why" } } }
function Test($name, $body) { try { $r = @(& $body)[-1]; if ($r -is [bool] -and $r) { S "  ok    $name" } else { S "  FAIL  $name : $r" } } catch { S "  FAIL  $name : $_" } }
function Say($text) { [void][Windows.Forms.MessageBox]::Show((New-Object Windows.Forms.Form -Property @{ TopMost = $true }), $text, 'Проверка WinStyler') }
function Real([string[]]$ops) {
    $p = Start-Process 'C:\Program Files\WinStylerTest\WinStyler.exe' -ArgumentList (@('real') + $ops) -PassThru -WindowStyle Hidden -RedirectStandardOutput "$env:TEMP\real.txt"
    if (-not $p.WaitForExit(300000)) { $p.Kill() }
    $r = (Get-Content "$env:TEMP\real.txt" -Encoding UTF8) -join "`n"; S ('    ' + $r.Replace("`n", "`n    ")); $r
}
$me = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$oldDir = "$env:LOCALAPPDATA\Programs\WinStyler"; $app = 'C:\Program Files\WinStyler'
$hkcu = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{6F1C2B7A-4E3D-4B8E-9C1A-57A0D3E2B9F4}_is1'
S "EnableLUA=$((Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System).EnableLUA)"
Test 'сценарий работает с обычными правами' { (-not ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) | Ok 'права администратора' }

Say "Шаг 1 из 3. Сейчас установится новая версия поверх старой.`n`nПосле «ОК» появится окно Windows с вопросом о правах — нажмите ДА."
if (-not (Test-Path $hkcu)) { Start-Process 'C:\in\old.exe' -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/TASKS=autostart' -Wait; Start-Sleep 5 }
Test 'перед переходом стоит старая версия' { ((Test-Path $hkcu) -and (Test-Path "$oldDir\WinStyler.exe")) | Ok 'нет' }
$p = Start-Process 'C:\in\new.exe' -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/TASKS=autostart' -PassThru
$p.WaitForExit(300000) | Out-Null; Start-Sleep 6
Test 'переход с настоящим UAC: старая убрана, новая работает с обычными правами' {
    $w = @(Get-Process WinStyler -ErrorAction SilentlyContinue)
    (-not (Test-Path $hkcu) -and -not (Test-Path "$oldDir\WinStyler.exe") -and $w.Count -eq 1 -and $w[0].Path -eq "$app\WinStyler.exe") | Ok "запись $(Test-Path $hkcu), процессы $($w.Path)"
}
Test 'автозапуск ведёт на новую' { ((Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').WinStyler -like "*$app*") | Ok 'нет' }
Test 'программа без прав администратора не может менять свою папку' { $r = try { [IO.File]::WriteAllText("$app\version.dll", 'x'); 'CHANGED' } catch { 'denied' }; ($r -eq 'denied') | Ok $r }
S ('    хозяева файлов: ' + ((Get-ChildItem $app -Recurse | Get-Acl | Group-Object Owner | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ', '))

# Подсовываем чужой код через переменные среды пользователя — как это сделала бы вредоносная программа.
foreach ($v in 'DOTNET_STARTUP_HOOKS', 'CORECLR_PROFILER_PATH') { [Environment]::SetEnvironmentVariable($v, 'C:\out\evil.dll', 'User') }
[Environment]::SetEnvironmentVariable('CORECLR_ENABLE_PROFILING', '1', 'User'); [Environment]::SetEnvironmentVariable('CORECLR_PROFILER', '{00000000-0000-0000-0000-000000000001}', 'User')
Say "Шаг 2 из 3. Проверяем помощника.`n`nПосле «ОК» в окне Windows нажмите ДА."
Test 'помощник работает через настоящий UAC, несмотря на подсунутые переменные' { $r = Real @('Service=DiagTrack=disabled;stopped', 'Tweak=web-search=on', 'Service=WinDefend=disabled;stopped'); (([regex]::Matches($r, 'ok=True')).Count -eq 2 -and $r -like '*нужна для защиты*') | Ok 'см. выше' }
Test 'настройка записана этому пользователю' { ((Get-ItemProperty 'HKCU:\Software\Policies\Microsoft\Windows\Explorer' -ErrorAction SilentlyContinue).DisableSearchBoxSuggestions -eq 1) | Ok 'нет' }
foreach ($v in 'DOTNET_STARTUP_HOOKS', 'CORECLR_PROFILER_PATH', 'CORECLR_ENABLE_PROFILING', 'CORECLR_PROFILER') { [Environment]::SetEnvironmentVariable($v, $null, 'User') }
Say "Шаг 3 из 3. Отказ от прав.`n`nПосле «ОК» в окне Windows нажмите НЕТ."
Test 'отказ в UAC: ничего не изменено' { $r = Real @('Service=DiagTrack=auto;running'); ($r -like '*cancelled=True*' -and $r -like '*disabled;stopped -> disabled;stopped*') | Ok 'см. выше' }
$e = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'WinStyler' } -MaxEvents 12)
Test 'в журнале — настоящий пользователь' { (@($e | Where-Object { $_.Id -eq 100 -and $_.Message -like "*$me*" }).Count -gt 0) | Ok "нет $me" }
S 'Журнал:'; $e | Sort-Object RecordId | ForEach-Object { S "    $($_.Id) $($_.Message)" }
S 'КОНЕЦ'
Say 'Готово, спасибо! Песочницу можно закрывать.'
