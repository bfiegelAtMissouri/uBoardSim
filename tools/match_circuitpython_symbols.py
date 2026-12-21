#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes a CircuitPython image's symbol table for the Wi-Fi bridge from another board's table for the same release.

Two boards' images of one release hold the same functions a few bytes apart. For each function of the known table, this
script looks in the other image for the same bytes, whole function, within 4 KB of the same address, and takes the
nearest place. All functions of a segment must have moved by the same distance. An event base (a variable that points
to its name) is found by its name. It stops if anything is missing.

usage: match_circuitpython_symbols.py KNOWN_TABLE KNOWN_IMAGE OTHER_IMAGE BOARD OUTPUT
"""
import json
import struct
import sys

from gen_circuitpython_symbols import APPLICATION_OFFSET, EVENT_BASES, segments

REACH = 4096


def main():
    table_path, known_path, other_path, board, output = sys.argv[1:6]
    known, other = open(known_path, "rb").read(), open(other_path, "rb").read()
    known_layout, other_layout = segments(known, APPLICATION_OFFSET), segments(other, APPLICATION_OFFSET)

    def address_of(at):
        for start, size, offset in other_layout:
            if offset <= at < offset + size:
                return start + at - offset
        return None

    symbols, moves = [], {}
    for address, name, file, line, size in json.load(open(table_path))["symbols"]:
        if name in EVENT_BASES:
            text = other.find(b"\0" + name.encode() + b"\0") + 1
            pointers = []
            if 0 < text:
                value = struct.pack("<I", address_of(text))
                at = other.find(value)
                while 0 <= at:
                    if address_of(at) is not None and 0 == address_of(at) % 4:
                        pointers.append(address_of(at))
                    at = other.find(value, at + 1)
            # Code also keeps pointers to the name, in the instruction segment; the variable is in read-only data.
            pointers = [p for p in pointers if address >> 24 == p >> 24]
            if 1 != len(pointers):
                sys.exit(f"{name}: {len(pointers)} candidates")
            symbols.append([pointers[0], name, file, line, size])
            continue
        index = next(i for i, (start, length, _) in enumerate(known_layout) if start <= address < start + length)
        start, _, offset = known_layout[index]
        body = known[offset + address - start:offset + address - start + size]
        other_start, other_size, other_offset = other_layout[index]
        places = []
        at = other.find(body, other_offset, other_offset + other_size)
        while 0 <= at:
            moved = other_start + at - other_offset - address
            if REACH >= abs(moved):
                places.append(moved)
            at = other.find(body, at + 1, other_offset + other_size)
        if not places:
            sys.exit(f"{name}: not found")
        nearest = min(places, key=abs)
        moves.setdefault(index, set()).add(nearest)
        symbols.append([address + nearest, name, file, line, size])
    for index, distances in moves.items():
        if 1 != len(distances):
            sys.exit(f"segment {index}: functions moved by different distances {sorted(distances)}")
    print("moved by segment:", {hex(known_layout[i][0]): d.pop() for i, d in moves.items()})
    with open(output, "w") as file:
        json.dump({"version": 1, "mcu": "esp32s3", "source": "CircuitPython, " + board, "symbols": symbols}, file, indent=0)


if "__main__" == __name__:
    main()
