#!/usr/bin/env bash
set -euo pipefail
APP_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
RULE="${APP_DIR}/70-steeloled.rules"
DEST="/etc/udev/rules.d/70-steeloled.rules"
if [[ ! -f "$RULE" ]]; then
    printf 'Could not find %s\n' "$RULE" >&2
    exit 1
fi
if [[ "${EUID}" -eq 0 ]]; then
    install -m 0644 "$RULE" "$DEST"
    udevadm control --reload-rules
    udevadm trigger --subsystem-match=hidraw
elif command -v pkexec >/dev/null 2>&1; then
    pkexec /bin/sh -c 'install -m 0644 "$1" "$2" && udevadm control --reload-rules && udevadm trigger --subsystem-match=hidraw' sh "$RULE" "$DEST"
else
    printf 'No graphical Polkit prompt is available. Run this script from a terminal so sudo can ask for your password.\n' >&2
    exit 1
fi
printf 'USB permissions rule installed. Unplug and reconnect the SteelSeries devices, then launch SteelOLED again.\n'
