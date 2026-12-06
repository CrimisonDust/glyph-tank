# Builds the Glyph Tank screensaver and installs it for the current Windows user.
#
#   powershell -ExecutionPolicy Bypass -File install.ps1            build and install
#   powershell -ExecutionPolicy Bypass -File install.ps1 -Activate  ...and make it the screensaver (after 5 minutes)
#   ... -Activate -Minutes 10                                       ...after 10 minutes instead
#
# Nothing is downloaded: it uses the C# compiler that comes with Windows (.NET Framework 4) and runs in
# Microsoft Edge. It installs to %LOCALAPPDATA%\GlyphTankSaver: Glyph Tank.scr, screensaver.html and
# index.html (an offline copy of the game, used only when GitHub can't be reached).
param([switch]$Activate, [int]$Minutes = 5)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$repo = Split-Path $here
$dest = Join-Path $env:LOCALAPPDATA 'GlyphTankSaver'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (-not (Test-Path $csc)) { throw 'The .NET Framework 4 C# compiler (csc.exe) was not found.' }

New-Item -ItemType Directory -Force $dest | Out-Null
$scr = Join-Path $dest 'Glyph Tank.scr'
& $csc /nologo /codepage:65001 /target:winexe /optimize+ "/out:$scr" `
  /reference:System.Windows.Forms.dll /reference:System.Drawing.dll (Join-Path $here 'GlyphTankSaver.cs')
if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
Copy-Item (Join-Path $repo 'screensaver.html') $dest -Force
Copy-Item (Join-Path $repo 'index.html') $dest -Force
Write-Output "Installed to $dest"

if ($Activate) {
  # Windows reads this path itself, so use the short (8.3) form when the drive has one: no spaces
  $path = $scr
  try { $short = (New-Object -ComObject Scripting.FileSystemObject).GetFile($scr).ShortPath; if ($short) { $path = $short } } catch { }
  $desk = 'HKCU:\Control Panel\Desktop'
  Set-ItemProperty $desk -Name 'SCRNSAVE.EXE' -Value $path
  Set-ItemProperty $desk -Name 'ScreenSaveActive' -Value '1'
  Set-ItemProperty $desk -Name 'ScreenSaveTimeOut' -Value ([string]($Minutes * 60))
  # tell Windows the settings changed (SPI_SETSCREENSAVEACTIVE)
  Add-Type -Namespace GT -Name Spi -MemberDefinition '[DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint b, System.IntPtr c, uint d);'
  [GT.Spi]::SystemParametersInfo(0x0011, 1, [IntPtr]::Zero, 3) | Out-Null
  [GT.Spi]::SystemParametersInfo(0x000F, [uint32]($Minutes * 60), [IntPtr]::Zero, 3) | Out-Null
  Write-Output "Glyph Tank is now your screensaver (after $Minutes minutes idle)."
}
