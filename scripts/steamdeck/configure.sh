#!/bin/bash
# Point OpenScanner at the local AI server. The first run sets everything; later runs
# only fill in settings that are still empty, so choices made in Settings are kept.
set -uo pipefail
. "$(dirname "$0")/env.sh"
API="http://127.0.0.1:$SCANNER_PORT/api/settings"
current=$(curl -fs "$API") || { echo "OpenScanner is not running." >&2; exit 1; }
MARKER="$OS_HOME/scanner/config/.deck-configured"
set_default() {  # key value
    if [ ! -f "$MARKER" ] || [ -z "$(jq -r --arg k "$1" '.[$k] // empty' <<<"$current")" ]; then
        curl -fs -X POST -H 'Content-Type: application/json' -d "$(jq -n --arg v "$2" '$v')" "$API/$1" >/dev/null \
            && echo "  $1 = $2"
    fi
}
echo "Configuring OpenScanner to use the local AI server:"
set_default TranscriptionBackend remote
set_default RemoteTranscriptionUrl "http://127.0.0.1:$AI_PORT"
set_default RemoteTranscriptionModel "$WHISPER_MODEL"
set_default AiFeaturesEnabled true
touch "$MARKER"
