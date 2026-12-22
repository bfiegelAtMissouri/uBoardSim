# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Prints m328_audit.c's results. Usage: decode.py audit.bin NAMES, where NAMES is src/UBoardSim.Core/Devices/atmega328p.names"""
import re, sys
data = open(sys.argv[1], "rb").read(); names = {}
for line in open(sys.argv[2]):
    if m := re.match(r"^(\w+)\s+_SFR_(IO|MEM)8\s*\(0x([0-9A-Fa-f]+)\)", line): names.setdefault(int(m[3], 16) + (0x20 if "IO" == m[2] else 0), m[1])
print("done" if 0x55 == data[0x2B0] else "NOT DONE")
for i in range(0xE0):
    address = 0x20 + i; start, ones, zeros = data[i], data[0xE0 + i], data[0x1C0 + i]
    if address not in names and 0 == start == ones == zeros: continue
    print(f"0x{address:02X} {names.get(address, '-'):8s} start {start:02X}" + ("" if 0xEE == ones == zeros else f"  after 0xFF {ones:02X}  after 0 {zeros:02X}"))
wide = data[0x2A0:0x2AC]
print("16-bit 0x1234:", ", ".join(f"{n} {wide[2*i+1]:02X}{wide[2*i]:02X}" for i, n in enumerate(("TCNT1", "ICR1", "OCR1A", "OCR1B"))), f"; OCR1AH alone 0x56: OCR1AH {wide[8]:02X} OCR1AL {wide[9]:02X}; ICR1 in mode 14 0x789A: {wide[11]:02X}{wide[10]:02X}")
