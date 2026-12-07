#!/bin/bash
# Run once: gives the DM-1701's USB network adapter a NetworkManager profile that routes only the radio itself to it.
#
# Without this the radio's DHCP routes all of 12.0.0.0/8, 13.0.0.0/8 and 225.0.0.0/8 to the radio. Those hold real
# internet addresses (much of AWS and Azure is in 13.x), which then stop working, and on a DMR channel the radio may try
# to send that traffic over the air.
set -euo pipefail
. "$(dirname "$0")/common.sh"

PROFILE="OpenScanner DM-1701"

to_network_mode
adapter=$(radio_adapter)
wait_for "an address from the radio" host_address "$adapter"
host=$(host_address "$adapter")
radio=12.${host#13.}
mac=$(cat "/sys/class/net/$adapter/address")

# The adapter's MAC comes from the radio's chip ID, so it is the same after a restart and on every USB port.
nmcli -t -f NAME connection show | grep -qxF "$PROFILE" && nmcli connection delete "$PROFILE" >/dev/null
nmcli connection add type ethernet con-name "$PROFILE" ifname "*" \
    802-3-ethernet.mac-address "$mac" connection.autoconnect-priority 100 \
    ipv4.method auto ipv4.never-default yes ipv4.ignore-auto-routes yes ipv4.ignore-auto-dns yes \
    ipv4.routes "$radio/32" ipv6.method disabled >/dev/null
nmcli connection up "$PROFILE" ifname "$adapter" >/dev/null

echo "Radio at $radio, on $adapter. Its routes are now:"
ip route show dev "$adapter"
echo "Run this again if you change the radio's DMR ID: its address comes from the ID."
