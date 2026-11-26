# PostToolUse hook: после правки .cs/.xaml/.csproj собирает решение и возвращает ошибки Claude.
$ErrorActionPreference = 'SilentlyContinue'
$payload = [Console]::In.ReadToEnd() | ConvertFrom-Json
$path = $payload.tool_input.file_path
if (-not $path -or $path -notmatch '\.(cs|xaml|csproj)$') { exit 0 }

$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
# Отдельная папка вывода, чтобы не конфликтовать с запущенным app\WinStyler.exe и bin\.
$out = Join-Path $env:TEMP 'winstyler-hookbuild'
$log = & dotnet build (Join-Path $root 'WinStyler.sln') -c Debug -nologo -v q -clp:NoSummary --artifacts-path $out 2>&1
if ($LASTEXITCODE -ne 0) {
    $errors = $log | Select-String -Pattern 'error' | Select-Object -First 20 | ForEach-Object { $_.Line.Trim() }
    [Console]::Error.WriteLine("dotnet build FAILED after editing $path`n" + ($errors -join "`n"))
    exit 2
}
exit 0
