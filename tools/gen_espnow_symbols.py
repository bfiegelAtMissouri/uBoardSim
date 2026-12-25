#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Adds ESP-NOW's functions to the symbol table kept for a CircuitPython release (gen_circuitpython_symbols.py) without a build of it.

The functions come linked from Espressif's published libraries, of the version that the release's ESP-IDF names (its
components/esp_wifi/lib submodule, repository esp32-wifi-lib). Each function's code is linked alone here, then looked for in the release
image with the operands of its calls and literal loads left open. Functions whose code is otherwise the same are told apart by their order,
which is the library's.

usage: gen_espnow_symbols.py LIBRARY_DIR RELEASE_IMAGE TOOL_PREFIX TABLE
  LIBRARY_DIR    the folder with libespnow.a and libnet80211.a for the ESP32-S3
  RELEASE_IMAGE  the release's full flash image (.bin)
  TOOL_PREFIX    the toolchain's path up to and with xtensa-esp32s3-elf-
  TABLE          the .addrinfo file to add to
"""
import json
import re
import struct
import subprocess
import sys
import tempfile

# In the library's order.
ESP_NOW = ["esp_now_init", "esp_now_deinit", "esp_now_register_recv_cb", "esp_now_unregister_recv_cb", "esp_now_register_send_cb",
           "esp_now_unregister_send_cb", "esp_now_send", "esp_now_add_peer", "esp_now_del_peer", "esp_now_mod_peer"]
OTHERS = ["esp_wifi_set_channel"]
ROM = {"memcpy": 0x400011F4, "memset": 0x400011E8, "memcmp": 0x4000120C}


def link(folder, tools, output):
    """Links the functions, with an address nearby for each symbol the two libraries lack."""
    places = {}
    while True:
        wanted = [part for name in ESP_NOW + OTHERS for part in ("-u", name)]
        given = [f"--defsym={name}={address:#x}" for name, address in places.items()]
        result = subprocess.run([tools + "ld", "-relax", "--gc-sections", "-Ttext=0x42010000", "-Tdata=0x3fc90000",
                                 "-Trodata-segment=0x3c100000", "-e", ESP_NOW[0], *wanted, *given, folder + "/libespnow.a",
                                 folder + "/libnet80211.a", "-o", output], capture_output=True, text=True, check=False)
        lacking = set(re.findall(r"undefined reference to `([^']+)'", result.stderr)) - set(places)
        if not lacking:
            return
        for name in lacking:
            places[name] = ROM.get(name, 0x3FC80000 if name.startswith(("g_", "s_")) else 0x42030000)


def pattern(tools, elf, address, size):
    """The code of a function as a regular expression."""
    listing = subprocess.run([tools + "objdump", "-d", f"--start-address={address}", f"--stop-address={address + size}", elf],
                             capture_output=True, text=True, check=True).stdout
    code = b""
    for match in re.finditer(r"^\s*[0-9a-f]+:\s+([0-9a-f]+)\s+(\S+)", listing, re.M):
        word, name = bytes.fromhex(match[1])[::-1], match[2]
        if "l32r" == name:
            code += re.escape(word[:1]) + b".."
        elif re.fullmatch(r"call\d+", name):
            code += b"[" + b"".join(re.escape(bytes([word[0] & 0x3F | n << 6])) for n in range(4)) + b"].."
        else:
            code += re.escape(word)
    return b"(?=(" + code + b"))"


def main():
    folder, release, tools, table = sys.argv[1:5]
    image = open(release, "rb").read()
    segments, at = [], 0x10018
    for _ in range(image[0x10001]):
        start, size = struct.unpack_from("<II", image, at)
        segments.append((start, image[at + 8:at + 8 + size]))
        at += 8 + size
    with tempfile.NamedTemporaryFile(suffix=".elf") as linked:
        link(folder, tools, linked.name)
        sizes = {}
        for line in subprocess.run([tools + "nm", "-S", "--defined-only", linked.name], capture_output=True, text=True, check=True).stdout.splitlines():
            parts = line.split()
            if 4 == len(parts):
                sizes[parts[3]] = (int(parts[0], 16), int(parts[1], 16))
        found, last = {}, 0
        for name in ESP_NOW + OTHERS:
            code = pattern(tools, linked.name, *sizes[name])
            places = [start + match.start() for start, data in segments if 0x42000000 <= start < 0x44000000
                      for match in re.finditer(code, data, re.S)]
            if name in OTHERS:
                last = 0
            places = [place for place in places if last <= place]
            # Each function begins right after the one before it.
            if not places or last and 12 < places[0] - last or name in OTHERS and 1 != len(places):
                sys.exit(f"{name} is not where it is expected: {[hex(place) for place in places]}")
            found[name] = places[0]
            last = places[0] + sizes[name][1]
    kept = json.load(open(table))
    kept["symbols"] = [symbol for symbol in kept["symbols"] if symbol[1] not in found]
    kept["symbols"] += [[address, name, "", 0, sizes[name][1]] for name, address in found.items()]
    with open(table, "w") as file:
        json.dump(kept, file, indent=0)


if "__main__" == __name__:
    main()
