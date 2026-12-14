# Собрать установщик: powershell -ExecutionPolicy Bypass -File installer\build.ps1
# Результат: installer\out\WinStyler-Setup-<версия>.exe (программа внутри со своим .NET — ничего доставлять не нужно).
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src\WinStyler\WinStyler.csproj'
$version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$build = Join-Path $PSScriptRoot 'build\app'
if (Test-Path $build) { Remove-Item $build -Recurse -Force }

dotnet publish $proj -c Release -r win-x64 --self-contained true -o $build -p:DebugType=none -p:SatelliteResourceLanguages=ru%3Ben
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

# Помощник администратора — отдельный нативный файл; для него нужны Visual Studio Build Tools с C++.
$vsInstaller = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
if ((Test-Path $vsInstaller) -and ($env:PATH -notlike "*$vsInstaller*")) { $env:PATH += ";$vsInstaller" }
$admin = Join-Path $PSScriptRoot 'build\admin'
if (Test-Path $admin) { Remove-Item $admin -Recurse -Force }
dotnet publish (Join-Path $root 'src\WinStyler.Admin\WinStyler.Admin.csproj') -c Release -o $admin "-p:Version=$version"
if ($LASTEXITCODE) { throw 'dotnet publish (Admin) failed' }
Copy-Item (Join-Path $admin 'WinStyler.Admin.exe') $build

# Подпись (когда появится сертификат): WINSTYLER_SIGN_THUMBPRINT — отпечаток сертификата из хранилища Windows.
# Пароль и сам ключ в скрипте и репозитории не хранятся. Все свои файлы подписываются одним издателем: программа это проверяет.
$thumb = $env:WINSTYLER_SIGN_THUMBPRINT
function Invoke-Sign([string[]]$files) {
    if (-not $thumb) { return }
    $tool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" | Sort-Object FullName | Select-Object -Last 1
    if (-not $tool) { throw 'signtool.exe не найден (Windows SDK)' }
    & $tool.FullName sign /sha1 $thumb /fd SHA256 /tr http://timestamp.digicert.com /td SHA256 $files
    if ($LASTEXITCODE) { throw 'signtool sign failed' }
    & $tool.FullName verify /pa /all $files
    if ($LASTEXITCODE) { throw 'signtool verify failed' }
}
Invoke-Sign (Get-ChildItem $build -Filter 'WinStyler*' | Where-Object { $_.Extension -in '.exe', '.dll' } | ForEach-Object FullName)
if (-not $thumb) { Write-Warning 'Файлы не подписаны: WINSTYLER_SIGN_THUMBPRINT не задан.' }

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 не найден: winget install JRSoftware.InnoSetup' }

& $iscc /Q "/DMyVersion=$version" "/DSourceDir=$build" (Join-Path $PSScriptRoot 'WinStyler.iss')
if ($LASTEXITCODE) { throw 'ISCC failed' }
Invoke-Sign @(Join-Path $PSScriptRoot "out\WinStyler-Setup-$version.exe")
Get-Item (Join-Path $PSScriptRoot "out\WinStyler-Setup-$version.exe") | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
