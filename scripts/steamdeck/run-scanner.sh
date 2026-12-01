#!/bin/bash
# Runs inside the openscanner distrobox (started by openscanner.service).
set -euo pipefail
. "$(dirname "$0")/env.sh"
export OPENSCANNER_HOME="$OS_HOME/scanner"
export DOTNET_ENVIRONMENT=Production
# 0.0.0.0 so a phone or laptop on the same network can open the dashboard too.
export ASPNETCORE_URLS="http://0.0.0.0:$SCANNER_PORT"
# The box shares the host's PID namespace, so the systemd unit stops this process by
# PID from the host (exec keeps the PID).
mkdir -p "$OS_HOME/run" && echo $$ > "$OS_HOME/run/scanner.pid"
cd "$OPENSCANNER_HOME/app/server"
exec ./OpenScanner.Server --urls "$ASPNETCORE_URLS"
