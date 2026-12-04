#!/bin/bash
# host-setup.sh — one-time host changes for the RTL-SDR on SteamOS. Run with sudo.
#
# Both files live in /etc, which SteamOS keeps across system updates:
#   - a udev rule that gives the logged-in user access to RTL2832U dongles
#   - a blacklist for the kernel's DVB-T driver, which otherwise claims the dongle
set -euo pipefail
[ "$(id -u)" = 0 ] || { echo "Run with sudo: sudo $0" >&2; exit 1; }

cat > /etc/udev/rules.d/20-rtlsdr.rules <<'RULES'
# RTL2832U-based SDR dongles (Realtek reference IDs + common RTL-SDR Blog / Nooelec variants)
SUBSYSTEM=="usb", ATTRS{idVendor}=="0bda", ATTRS{idProduct}=="2832", MODE="0660", TAG+="uaccess"
SUBSYSTEM=="usb", ATTRS{idVendor}=="0bda", ATTRS{idProduct}=="2838", MODE="0660", TAG+="uaccess"
RULES

cat > /etc/modprobe.d/blacklist-rtlsdr.conf <<'CONF'
blacklist dvb_usb_rtl28xxu
blacklist rtl2832
blacklist rtl2830
CONF

udevadm control --reload-rules
udevadm trigger --subsystem-match=usb
# Unload the DVB driver now if it already grabbed a plugged-in dongle.
modprobe -r dvb_usb_rtl28xxu 2>/dev/null || true
echo "Done. Unplug and replug the RTL-SDR, then check it with:"
echo "  distrobox enter openscanner -- rtl_test -t"
