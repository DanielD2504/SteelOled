#!/usr/bin/env python3
"""Linux/Wayland companion for Steel OLED hardware."""
import ctypes
import ctypes.util
import fcntl
import glob
import json
import os
import queue
import shlex
import socket
import stat
import subprocess
import sys
import threading
import time
from datetime import datetime


def register_windows_display_fonts():
    """Use the user's mounted Windows fonts when available, without copying them."""
    candidates = []
    if os.environ.get("STEEL_OLED_WINDOWS_FONTS"):
        candidates.append(os.environ["STEEL_OLED_WINDOWS_FONTS"])
    for pattern in ("/run/media/*/*/Windows/Fonts", "/media/*/*/Windows/Fonts", "/mnt/*/Windows/Fonts", "/Windows/Fonts"):
        candidates.extend(glob.glob(pattern))
    font_dir = next((path for path in candidates if os.path.isfile(os.path.join(path, "segoeui.ttf")) and os.path.isfile(os.path.join(path, "consola.ttf"))), None)
    if not font_dir:
        return None
    library = ctypes.util.find_library("fontconfig")
    if not library:
        return None
    try:
        fc = ctypes.CDLL(library)
        fc.FcInit.restype = ctypes.c_int
        fc.FcConfigGetCurrent.restype = ctypes.c_void_p
        fc.FcConfigAppFontAddDir.argtypes = [ctypes.c_void_p, ctypes.c_char_p]
        fc.FcConfigAppFontAddDir.restype = ctypes.c_int
        fc.FcConfigBuildFonts.argtypes = [ctypes.c_void_p]
        fc.FcConfigBuildFonts.restype = ctypes.c_int
        if not fc.FcInit():
            return None
        config = fc.FcConfigGetCurrent()
        if not config or not fc.FcConfigAppFontAddDir(config, os.fsencode(font_dir)):
            return None
        fc.FcConfigBuildFonts(config)
        return font_dir
    except (OSError, AttributeError):
        return None


WINDOWS_FONT_DIR = register_windows_display_fonts()

import gi
gi.require_version("Gtk", "4.0")
gi.require_version("PangoCairo", "1.0")
from gi.repository import Gtk, GLib, Gdk, Gio, Pango, PangoCairo

VID = 0x1038
DEVICES = {0x1612: ("Apex 7", 40, 1), 0x1290: ("Arctis Pro Wireless", 48, 0)}
WIDTH = 128
CONFIG = os.path.join(GLib.get_user_config_dir(), "SteelOLED", "settings.json")
DEFAULTS = {
    "SongScrollSpeedPixelsPerSecond": 12, "NotificationScrollSpeedPixelsPerSecond": 12,
    "IdleBlankMinutes": 10, "MusicStopIdleSeconds": 5,
    "NotificationMinimumSeconds": 8, "DockNotificationMinimumSeconds": 4,
    "BatteryIconWidth": 24, "BatteryIconHeight": 11, "BatteryIconTop": 9,
    "HideDockBatteryDuringMusic": True, "HideDockBatteryDuringNotifications": True,
    "ShowKeyboardBatteryDuringMusic": True, "KeyboardBatteryWidth": 18,
    "KeyboardBatteryHeight": 8, "KeyboardBatteryLeft": 107, "KeyboardBatteryTop": 2,
    "ShowNotificationsOnKeyboard": True, "ShowNotificationsOnDock": True,
    "ShowNowPlayingOnDock": True, "DarkMode": True, "AccentTheme": "Steel Teal",
    "SkipHotkey": "CTRL ALT, N", "IgnoredApps": [],
}


def load_settings():
    try:
        with open(CONFIG, encoding="utf-8") as f:
            saved = json.load(f)
    except (OSError, ValueError):
        saved = {}
    return DEFAULTS | saved


def save_settings(settings):
    os.makedirs(os.path.dirname(CONFIG), exist_ok=True)
    tmp = CONFIG + ".tmp"
    with open(tmp, "w", encoding="utf-8") as f:
        json.dump(settings, f, indent=2)
    os.replace(tmp, CONFIG)


