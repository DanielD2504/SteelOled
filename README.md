# Steel OLED Companion for Linux (C++ port)

This folder contains the C++ Linux/Wayland implementation for Hyprland and SwayNC. The Python prototype is retained for reference; the launcher now builds and runs `steel_oled.cpp` only.

## Current behavior

- Finds the Apex 7 (`1038:1612`, HID interface 1) and original Arctis Pro Wireless transmitter (`1038:1290`, HID interface 0) through hidapi.
- Renders both OLEDs in C++ with Cairo/Pango, including page-packed Arctis frames, row-packed Apex frames, Windows date/font sizing, horizontal marquee, progress marker, battery icon, and the original device-specific retention shift. The dock is fixed at `(0, 0)`.
- Reads MPRIS playback through `playerctl`.
- Observes new `org.freedesktop.Notifications.Notify` calls on the user D-Bus session, suitable for SwayNC, and applies ignored-app filters.
- Reads headset battery data from the Arctis transmitter and stores compatible settings JSON under `~/.config/SteelOLED/settings.json`.
- Includes settings for timing, notification routing, battery placement/visibility, appearance, ignored apps, OLED scene elements, and a generated Hyprland skip-shortcut binding.
- The GTK OLED Layout Designer follows the Windows editor flow: display and screen selectors, an 8 px guide toggle, a checked item list, add/remove, width/height and text alignment controls, and the same six alignment actions. Drag in the preview to move an element and use its edge/corner grips to resize it. “Restore defaults” reloads the original Windows screen layouts for every device and scene; “Back” discards unapplied edits. The OLED canvas stays monochrome while the surrounding controls use GTK theming.
- Closing the main window hides it while OLED updates, media polling, and notification capture continue in the background. Use the StatusNotifier tray icon’s **Show Steel OLED Companion** and **Quit** menu items to manage it. On Sway, a tray host such as Waybar must be running with its tray module enabled for the icon to appear. From a terminal, `pkill -x steel_oled_cpp` exits the background app.

Notification capture watches the session bus and does not dismiss or alter desktop notifications. SwayNC's documented `swaync-client --subscribe` stream is for add/close event state; it does not provide notification text, so this port listens for notification calls through `dbus-monitor` instead.

The renderer looks for the original `segoeui.ttf` and `consola.ttf` in a mounted Windows `Windows/Fonts` folder and loads those fonts into this process without copying them. It also uses pixel-sized, single-bit hinted text, the original battery icon mask and progress marker, Windows date format, and the keyboard-only retention shift. If the Windows drive is mounted somewhere unusual, set `STEEL_OLED_WINDOWS_FONTS` to its `Windows/Fonts` directory before launching.

The Arctis dock stays at a fixed `(0, 0)` frame offset as in the Windows renderer; only the Apex 7 uses the OLED retention shift. GTK's application ID handles repeat launches by activating the existing window instead of starting a second OLED writer.

## Install dependencies

On Arch Linux, install the build and runtime dependencies:

```sh
sudo pacman -S gcc pkgconf gtk4 pango hidapi fontconfig json-glib playerctl dbus
```

Make sure SwayNC is the active notification daemon and `dbus-monitor`, `playerctl`, `pkg-config`, and `g++` are on `PATH`.

For USB access, double-click `Install-HID-Permissions.sh` and approve the system authorization prompt. It installs a udev rule scoped to SteelSeries vendor `1038` and these two product IDs, then reloads device rules. Unplug and reconnect both devices afterward. Close SteelSeries GG and other OLED writers before connecting. If the app says the devices were detected but could not be opened, this permission step is the likely fix. If no graphical authorization prompt appears, run the script from a terminal.

## One-click launch

Double-click `Build-and-Run.sh`. If your file manager asks, choose **Run**. It rebuilds the C++ app when the source has changed, stops older Python prototype copies from this folder, and starts or activates the GTK app. Build and runtime output goes to `~/.config/SteelOLED/launcher.log`.

For an app-menu entry, double-click `Install-Desktop-Shortcut.sh` once. The Steel OLED Companion shortcut will then appear in your applications menu. The desktop session may ask you to mark the downloaded `.desktop` file as trusted before its first launch.

The launcher compiles `steel_oled.cpp` automatically. Compiling does not require `sudo`.

### Quiet autostart on Hyprland

Add this to `~/.config/hypr/hyprland.lua`:

```lua
hl.on("hyprland.start", function()
  hl.exec_cmd("/home/daniel/Documents/Codex/2026-12-08/thi/outputs/SteelOLED-Linux/Build-and-Run.sh --start-hidden")
end)
```

The app starts its OLED and tray services without opening the main window. Open it from the tray when needed. A tray host such as Waybar must have its tray module enabled. The `hyprland.start` event runs at compositor startup, so log out and back in after adding this.

## Run from a terminal

```sh
g++ -std=c++20 -O2 steel_oled.cpp -o steel_oled_cpp $(pkg-config --cflags --libs gtk4 pangocairo hidapi-hidraw fontconfig json-glib-1.0)
./steel_oled_cpp
```

If launching from a desktop entry, run it inside the graphical user session so it inherits `DBUS_SESSION_BUS_ADDRESS` and Wayland environment variables.

## Port status

The C++ app is a fresh implementation of the rendering and HID path. Its bytes are generated with the same OLED packing rules as the Windows source; it no longer uses the Python renderer. Windows installed-app suggestions are not available in this Linux port. HID writes have not been validated against physical displays in this execution environment.
# Steel OLED Companion

Windows tray app for the SteelSeries Apex 7 and original Arctis Pro Wireless transmitter. It writes directly to both OLEDs over USB HID; SteelSeries GG is not part of the display path.

