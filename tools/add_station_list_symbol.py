#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Adds esp_wifi_ap_get_sta_list to a CircuitPython image's symbol table for the Wi-Fi bridge.

In ESP-IDF 5.5's libnet80211.a it is esp_wifi_sta_get_ap_info, which the table has, with the driver's command 9 in place of 8 (MOVI.N
a8, 9) and another function for the driver's task to run. The script looks in the image for that code, with every call and constant but
that one leading where the known function's lead, and stops unless there is one place.

usage: add_station_list_symbol.py TABLE IMAGE
"""
import json
import sys

from gen_circuitpython_symbols import APPLICATION_OFFSET, segments

KNOWN, WANTED = "esp_wifi_sta_get_ap_info", "esp_wifi_ap_get_sta_list"
KNOWN_COMMAND, WANTED_COMMAND = b"\x0c\x88\x82\x4a\x00", b"\x0c\x98\x82\x4a\x00"


def instructions(code):
    """The offset of each instruction: a first byte whose low 4 bits are 8 or more starts a 2-byte one."""
    at = 0
    while len(code) > at:
        yield at
        at += 2 if 8 <= code[at] & 15 else 3


def resolved(code, address):
    """The code with each L32R's and CALL8's target in place of its offset, but the L32R's after the command."""
    found, commanded = [], False
    for at in instructions(code):
        length = 2 if 8 <= code[at] & 15 else 3
        word, pc = int.from_bytes(code[at:at + length], "little"), address + at
        if 1 == word & 15:
            found.append("the function to run" if commanded else ("L32R", word >> 4 & 15, ((pc + 3) & ~3) + ((word >> 8) - 0x10000) * 4))
        elif 5 == word & 15:
            offset = word >> 6
            found.append(("CALL", word >> 4 & 3, (pc & ~3) + 4 + (offset - (offset >> 17 << 18)) * 4))
        else:
            found.append(word)
            commanded = commanded or word in (0x880C, 0x980C)
    return found


def main():
    table_path, image_path = sys.argv[1:]
    table, image = json.load(open(table_path)), open(image_path, "rb").read()
    address, size = next((entry[0], entry[4]) for entry in table["symbols"] if KNOWN == entry[1])
    start, length, offset = next(part for part in segments(image, APPLICATION_OFFSET) if part[0] <= address < part[0] + part[1])
    segment = image[offset:offset + length]
    code = segment[address - start:address - start + size]
    if 1 != code.count(KNOWN_COMMAND):
        sys.exit(f"{KNOWN} is not as expected")
    wanted = resolved(code.replace(KNOWN_COMMAND, WANTED_COMMAND), address)
    command_at, places, at = code.index(KNOWN_COMMAND), [], segment.find(WANTED_COMMAND)
    while 0 <= at:
        place = at - command_at
        if resolved(segment[place:place + size], start + place) == wanted:
            places.append(start + place)
        at = segment.find(WANTED_COMMAND, at + 1)
    if 1 != len(places):
        sys.exit(f"{WANTED}: {len(places)} places")
    print(f"{WANTED}: {places[0]:#x}")
    table["symbols"] = [entry for entry in table["symbols"] if WANTED != entry[1]] + [[places[0], WANTED, "", 0, size]]
    with open(table_path, "w") as file:
        json.dump(table, file, indent=0)


if "__main__" == __name__:
    main()
