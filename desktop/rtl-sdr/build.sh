#!/usr/bin/env bash
# Gets the rtl-sdr programs the app ships (RTL-SDR Blog's version, which also knows the V4 dongle).
#   rtl-sdr/build.sh OUTDIR
# Windows gets RTL-SDR Blog's own build. Linux and macOS build the same sources with libusb inside, so nothing has to be
# installed; that needs a C compiler and make. The sources go along because the GPL and LGPL ask for them.
set -euo pipefail
RTL_TAG=V1.4.1
RTL_COMMIT=67d4a4ed54e964be128a69c05bf95625a16c52d2
RTL_WINDOWS_SHA256=33d843f872ff317a43cb95300d011aa44a78ca9cfc1578f40a9b91fa90b88ea5
LIBUSB=1.0.30       # also what RTL-SDR Blog's Windows build contains
LIBUSB_SHA256=fea36f34f9156400209595e300840767ab1a385ede1dc7ee893015aea9c6dbaf
PROGRAMS="rtl_sdr rtl_fm rtl_test"

mkdir -p "$1/bin" "$1/licenses"; OUT=$(cd "$1" && pwd)
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT
cd "$WORK"

sha256() { if command -v sha256sum > /dev/null; then sha256sum "$1"; else shasum -a 256 "$1"; fi | cut -d' ' -f1; }
get() { # URL FILE SHA256
  curl -fsSL --retry 3 -o "$2" "$1"
  [ "$(sha256 "$2")" = "$3" ] || { echo "$1 is not the expected file" >&2; exit 1; }
}

git clone -q --depth 1 --branch "$RTL_TAG" https://github.com/rtlsdrblog/rtl-sdr-blog.git rtl-sdr 2> /dev/null
[ "$(git -C rtl-sdr rev-parse HEAD)" = "$RTL_COMMIT" ] || { echo "rtl-sdr-blog $RTL_TAG is not the expected commit" >&2; exit 1; }
get "https://github.com/libusb/libusb/releases/download/v$LIBUSB/libusb-$LIBUSB.tar.bz2" libusb.tar.bz2 "$LIBUSB_SHA256"
tar -xjf libusb.tar.bz2

git -C rtl-sdr archive --format=tar.gz --prefix="rtl-sdr-blog-$RTL_TAG/" -o "$OUT/licenses/rtl-sdr-blog-$RTL_TAG.tar.gz" HEAD
cp libusb.tar.bz2 "$OUT/licenses/libusb-$LIBUSB.tar.bz2"
cp rtl-sdr/COPYING "$OUT/licenses/rtl-sdr-GPL-2.0.txt"
cp "libusb-$LIBUSB/COPYING" "$OUT/licenses/libusb-LGPL-2.1.txt"

case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*)
    get "https://github.com/rtlsdrblog/rtl-sdr-blog/releases/download/$RTL_TAG/Release.zip" release.zip "$RTL_WINDOWS_SHA256"
    python -m zipfile -e release.zip .
    for p in $PROGRAMS; do cp "x64/$p.exe" "$OUT/bin/"; done
    cp x64/rtlsdr.dll "$OUT/bin/"
    exit ;;
  Darwin) SYSTEM_LIBS="-framework IOKit -framework CoreFoundation -framework Security"; USB_OPTIONS= ;;
  *) SYSTEM_LIBS=; USB_OPTIONS=--disable-udev ;;
esac

# shellcheck disable=SC2086
(cd "libusb-$LIBUSB" && ./configure --quiet --disable-shared --enable-static $USB_OPTIONS && make -s -j4 -C libusb)
cd rtl-sdr/src
for p in $PROGRAMS; do
  # shellcheck disable=SC2086
  ${CC:-cc} -O2 -w -DDETACH_KERNEL_DRIVER=1 -I../include -I"$WORK/libusb-$LIBUSB/libusb" -o "$OUT/bin/$p" \
    $p.c convenience/convenience.c librtlsdr.c tuner_*.c "$WORK/libusb-$LIBUSB/libusb/.libs/libusb-1.0.a" \
    -lpthread -lm $SYSTEM_LIBS
done
