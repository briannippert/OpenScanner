#!/usr/bin/env bash
# Builds the DM-1701 firmware the app installs: RadioFoundry plus radiofoundry.patch, without the voice codec, which
# stays in the radio. Run it on Linux after changing the patch and commit the result.
#   firmware/build-firmware.sh [WORKDIR]
set -euo pipefail
. "$(dirname "$0")/common.sh"
WORK=${1:-$(mktemp -d)}/radiofoundry
get_source "$WORK"
cd "$WORK"
git apply "$HERE/radiofoundry.patch"
grep -q "\"patch\", \"$PATCH_ID\"" core/debuglink/debuglink.c || { echo "the patch doesn't report $PATCH_ID" >&2; exit 1; }
git submodule update -q --init --depth 1
sh tools/install-arm-toolchain.sh
make -C tests/host run-call run-usbaudio
# The commit's time, so the same source gives the same image
make BOARD=dm1701 RFOUNDRY_GIT_TIME="$(git show -s --format=%ct HEAD)" -j"$(nproc)"
rm -f "$HERE"/rfoundry-dm1701-*
python3 tools/release.py --board dm1701 --version "$PATCH_ID" --out "$WORK/dist"   # refuses an image with the codec
cp "$WORK/dist/"rfoundry-dm1701-* "$HERE/"
mkdir -p "$HERE/licenses"
cp LICENSE "$HERE/licenses/RadioFoundry.txt"
cp LICENSES/OFL-1.1.txt "$HERE/licenses/fonts-OFL-1.1.txt"
cp platform/stm32f4/LICENSE-STM32F4xx-HAL.txt "$HERE/licenses/"
for d in third_party/*/; do cp "$(find "$d" -maxdepth 1 -type f -name "LICENSE*" | head -1)" "$HERE/licenses/$(basename "$d").txt"; done
