# Install AwayLock for the current user and enable start at sign-in.
#   powershell -ExecutionPolicy Bypass -File .\install.ps1            (install + start at sign-in)
#   powershell -ExecutionPolicy Bypass -File .\install.ps1 -NoStartup (install only)
param([switch]$NoStartup)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$exeSrc = Join-Path $root 'bin\AwayLock.exe'
if (-not (Test-Path -LiteralPath $exeSrc)) { & (Join-Path $root 'build.ps1') }

$dest = Join-Path $env:LOCALAPPDATA 'Programs\AwayLock'
Write-Host "Installing AwayLock to $dest"
Get-Process AwayLock -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
New-Item -ItemType Directory -Force -Path $dest | Out-Null
Copy-Item -LiteralPath $exeSrc -Destination $dest -Force
foreach ($f in 'README.md', 'LICENSE') {
    $p = Join-Path $root $f
    if (Test-Path -LiteralPath $p) { Copy-Item -LiteralPath $p -Destination $dest -Force }
}

$exe = Join-Path $dest 'AwayLock.exe'
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
if ($NoStartup) { Remove-ItemProperty -Path $run -Name 'AwayLock' -ErrorAction SilentlyContinue }
else { Set-ItemProperty -Path $run -Name 'AwayLock' -Value ('"' + $exe + '"') }

Start-Process -FilePath $exe
Start-Sleep -Seconds 3
Write-Host ('Start at sign-in: ' + ((Get-ItemProperty $run).AwayLock))
Get-Process AwayLock -ErrorAction SilentlyContinue | Select-Object Id, Path | Format-List | Out-String | Write-Host
Write-Host 'DONE'