## What the app does

- Reads Windows' current media session and shows the track title on the Arctis dock's first line and artist on its second line while playback is active.
- Shows a compact playback position marker at the bottom of the dock OLED when Windows provides track timing; paused tracks are labeled.
- Queues new Windows toast notifications from any app and shows them in order. The dock shows only the sender and app name; the keyboard shows the sender on its first line and the message on its second, keeping long text up for a full scroll before advancing. Settings can independently turn notification display on either screen and adjust minimum display times.
- Shows a clock on both displays while idle.
- Scrolls long track titles and notification text at 12 pixels per second so the full text can be read; short text stays still.
- Includes a Settings window for scroll speed and app notification filters, with autocomplete suggestions and support for typing app names directly.
- Shifts the layout by one pixel every 30 seconds to reduce static image retention and uneven OLED wear. This helps reduce burn-in risk but cannot eliminate it.
- Can blank both OLEDs after an idle period (10 minutes by default) to further reduce static-image exposure. Set the idle blank time to `0` to disable this.
- Includes a dark app theme and a custom OLED-themed tray/window icon.
- Runs in the system tray. Minimize or close the window to hide it; use the tray icon to reopen or exit.
- Skips the current notification with the system-wide `Ctrl+Alt+N` shortcut (which can be assigned to a keyboard macro) or the tray menu. The tray menu can also pause custom dock display writes for 30 seconds so you can try the transmitter's built-in controls.
- Uses direct USB HID for Apex 7 (`1038:1612`) and original Arctis Pro Wireless (`1038:1290`).

Notification access uses Windows' User Notification Listener. Windows asks you to grant notification permission on first launch. The app reads new notification text from apps Windows reports but does not dismiss or modify notifications. Only notifications Windows actually receives can be shown; app sounds or in-app badges alone are not available to the listener.

Settings are stored in `%LOCALAPPDATA%\SteelOLED\settings.json`. The Settings window updates this file immediately. It lets you change the notification skip shortcut, notification screen routing, now-playing display, music-stop idle delay, notification display times, scroll speeds, OLED blanking delay, dark theme, and ignored apps. To set the shortcut, click its field and press a key with Ctrl, Alt, or Shift. `SongScrollSpeedPixelsPerSecond` and `NotificationScrollSpeedPixelsPerSecond` accept values from 1 to 40; the song setting also controls artist text. `MusicStopIdleSeconds` controls how long the last track stays visible after playback stops (0 to 60 seconds). `NotificationMinimumSeconds` controls the keyboard's minimum reading time (3 to 60 seconds); `DockNotificationMinimumSeconds` sets the dock's minimum sender/app time (2 to 30 seconds). `IdleBlankMinutes` sets screen blanking from 0 (off) to 60. Entries in `IgnoredApps` hide matching notification sources; matches are case-insensitive partial matches against the app display name or app ID. The app name suggestions include installed Start menu shortcuts, common Windows apps, and apps seen in Windows' notification history; any name can also be typed manually.

## Install and run the live version

This local development build must be registered as a Windows app so the notification listener can work. Windows Developer Mode is required for loose-file registration; Microsoft describes this as a development/testing install method.

1. Keep the keyboard and transmitter connected to the PC by USB.
2. Close the older Steel OLED Companion copy from its tray menu if it is running. Close SteelSeries GG and any other OLED utility so they do not hold the USB display connection.
3. Install the .NET 10 SDK, Visual Studio's **.NET desktop development** workload, the .NET Framework 4.8 targeting pack, and Windows 10 SDK 10.0.26100.0 (build requirements below).
4. In Windows Settings, open **System → For developers** and turn on **Developer Mode**. Approve the Windows confirmation. You can turn it off again after registration; the app remains installed.
5. Open a normal, non-administrator PowerShell window and run:

   ```powershell
   Set-Location "$HOME\Documents\Codex\2026-09-28\i-wa\outputs\SteelOLED\installer"
   .\Install-Dev.ps1
   ```

6. Open **Steel OLED Companion** from the Start menu. On first launch, allow notification access when Windows asks.
7. Confirm the app you want alerts from is allowed to send notifications in Windows. A new Windows notification should appear on both OLEDs; after four seconds, the dock returns to the current track.

The provided `installer\Uninstall-Dev.ps1` removes the registered app. To launch it directly for media/clock only, use `bin\Release\net48\SteelOLED.exe`; notification listening requires the registered app identity and capability.

## Build from source

The source targets .NET Framework 4.8 and references the Windows SDK metadata at `C:\Program Files (x86)\Windows Kits\10\UnionMetadata\10.0.26100.0\Windows.winmd`. Install the .NET 10 SDK, Visual Studio with the **.NET desktop development** workload, the .NET Framework 4.8 targeting pack, and Windows 10 SDK 10.0.26100.0. Then open `SteelOLED.csproj` and choose **Build → Build Solution**.

Or from PowerShell in this folder:

```powershell
dotnet build .\SteelOLED.csproj -c Release
```

The executable is written to `bin\Release\net48\SteelOLED.exe`. `installer\Install-Dev.ps1` builds the source, stages the executable, and registers the app. Run it again after code changes to update the installed development build.

## If something does not appear

- In the app, press **Find devices**. If a display is missing, check its USB cable and close GG or other OLED software before trying again.
- If the app reports that notification access is unavailable, make sure the Start menu installed copy was opened and accept the Windows notification permission prompt.
- If notifications are not arriving, allow the sending app to notify in **Windows Settings → System → Notifications**. Only notifications Windows actually receives can be shown.
- Track metadata comes from Windows media sessions. The player must publish its title/artist to Windows; Spotify and many browser media players do.