class HidApi:
    class Info(ctypes.Structure):
        pass

    Info._fields_ = [("path", ctypes.c_char_p), ("vendor_id", ctypes.c_ushort),
        ("product_id", ctypes.c_ushort), ("serial_number", ctypes.c_wchar_p),
        ("release_number", ctypes.c_ushort), ("manufacturer_string", ctypes.c_wchar_p),
        ("product_string", ctypes.c_wchar_p), ("usage_page", ctypes.c_ushort),
        ("usage", ctypes.c_ushort), ("interface_number", ctypes.c_int),
        ("next", ctypes.POINTER(Info))]

    def __init__(self):
        lib = ctypes.util.find_library("hidapi-hidraw") or ctypes.util.find_library("hidapi-libusb")
        if not lib:
            raise RuntimeError("Install hidapi (libhidapi-hidraw) to access the OLEDs.")
        self.lib = ctypes.CDLL(lib)
        self.lib.hid_init()
        self.lib.hid_enumerate.restype = ctypes.POINTER(self.Info)
        self.lib.hid_open_path.argtypes = [ctypes.c_char_p]
        self.lib.hid_open_path.restype = ctypes.c_void_p
        self.lib.hid_send_feature_report.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ubyte), ctypes.c_size_t]
        self.lib.hid_send_feature_report.restype = ctypes.c_int
        self.lib.hid_send_output_report.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ubyte), ctypes.c_size_t]
        self.lib.hid_send_output_report.restype = ctypes.c_int
        self.lib.hid_read_timeout.argtypes = [ctypes.c_void_p, ctypes.POINTER(ctypes.c_ubyte), ctypes.c_size_t, ctypes.c_int]
        self.lib.hid_read_timeout.restype = ctypes.c_int
        self.lib.hid_close.argtypes = [ctypes.c_void_p]
        self.lib.hid_error.argtypes = [ctypes.c_void_p]
        self.lib.hid_error.restype = ctypes.c_wchar_p
        self.handles = {}
        self.device_paths = {}
        self.detected = {}
        self.open_errors = {}
        self.io_lock = threading.Lock()

    def connect(self):
        head = self.lib.hid_enumerate(VID, 0)
        node = head
        found = {}
        self.detected = {pid: [] for pid in DEVICES}
        self.open_errors = {}
        while node:
            i = node.contents
            if i.vendor_id == VID and i.product_id in DEVICES:
                pid = i.product_id
                path = i.path.decode(errors="replace") if i.path else "(unknown HID path)"
                self.detected[pid].append((i.interface_number, path))
                if i.interface_number == DEVICES[pid][2] and pid not in found:
                    handle = self.lib.hid_open_path(i.path)
                    if handle:
                        found[pid] = handle
                        self.device_paths[pid] = path
                    else:
                        self.open_errors[pid] = self.lib.hid_error(None) or "open denied or device node unavailable"
            node = i.next
        self.lib.hid_free_enumeration(head)
        for h in self.handles.values():
            self.lib.hid_close(h)
        self.handles = found
        return [DEVICES[p][0] for p in found]

    def show(self, pid, pixels, height):
        handle = self.handles.get(pid)
        if not handle:
            return
        if pid == 0x1612:
            # Apex 7 report: report ID 0, command 0x61, 640-byte row-major bitmap.
            payload = bytes([0, 0x61]) + pixels + bytes(643 - 642)
        else:
            # Arctis report: report ID 0, D2 command, 128x48 page-packed bitmap.
            payload = bytes([0, 0xD2]) + pixels + bytes(max(0, 770 - 2 - len(pixels)))
        buf = (ctypes.c_ubyte * len(payload)).from_buffer_copy(payload)
        with self.io_lock:
            if self.lib.hid_send_feature_report(handle, buf, len(payload)) < 0:
                detail = self.lib.hid_error(handle) or "unknown hidapi error"
                raise OSError(f"HID feature report failed for {self.device_paths.get(pid)}: {detail}")

    def read_battery(self):
        """Poll the original Arctis transmitter status and 0–4 headset battery bars."""
        handle = self.handles.get(0x1290)
        if not handle:
            return None
        with self.io_lock:
            def request(command):
                out = bytearray(32)
                out[1:3] = bytes((command, 0xAA))
                out_buf = (ctypes.c_ubyte * len(out)).from_buffer_copy(out)
                if self.lib.hid_send_output_report(handle, out_buf, len(out)) < 0:
                    return None
                incoming = (ctypes.c_ubyte * 32)()
                count = self.lib.hid_read_timeout(handle, incoming, len(incoming), 500)
                return bytes(incoming[:count]) if count > 0 else None
            status = request(0x41)
            if not status:
                return None
            offset = 1 if len(status) > 1 and status[0] == 0 and status[1] in (0x02, 0x04) else 0
            if status[offset] == 0x02:
                return {"offline": True, "bars": None}
            if status[offset] != 0x04:
                return None
            battery = request(0x40)
            if not battery or offset >= len(battery) or battery[offset] > 4:
                return None
            return {"offline": False, "bars": battery[offset]}


