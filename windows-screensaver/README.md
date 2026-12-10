# Glyph Tank screensaver for Windows

A fresh tank in the close-up camera, drifting from fish to fish, on every monitor. Each monitor gets its own tank. It never reads or changes your saved tank.

You don't need Windows for the screensaver itself. Open https://crimisondust.github.io/glyph-tank/screensaver.html in any browser and go fullscreen (F11).

## Install on Windows 10 or 11

You need Microsoft Edge, which comes with Windows. Nothing is downloaded: the script builds the screensaver with the C# compiler that ships with Windows.

1. **Build and copy it.** This installs to `%LOCALAPPDATA%\GlyphTankSaver`. It doesn't change any Windows setting.

   ```powershell
   powershell -ExecutionPolicy Bypass -File install.ps1
   ```

2. **Run its setup once.** This makes one kept Edge profile per monitor (see "Your Windows sign-in" below), shows the screensaver for 15 seconds, then closes.

   ```powershell
   & "$env:LOCALAPPDATA\GlyphTankSaver\Glyph Tank.scr" /setup /test:15
   ```

3. **Pick it yourself.** Open **Screen Saver Settings**, choose **Glyph Tank** from the list (or right-click `Glyph Tank.scr` and choose **Install**), and set the wait time. Its **Settings…** button can show each fish's name, or follow the real clock so the tank goes dark at night.

Any key, click, scroll or mouse movement closes it.

## Your Windows sign-in

The first time Edge starts in a brand-new profile, it checks whether your Windows password is blank by trying to sign in with one. Windows counts that as a wrong password, and enough of them lock the account. Edge remembers the answer in the profile, along with when the password last changed, and asks again after the password changes.

So the screensaver:

- **Never makes a profile itself.** Each monitor has one kept profile in `profiles\screen-1`, `screen-2` and so on. Only the setup makes them, from a seed file that already holds Edge's answer (`/seed:<file>`).
- **Checks each profile before every start.** If a profile is missing, or your Windows password has changed since the setup, that monitor shows a note and Edge isn't opened there. Run the setup again (with a fresh seed, if the password changed).
- **Refuses the setup itself** if the seed is out of date.

The seed is Edge's own "Local State" note from a profile whose answer is already known. It's private to your PC. Never put it in the repo.

## How it works

- `screensaver.html` (in the repo root) holds no copy of the game. It loads the game's own `index.html`, swaps the boot code for a screensaver boot (a fresh tank of 6 to 8 grown fish, the follow camera in ambient mode, every button hidden), and runs it. So it always shows the newest version.
- `Glyph Tank.scr` opens that page in Edge kiosk windows, one per monitor. The page tries the game on GitHub first and falls back to the copy installed with it when you're offline.
- The `.scr` watches the keyboard and mouse itself, so the key that wakes the screen never reaches the page. It then closes every Edge process it started.
- It never reads or changes the registry. Its settings are in `settings.ini` next to it.

For testing: `/test:<seconds>` closes it by itself, `/shots` saves screenshots to `%TEMP%` at 8 and 30 seconds, and `/profiles:<folder>` uses another profiles folder.

Windows can't show a live picture on its lock screen, so unlike the Linux version this one stops at the screensaver.
