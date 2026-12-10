#!/usr/bin/env bash
set -euo pipefail
APP_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
DESKTOP_DIR="${XDG_DATA_HOME:-${HOME}/.local/share}/applications"
mkdir -p "$DESKTOP_DIR"
sed "s|/home/daniel/Documents/Codex/2026-12-08/thi/outputs/SteelOLED-Linux|${APP_DIR}|g" "$APP_DIR/SteelOLED.desktop" >"$DESKTOP_DIR/steel-oled-companion.desktop"
chmod +x "$DESKTOP_DIR/steel-oled-companion.desktop"
printf 'Installed app-menu shortcut: %s\n' "$DESKTOP_DIR/steel-oled-companion.desktop"
