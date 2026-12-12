#!/usr/bin/env bash
# Makes RadioFoundry's flashing tool into one program for the system this runs on, as its own releases do.
#   firmware/build-flasher.sh OUTDIR        needs git and Python 3.9 through 3.14
set -euo pipefail
. "$(dirname "$0")/common.sh"
mkdir -p "$1"; OUT=$(cd "$1" && pwd)
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
get_source "$WORK/radiofoundry"
"${PYTHON:-$(command -v python3 || command -v python)}" -m venv "$WORK/venv"
PY=$WORK/venv/bin/python; [ -x "$PY" ] || PY=$WORK/venv/Scripts/python.exe
cd "$WORK/radiofoundry"
"$PY" -m pip install -q pyinstaller==6.16.0 ./tools/rfoundry
SEP=$("$PY" -c 'import os; print(os.pathsep)')
"$PY" -m PyInstaller --onefile --clean --log-level WARN --name rfoundry --paths tools/rfoundry --distpath "$WORK/dist" \
  --collect-binaries libusb_package --collect-data certifi --hidden-import usb.backend.libusb1 \
  --add-data "tools/rfoundry/rfoundry/codec_maps${SEP}rfoundry/codec_maps" \
  --add-data "tools/rfoundry/rfoundry/registry.json${SEP}rfoundry" \
  tools/rfoundry/rfoundry/__main__.py
cp "$WORK"/dist/rfoundry* "$OUT/"
"$OUT/rfoundry" --version
