# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""The computer's side of S3Usb: python3 host.py PORT FILE, started 4 s after the board. Sends 200 bytes when the sketch asks."""

import os
import select
import sys
import time
import tty

port = os.open(sys.argv[1], os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK)
tty.setraw(port)
received = b""
sent = False
end = time.time() + 12
while time.time() < end and b"\nend" not in received:
    if select.select([port], [], [], 0.05)[0]:
        received += os.read(port, 4096)
    if b"send\r\n" in received and not sent:
        sent = True
        os.write(port, bytes(range(1, 201)))
with open(sys.argv[2], "wb") as file:
    file.write(received)
