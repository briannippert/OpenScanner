#!/bin/bash
# Runs inside the openscanner distrobox (started by openscanner-ai.service).
set -euo pipefail
. "$(dirname "$0")/env.sh"
export DOTNET_ENVIRONMENT=Production
export ASPNETCORE_URLS="http://127.0.0.1:$AI_PORT"
# Override the repo's appsettings.json (which points at the author's machine).
export Whisper__ModelsDir="$OS_HOME/whisper/models"
export Whisper__WhisperServerBinary="$OS_HOME/whisper/bin/whisper-server"
export Whisper__DefaultModel="$WHISPER_MODEL"
export Whisper__UseGpu=true            # Vulkan build: runs on the Deck's RDNA2 GPU
export Whisper__MaxResidentModels=1
export Address__OllamaUrl="http://127.0.0.1:11434/"
export Address__Model="$LLM_MODEL"
export Address__ReservedVramMb=1024
# The box shares the host's PID namespace, so the systemd unit stops this process by
# PID from the host (exec keeps the PID).
mkdir -p "$OS_HOME/run" && echo $$ > "$OS_HOME/run/ai.pid"
cd "$OS_HOME/ai/app"
exec ./OpenScanner.AIServer
