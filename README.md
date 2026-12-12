# Steel OLED Companion for Linux (C++ port)

This folder contains the C++ Linux/Wayland implementation for Hyprland and SwayNC. The original Windows C# project is kept on the repository's `windows` branch. The Python prototype is retained for reference; the launcher now builds and runs `steel_oled.cpp` only.

## Current behavior

- Finds the Apex 7 (`1038:1612`, HID interface 1) and original Arctis Pro Wireless transmitter (`1038:1290`, HID interface 0) through hidapi.
- Renders both OLEDs in C++ with Cairo/Pango, including page-packed Arctis frames, row-packed Apex frames, Windows date/font sizing, horizontal marquee, progress marker, battery icon, and the original device-specific retention shift. The dock is fixed at `(0, 0)`.
- Reads MPRIS playback through `playerctl`.
- Observes new `org.freedesktop.Notifications.Notify` calls on the user D-Bus session, suitable for SwayNC, and applies ignored-app filters.
- Reads headset battery data from the Arctis transmitter and stores compatible settings JSON under `~/.config/SteelOLED/settings.json`.
- Includes settings for timing, notification routing, battery placement/visibility, appearance, ignored apps, OLED scene elements, and a generated Hyprland skip-shortcut binding.
- The GTK OLED Layout Designer follows the Windows editor flow: display and screen selectors, an 8 px guide toggle, a checked item list, add/remove, width/height and text alignment controls, and the same six alignment actions. Drag in the preview to move an element and use its edge/corner grips to resize it. “Restore defaults” reloads the original Windows screen layouts for every device and scene; “Back” discards unapplied edits. The OLED canvas stays monochrome while the surrounding controls use GTK theming.
- Closing the main window hides it while OLED updates, media polling, and notification capture continue in the background. Use the StatusNotifier tray icon’s **Show Steel OLED Companion** and **Quit** menu items to manage it. On Sway, a tray host such as Waybar must be running with its tray module enabled for the icon to appear. From a terminal, `pkill -x steel_oled_cpp` exits the background app.
- Listens for system suspend and shutdown through logind and writes a blank OLED frame before either transition; redraws the displays after resume. Normal app exit also blanks both screens.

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
