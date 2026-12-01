#!/bin/bash
# setup.sh — install OpenScanner + OpenScanner.AIServer on a Steam Deck (SteamOS).
#
#   scripts/steamdeck/setup.sh [--ai-repo <path>] [--whisper-model <name>] [--llm-model <name>]
#                              [--skip-ai] [--skip-build-tools]
#
# Runs as the normal `deck` user from Desktop or Game Mode's Konsole. SteamOS's root
# filesystem is read-only and has no apt, so everything native (rtl-sdr, dsd-fme,
# whisper.cpp, .NET, Node) lives in a Debian distrobox named `openscanner`; the home
# directory is shared with it. The only host changes are a udev rule and a driver
# blacklist for the RTL-SDR (see host-setup.sh, run once with sudo).
#
# Layout (everything under ~/openscanner):
#   scanner/        OPENSCANNER_HOME: app/ (server + client), data/, config/, whisper -> ../whisper
#   ai/app/         the published AIServer
#   whisper/        whisper.cpp binaries (bin/whisper-cli, bin/whisper-server) and models/
#   ollama/         the Ollama runtime and its models
#   bin/            start/stop/launch scripts
#
# The services are not started at login: the Steam shortcut (deck-launch.sh) starts
# them and stops them when you exit.
#
# Safe to re-run: each step skips what is already done. Re-running rebuilds and
# republishes both apps from the current checkouts.
set -euo pipefail

SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
REPO_ROOT=$(cd "$SCRIPT_DIR/../.." && pwd)
AI_REPO="$(cd "$REPO_ROOT/.." && pwd)/OpenScanner.AIServer"
WHISPER_MODEL="small.en"
LLM_MODEL="qwen3:1.7b"
SKIP_AI=false
SKIP_BUILD_TOOLS=false
BOX=openscanner
BOX_IMAGE=docker.io/library/debian:trixie

while [ $# -gt 0 ]; do
    case "$1" in
        --ai-repo) AI_REPO="$2"; shift ;;
        --whisper-model) WHISPER_MODEL="$2"; shift ;;
        --llm-model) LLM_MODEL="$2"; shift ;;
        --skip-ai) SKIP_AI=true ;;
        --skip-build-tools) SKIP_BUILD_TOOLS=true ;;
        -h|--help) sed -n '2,24p' "$0"; exit 0 ;;
        *) echo "Unknown option: $1" >&2; exit 2 ;;
    esac
    shift
done

OS_HOME="$HOME/openscanner"
WHISPER_CPP_REF="${WHISPER_CPP_REF:-v1.9.4}"
DOTNET_CHANNEL=10.0
NODE_VERSION="${NODE_VERSION:-22.21.1}"

step() { printf '\n\033[1;36m==> %s\033[0m\n' "$*"; }
ok() { printf '\033[32m    %s\033[0m\n' "$*"; }
warn() { printf '\033[33m    %s\033[0m\n' "$*"; }
# Run a command inside the box, with the toolchains on PATH.
inbox() {
    distrobox enter "$BOX" -- env \
        DOTNET_ROOT="$HOME/.dotnet" DOTNET_CLI_TELEMETRY_OPTOUT=1 \
        PATH="$HOME/.dotnet:$HOME/.local/node/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin" \
        bash -c "$1"
}

if [ -f /etc/os-release ] && ! grep -qi steamos /etc/os-release; then
    warn "This doesn't look like SteamOS; continuing anyway."
fi
command -v distrobox > /dev/null || { echo "distrobox is required (it ships with SteamOS 3.5+)." >&2; exit 1; }

mkdir -p "$OS_HOME"/{scanner/{app,data,config},ai,whisper/{bin,models},ollama,bin,build}

# ----------------------------------------------------------------
step "Distrobox '$BOX' (Debian trixie)"
if ! distrobox list 2>/dev/null | awk -F'|' '{gsub(/ /,"",$2); print $2}' | grep -qx "$BOX"; then
    distrobox create --yes --name "$BOX" --image "$BOX_IMAGE"
fi
inbox 'set -e
PKGS="build-essential cmake git curl ca-certificates xz-utils zstd pkg-config jq openssl ffmpeg
 rtl-sdr librtlsdr-dev multimon-ng libitpp-dev libsndfile1-dev libusb-1.0-0-dev libncurses-dev
 libpulse-dev libasound2-dev libcodec2-dev libgomp1 libicu-dev
 libvulkan-dev glslc spirv-headers mesa-vulkan-drivers vulkan-tools"
missing=$(for p in $PKGS; do dpkg -s "$p" >/dev/null 2>&1 || echo "$p"; done)
if [ -n "$missing" ]; then
  sudo apt-get update -qq
  sudo DEBIAN_FRONTEND=noninteractive apt-get install -y -qq $missing >/dev/null
fi'
ok "Box packages installed."

