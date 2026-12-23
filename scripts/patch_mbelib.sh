#!/bin/bash
# patch_mbelib.sh — replace the installed mbelib with one that doesn't click.
#
#   patch_mbelib.sh build   <work_dir>   fetch, patch and compile (service may be running)
#   patch_mbelib.sh install <work_dir>   put the compiled library in place (needs root)
#
# mbelib restarts the noise in digital voice (P25, DMR) with new phases every 20 ms,
# which is heard as crackling. patches/mbelib-continuous-noise.patch fixes that. The
# library is compiled here because no mbelib binary may be shipped; see
# THIRD-PARTY-NOTICES.md.
#
# Both steps do nothing when the patched library is already installed, or when
# dsd-fme isn't. <work_dir>/mbelib-original keeps the library that was replaced.
# apply_update.sh runs this on every install and update; install_mac.sh on macOS.
set -euo pipefail

STEP="${1:-}"
WORK="${2:-}"
case "$STEP" in build|install) ;; *) echo "Usage: $0 <build|install> <work_dir>" >&2; exit 2 ;; esac
[ -n "$WORK" ] || { echo "Usage: $0 <build|install> <work_dir>" >&2; exit 2; }

REPO="https://github.com/szechyjs/mbelib.git"
COMMIT="9a04ed5c78176a9965f3d43f7aa1b1f5330e771f"
PATCH="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/patches/mbelib-continuous-noise.patch"
SRC="$WORK/mbelib-patched"
MARKER="$WORK/mbelib-patched.installed"   # "<patch hash> <library hash>" of the last install

log() { echo "[mbelib] $*"; }
hash_of() { if command -v sha256sum > /dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1; }

DSD=$(command -v dsd-fme || true)
[ -n "$DSD" ] || { log "dsd-fme is not installed; nothing to patch"; exit 0; }

if [ "$(uname -s)" = Darwin ]; then
    NAME="libmbe.1.3.dylib"
    loaded_library() { otool -L "$DSD" | awk '/libmbe/ { print $1; exit }'; }
else
    NAME="libmbe.so.1.3"
    loaded_library() { ldd "$DSD" | awk '/libmbe/ && $3 ~ /^\// { print $3; exit }'; }
fi
BUILT="$SRC/build/$NAME"
TARGET="/usr/local/lib/$NAME"

PATCH_HASH=$(hash_of "$PATCH")
LOADED=$(loaded_library)
if [ -n "$LOADED" ] && [ -f "$LOADED" ] && [ -f "$MARKER" ] \
    && [ "$(cat "$MARKER")" = "$PATCH_HASH $(hash_of "$LOADED")" ]; then
    log "Already patched"
    exit 0
fi

if [ "$STEP" = build ]; then
    log "Building the patched library"
    rm -rf "$SRC"
    mkdir -p "$SRC"
    git -C "$SRC" init --quiet
    # The clone the decoders were first built from saves a download.
    git -C "$SRC" fetch --quiet "$WORK/mbelib" "$COMMIT" 2>/dev/null \
        || git -C "$SRC" fetch --quiet --depth 1 "$REPO" "$COMMIT"
    git -C "$SRC" -c advice.detachedHead=false checkout --quiet FETCH_HEAD
    git -C "$SRC" apply "$PATCH"
    # mbelib asks for a CMake policy version that CMake 4 refuses.
    cmake -S "$SRC" -B "$SRC/build" -DCMAKE_POLICY_VERSION_MINIMUM=3.5 \
        -DCMAKE_BUILD_TYPE=Release -DDISABLE_TEST=ON -Wno-dev -Wno-deprecated > /dev/null
    cmake --build "$SRC/build" --target mbe-shared > /dev/null
    [ -f "$BUILT" ] || { log "ERROR: the build produced no $NAME"; exit 1; }
    echo "$PATCH_HASH" > "$SRC/build/patch-hash"
    exit 0
fi

# Never install a leftover from an earlier patch or a build that failed.
if [ ! -f "$BUILT" ] || [ "$(cat "$SRC/build/patch-hash" 2>/dev/null)" != "$PATCH_HASH" ]; then
    log "ERROR: there is no finished build to install"
    exit 1
fi

if [ -f "$TARGET" ] && [ ! -f "$WORK/mbelib-original/$NAME" ]; then
    mkdir -p "$WORK/mbelib-original"
    cp -p "$TARGET" "$WORK/mbelib-original/$NAME"
fi
# Renamed into place, so a running dsd-fme keeps the file it has open.
mkdir -p "$(dirname "$TARGET")"
cp "$BUILT" "$TARGET.new"
chmod 755 "$TARGET.new"
mv -f "$TARGET.new" "$TARGET"
[ "$(uname -s)" = Darwin ] || ldconfig

LOADED=$(loaded_library)
if [ -z "$LOADED" ] || [ "$(hash_of "$LOADED")" != "$(hash_of "$TARGET")" ]; then
    log "ERROR: dsd-fme loads ${LOADED:-no mbelib}, not $TARGET"
    exit 1
fi
echo "$PATCH_HASH $(hash_of "$TARGET")" > "$MARKER"
rm -rf "$SRC"
log "Patched library installed"
