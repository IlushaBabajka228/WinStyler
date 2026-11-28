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

$iscc = @("$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe", "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 6\ISCC.exe") |
    Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 не найден: winget install JRSoftware.InnoSetup' }

& $iscc /Q "/DMyVersion=$version" "/DSourceDir=$build" (Join-Path $PSScriptRoot 'WinStyler.iss')
if ($LASTEXITCODE) { throw 'ISCC failed' }
Get-Item (Join-Path $PSScriptRoot "out\WinStyler-Setup-$version.exe") | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