# ----------------------------------------------------------------
step ".NET $DOTNET_CHANNEL SDK and Node $NODE_VERSION (user-local)"
if ! inbox 'dotnet --list-sdks 2>/dev/null | grep -q "^10\."'; then
    curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$OS_HOME/build/dotnet-install.sh"
    inbox "bash '$OS_HOME/build/dotnet-install.sh' --channel $DOTNET_CHANNEL --install-dir '$HOME/.dotnet' >/dev/null"
fi
ok "dotnet $(inbox 'dotnet --version')"
if ! inbox "node --version 2>/dev/null | grep -q '^v${NODE_VERSION%%.*}\.'"; then
    curl -fsSL "https://nodejs.org/dist/v$NODE_VERSION/node-v$NODE_VERSION-linux-x64.tar.xz" -o "$OS_HOME/build/node.tar.xz"
    rm -rf "$HOME/.local/node" && mkdir -p "$HOME/.local/node"
    tar -xJf "$OS_HOME/build/node.tar.xz" -C "$HOME/.local/node" --strip-components=1
fi
ok "node $(inbox 'node --version')"

# ----------------------------------------------------------------
if [ "$SKIP_BUILD_TOOLS" = false ]; then
    step "Radio decoders (mbelib + dsd-fme)"
    inbox "set -e
