# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""What a controller reports around connections, with times in ms: as a central to a board that runs tests/Sketches/BleBoards
("serve NAME"), then as a peripheral that the board connects to.
Usage: connection.py RADIO_PORT BOARD_PORT, with tools/bluetooth_radio on the first."""
import os, struct, sys, time, tty
from hci import Radio
r = Radio(sys.argv[1]); print("#", r.info())
board = os.open(sys.argv[2], os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK); tty.setraw(board)
def tell(line): os.write(board, (line + "\n").encode())
zero = [0]
def show(seconds, start=None):
    """Prints what the controller sends for a while; an MTU request is answered."""
    end = time.time() + seconds; handle = None
    while time.time() < end:
        x = r.wait(lambda i: True, .05)
        if not x or x[2][:3] == b"\x3e\x2b\x0d": continue
        if x[0] == "sent": continue
        if x[2] and x[2][0] == 0x3e and x[2][2] in (1, 0x0a) and x[2][3] == 0:
            handle = struct.unpack_from("<H", x[2], 4)[0]; zero[0] = x[1]
        print(f"  {((x[1] - zero[0]) & 0xffffffff) / 1000:9.3f} {x[0]} {x[2].hex()}")
        if x[0] == "acl" and len(x[2]) > 8 and x[2][8] == 2: r.acl(struct.unpack_from('<H', x[2])[0] & 0xfff, struct.pack("<HHBH", 3, 4, 3, 247))
    return handle
def setup(extra=0):
    r.cmd(0x0c03); r.cmd(0x0c01, bytes.fromhex("ffffffffffffff3f")); r.cmd(0x2001, struct.pack("<Q", 0xfffff & ~(1 << 1)))
    r.cmd(0x2024, struct.pack("<HH", 251, 2120))
def find(name):
    r.cmd(0x2001, struct.pack("<Q", 2)); r.cmd(0x200b, struct.pack("<BHHBB", 1, 96, 96, 0, 0)); r.cmd(0x200c, b"\1\0")
    x = r.wait(lambda i: i[0] == "evt" and i[2][:1] == b"\x3e" and name in i[2], 8); r.cmd(0x200c, b"\0\0"); r.items.clear(); r.cmd(0x2001, struct.pack("<Q", 0xfffff & ~(1 << 1)))
    return x[2][5:12] if x else None
tell("serve uB peer"); time.sleep(1); setup(); peer = find(bytes.fromhex("6e5d4c3b2a1f0b9e554c3e7a01001d5b"))
print("peer found" if peer else "no peer")
for least, most in ((24, 40), (80, 80), (6, 6)):
    print(f"# central: LE Create Connection, interval {least} to {most}; an MTU request at once; then remote version, features, PHY, RSSI; then an update to 60; then disconnect")
    r.items.clear(); print("  ", r.cmd(0x200d, struct.pack("<HHB", 96, 96, 0) + peer + struct.pack("<BHHHHHH", 0, least, most, 0, 400, 0, 0))[0].hex())
    x = r.wait(lambda i: i[0] == "evt" and i[2][0] == 0x3e and i[2][2] in (1, 0x0a), 5)
    if not x: print("  no connection"); r.cmd(0x200e); show(.5); continue
    zero[0] = x[1]; h = struct.unpack_from("<H", x[2], 4)[0]; print(f"      0.000 evt {x[2].hex()}")
    if x[2][3]: continue
    r.acl(h, struct.pack("<HHBH", 3, 4, 2, 247), 0); show(1)
    for op, p in ((0x041d, struct.pack("<H", h)), (0x2016, struct.pack("<H", h)), (0x2032, struct.pack("<HBBBH", h, 0, 2, 2, 0)), (0x1405, struct.pack("<H", h)), (0x2013, struct.pack("<HHHHHHH", h, 60, 60, 0, 400, 0, 0))):
        e, _ = r.cmd(op, p); print(f"  {op:04x} -> {e.hex() if e else None}"); show(1.2)
    print("  0406 ->", r.cmd(0x0406, struct.pack("<HB", h, 0x13))[0].hex()); show(.6); time.sleep(.5)
print("# peripheral: the board connects and lists the services (this host answers only the MTU request)")
setup(); r.cmd(0x2006, struct.pack("<HHBBB6sBB", 160, 160, 0, 0, 0, bytes(6), 7, 0)); adv = b"\2\1\6" + b"\6\x09uB hc"; r.cmd(0x2008, bytes([len(adv)]) + adv.ljust(31, b"\0")); r.cmd(0x200a, b"\1")
tell("connect uB hc"); show(6)
print("# peripheral: disconnects"); print("  ", r.cmd(0x0406, struct.pack("<HB", 0, 0x13))[0].hex()); show(1); r.cmd(0x0c03)
