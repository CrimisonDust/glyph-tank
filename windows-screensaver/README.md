# Glyph Tank screensaver for Windows

A fresh tank in the close-up camera, drifting from fish to fish, on every monitor. Each monitor gets its own tank. It never reads or changes your saved tank.

You don't need Windows for the screensaver itself. Open https://crimisondust.github.io/glyph-tank/screensaver.html in any browser and go fullscreen (F11).

## Install on Windows 10 or 11

You need Microsoft Edge, which comes with Windows. Nothing is downloaded: the script builds the screensaver with the C# compiler that ships with Windows.

```powershell
powershell -ExecutionPolicy Bypass -File install.ps1 -Activate
```

This installs to `%LOCALAPPDATA%\GlyphTankSaver` and makes Glyph Tank your screensaver after 5 minutes of idle time (`-Minutes 10` for 10). Leave out `-Activate` to install it without switching your screensaver; you can then choose it yourself in **Screen Saver Settings**. **Settings…** there can show each fish's name, or follow the real clock so the tank goes dark at night.

Any key, click, scroll or mouse movement closes it.

## How it works

- `screensaver.html` (in the repo root) holds no copy of the game. It loads the game's own `index.html`, swaps the boot code for a screensaver boot (a fresh tank of 6 to 8 grown fish, the follow camera in ambient mode, every button hidden), and runs it. So it always shows the newest version.
- `Glyph Tank.scr` opens that page in Edge kiosk windows, one per monitor, each with a throwaway profile. The page tries the game on GitHub first and falls back to the copy installed with it when you're offline.
- The `.scr` watches the keyboard and mouse itself, so the key that wakes the screen never reaches the page. It then ends every Edge process it started and deletes their profiles.

Windows can't show a live picture on its lock screen, so unlike the Linux version this one stops at the screensaver.
