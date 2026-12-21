# Win11 Dynamic Island

A lightweight shell add-on for Windows 11, written in C# / .NET 8 / WPF: a Dynamic Island-style capsule at the top of the screen with music, lyrics, weather and a control center, monitor brightness over DDC/CI, PC lighting through OpenRGB and a system monitor.

It never injects into `explorer.exe` and never patches system files: everything is drawn in its own windows, so Windows updates do not break it. It runs without administrator rights.

The interface is available in **Russian and English** (Settings → Language).

## Screenshots

| | |
|---|---|
| ![Home](docs/screenshots/home.png) | ![Light](docs/screenshots/light.png) |
| **Home:** weather, toggles, now playing, output device and volume | **Light:** PC lighting through OpenRGB and monitor brightness |
| ![System](docs/screenshots/system.png) | ![Output device](docs/screenshots/output-device.png) |
| **System:** CPU, RAM and AMD GPU sensors | **Output device:** pick where the sound plays |
| ![Settings](docs/screenshots/settings.png) | ![Capsule](docs/screenshots/capsule.png) ![Game mode](docs/screenshots/game-mode.png) |
| **Settings:** language, autostart, data and admin setup | **Capsule** at rest and in **game mode** |
## Features

**Island**
- Capsule at the top center of the primary monitor with spring morphing and a frosted-glass look: the island captures and blurs what is beneath it and draws it inside its own shape (it is excluded from screen capture, so it never sees itself).
- Idle: time and weather (Open-Meteo, no API key). Music: cover art, time and an equalizer driven by the real audio level; the track title slides in for 3 seconds when a track changes or starts.
- Game mode: when a borderless fullscreen game or video is in front, the island shrinks to time and music and shows CPU / GPU / RAM load every 10 minutes and on hover.
- Drop files or folders on the island to move them to the recycle bin (restorable). The desktop recycle bin icon is hidden and can be brought back in Settings.

**Expanded island** (click the capsule, close with Esc or a click outside)
- **Home:** compact weather; mouse and gamepad battery; toggles for Wi-Fi, Bluetooth, dark theme, microphone, night light (with a strength slider), recycle bin, view bin and empty bin (right-click opens the matching Windows settings page); now playing with previous, play/pause, next and repeat (left click: off → playlist → song, right click goes back); output device picker; volume.
- **Music:** cover, seek bar, controls, volume, "open player", synced lyrics from lrclib.net with the current line highlighted (click a line to jump to it). Without lyrics the player takes the whole tab.
- **Light:** PC lighting through OpenRGB: Off, Screen mode (the lighting follows the color of the chosen monitor), a color palette, a color wheel for any color (the lighting follows while you drag), HEX, brightness and per-device on/off. Monitor brightness 0–100%: the upper 70% drive the monitor backlight over DDC/CI, the lower 30% dim the picture further with the gamma ramp.
- **System:** CPU load with a one-minute graph, RAM, and AMD GPU load, temperature, hotspot, memory temperature, VRAM, power, fan and clock (read from the driver via ADL, no elevation). A replacement for the laggy Alt+R overlay.
- **Settings:** autostart, weather, lyrics, language, desktop recycle bin icon, city, accent color, one-time administrator setup and a Data screen (what is stored, where the app goes online, "Delete all data").

**Taskbar**
- Mouse and gamepad battery just left of the tray, one block per device in the style of the clock (our own window on top of the taskbar, no injection); orange glyph while charging, red at 20% and below. Read-only HID: Attack Shark mice (receiver `1D57`) and DualSense. Over Bluetooth the DualSense reports its battery only after Steam or PS Accessories has switched it to full reports. Can be turned off in Settings.
- The app's own icon stays in the hidden-icons flyout.

**Safety**
- Single instance; launching again opens the settings in the running copy.
- Autostart via a Task Scheduler "At logon" task (no delay).
- **Ctrl+Alt+H** hides the island and shows it again (also in the tray menu).
- If the previous run crashed, the stock Windows look is restored at startup. **Ctrl+Alt+Shift+R** restores it at any time; exit and crash recovery also reset screen colors.

**One-time administrator setup** (Settings → Administrator rights, a single UAC prompt). Afterwards the app still runs without elevation, but:
- the Windows gamma ramp limit is lifted (dimming down to 25%, night light down to 1900 K; takes effect after signing in again);
- the user is added to the Performance Log Users group (needed for in-game FPS);
- OpenRGB starts at logon with full rights and sees every device.

## Installation

```powershell
.\scripts\build.ps1                 # builds dist\Win11DynamicIsland.exe (self-contained, no .NET install needed)
.\dist\Win11DynamicIsland.exe --install
```

The installer copies the app to `%LOCALAPPDATA%\Programs\Win11DynamicIsland`, adds a Start menu shortcut, an entry in Settings → Apps (uninstall from there) and autostart, then launches it. No administrator rights are required.

Other switches: `--uninstall`, `--exit` (close the running copy), `--restore` (only restore the taskbar), `--snapshot <folder> [--bg <image>] [--en] [--demo]` (render every island state to PNG without showing anything on screen), `--probe-gpu` (log the GPU sensors).

### PC lighting

Lighting is handled by the free [OpenRGB](https://openrgb.org) app (the island talks to its SDK server on `127.0.0.1:6742`). Install OpenRGB, run it once as administrator so it detects the motherboard, and close MSI Center (two apps cannot control lighting at the same time). The island starts the OpenRGB server itself when it is installed. Empty addressable headers (JRAINBOW) are given a size automatically.

## Development

```powershell
dotnet build src\Win11DynamicIsland -c Debug
src\Win11DynamicIsland\bin\Debug\net8.0-windows10.0.22621.0\Win11DynamicIsland.exe
```

Log: `%LOCALAPPDATA%\Win11DynamicIsland\logs\win11-dynamic-island.log`.

Project layout: `Core` (settings, autostart, installer, crash guard, admin setup), `Services` (media, weather, lyrics, audio, system stats, GPU sensors, monitors, gamma, OpenRGB, batteries, recycle bin), `Island` (the island window and its tabs), `Ui` and `Theme` (controls, icons, palette, localization).

## Privacy

Everything is stored on this PC only, in `%LOCALAPPDATA%\Win11DynamicIsland` (settings, weather and lyrics cache, log). The app goes online only for weather (`api.open-meteo.com`) and lyrics (`lrclib.net`).

## Roadmap

- Alt+Space search, timer, call indicator, notifications over HTTP `127.0.0.1:47823/notify` and a Claude Code hook.
- Own Start menu with Win key interception.
- Own taskbar on ManagedShell.
- In-game FPS (ETW) and desktop widgets.
- CPU temperature through an elevated helper.

## License

Fonts: Unbounded is licensed under the SIL Open Font License (`src/Win11DynamicIsland/Assets/Fonts/OFL.txt`).
