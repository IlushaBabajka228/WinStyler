# Проверка установки, перехода со старой версии и помощника администратора в Песочнице Windows.
# Песочница — одноразовая Windows: всё, что там сделано, исчезает вместе с её окном, этот компьютер не меняется.
#   powershell -ExecutionPolicy Bypass -File installer\sandbox\prepare.ps1 -Old путь\WinStyler-Setup-0.11.0.exe
# Итог: installer\out\sandbox\out\result.txt
param([Parameter(Mandatory)][string]$Old)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$dir = Join-Path $root 'installer\out\sandbox'
$in = Join-Path $dir 'in'; $out = Join-Path $dir 'out'
if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
New-Item -ItemType Directory -Force $in, $out | Out-Null

$version = ([xml](Get-Content (Join-Path $root 'src\WinStyler\WinStyler.csproj'))).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
Copy-Item $Old (Join-Path $in 'old.exe')
Copy-Item (Join-Path $root "installer\out\WinStyler-Setup-$version.exe") (Join-Path $in 'new.exe')
Copy-Item (Join-Path $root 'installer\build\admin\WinStyler.Admin.exe') $in
Copy-Item (Join-Path $PSScriptRoot 'test.ps1'), (Join-Path $PSScriptRoot 'uac.ps1') $in
dotnet publish (Join-Path $root 'tools\securitytest') -c Release -r win-x64 --self-contained true -o (Join-Path $in 'driver') -v q
if ($LASTEXITCODE) { throw 'dotnet publish failed' }

$wsb = Join-Path $dir 'WinStyler.wsb'
@"
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder><HostFolder>$in</HostFolder><SandboxFolder>C:\in</SandboxFolder><ReadOnly>true</ReadOnly></MappedFolder>
    <MappedFolder><HostFolder>$out</HostFolder><SandboxFolder>C:\out</SandboxFolder><ReadOnly>false</ReadOnly></MappedFolder>
  </MappedFolders>
  <LogonCommand><Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\in\test.ps1</Command></LogonCommand>
</Configuration>
"@ | Out-File $wsb -Encoding utf8
Write-Host "Готово. Запустить: $wsb"
