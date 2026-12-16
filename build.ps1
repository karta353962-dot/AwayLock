# Build AwayLock.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
# No SDK or packages needed. Output: bin\AwayLock.exe
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$fw   = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$gac  = "$env:WINDIR\Microsoft.NET\assembly\GAC_MSIL"
$wmd  = "$env:WINDIR\System32\WinMetadata"
$out  = Join-Path $root 'bin'
New-Item -ItemType Directory -Force -Path $out | Out-Null

$refs = @(
  'System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll',
  "$gac\System.Runtime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.dll",
  "$gac\System.Threading.Tasks\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Threading.Tasks.dll",
  "$gac\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll",
  "$wmd\Windows.Foundation.winmd", "$wmd\Windows.Media.winmd", "$wmd\Windows.Graphics.winmd",
  "$wmd\Windows.Devices.winmd", "$wmd\Windows.Storage.winmd"
) | ForEach-Object { "/r:$_" }

& "$fw\csc.exe" /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 `
  "/out:$out\AwayLock.exe" @refs (Join-Path $root 'src\AwayLock.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
Write-Host "Built: $out\AwayLock.exe"
