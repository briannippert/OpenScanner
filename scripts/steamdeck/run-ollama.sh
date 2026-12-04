#!/bin/bash
# Runs on the host (started by openscanner-ollama.service). Ollama ships its own
# libraries, and the host's Mesa provides Vulkan for the GPU.
set -euo pipefail
. "$(dirname "$0")/env.sh"
export OLLAMA_HOST=127.0.0.1:11434
export OLLAMA_MODELS="$OS_HOME/ollama/models"
export OLLAMA_VULKAN=1
# The Deck's GPU is integrated (shared RAM); Ollama skips those unless told otherwise.
export OLLAMA_IGPU_ENABLE=1
# One model at a time and a modest context: RAM is shared with the GPU and the scanner.
export OLLAMA_MAX_LOADED_MODELS=1
export OLLAMA_NUM_PARALLEL=1
export OLLAMA_KEEP_ALIVE=10m
exec "$OS_HOME/ollama/bin/ollama" serve