def render(frame, height, elements, shift, settings):
    surface = cairo.ImageSurface(cairo.FORMAT_ARGB32, WIDTH, height)
    ctx = cairo.Context(surface)
    ctx.set_source_rgb(0, 0, 0)
    ctx.paint()
    now = datetime.now()
    content = {"Clock": now.strftime("%H:%M"), "Date": now.strftime("%a  %d %b %Y"), **frame}
    font_options = cairo.FontOptions()
    font_options.set_antialias(cairo.ANTIALIAS_NONE)
    font_options.set_hint_style(cairo.HINT_STYLE_FULL)
    font_options.set_hint_metrics(cairo.HINT_METRICS_ON)
    ctx.set_font_options(font_options)
    for e in elements:
        if not e.get("Visible", True):
            continue
        ident = e["Id"]
        if ident == "Battery":
            bars = frame.get("BatteryBars")
            if bars is None:
                continue
            x, y, w, h = e["X"], e["Y"], e["Width"], e["Height"]
            x += shift[0]
            y += shift[1]
            icon = draw_battery_icon(bars)
            ctx.save()
            ctx.translate(x, y)
            ctx.scale(w / 32.0, h / 13.0)
            ctx.set_source_surface(icon, 0, 0)
            ctx.get_source().set_filter(cairo.FILTER_NEAREST)
            ctx.rectangle(0, 0, 32, 13)
            ctx.fill()
            ctx.restore()
            continue
        if ident == "Progress":
            progress = frame.get("Progress")
            if progress is not None:
                x, y, width, height_px = e["X"] + shift[0], e["Y"] + shift[1], e["Width"], e["Height"]
                center_y = y + height_px // 2
                ctx.set_source_rgb(105 / 255, 105 / 255, 105 / 255)
                ctx.set_line_width(1)
                ctx.move_to(x, center_y + 0.5)
                ctx.line_to(x + width - 1, center_y + 0.5)
                ctx.stroke()
                marker_x = x + round((width - 1) * max(0, min(1, progress)))
                ctx.set_source_rgb(1, 1, 1)
                ctx.rectangle(marker_x - 2, center_y - 2, 5, 5)
                ctx.fill()
            continue
        if ident == "Divider":
            ctx.set_source_rgb(1, 1, 1)
            ctx.set_line_width(1)
            ctx.move_to(e["X"] + shift[0], e["Y"] + shift[1] + e["Height"] // 2 + 0.5)
            ctx.line_to(e["X"] + shift[0] + e["Width"] - 1, e["Y"] + shift[1] + e["Height"] // 2 + 0.5)
            ctx.stroke()
            continue
        if ident not in content or not content[ident]:
            continue
        large = ident in ("Clock", "Sender", "Title")
        size = (12 if large else 9) if height == 40 else (15 if large else 9)
        layout = PangoCairo.create_layout(ctx)
        family = "Segoe UI" if large or ident == "Clock" else "Consolas"
        desc = Pango.FontDescription(f"{family} {'Bold' if large else 'Regular'}")
        desc.set_absolute_size(size * Pango.SCALE)
        layout.set_font_description(desc)
        text = str(content[ident]).replace("\n", " ")
        layout.set_text(text, -1)
        width = e["Width"]
        tw, _ = layout.get_pixel_size()
        measured_width = tw + 3  # GDI+ MeasureString includes a small trailing overhang.
        speed = settings["NotificationScrollSpeedPixelsPerSecond"] if frame.get("_scene") == "Notification" else settings["SongScrollSpeedPixelsPerSecond"]
        offset = int(max(0, time.monotonic() - frame.get("_started", time.monotonic()) - 1) * speed)
        ctx.save()
        left, top = e["X"] + shift[0], e["Y"] + shift[1]
        ctx.rectangle(left, top, width, e["Height"])
        ctx.clip()
        if measured_width <= width:
            align = e.get("Alignment", "Left")
            x = left + ((width - measured_width) / 2 if align == "Center" else width - measured_width if align == "Right" else 0)
        else:
            cycle = max(1, int(measured_width + 28))
            x = left - offset % cycle
        y = top
        ctx.set_source_rgb(1, 1, 1)
        ctx.move_to(x, y)
        PangoCairo.show_layout(ctx, layout)
        if measured_width > width:
            ctx.move_to(x + measured_width + 28, y)
            PangoCairo.show_layout(ctx, layout)
        ctx.restore()
    surface.flush()
    raw = surface.get_data()
    stride = surface.get_stride()
    if height == 40:
        out = bytearray(640)
        for y in range(height):
            for x in range(WIDTH):
                b, g, r = raw[y * stride + x * 4:y * stride + x * 4 + 3]
                if r > 80:
                    out[y * 16 + x // 8] |= 0x80 >> (x % 8)
        return bytes(out)
    out = bytearray(128 * 6)
    for y in range(height):
        for x in range(WIDTH):
            b, g, r = raw[y * stride + x * 4:y * stride + x * 4 + 3]
            if r > 80:
                out[(y // 8) * WIDTH + x] |= 1 << (y & 7)
    return bytes(out)


import cairo


def draw_battery_icon(bars):
    """Render the same 32x13 headset plus four-cell battery mask as Windows."""
    surface = cairo.ImageSurface(cairo.FORMAT_ARGB32, 32, 13)
    ctx = cairo.Context(surface)
    options = cairo.FontOptions()
    options.set_antialias(cairo.ANTIALIAS_NONE)
    ctx.set_antialias(cairo.ANTIALIAS_NONE)
    ctx.set_source_rgb(0, 0, 0)
    ctx.paint()
    ctx.set_source_rgb(1, 1, 1)
    headset = (
        "..........", ".########.", "##########", "##......##",
        "##......##", "##......##", "##......##", "###....###",
        "####..####", "####..####", "####..####", "####..####",
    )
    for y, row in enumerate(headset):
        for x, pixel in enumerate(row):
            if pixel == "#":
                ctx.rectangle(x, y, 1, 1)
    ctx.fill()
    ctx.set_line_width(1)
    ctx.rectangle(13.5, 1.5, 16, 11)
    ctx.stroke()
    ctx.rectangle(30, 5, 2, 3)
    for index in range(min(4, max(0, int(bars)))):
        ctx.rectangle(14 + index * 4, 2, 3, 10)
    ctx.fill()
    surface.flush()
    return surface


def defaults_layout():
    rows = []
    defs = {
        ("Keyboard", "Idle"): [("Clock", 3, 3, 122, 17), ("Divider", 3, 23, 122, 1), ("Date", 3, 27, 122, 11)],
        ("Keyboard", "Music"): [("Clock", 3, 3, 100, 17), ("Battery", 107, 2, 18, 8), ("Divider", 3, 23, 122, 1), ("Date", 3, 27, 122, 11)],
        ("Keyboard", "Notification"): [("Sender", 3, 3, 122, 17), ("Divider", 3, 23, 122, 1), ("Message", 3, 27, 122, 11)],
        ("Dock", "Idle"): [("Battery", 3, 9, 24, 11), ("Clock", 30, 5, 95, 19), ("Divider", 3, 27, 122, 1), ("Date", 3, 32, 122, 13)],
        ("Dock", "Music"): [("Battery", 3, 9, 24, 11), ("Title", 3, 5, 122, 19), ("Artist", 3, 32, 122, 13), ("Progress", 4, 42, 120, 4)],
        ("Dock", "Notification"): [("Battery", 3, 9, 24, 11), ("Sender", 3, 5, 122, 19), ("App", 3, 32, 122, 13)],
    }
    for (device, scene), items in defs.items():
        for ident, x, y, w, h in items:
            rows.append({"Device": device, "Scene": scene, "Id": ident, "X": x, "Y": y, "Width": w, "Height": h, "Visible": True, "Alignment": "Left"})
    return rows


class SteelOLED(Gtk.Application):
    def __init__(self):
        super().__init__(application_id="com.steelseries.SteelOLED")
        self.settings = load_settings()
        self.layouts = self.settings.get("ScreenElements") or defaults_layout()
        self.music = {}
        self.last_music = {}
        self.music_stopped_at = 0
        self.song_scroll_started = time.monotonic()
        self.notification_scroll_started = time.monotonic()
        self.last_song_signature = None
        self.last_notification_signature = None
        self.notification = None
        self.notification_until = 0
        self.keyboard_notification_until = 0
        self.dock_notification_until = 0
        self.notifications = []
        self.queue = queue.Queue()
        self.started = time.monotonic()
        self.last_display_activity = time.monotonic()
        self.last_content_signature = None
        self.hid = None
        self.devices = []
        self.battery_bars = None
        self.battery_offline = None
        self.battery_thread_started = False

    def do_activate(self):
        self.window = Gtk.ApplicationWindow(application=self, title="Steel OLED Companion")
        self.window.set_default_size(900, 620)
        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=12)
        root.set_margin_top(18); root.set_margin_bottom(18); root.set_margin_start(20); root.set_margin_end(20)
        title = Gtk.Label(label="Steel OLED Companion")
        title.add_css_class("title-1")
        root.append(title)
        self.device_label = Gtk.Label(label="Looking for Apex 7 and Arctis Pro Wireless…")
        root.append(self.device_label)
        self.mode_label = Gtk.Label(label="Linux media and SwayNC connections starting…")
        root.append(self.mode_label)
        actions = Gtk.Box(spacing=8, halign=Gtk.Align.CENTER)
        for label, fn in (("Find devices", self.connect_devices), ("Show clock", self.clear_notification), ("Skip notification", self.skip_notification)):
            button = Gtk.Button(label=label); button.connect("clicked", lambda _b, f=fn: f()); actions.append(button)
        root.append(actions)
        self.preview = Gtk.Label(label="Idle clock\n\nTrack title · artist\n\nNotification sender · message", wrap=True)
        self.preview.set_vexpand(True); self.preview.add_css_class("monospace")
        root.append(self.preview)
        settings_btn = Gtk.Button(label="Settings")
        settings_btn.connect("clicked", self.open_settings)
        root.append(settings_btn)
        layout_btn = Gtk.Button(label="OLED layout")
        layout_btn.connect("clicked", self.open_layout_editor)
        root.append(layout_btn)
        self.window.set_child(root)
        self.apply_theme()
        self.window.present()
        if WINDOWS_FONT_DIR:
            self.mode_label.set_text("Using the matching Segoe UI and Consolas fonts from the mounted Windows installation.")
        self.connect_devices()
        threading.Thread(target=self.media_loop, daemon=True).start()
        threading.Thread(target=self.swaync_loop, daemon=True).start()
        threading.Thread(target=self.ipc_loop, daemon=True).start()
        GLib.timeout_add(250, self.tick)

    def connect_devices(self):
        try:
            self.hid = self.hid or HidApi()
            self.devices = self.hid.connect()
            if self.devices:
                missing_open = [DEVICES[p][0] for p in DEVICES if self.hid.detected[p] and p not in self.hid.handles]
                status = "Connected: " + ", ".join(self.devices)
                if missing_open:
                    status += " · detected but could not open: " + ", ".join(missing_open)
                self.device_label.set_text(status)
                if not self.battery_thread_started:
                    threading.Thread(target=self.battery_loop, daemon=True).start()
                    self.battery_thread_started = True
            else:
                visible = [f"{DEVICES[p][0]} interface(s) {', '.join(str(x[0]) for x in self.hid.detected[p])}" for p in DEVICES if self.hid.detected[p]]
                if visible:
                    failures = "; ".join(f"{DEVICES[p][0]}: {self.hid.open_errors.get(p, 'expected interface unavailable')}" for p in DEVICES if self.hid.detected[p])
                    self.device_label.set_text("USB found, HID open failed. " + failures + ". Install the included hidraw permissions rule, then reconnect.")
                else:
                    self.device_label.set_text("No SteelSeries OLED USB devices were enumerated. Reconnect directly by USB and press Find devices.")
        except Exception as exc:
            self.device_label.set_text("HID unavailable: " + str(exc))

    def media_loop(self):
        while True:
            try:
                status = subprocess.run(["playerctl", "status"], capture_output=True, text=True, timeout=2).stdout.strip()
                if status in ("Playing", "Paused"):
                    data = subprocess.run(["playerctl", "metadata", "--format", "{{title}}\t{{artist}}\t{{position}}\t{{mpris:length}}"], capture_output=True, text=True, timeout=2).stdout.strip().split("\t")
                    position = int(data[2]) if len(data) > 2 and data[2].isdigit() else 0
                    duration = int(data[3]) if len(data) > 3 and data[3].isdigit() else 0
                    self.music = {"status": status, "title": data[0] if data else "", "artist": data[1] if len(data)>1 else "", "Progress": (position / duration if duration else None)}
                    self.last_music = self.music.copy()
                    self.music_stopped_at = 0
                else:
                    if self.music and not self.music_stopped_at:
                        self.music_stopped_at = time.monotonic()
                    self.music = {}
            except (OSError, subprocess.SubprocessError):
                self.music = {}
            time.sleep(1)

    def battery_loop(self):
        while True:
            try:
                reading = self.hid.read_battery() if self.hid else None
                if reading:
                    self.battery_bars = reading["bars"]
                    self.battery_offline = reading["offline"]
            except Exception:
                pass
            time.sleep(60)

    def swaync_loop(self):
        # SwayNC's public subscription stream reports notification counts, not
        # message bodies. Mirror Notify calls on the session bus without replying
        # to or changing the notifications.
        try:
            proc = subprocess.Popen(["dbus-monitor", "--session", "type='method_call',interface='org.freedesktop.Notifications',member='Notify'"], stdout=subprocess.PIPE, stderr=subprocess.DEVNULL, text=True, bufsize=1)
            block = []
            for line in proc.stdout:
                if line.startswith("method call"):
                    if block:
                        self._read_notify_call(block)
                    block = [line]
                elif block:
                    block.append(line)
        except OSError:
            self.queue.put({"_error": "dbus-monitor is unavailable; install dbus tools for SwayNC notifications"})

    @staticmethod
    def ipc_path():
        runtime = os.environ.get("XDG_RUNTIME_DIR", f"/tmp/steel-oled-{os.getuid()}")
        os.makedirs(runtime, mode=0o700, exist_ok=True)
        return os.path.join(runtime, "steel-oled-companion.sock")

    def ipc_loop(self):
        path = self.ipc_path()
        if os.path.lexists(path):
            try:
                info = os.lstat(path)
                if stat.S_ISSOCK(info.st_mode) and info.st_uid == os.getuid():
                    os.unlink(path)
                else:
                    return
            except OSError:
                return
        server = socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM)
        try:
            server.bind(path)
            os.chmod(path, 0o600)
            while True:
                if server.recv(128) == b"skip-notification":
                    GLib.idle_add(self.skip_notification)
        except OSError:
            pass
        finally:
            server.close()
            try:
                os.unlink(path)
            except OSError:
                pass

    def _read_notify_call(self, block):
        import re
        header = block[0]
        if "member=Notify" not in header:
            return
        strings = re.findall(r'\bstring "((?:\\.|[^"\\])*)"', "".join(block))
        # Notify(app_name, replaces_id, app_icon, summary, body, ...)
        if len(strings) < 5:
            return
        decode = lambda value: json.loads('"' + value + '"')
        self.queue.put({"app_name": decode(strings[0]), "summary": decode(strings[3]), "body": decode(strings[4])})

    def tick(self):
        while not self.queue.empty():
            evt = self.queue.get()
            if "_error" in evt:
                self.mode_label.set_text(evt["_error"])
                continue
            self.accept_notification(evt)
        now = time.monotonic()
        if self.notification and now >= self.notification_until:
            self.notification = self.notifications.pop(0) if self.notifications else None
            if self.notification:
                self._start_notification(now)
        music_active = bool(self.music and self.music.get("title"))
        if not music_active and self.music_stopped_at:
            music_active = now - self.music_stopped_at < self.settings["MusicStopIdleSeconds"]
        displayed_music = self.music if self.music else self.last_music
        scene = "Notification" if self.notification else "Music" if music_active else "Idle"
        note = self.notification or {}
        signature = (self.music.get("title"), self.music.get("artist"), note.get("summary"), note.get("body"))
        if signature != self.last_content_signature:
            self.last_content_signature = signature
            self.last_display_activity = now
        song_signature = (self.music.get("title"), self.music.get("artist"))
        if song_signature != self.last_song_signature:
            self.last_song_signature = song_signature
            self.song_scroll_started = now
        notification_signature = (note.get("summary"), note.get("body"))
        if notification_signature != self.last_notification_signature:
            self.last_notification_signature = notification_signature
            self.notification_scroll_started = now
        artist_text = displayed_music.get("artist") or "Unknown artist"
        if displayed_music.get("status") == "Paused" and music_active:
            artist_text = "PAUSED · " + artist_text
        frames = {
            "Keyboard": {"Sender": (note.get("summary") or note.get("app_name", "")) + (":" if note else ""), "Message": note.get("body", ""), "Clock": datetime.now().strftime("%H:%M"), "BatteryBars": self.battery_bars, "BatteryOffline": self.battery_offline},
            "Dock": {"Sender": (note.get("summary") or note.get("app_name", "")) + (":" if note else ""), "App": note.get("app_name", ""), "Title": displayed_music.get("title", ""), "Artist": artist_text, "Clock": datetime.now().strftime("%H:%M"), "Progress": displayed_music.get("Progress"), "BatteryBars": self.battery_bars, "BatteryOffline": self.battery_offline},
        }
        self.preview.set_text(("♪ " + displayed_music.get("title", "") + " — " + displayed_music.get("artist", "")) if music_active else (note.get("app_name", "") + ": " + note.get("summary", "")) if note else datetime.now().strftime("%H:%M  ·  %a %d %b"))
        if self.hid:
            try:
                for pid, (name, height, _iface) in DEVICES.items():
                    dev = "Keyboard" if pid == 0x1612 else "Dock"
                    if name not in self.devices: continue
                    notification_active = self.notification and now < (self.keyboard_notification_until if dev == "Keyboard" else self.dock_notification_until)
                    current_scene = "Notification" if notification_active else "Music" if music_active else "Idle"
                    if dev == "Dock" and current_scene == "Music" and not self.settings.get("ShowNowPlayingOnDock", True): current_scene = "Idle"
                    if current_scene == "Notification" and not self.settings.get("ShowNotificationsOn" + dev, True): current_scene = "Music" if music_active else "Idle"
                    if dev == "Keyboard" and current_scene != "Music":
                        layout = []
                    if dev == "Keyboard" and current_scene == "Music" and not self.settings.get("ShowKeyboardBatteryDuringMusic", True):
                        layout = [e for e in self.layouts if e["Device"] == dev and e["Scene"] == current_scene and e["Id"] != "Battery"]
                    else:
                        layout = [e for e in self.layouts if e["Device"] == dev and e["Scene"] == current_scene]
                    if dev == "Dock" and current_scene == "Music" and self.settings.get("HideDockBatteryDuringMusic", True):
                        layout = [e for e in layout if e["Id"] != "Battery"]
                    if dev == "Dock" and current_scene == "Notification" and self.settings.get("HideDockBatteryDuringNotifications", True):
                        layout = [e for e in layout if e["Id"] != "Battery"]
                    scroll_started = self.notification_scroll_started if current_scene == "Notification" else self.song_scroll_started
                    frame = frames[dev] | {"_scene": current_scene, "_started": scroll_started}
                    blank_after = self.settings["IdleBlankMinutes"] * 60
                    blanked = blank_after > 0 and now - self.last_display_activity >= blank_after and not self.notification and not music_active
                    wall = datetime.now()
                    shift_step = (wall.hour * 3600 + wall.minute * 60 + wall.second) // 30 % 4
                    # Match the Windows OLED-retention shift on the keyboard.
                    # The Arctis transmitter is deliberately kept anchored because
                    # moving it between pixels can split or clip glyphs.
                    shift = (1 if shift_step in (1, 2) else 0, 1 if shift_step in (2, 3) else 0) if dev == "Keyboard" else (0, 0)
                    bitmap = bytes(640 if height == 40 else 128 * 6) if blanked else render(frame, height, layout, shift, self.settings)
                    self.hid.show(pid, bitmap, height)
            except Exception as exc:
                self.mode_label.set_text("OLED write failed: " + str(exc))
        return True

    def accept_notification(self, evt):
        # SwayNC subscription events expose notification payload and lifecycle changes.
        if evt.get("type") in ("close", "closed") or evt.get("event") == "close":
            return
        app = str(evt.get("app_name", evt.get("app-name", "")))
        app_id = str(evt.get("desktop_entry", evt.get("desktop-entry", "")))
        if any(x.casefold() in (app + " " + app_id).casefold() for x in self.settings.get("IgnoredApps", [])):
            return
        incoming = {"app_name": app, "desktop_entry": app_id, "summary": str(evt.get("summary", "")), "body": str(evt.get("body", ""))}
        if self.notification is None:
            self.notification = incoming
            self._start_notification(time.monotonic())
        else:
            self.notifications.append(incoming)

    def _start_notification(self, now):
        keyboard_min = self.settings["NotificationMinimumSeconds"]
        dock_min = self.settings["DockNotificationMinimumSeconds"]
        text = self.notification.get("body", "")
        self.keyboard_notification_until = now + keyboard_min
        self.dock_notification_until = now + dock_min
        self.notification_until = max(self.keyboard_notification_until, self.dock_notification_until)
        self.started = now

    def clear_notification(self):
        self.notification = None
        self.notifications.clear()
        self.notification_until = 0
        self.keyboard_notification_until = 0
        self.dock_notification_until = 0

    def skip_notification(self):
        now = time.monotonic()
        self.notification = self.notifications.pop(0) if self.notifications else None
        if self.notification:
            self._start_notification(now)
        else:
            self.clear_notification()

    def open_settings(self, *_):
        dialog = Gtk.Window(title="Steel OLED Settings", transient_for=self.window, modal=True)
        box = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=10)
        box.set_margin_top(16); box.set_margin_bottom(16); box.set_margin_start(16); box.set_margin_end(16)
        controls = {}
        bool_options = (
            ("ShowNotificationsOnKeyboard", "Notifications on Apex 7"),
            ("ShowNotificationsOnDock", "Notifications on Arctis dock"),
            ("ShowNowPlayingOnDock", "Now playing on Arctis dock"),
            ("DarkMode", "Dark theme"),
            ("HideDockBatteryDuringMusic", "Hide dock battery during music"),
            ("HideDockBatteryDuringNotifications", "Hide dock battery during notifications"),
            ("ShowKeyboardBatteryDuringMusic", "Show headset battery on keyboard during music"),
        )
        for key, label in bool_options:
            row = Gtk.CheckButton(label=label); row.set_active(bool(self.settings.get(key, True))); controls[key] = row; box.append(row)
        number_options = (
            ("SongScrollSpeedPixelsPerSecond", "Track scroll speed", 1, 40),
            ("NotificationScrollSpeedPixelsPerSecond", "Notification scroll speed", 1, 40),
            ("IdleBlankMinutes", "Idle blank minutes (0 = off)", 0, 60),
            ("MusicStopIdleSeconds", "Music stop delay", 0, 60),
            ("NotificationMinimumSeconds", "Keyboard notification minimum", 3, 60),
            ("DockNotificationMinimumSeconds", "Dock notification minimum", 2, 30),
            ("BatteryIconWidth", "Dock battery width", 8, 48),
            ("BatteryIconHeight", "Dock battery height", 4, 24),
            ("BatteryIconTop", "Dock battery top", 0, 44),
            ("KeyboardBatteryWidth", "Keyboard battery width", 8, 48),
            ("KeyboardBatteryHeight", "Keyboard battery height", 4, 24),
            ("KeyboardBatteryLeft", "Keyboard battery left", 0, 120),
            ("KeyboardBatteryTop", "Keyboard battery top", 0, 36),
        )
        for key, label, lo, hi in number_options:
            row = Gtk.SpinButton.new_with_range(lo, hi, 1); row.set_value(self.settings.get(key, lo)); controls[key] = row
            line = Gtk.Box(spacing=8); line.append(Gtk.Label(label=label, xalign=0)); line.append(row); box.append(line)
        theme = Gtk.ComboBoxText()
        themes = ("Steel Teal", "Arctic Blue", "Violet", "Ember", "Rose")
        for value in themes:
            theme.append_text(value)
        current_theme = self.settings.get("AccentTheme", "Steel Teal")
        theme.set_active(themes.index(current_theme) if current_theme in themes else 0)
        box.append(Gtk.Label(label="Accent theme", xalign=0)); box.append(theme)
        hotkey = Gtk.Entry(); hotkey.set_text(self.settings.get("SkipHotkey", "CTRL ALT, N")); hotkey.set_placeholder_text("Hyprland format, e.g. CTRL ALT, N")
        box.append(Gtk.Label(label="Skip notification shortcut (Hyprland)", xalign=0)); box.append(hotkey)
        binding_hint = Gtk.Label(label="After saving, add this line to ~/.config/hypr/hyprland.conf and reload Hyprland: source = ~/.config/SteelOLED/hyprland.conf", wrap=True, xalign=0)
        box.append(binding_hint)
        apps = Gtk.Entry(); apps.set_placeholder_text("Ignored app names, comma separated"); apps.set_text(", ".join(self.settings.get("IgnoredApps", []))); box.append(apps)
        save = Gtk.Button(label="Save"); box.append(save)
        def commit(_):
            for key, widget in controls.items():
                self.settings[key] = widget.get_value_as_int() if isinstance(widget, Gtk.SpinButton) else widget.get_active()
            for item in self.layouts:
                if item.get("Id") == "Battery" and item.get("Device") == "Dock" and item.get("Scene") == "Idle":
                    item.update(Width=self.settings["BatteryIconWidth"], Height=self.settings["BatteryIconHeight"], Y=self.settings["BatteryIconTop"])
                elif item.get("Id") == "Battery" and item.get("Device") == "Keyboard" and item.get("Scene") == "Music":
                    item.update(Width=self.settings["KeyboardBatteryWidth"], Height=self.settings["KeyboardBatteryHeight"], X=self.settings["KeyboardBatteryLeft"], Y=self.settings["KeyboardBatteryTop"])
            self.settings["AccentTheme"] = theme.get_active_text() or "Steel Teal"
            self.settings["SkipHotkey"] = hotkey.get_text().strip() or "CTRL ALT, N"
            self.settings["IgnoredApps"] = [a.strip() for a in apps.get_text().split(",") if a.strip()]
            self.settings["ScreenElements"] = self.layouts
            save_settings(self.settings)
            self.write_hyprland_binding()
            self.apply_theme()
            dialog.close()
        save.connect("clicked", commit)
        scroll = Gtk.ScrolledWindow()
        scroll.set_min_content_height(560)
        scroll.set_child(box)
        dialog.set_child(scroll); dialog.present()

    def apply_theme(self):
        if not hasattr(self, "window"):
            return
        accent = {"Steel Teal": "#48beb3", "Arctic Blue": "#61a8ff", "Violet": "#a78bfa", "Ember": "#fb923c", "Rose": "#fb7185"}.get(self.settings.get("AccentTheme"), "#48beb3")
        dark = self.settings.get("DarkMode", True)
        bg, fg = ("#16181e", "#e8ebf2") if dark else ("#f3f4f6", "#17191e")
        provider = Gtk.CssProvider()
        provider.load_from_data(f"window {{ background-color: {bg}; color: {fg}; }} button {{ background-color: {accent}; color: #101318; }}".encode())
        display = Gdk.Display.get_default()
        if display:
            previous = getattr(self, "theme_provider", None)
            if previous:
                Gtk.StyleContext.remove_provider_for_display(display, previous)
            Gtk.StyleContext.add_provider_for_display(display, provider, Gtk.STYLE_PROVIDER_PRIORITY_APPLICATION)
            self.theme_provider = provider

    def write_hyprland_binding(self):
        shortcut = self.settings.get("SkipHotkey", "CTRL ALT, N").strip()
        if "," not in shortcut or "\n" in shortcut:
            return
        bind_path = os.path.abspath(os.path.join(os.path.dirname(__file__), "Build-and-Run.sh"))
        include = os.path.join(os.path.dirname(CONFIG), "hyprland.conf")
        os.makedirs(os.path.dirname(include), exist_ok=True)
        with open(include, "w", encoding="utf-8") as f:
            f.write("# Generated by Steel OLED Companion. Add this line to your Hyprland config:\n")
            f.write(f"bind = {shortcut}, exec, {shlex.quote(bind_path)} --skip-notification\n")

    def open_layout_editor(self, *_):
        dialog = Gtk.Window(title="OLED layout", transient_for=self.window, modal=True)
        dialog.set_default_size(900, 650)
        root = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=8)
        root.set_margin_top(12); root.set_margin_bottom(12); root.set_margin_start(12); root.set_margin_end(12)
        selectors = Gtk.Box(spacing=8)
        device = Gtk.ComboBoxText(); device.append_text("Keyboard"); device.append_text("Dock"); device.set_active(0)
        scene = Gtk.ComboBoxText()
        for name in ("Idle", "Music", "Notification"): scene.append_text(name)
        scene.set_active(0)
        selectors.append(Gtk.Label(label="Display")); selectors.append(device)
        selectors.append(Gtk.Label(label="Scene")); selectors.append(scene)
        root.append(selectors)
        listing = Gtk.Box(orientation=Gtk.Orientation.VERTICAL, spacing=5)
        scroll = Gtk.ScrolledWindow(); scroll.set_vexpand(True); scroll.set_child(listing); root.append(scroll)
        addrow = Gtk.Box(spacing=8)
        add_kind = Gtk.ComboBoxText()
        for ident in ("Clock", "Date", "Divider", "Battery", "Sender", "Message", "App", "Title", "Artist", "Progress"):
            add_kind.append_text(ident)
        add_kind.set_active(0)
        add_button = Gtk.Button(label="Add element"); addrow.append(add_kind); addrow.append(add_button); root.append(addrow)
        save = Gtk.Button(label="Save layout"); root.append(save)

        def selected_items():
            d, s = device.get_active_text(), scene.get_active_text()
            return [item for item in self.layouts if item.get("Device") == d and item.get("Scene") == s]

        def reload_rows(*_):
            while child := listing.get_first_child():
                listing.remove(child)
            for item in selected_items():
                row = Gtk.Box(spacing=4)
                row.append(Gtk.Label(label=item.get("Id", "Element"), width_chars=12, xalign=0))
                for key, maximum in (("X", 127), ("Y", 47), ("Width", 128), ("Height", 48)):
                    spin = Gtk.SpinButton.new_with_range(0 if key in ("X", "Y") else 1, maximum, 1)
                    spin.set_value(item.get(key, 1)); spin.set_width_chars(4)
                    spin.connect("value-changed", lambda widget, obj=item, prop=key: obj.__setitem__(prop, widget.get_value_as_int()))
                    row.append(spin)
                visible = Gtk.CheckButton(label="Visible"); visible.set_active(item.get("Visible", True))
                visible.connect("toggled", lambda widget, obj=item: obj.__setitem__("Visible", widget.get_active()))
                row.append(visible)
                align = Gtk.ComboBoxText()
                for value in ("Left", "Center", "Right"): align.append_text(value)
                align.set_active(("Left", "Center", "Right").index(item.get("Alignment", "Left")))
                align.connect("changed", lambda widget, obj=item: obj.__setitem__("Alignment", widget.get_active_text() or "Left"))
                row.append(align)
                remove = Gtk.Button(label="Remove")
                remove.connect("clicked", lambda _b, obj=item: (self.layouts.remove(obj), reload_rows()))
                row.append(remove)
                listing.append(row)
        device.connect("changed", reload_rows); scene.connect("changed", reload_rows)
        add_button.connect("clicked", lambda _b: (self.layouts.append({"Device": device.get_active_text(), "Scene": scene.get_active_text(), "Id": add_kind.get_active_text(), "X": 3, "Y": 3, "Width": 64, "Height": 12, "Visible": True, "Alignment": "Left"}), reload_rows()))
        def save_layout(_):
            for item in self.layouts:
                if item.get("Id") == "Battery" and item.get("Device") == "Dock" and item.get("Scene") == "Idle":
                    self.settings.update(BatteryIconWidth=item["Width"], BatteryIconHeight=item["Height"], BatteryIconTop=item["Y"])
                elif item.get("Id") == "Battery" and item.get("Device") == "Keyboard" and item.get("Scene") == "Music":
                    self.settings.update(KeyboardBatteryWidth=item["Width"], KeyboardBatteryHeight=item["Height"], KeyboardBatteryLeft=item["X"], KeyboardBatteryTop=item["Y"])
            self.settings["ScreenElements"] = self.layouts
            save_settings(self.settings)
            dialog.close()
        save.connect("clicked", save_layout)
        reload_rows()
        dialog.set_child(root); dialog.present()


def main():
    if "--skip-notification" in sys.argv:
        try:
            with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as client:
                client.sendto(b"skip-notification", SteelOLED.ipc_path())
        except OSError:
            pass
        return
    global INSTANCE_LOCK
    runtime = os.environ.get("XDG_RUNTIME_DIR", f"/tmp/steel-oled-{os.getuid()}")
    os.makedirs(runtime, mode=0o700, exist_ok=True)
    INSTANCE_LOCK = open(os.path.join(runtime, "steel-oled-companion.lock"), "w", encoding="utf-8")
    try:
        fcntl.flock(INSTANCE_LOCK.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
    except BlockingIOError:
        print("Steel OLED Companion is already running; close the older copy before starting this one.")
        return
    app = SteelOLED()
    app.run()


if __name__ == "__main__":
    main()
