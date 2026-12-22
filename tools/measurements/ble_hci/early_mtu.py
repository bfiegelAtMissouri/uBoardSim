# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""A peripheral that asks for a longer MTU as soon as it is connected, as CircuitPython does, and a central with the Arduino
library, which takes "already exchanged" for a failure (BLEClient.cpp): which comes first?
Usage: early_mtu.py RADIO_PORT BOARD_PORT, with tools/bluetooth_radio on the first and BleBoards on the second."""
import os, struct, sys, time, tty
from hci import Radio
r = Radio(sys.argv[1]); print("#", r.info())
board = os.open(sys.argv[2], os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK); tty.setraw(board)
r.cmd(0x0c03); r.cmd(0x0c01, bytes.fromhex("ffffffffffffff3f")); r.cmd(0x2001, struct.pack("<Q", 0xfffff & ~2))
r.cmd(0x2006, struct.pack("<HHBBB6sBB", 160, 160, 0, 0, 0, bytes(6), 7, 0)); adv = b"\2\1\6" + b"\6\x09uB hc"; r.cmd(0x2008, bytes([len(adv)]) + adv.ljust(31, b"\0"))
for trial in range(12):
    wait = (0, 0, 5, 5, 20, 20, 40, 40, 60, 60, 100, 100)[trial]  # ms from the connection to the request
    try: os.read(board, 65536)
    except BlockingIOError: pass
    r.items.clear(); r.cmd(0x200a, b"\1"); os.write(board, b"connect uB hc\n")
    x = r.wait(lambda i: i[0] == "evt" and i[2][0] == 0x3e and i[2][2] in (1, 0x0a), 8)
    if not x: print("no connection"); continue
    h, t0 = struct.unpack_from("<H", x[2], 4)[0], x[1]
    time.sleep(wait / 1000); r.write(b"\2" + struct.pack("<HHHHBH", h, 7, 3, 4, 2, 256)); seen = []; end = time.time() + 2.5
    while time.time() < end:
        i = r.wait(lambda i: True, .05)
        if not i: continue
        if i[0] == "sent": seen.append(f"{(i[1]-t0)/1000:.1f} request to the controller")
        elif i[0] == "acl":
            seen.append(f"{(i[1]-t0)/1000:.1f} data {i[2][8:].hex()}")
            if i[2][8] == 2: r.acl(h, struct.pack("<HHBH", 3, 4, 3, 256))
        elif i[2][0] in (0x13, 0x05): seen.append(f"{(i[1]-t0)/1000:.1f} event {i[2].hex()}")
    try: said = os.read(board, 65536).decode("utf-8", "replace")
    except BlockingIOError: said = ""
    print(f"asked after {wait} ms:", "; ".join(e for e in seen if not e.startswith("-"))[:260]); print("   board:", " | ".join(l.strip() for l in said.splitlines() if "connect" in l and ">" not in l))
    r.cmd(0x0406, struct.pack("<HB", h, 0x13)); time.sleep(1.5)
r.cmd(0x0c03)
