# Shared by setup-network.sh and run.sh. Finds a DM-1701 running RadioFoundry by its USB strings.

# Prints the sysfs directory of the radio with the given USB product ID (0094 serial, 0096 network).
radio_usb() {
    local d
    for d in /sys/bus/usb/devices/*; do
        [ "$(cat "$d/idVendor" 2>/dev/null)" = 1fc9 ] || continue
        [ "$(cat "$d/idProduct" 2>/dev/null)" = "$1" ] || continue
        [ "$(cat "$d/manufacturer" 2>/dev/null)" = RadioFoundry ] || continue
        echo "$d"
        return 0
    done
    return 1
}

# Prints the name of the radio's network adapter.
radio_adapter() {
    local usb net
    usb=$(radio_usb 0096) || return 1
    for net in "$usb"/*/net/*; do
        [ -e "$net" ] && basename "$net" && return 0
    done
    return 1
}

# Prints the address the radio gave this computer (13.x.y.z) on the given adapter.
host_address() {
    ip -4 -o addr show dev "$1" | sed -nE 's/.* inet (13\.[0-9.]+).*/\1/p' | head -1
}

# Switches a radio in USB serial mode to network mode, and waits for its adapter.
to_network_mode() {
    radio_adapter >/dev/null && return 0
    local usb tty
    usb=$(radio_usb 0094) || { echo "No DM-1701 running RadioFoundry found on USB." >&2; return 1; }
    tty=$(basename "$(ls -d "$usb"/*/tty/* 2>/dev/null | head -1)")
    [ -n "$tty" ] || { echo "The radio has no serial port yet. Try again in a few seconds." >&2; return 1; }
    echo "Switching the radio to USB network mode"
    python3 "$(dirname "${BASH_SOURCE[0]}")/usb_network.py" "/dev/$tty" || return 1
    wait_for "the radio's network adapter" radio_adapter
}

# wait_for WHAT COMMAND...: up to 15 s.
wait_for() {
    local what=$1 i
    shift
    for i in $(seq 30); do
        [ -n "$("$@" 2>/dev/null)" ] && return 0
        sleep 0.5
    done
    echo "Timed out waiting for $what." >&2
    return 1
}
