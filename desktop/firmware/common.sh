# The RadioFoundry version the app installs, and the number of our changes to it (patch= in the firmware's VERSION,
# core/debuglink/debuglink.c in radiofoundry.patch). Raise the number in both places when the patch changes.
COMMIT=a4b7d594fcb15f3c8d8ff6f99311c251f1bcf783
PATCH_ID=openscanner-1
HERE=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)

get_source() { # DIR
  git clone -q https://github.com/RadioFoundry/RadioFoundry.git "$1"
  git -C "$1" -c advice.detachedHead=false checkout -q "$COMMIT"
}
