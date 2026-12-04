#!/bin/bash
# finish-setup.sh — the two Steam Deck steps setup.sh can't do on its own:
#
#   1. RTL-SDR access: the udev rule and DVB driver blacklist (asks for your sudo password)
#   2. Steam: adds "OpenScanner" as a non-Steam game, with the
#      "Gamepad with Mouse Trackpad" controller layout already selected
#
#   scripts/steamdeck/finish-setup.sh [-y] [--skip-sdr] [--skip-steam] [--name <title>]
#
#   -y            don't ask before closing Steam
#   --skip-sdr    skip step 1
#   --skip-steam  skip step 2
#   --name        the title shown in Steam (default: OpenScanner)
#
# Steam rewrites its shortcut and controller files when it exits, so step 2 closes
# Steam, edits them, and starts it again. Run it from Desktop Mode (Konsole). Safe to
# re-run: an existing OpenScanner shortcut is updated rather than duplicated.
set -euo pipefail

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
OS_HOME="$HOME/openscanner"
NAME="OpenScanner"
ASSUME_YES=false
DO_SDR=true
DO_STEAM=true
while [ $# -gt 0 ]; do
    case "$1" in
        -y|--yes) ASSUME_YES=true ;;
        --skip-sdr) DO_SDR=false ;;
        --skip-steam) DO_STEAM=false ;;
        --name) NAME="$2"; shift ;;
        -h|--help) sed -n '2,19p' "$0"; exit 0 ;;
        *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
    shift
done

step() { printf '\n\033[1;36m==> %s\033[0m\n' "$*"; }
ok() { printf '\033[32m    %s\033[0m\n' "$*"; }
warn() { printf '\033[33m    %s\033[0m\n' "$*"; }

LAUNCHER="$OS_HOME/bin/deck-launch.sh"
[ -x "$LAUNCHER" ] || { echo "Run scripts/steamdeck/setup.sh first ($LAUNCHER is missing)." >&2; exit 1; }

# ----------------------------------------------------------------
if [ "$DO_SDR" = true ]; then
    step "RTL-SDR access"
    if [ -f /etc/udev/rules.d/20-rtlsdr.rules ] && [ -f /etc/modprobe.d/blacklist-rtlsdr.conf ]; then
        ok "Already set up."
    else
        if passwd -S "$USER" 2>/dev/null | awk '{exit !($2 == "NP" || $2 == "L")}'; then
            warn "Your account has no password yet, so sudo can't be used."
            warn "Set one with:  passwd   — then run this script again."
            exit 1
        fi
        sudo "$SCRIPT_DIR/host-setup.sh"
    fi
fi

# ----------------------------------------------------------------
if [ "$DO_STEAM" = true ]; then
    step "Steam shortcut '$NAME'"
    steam_running() { pgrep -x steam > /dev/null; }
    RESTART_STEAM=false
    if steam_running; then
        if [ "$ASSUME_YES" = false ]; then
            read -r -p "    Steam has to close for a moment to add the shortcut. Close it now? [Y/n] " reply
            case "${reply:-y}" in [yY]*) ;; *) echo "    Skipped. Run this again when Steam is closed."; exit 0 ;; esac
        fi
        steam -shutdown > /dev/null 2>&1 || true
        for _ in $(seq 60); do steam_running || break; sleep 1; done
        if steam_running; then
            echo "Steam did not close within 60 seconds; quit it from its menu and run this again." >&2
            exit 1
        fi
        RESTART_STEAM=true
    fi

    python3 -I "$SCRIPT_DIR/steam_shortcut.py" --name "$NAME" --exe "$LAUNCHER" | sed 's/^/    /'

    if [ "$RESTART_STEAM" = true ]; then
        # In Game Mode the session restarts Steam by itself; in Desktop Mode start it again.
        if [ -n "${DISPLAY:-}${WAYLAND_DISPLAY:-}" ] && ! pgrep -x gamescope-session > /dev/null; then
            setsid steam > /dev/null 2>&1 < /dev/null &
            ok "Restarting Steam."
        fi
    fi
fi

cat <<EOF

$(printf '\033[1;32m')Done.$(printf '\033[0m') Switch to Game Mode and launch "$NAME" from your library (under Non-Steam).
EOF
