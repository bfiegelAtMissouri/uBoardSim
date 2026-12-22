# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""How long LE Read Remote Features and Read Remote Version take when a central asks at once, as NimBLE does, against a data
packet sent at the same time. Usage: features_at_once.py RADIO_PORT BOARD_PORT (the board runs BleBoards)."""
import os, struct, sys, time, tty
from hci import Radio
r = Radio(sys.argv[1]); print("#", r.info())
board = os.open(sys.argv[2], os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK); tty.setraw(board); os.write(board, b"serve uB peer\n"); time.sleep(1)
r.cmd(0x0c03); r.cmd(0x0c01, bytes.fromhex("ffffffffffffff3f")); r.cmd(0x2001, struct.pack("<Q", 2)); r.cmd(0x200b, struct.pack("<BHHBB", 1, 96, 96, 0, 0)); r.cmd(0x200c, b"\1\0")
x = r.wait(lambda i: i[0] == "evt" and bytes.fromhex("6e5d4c3b2a1f0b9e554c3e7a01001d5b") in i[2], 8); peer = x[2][5:12]; r.cmd(0x200c, b"\0\0"); r.cmd(0x2001, struct.pack("<Q", 0xfffff & ~2))
for interval in (40, 40, 40, 80, 80, 12, 12):
    r.items.clear(); r.cmd(0x200d, struct.pack("<HHB", 96, 96, 0) + peer + struct.pack("<BHHHHHH", 0, interval, interval, 0, 400, 0, 0))
    x = r.wait(lambda i: i[0] == "evt" and i[2][0] == 0x3e and i[2][2] in (1, 0x0a), 5)
    if not x: print("no connection"); r.cmd(0x200e); continue
    h, t0 = struct.unpack_from("<H", x[2], 4)[0], x[1]
    r.write(struct.pack("<BHBH", 1, 0x2016, 2, h) + b"\2" + struct.pack("<HHHHBH", h, 7, 3, 4, 2, 247) + struct.pack("<BHBH", 1, 0x041d, 2, h)); out = []; end = time.time() + 1.2
    while time.time() < end:
        i = r.wait(lambda i: True, .05)
        if i: out.append(f"{((i[1] - t0) & 0xffffffff) / 1000:.1f} " + {"sent": "sent"}.get(i[0], i[0] + " " + i[2].hex()[:26]))
    print(f"interval {interval * 1.25} ms:", "; ".join(out)); r.cmd(0x0406, struct.pack("<HB", h, 0x13)); time.sleep(1.2)
r.cmd(0x0c03)
