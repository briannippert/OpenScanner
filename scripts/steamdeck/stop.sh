#!/bin/bash
# Stop all OpenScanner services.
#   --container  also stop the (otherwise idle) openscanner distrobox; deck-launch.sh
#                uses this so nothing is left running after you exit from Game Mode.
#                Don't use it while you have a shell open in the box.
systemctl --user stop openscanner.service openscanner-ai.service openscanner-ollama.service 2>/dev/null
if [ "${1:-}" = "--container" ]; then
    podman stop --time 5 openscanner >/dev/null 2>&1
fi
echo "Stopped."
