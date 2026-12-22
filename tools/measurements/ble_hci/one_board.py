# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""What a controller answers, by itself: every command of the Bluetooth LE host's start-up and the errors of commands given
wrongly or out of turn. Usage: one_board.py PORT > measured_BOARD.txt, with tools/bluetooth_radio on the board."""
import sys, struct
# Not given: Read Authenticated Payload Timeout (0x0C7B) without its parameter, which resets the ESP32-S3.
from hci import Radio
r = Radio(sys.argv[1]); print("#", r.info())
def c(name, op, p=b"", quiet=False):
    e, us = r.cmd(op, p)
    print(f"{op:04x} {name:42s} {p.hex() or '-':24s} -> {e.hex() if e else 'nothing'} {us} us")
    while x := r.wait(lambda i: i[0] in ("evt", "acl"), .01): print("     also", x[0], x[2].hex())
    return e
c("Reset", 0x0c03)
for n, op in [("Read Local Version", 0x1001), ("Read Local Supported Commands", 0x1002), ("Read Local Supported Features", 0x1003), ("Read Local Extended Features", 0x1004), ("Read Buffer Size", 0x1005),
              ("LE Read Buffer Size", 0x2002), ("LE Read Local Supported Features", 0x2003), ("LE Read Advertising Channel Tx Power", 0x2007), ("LE Read Filter Accept List Size", 0x200f),
              ("LE Read Supported States", 0x201c), ("LE Rand", 0x2018), ("LE Read Suggested Default Data Length", 0x2023), ("LE Read Resolving List Size", 0x202a), ("LE Read Maximum Data Length", 0x202f),
              ("LE Read Maximum Advertising Data Length", 0x203a), ("LE Read Number of Advertising Sets", 0x203b), ("LE Read Periodic Advertiser List Size", 0x204a), ("LE Read Transmit Power", 0x204b),
              ("LE Read RF Path Compensation", 0x204c), ("LE Read Buffer Size v2", 0x2060), ("Read LE Host Support", 0x0c6c)]:
    c(n, op)
print("# encryption: the zero key and block, and FIPS-197's example (both least significant octet first)")
c("LE Encrypt", 0x2017, bytes(32)); c("LE Encrypt", 0x2017, bytes(range(15, -1, -1)) + bytes.fromhex("ffeeddccbbaa99887766554433221100"))
print("# settings")
c("Set Event Mask", 0x0c01, bytes.fromhex("908800020080003d")); c("Set Event Mask Page 2", 0x0c63, bytes.fromhex("0000800000000000")); c("LE Set Event Mask", 0x2001, bytes.fromhex("ffffff7f00000000"))
c("Host Buffer Size", 0x0c33, struct.pack("<HBHH", 255, 0, 24, 0)); c("Set Controller To Host Flow Control", 0x0c31, b"\1"); c("LE Write Suggested Default Data Length", 0x2024, struct.pack("<HH", 251, 2120)); c("LE Set Default PHY", 0x2031, b"\0\3\3")
c("LE Set Resolvable Private Address Timeout", 0x202e, struct.pack("<H", 900)); c("LE Set Address Resolution Enable", 0x202d, b"\1"); c("LE Set Address Resolution Enable", 0x202d, b"\0")
c("LE Write RF Path Compensation", 0x204d, bytes(4)); c("LE Set Host Feature", 0x2074, b"\x20\1")
print("# wrong lengths, unknown commands, out of turn")
c("LE Set Random Address, short", 0x2005, b"\1\2"); c("LE unknown", 0x20ff); c("unknown group", 0x3801); c("Inquiry", 0x0401, bytes(5)); c("Read RSSI, no connection", 0x1405, b"\0\0"); c("Disconnect, no connection", 0x0406, b"\0\0\x13")
c("LE Create Connection Cancel, none", 0x200e); c("LE Connection Update, none", 0x2013, struct.pack("<HHHHHHH", 0, 24, 40, 0, 400, 0, 0)); c("LE Read Remote Features, none", 0x2016, b"\0\0"); c("LE Read PHY, none", 0x2030, b"\0\0")
c("LE Set Advertising Enable, random address not set", 0x2006, struct.pack("<HHBBB6sBB", 160, 160, 0, 1, 0, bytes(6), 7, 0)); c("  enable", 0x200a, b"\1"); c("  disable", 0x200a, b"\0")
c("LE Set Advertising Parameters, interval too short", 0x2006, struct.pack("<HHBBB6sBB", 16, 16, 0, 0, 0, bytes(6), 7, 0)); c("LE Set Advertising Parameters, no channel", 0x2006, struct.pack("<HHBBB6sBB", 160, 160, 0, 0, 0, bytes(6), 0, 0)); c("LE Set Advertising Parameters, min above max", 0x2006, struct.pack("<HHBBB6sBB", 200, 160, 0, 0, 0, bytes(6), 7, 0))
c("LE Set Advertising Parameters", 0x2006, struct.pack("<HHBBB6sBB", 160, 160, 0, 0, 0, bytes(6), 7, 0)); c("LE Set Advertising Data", 0x2008, b"\3\2\1\6" + bytes(28)); c("LE Set Advertising Data, too long", 0x2008, b"\x20" + bytes(31))
c("LE Set Advertising Enable", 0x200a, b"\1"); c("  again", 0x200a, b"\1"); c("  parameters meanwhile", 0x2006, struct.pack("<HHBBB6sBB", 160, 160, 0, 0, 0, bytes(6), 7, 0)); c("  random address meanwhile", 0x2005, bytes.fromhex("0102030405c6")); c("  an extended command", 0x2039, b"\0\0"); c("  disable", 0x200a, b"\0"); c("  disable again", 0x200a, b"\0")
c("LE Set Scan Parameters, window above interval", 0x200b, struct.pack("<BHHBB", 1, 16, 32, 0, 0)); c("LE Set Scan Parameters", 0x200b, struct.pack("<BHHBB", 0, 160, 16, 0, 0)); c("LE Set Scan Enable", 0x200c, b"\0\0"); c("  extended scan parameters after legacy ones", 0x2041, struct.pack("<BBBBHH", 0, 0, 1, 0, 96, 48))
print("# extended commands after a reset"); c("Reset", 0x0c03)
c("LE Set Extended Advertising Parameters", 0x2036, struct.pack("<BH3s3sBBB6sBbBBBBB", 0, 0x13, b"\xa0\0\0", b"\xa0\0\0", 7, 0, 0, bytes(6), 0, 127, 1, 0, 1, 0, 0)); c("LE Set Extended Advertising Data", 0x2037, b"\0\3\1\3\2\1\6"); c("LE Set Extended Advertising Enable", 0x2039, struct.pack("<BBBHB", 1, 1, 0, 0, 0)); c("  a legacy command", 0x200a, b"\0"); c("  disable", 0x2039, b"\0\0"); c("  clear", 0x203d)
c("LE Set Extended Scan Parameters", 0x2041, struct.pack("<BBBBHH", 0, 0, 1, 0, 160, 16)); c("Reset", 0x0c03)
