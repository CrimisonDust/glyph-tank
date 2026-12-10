# Builds the Glyph Tank screensaver and copies it into %LOCALAPPDATA%\GlyphTankSaver for the current Windows user.
#
#   powershell -ExecutionPolicy Bypass -File install.ps1
#
# It only builds and copies files: Glyph Tank.scr, screensaver.html and index.html (an offline copy of the game,
# used only when GitHub can't be reached). It doesn't change any Windows setting and doesn't open Edge.
# Nothing is downloaded: it uses the C# compiler that comes with Windows (.NET Framework 4).
#
# Afterwards (see README.md):
#   1. Run the setup once:  "Glyph Tank.scr" /setup /test:15
#      It makes one kept Edge profile per monitor from a seed file, so Edge never tries a blank Windows password.
#   2. Pick "Glyph Tank" yourself in Screen Saver Settings.
# Reinstalling keeps the profiles and settings that are already there.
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
if (-not (Test-Path (Join-Path $dest 'profiles'))) { Write-Output 'Next: run the setup once (see README.md), then pick Glyph Tank in Screen Saver Settings.' }
