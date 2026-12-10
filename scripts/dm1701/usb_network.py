"""Switches a RadioFoundry radio on a serial port to USB network mode (debug link RADIO operation 25)."""
import os
import select
import struct
import sys
import time
import tty


def crc(data):
    c = 0xFFFF
    for b in data:
        c ^= b << 8
        for _ in range(8):
            c = ((c << 1) ^ 0x1021 if c & 0x8000 else c << 1) & 0xFFFF
    return c


body = struct.pack("<BBH", 0x0A, 1, 2) + bytes([25, 1])
fd = os.open(sys.argv[1], os.O_RDWR | os.O_NOCTTY)
tty.setraw(fd)
os.write(fd, b"\xa5\x5a" + body + struct.pack("<H", crc(body)))

reply, until = b"", time.time() + 2
while time.time() < until:
    if select.select([fd], [], [], 0.1)[0]:
        try:
            reply += os.read(fd, 256)
        except OSError:     # already re-enumerating
            sys.exit(0)
    at = reply.find(b"\xa5\x5a\x8a\x01")
    if at >= 0 and len(reply) > at + 6:
        status = reply[at + 6]
        sys.exit(0 if status == 0 else f"The radio refused network mode (status {status}).")
sys.exit("The radio didn't answer on its serial port.")
