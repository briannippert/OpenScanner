#!/bin/bash
# Runs OpenScanner with a DM-1701 as its receiver, on this computer only. PORT sets the port (8090); LISTEN=0.0.0.0
# lets other devices on the network open it. SDR=1 also uses the RTL-SDR dongles plugged into this computer.
set -euo pipefail
. "$(dirname "$0")/common.sh"

to_network_mode
adapter=$(radio_adapter)
wait_for "an address from the radio" host_address "$adapter"

# One public address from each range the radio asks for.
for address in 12.0.0.1 13.107.4.50 225.0.0.1; do
    if ip route get "$address" 2>/dev/null | grep -qw "dev $adapter"; then
        echo "Internet traffic to $address would go to the radio. Run scripts/dm1701/setup-network.sh first." >&2
        exit 1
    fi
done

cd "$(dirname "$0")/../../server/OpenScanner.Server"
dotnet build -c Release -v quiet
provider=DM1701
[ "${SDR:-0}" = 1 ] && provider=DM1701+RTL-SDR
export Radio__Provider=$provider DOTNET_ENVIRONMENT=Production ASPNETCORE_ENVIRONMENT=Production
echo "OpenScanner: http://localhost:${PORT:-8090}"
exec dotnet bin/Release/net10.0/OpenScanner.Server.dll --urls "http://${LISTEN:-127.0.0.1}:${PORT:-8090}"
