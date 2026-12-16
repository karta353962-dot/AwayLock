# Remove AwayLock: stop it, remove start-at-sign-in, delete the installed files.
# Settings in %APPDATA%\AwayLock are kept unless you pass -RemoveSettings.
param([switch]$RemoveSettings)
$ErrorActionPreference = 'Stop'
Get-Process AwayLock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
Remove-ItemProperty -Path 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' -Name 'AwayLock' -ErrorAction SilentlyContinue
$dest = Join-Path $env:LOCALAPPDATA 'Programs\AwayLock'
if (Test-Path -LiteralPath $dest) { Remove-Item -LiteralPath $dest -Recurse -Force }
if ($RemoveSettings) {
    $cfg = Join-Path $env:APPDATA 'AwayLock'
    if (Test-Path -LiteralPath $cfg) { Remove-Item -LiteralPath $cfg -Recurse -Force }
}
Write-Host 'AwayLock removed.'