B='$OS_HOME/build'
if ! ldconfig -p | grep -q libmbe; then
  [ -d \"\$B/mbelib\" ] || git clone --quiet https://github.com/szechyjs/mbelib.git \"\$B/mbelib\"
  rm -rf \"\$B/mbelib/build\"
  cmake -S \"\$B/mbelib\" -B \"\$B/mbelib/build\" -DCMAKE_POLICY_VERSION_MINIMUM=3.5 >/dev/null
  make -C \"\$B/mbelib/build\" -j\$(nproc) >/dev/null
  sudo make -C \"\$B/mbelib/build\" install >/dev/null && sudo ldconfig
fi
if ! command -v dsd-fme >/dev/null; then
  [ -d \"\$B/dsd-fme\" ] || git clone --quiet https://github.com/lwvmobile/dsd-fme.git \"\$B/dsd-fme\"
  rm -rf \"\$B/dsd-fme/build\"
  cmake -S \"\$B/dsd-fme\" -B \"\$B/dsd-fme/build\" -DCMAKE_POLICY_VERSION_MINIMUM=3.5 >/dev/null
  make -C \"\$B/dsd-fme/build\" -j\$(nproc) >/dev/null
  sudo make -C \"\$B/dsd-fme/build\" install >/dev/null && sudo ldconfig
fi"
    ok "dsd-fme: $(inbox 'command -v dsd-fme')"

    step "whisper.cpp $WHISPER_CPP_REF (Vulkan, for the Deck's AMD GPU)"
    if [ ! -x "$OS_HOME/whisper/bin/whisper-server" ] || [ "$(cat "$OS_HOME/whisper/VERSION" 2>/dev/null)" != "$WHISPER_CPP_REF-vulkan" ]; then
        inbox "set -e
SRC='$OS_HOME/build/whisper.cpp'
rm -rf \"\$SRC\"
git clone --quiet --depth 1 --branch '$WHISPER_CPP_REF' https://github.com/ggerganov/whisper.cpp.git \"\$SRC\"
cmake -S \"\$SRC\" -B \"\$SRC/build\" -DCMAKE_BUILD_TYPE=Release -DBUILD_SHARED_LIBS=OFF \
  -DWHISPER_BUILD_TESTS=OFF -DGGML_NATIVE=ON -DGGML_VULKAN=ON >/dev/null
cmake --build \"\$SRC/build\" --target whisper-cli whisper-server -j\$(nproc) >/dev/null
install -m 755 \"\$SRC/build/bin/whisper-cli\" \"\$SRC/build/bin/whisper-server\" '$OS_HOME/whisper/bin/'
install -m 755 \"\$SRC/models/download-ggml-model.sh\" '$OS_HOME/whisper/download-ggml-model.sh'
echo '$WHISPER_CPP_REF-vulkan' > '$OS_HOME/whisper/VERSION'"
    fi
    ok "whisper-server built."
fi

step "Whisper model '$WHISPER_MODEL'"
if [ ! -s "$OS_HOME/whisper/models/ggml-$WHISPER_MODEL.bin" ]; then
    bash "$OS_HOME/whisper/download-ggml-model.sh" "$WHISPER_MODEL" "$OS_HOME/whisper/models" >/dev/null
fi
ok "$(du -h "$OS_HOME/whisper/models/ggml-$WHISPER_MODEL.bin" | cut -f1) ggml-$WHISPER_MODEL.bin"
# OpenScanner's installed layout expects whisper/ beside app/.
ln -sfn "$OS_HOME/whisper" "$OS_HOME/scanner/whisper"

# ----------------------------------------------------------------
step "Building OpenScanner (client + server)"
inbox "set -e
cd '$REPO_ROOT/client' && npm ci --no-audit --no-fund --loglevel=error && npm run build >/dev/null
rm -rf '$OS_HOME/scanner/app.new' && mkdir -p '$OS_HOME/scanner/app.new/client'
dotnet publish '$REPO_ROOT/server/OpenScanner.Server' -c Release -r linux-x64 --self-contained true \
  -p:SkipFrontendBuild=true -o '$OS_HOME/scanner/app.new/server' -v quiet -nologo
cp -a '$REPO_ROOT/client/dist' '$OS_HOME/scanner/app.new/client/dist'"
rm -rf "$OS_HOME/scanner/app" && mv "$OS_HOME/scanner/app.new" "$OS_HOME/scanner/app"
ok "Published to $OS_HOME/scanner/app"

if [ ! -f "$OS_HOME/scanner/config/appsettings.json" ]; then
    cat > "$OS_HOME/scanner/config/appsettings.json" <<EOF
{
  "Transcription": { "Model": "$WHISPER_MODEL" }
}
EOF
fi

# ----------------------------------------------------------------
if [ "$SKIP_AI" = false ]; then
    step "Building OpenScanner.AIServer"
    [ -f "$AI_REPO/OpenScanner.AIServer.csproj" ] || { echo "AIServer repo not found at $AI_REPO (use --ai-repo)." >&2; exit 1; }
    inbox "set -e
rm -rf '$OS_HOME/ai/app.new'
dotnet publish '$AI_REPO/OpenScanner.AIServer.csproj' -c Release -r linux-x64 --self-contained true \
  -o '$OS_HOME/ai/app.new' -v quiet -nologo"
    rm -rf "$OS_HOME/ai/app" && mv "$OS_HOME/ai/app.new" "$OS_HOME/ai/app"
    ok "Published to $OS_HOME/ai/app"

    step "Ollama (LLM for incident extraction)"
    if [ ! -x "$OS_HOME/ollama/bin/ollama" ]; then
        curl -fsSL https://ollama.com/download/ollama-linux-amd64.tar.zst -o "$OS_HOME/build/ollama.tar.zst"
        inbox "tar --zstd -xf '$OS_HOME/build/ollama.tar.zst' -C '$OS_HOME/ollama'"
    fi
    ok "$("$OS_HOME/ollama/bin/ollama" --version 2>/dev/null | tail -n1 || echo installed)"
fi

# ----------------------------------------------------------------
step "Launch scripts and systemd user services"
install -m 755 "$SCRIPT_DIR"/{run-scanner.sh,run-ai.sh,run-ollama.sh,deck-launch.sh,start.sh,stop.sh,configure.sh} "$OS_HOME/bin/"
cat > "$OS_HOME/bin/env.sh" <<EOF
# Written by setup.sh; sourced by the run-*.sh scripts.
OS_HOME="$OS_HOME"
BOX="$BOX"
WHISPER_MODEL="$WHISPER_MODEL"
LLM_MODEL="$LLM_MODEL"
SCANNER_PORT=5212
AI_PORT=8090
EOF
UNIT_DIR="$HOME/.config/systemd/user"
mkdir -p "$UNIT_DIR"
for unit in "$SCRIPT_DIR"/*.service; do
    sed "s|@OS_HOME@|$OS_HOME|g" "$unit" > "$UNIT_DIR/$(basename "$unit")"
done
systemctl --user daemon-reload
# On demand only: deck-launch.sh (or start.sh) starts them and stops them on exit, so
# they are not enabled at login. Earlier versions of this script enabled them.
systemctl --user disable openscanner.service openscanner-ai.service openscanner-ollama.service >/dev/null 2>&1 || true
ok "Services installed (on demand): openscanner, openscanner-ai, openscanner-ollama."

step "Starting services"
# A re-run republished the apps; restart whatever is already running to pick them up.
systemctl --user try-restart openscanner-ollama.service openscanner-ai.service openscanner.service
"$OS_HOME/bin/start.sh"
if [ "$SKIP_AI" = false ]; then
    if ! "$OS_HOME/ollama/bin/ollama" list 2>/dev/null | grep -q "^${LLM_MODEL}\b"; then
        warn "Pulling $LLM_MODEL (one-time download)..."
        OLLAMA_HOST=127.0.0.1:11434 "$OS_HOME/ollama/bin/ollama" pull "$LLM_MODEL"
    fi
    "$OS_HOME/bin/configure.sh"
fi

cat <<EOF

$(printf '\033[1;32m')Done.$(printf '\033[0m')
  Dashboard:   http://127.0.0.1:5212/       (Deck UI: http://127.0.0.1:5212/deck)
  AI server:   http://127.0.0.1:8090/health

Next:
  1. Once, for the RTL-SDR:   sudo $SCRIPT_DIR/host-setup.sh   (then replug the dongle)
  2. Add to Steam:            $OS_HOME/bin/deck-launch.sh as a non-Steam game.
     In Game Mode set its controller layout to "Gamepad" (see docs/steamdeck.md).
  3. The services run only while the Steam shortcut is open. To run them from
     Desktop Mode instead:  $OS_HOME/bin/start.sh  /  $OS_HOME/bin/stop.sh
EOF
# Setup started the services to configure them; leave them off until they are launched.
"$OS_HOME/bin/stop.sh" --container >/dev/null
