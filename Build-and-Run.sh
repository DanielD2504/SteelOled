#!/usr/bin/env bash
set -Eeuo pipefail

APP_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
SOURCE="$APP_DIR/steel_oled.cpp"
BINARY="$APP_DIR/steel_oled_cpp"
LOG_DIR="${XDG_CONFIG_HOME:-${HOME:?HOME is not set}/.config}/SteelOLED"
LOG_FILE="$LOG_DIR/launcher.log"
CXX="${CXX:-g++}"
mkdir -p "$LOG_DIR"

show_error() {
    local title="$1" message="$2"
    if command -v zenity >/dev/null 2>&1; then
        zenity --error --title="$title" --text="$message" 2>/dev/null || true
    elif command -v kdialog >/dev/null 2>&1; then
        kdialog --error "$message" --title "$title" 2>/dev/null || true
    else
        printf '%s\n%s\n' "$title" "$message" >&2
    fi
}

fail() {
    printf '[%s] %s\n' "$(date --iso-8601=seconds)" "$1" | tee -a "$LOG_FILE" >&2
    show_error "Steel OLED Companion" "$1"
    exit 1
}

# This shortcut only asks the already-running app to skip its current notice.
if [[ "${1:-}" == "--skip-notification" ]]; then
    [[ -x "$BINARY" ]] || fail "Steel OLED Companion has not been built yet. Open the app once from its app icon."
    exec "$BINARY" --skip-notification >>"$LOG_FILE" 2>&1
fi

[[ -f "$SOURCE" ]] || fail "Could not find steel_oled.cpp beside this script. Keep the project files together."
command -v "$CXX" >/dev/null 2>&1 || fail "C++ compiler not found. On Arch Linux install gcc."
command -v pkg-config >/dev/null 2>&1 || fail "pkg-config is missing. Install it with your distribution's package manager."
pkg-config --exists gtk4 pangocairo hidapi-hidraw fontconfig json-glib-1.0 || fail "Build libraries are missing. On Arch Linux install: sudo pacman -S gtk4 pango hidapi fontconfig json-glib"
for cmd in playerctl dbus-monitor; do
    command -v "$cmd" >/dev/null 2>&1 || fail "Missing $cmd. On Arch Linux install: sudo pacman -S playerctl dbus"
done
[[ -n "${WAYLAND_DISPLAY:-}${DISPLAY:-}" ]] || fail "No graphical session was found. Launch this from your desktop session."

# Build to a unique temporary file and replace the executable only after a
# successful compile. Repeated clicks reuse the current build when it is fresh.
if [[ ! -x "$BINARY" || "$SOURCE" -nt "$BINARY" ]]; then
    TMP_BINARY="$BINARY.tmp.$$"
    trap 'rm -f -- "${TMP_BINARY:-}"' EXIT
    read -r -a BUILD_FLAGS <<<"$(pkg-config --cflags --libs gtk4 pangocairo hidapi-hidraw fontconfig json-glib-1.0)"
    printf '[%s] Compiling Steel OLED Companion.\n' "$(date --iso-8601=seconds)" >>"$LOG_FILE"
    if ! "$CXX" -std=c++20 -O2 "$SOURCE" -o "$TMP_BINARY" "${BUILD_FLAGS[@]}" >>"$LOG_FILE" 2>&1; then
        fail "The C++ build failed. Open $LOG_FILE to see the compiler error."
    fi
    chmod +x "$TMP_BINARY"
    mv -f -- "$TMP_BINARY" "$BINARY"
    trap - EXIT
fi

# Stop only old Python prototypes launched from this project folder.
TARGET="$APP_DIR/steel_oled.py"
STOPPED=()
for proc in /proc/[0-9]*/cmdline; do
    pid="${proc#/proc/}"; pid="${pid%/cmdline}"
    [[ "$pid" == "$$" ]] && continue
    args=()
    mapfile -d '' -t args <"$proc" 2>/dev/null || continue
    [[ ${#args[@]} -ge 2 ]] || continue
    [[ "$(basename -- "${args[0]}")" == python* ]] || continue
    resolved="$(readlink -f -- "${args[1]}" 2>/dev/null || true)"
    [[ "$resolved" == "$TARGET" ]] && STOPPED+=("$pid")
done
for pid in "${STOPPED[@]}"; do kill -TERM "$pid" 2>/dev/null || true; done
if ((${#STOPPED[@]})); then
    sleep 0.2
    printf '[%s] Stopped previous Python prototype process(es): %s\n' "$(date --iso-8601=seconds)" "${STOPPED[*]}" >>"$LOG_FILE"
fi

cd "$APP_DIR"
printf '[%s] Launching Steel OLED Companion.\n' "$(date --iso-8601=seconds)" >>"$LOG_FILE"
set +e
"$BINARY" "$@" >>"$LOG_FILE" 2>&1
APP_STATUS=$?
set -e
if ((APP_STATUS != 0)); then
    fail "Steel OLED Companion exited with code $APP_STATUS. Open $LOG_FILE for details."
fi
