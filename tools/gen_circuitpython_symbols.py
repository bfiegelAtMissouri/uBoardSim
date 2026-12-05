#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes the symbol table the Wi-Fi bridge needs for a CircuitPython release image, from a build of the same source.

CircuitPython's releases do not publish their ELF files. A build of the release's tag with the same ESP-IDF places
its code at the same addresses; this script takes each function the bridge hooks or calls from the build's
firmware.elf, keeps it only if its first bytes (up to 24) are the same in the release image, and writes the table as
FluidNC-style .addrinfo JSON ([address, name, file, line, size] for each symbol).

usage: gen_circuitpython_symbols.py BUILD_DIR RELEASE_IMAGE NM OUTPUT
  BUILD_DIR      ports/espressif/build-<board> after `make BOARD=<board>`
  RELEASE_IMAGE  the release's full flash image (.bin)
  NM             the toolchain's xtensa-esp32s3-elf-nm
  OUTPUT         the .addrinfo file to write
"""
import json
import struct
import subprocess
import sys

FUNCTIONS = [
    "esp_wifi_internal_reg_rxcb", "esp_wifi_internal_tx", "esp_wifi_internal_tx_by_ref",
    "esp_wifi_internal_free_rx_buffer", "sys_arch_mbox_fetch", "malloc", "free", "esp_wifi_connect",
    "esp_wifi_disconnect", "esp_wifi_sta_get_ap_info", "esp_event_post", "esp_wifi_scan_start", "esp_wifi_scan_stop",
    "esp_wifi_scan_get_ap_num", "esp_wifi_scan_get_ap_records", "esp_wifi_scan_get_ap_record", "esp_wifi_clear_ap_list",
    "esp_wifi_sta_get_rssi", "esp_wifi_set_config", "esp_wifi_stop",
]
# Variables holding the address of an event base's name.
EVENT_BASES = ["WIFI_EVENT", "IP_EVENT"]
APPLICATION_OFFSET = 0x10000


def segments(image, offset):
    """(load address, size, file offset) of each segment of the application image at offset."""
    count = image[offset + 1]
    at = offset + 24
    found = []
    for _ in range(count):
        address, size = struct.unpack_from("<II", image, at)
        found.append((address, size, at + 8))
        at += 8 + size
    return found


def main():
    build, release_path, nm, output = sys.argv[1:5]
    release = open(release_path, "rb").read()
    ours = open(build + "/firmware.bin", "rb").read()
    layout = segments(release, APPLICATION_OFFSET)

    def file_offset(address):
        for start, size, at in layout:
            if start <= address < start + size:
                return at + address - start
        return None

    addresses, sizes = {}, {}
    listing = subprocess.run([nm, "-S", "--defined-only", build + "/firmware.elf"], capture_output=True, text=True,
                             check=True).stdout
    for line in listing.splitlines():
        parts = line.split()
        if 4 == len(parts):
            addresses.setdefault(parts[3], int(parts[0], 16))
            sizes.setdefault(parts[3], int(parts[1], 16))

    symbols = []
    for name in FUNCTIONS:
        if name not in addresses:
            print("not in this build:", name, file=sys.stderr)
            continue
        address = addresses[name]
        at = file_offset(address)
        length = min(sizes[name], 24)
        if at is None or ours[at:at + length] != release[at:at + length]:
            print("differs from the release:", name, file=sys.stderr)
            continue
        symbols.append([address, name, "", 0, sizes[name]])
    for name in EVENT_BASES:
        address = addresses[name]
        pointer = struct.unpack_from("<I", release, file_offset(address))[0]
        at = file_offset(pointer)
        if at is not None and release[at:at + len(name) + 1] == name.encode() + b"\0":
            symbols.append([address, name, "", 0, 4])
        else:
            print("differs from the release:", name, file=sys.stderr)
    # Small functions in internal RAM ending in RETW.N, for the bridge to return through.
    stubs = 0
    for name, address in sorted(addresses.items(), key=lambda item: item[1]):
        size = sizes[name]
        if 0x40378000 <= address < 0x403E0000 and 8 <= size <= 24:
            at = file_offset(address)
            if (at is not None and release[at + size - 2:at + size] == b"\x1d\xf0" and 0x36 == release[at] & 0x3F
                    and ours[at:at + size] == release[at:at + size]):
                symbols.append([address, name, "", 0, size])
                stubs += 1
                if 4 <= stubs:
                    break
    source = "CircuitPython, " + build.rstrip("/").rsplit("build-", 1)[-1]
    with open(output, "w") as file:
        json.dump({"version": 1, "mcu": "esp32s3", "source": source, "symbols": symbols}, file, indent=0)


if "__main__" == __name__:
    main()
