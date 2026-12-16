param([int]$Seconds = 60)
$f = Join-Path $env:APPDATA 'AwayLock\status.txt'
$lines = @()
for ($i = 0; $i -lt $Seconds; $i++) {
    $l = Get-Content -LiteralPath $f -Encoding UTF8 -ErrorAction SilentlyContinue
    if ($l) { $lines += $l }
    Start-Sleep -Seconds 1
}
$stall = ($lines | Where-Object { $_ -match 'noFrameStreak=([1-9]\d*)' }).Count
$last = $lines | Select-Object -Last 1
Write-Host ("samples=" + $lines.Count + " samplesWithoutFrames=" + $stall)
$lines | Select-Object -Last 3 | Write-Host
Write-Host 'MONITOR DONE'
