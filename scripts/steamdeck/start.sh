#!/bin/bash
# Start OpenScanner (and the AI services, if installed) and wait until they answer.
set -uo pipefail
. "$(dirname "$0")/env.sh"
units=(openscanner.service)
if [ -x "$OS_HOME/ai/app/OpenScanner.AIServer" ]; then
    units=(openscanner-ollama.service openscanner-ai.service openscanner.service)
fi
systemctl --user start "${units[@]}"
wait_for() {  # url seconds
    for _ in $(seq "$2"); do curl -fs -o /dev/null "$1" && return 0; sleep 1; done
    return 1
}
# The first start after boot also starts the container, which takes a while.
wait_for "http://127.0.0.1:$SCANNER_PORT/" 120 || { echo "OpenScanner did not start; see: journalctl --user -u openscanner" >&2; exit 1; }
echo "OpenScanner is up on :$SCANNER_PORT"
if [[ " ${units[*]} " == *openscanner-ai* ]]; then
    if wait_for "http://127.0.0.1:$AI_PORT/health" 60; then echo "AI server is up on :$AI_PORT"
    else echo "AI server is not answering yet; see: journalctl --user -u openscanner-ai" >&2; fi
fi
