#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Adds a function to a CircuitPython symbol table, found in the image by its likeness to the same function elsewhere.

The function's body comes from an ELF file built with another ESP-IDF (an Arduino sketch's, for Espressif's Wi-Fi
libraries). Its calls and literal loads differ in the image, so the place is taken where the most bytes agree: it must
start with the same instruction, agree in at least 60%, and be the only such place.

usage: find_function_in_image.py ELF NM NAME IMAGE TABLE
"""
import json
import struct
import subprocess
import sys

from gen_circuitpython_symbols import APPLICATION_OFFSET, segments

LEAST = 0.6


def main():
    elf_path, nm, name, image_path, table_path = sys.argv[1:6]
    listing = subprocess.run([nm, "-S", "--defined-only", elf_path], capture_output=True, text=True, check=True).stdout
    start, size = next((int(p[0], 16), int(p[1], 16)) for p in map(str.split, listing.splitlines())
                       if 4 == len(p) and name == p[3])
    elf, image = open(elf_path, "rb").read(), open(image_path, "rb").read()
    program, count = struct.unpack_from("<I", elf, 28)[0], struct.unpack_from("<H", elf, 44)[0]
    body = None
    for index in range(count):
        _, offset, address, _, length = struct.unpack_from("<5I", elf, program + 32 * index)
        if address <= start < address + length:
            body = elf[offset + start - address:offset + start - address + size]
    places = []
    for address, length, offset in segments(image, APPLICATION_OFFSET):
        at = image.find(body[:3], offset, offset + length)
        while 0 <= at:
            alike = sum(a == b for a, b in zip(body, image[at:at + size])) / size
            if LEAST <= alike:
                places.append((address + at - offset, alike))
            at = image.find(body[:3], at + 1, offset + length)
    if 1 != len(places):
        sys.exit(f"{name}: {len(places)} places")
    address, alike = places[0]
    table = json.load(open(table_path))
    # Before the event bases and the small functions at the end, with the other functions; an old entry goes.
    symbols = [symbol for symbol in table["symbols"] if name != symbol[1]]
    symbols.insert(next(i for i, symbol in enumerate(symbols) if "WIFI_EVENT" == symbol[1]), [address, name, "", 0, size])
    table["symbols"] = symbols
    with open(table_path, "w") as file:
        json.dump(table, file, indent=0)
    print(f"{name}: 0x{address:08x}, {alike:.0%} alike")


if "__main__" == __name__:
    main()
