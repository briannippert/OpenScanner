#!/bin/bash
# Steam shortcut target: start OpenScanner and its AI services, open the Deck UI full
# screen, and stop the services again when you exit. Add this file to Steam as a
# non-Steam game.
#
# The services only run while this is open. If they were already running when it
# started (e.g. via start.sh in Desktop Mode), they are left running on exit.
set -uo pipefail
BIN=$(cd "$(dirname "$0")" && pwd)
. "$BIN/env.sh"
URL="http://127.0.0.1:$SCANNER_PORT/deck"
WATCH_UNIT=openscanner-session-watch

STARTED_HERE=false
if ! systemctl --user is-active -q openscanner.service; then
    STARTED_HERE=true
    # Steam may SIGKILL this script (e.g. "Exit game" when the browser is slow to quit),
    # and then no trap runs. So a watcher outside Steam's process tree stops the services
    # once this script is gone, whichever way it ends.
    systemctl --user stop "$WATCH_UNIT" 2>/dev/null
    systemd-run --user --quiet --collect --unit="$WATCH_UNIT" \
        bash -c "while kill -0 $$ 2>/dev/null; do sleep 2; done; '$BIN/stop.sh' --container"
fi

cleanup() {
    trap - EXIT INT TERM HUP
    [ -n "${BROWSER_PID:-}" ] && kill "$BROWSER_PID" 2>/dev/null
    if [ "$STARTED_HERE" = true ]; then
        systemctl --user stop "$WATCH_UNIT" 2>/dev/null
        "$BIN/stop.sh" --container >/dev/null
    fi
}
trap cleanup EXIT INT TERM HUP

if ! "$BIN/start.sh"; then
    # Show the failure in the browser rather than silently exiting back to Steam.
    URL="data:text/html,<body style='background:%23111;color:%23eee;font:24px sans-serif;padding:48px'><h1>OpenScanner did not start</h1><p>Switch to Desktop Mode and run: journalctl --user -u openscanner</p></body>"
fi

CHROMIUM=org.chromium.Chromium
if ! flatpak info "$CHROMIUM" >/dev/null 2>&1; then
    flatpak install -y --noninteractive flathub "$CHROMIUM" >/dev/null 2>&1 || CHROMIUM=""
fi

if [ -n "$CHROMIUM" ]; then
    # A separate profile so kiosk flags and zoom don't touch the everyday browser.
    # Autoplay is allowed because a gamepad press doesn't count as a user gesture.
    flatpak run "$CHROMIUM" \
        --user-data-dir="$HOME/.var/app/$CHROMIUM/openscanner-deck" \
        --kiosk --app="$URL" \
        --autoplay-policy=no-user-gesture-required \
        --noerrdialogs --disable-session-crashed-bubble --disable-infobars \
        --no-first-run --password-store=basic --disable-features=Translate \
        --ozone-platform-hint=auto &
else
    # Fallback: Firefox (preinstalled on SteamOS) with its own kiosk profile.
    PROFILE="$HOME/.var/app/org.mozilla.firefox/openscanner-deck"
    mkdir -p "$PROFILE"
    cat > "$PROFILE/user.js" <<'PREFS'
user_pref("media.autoplay.default", 0);
user_pref("media.autoplay.blocking_policy", 0);
user_pref("browser.shell.checkDefaultBrowser", false);
user_pref("browser.sessionstore.resume_from_crash", false);
user_pref("dom.gamepad.enabled", true);
PREFS
    flatpak run org.mozilla.firefox --profile "$PROFILE" --no-remote --kiosk "$URL" &
fi
# Wait in the background so a TERM from Steam runs the cleanup straight away.
BROWSER_PID=$!
wait "$BROWSER_PID"
