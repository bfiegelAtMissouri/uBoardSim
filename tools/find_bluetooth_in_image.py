#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Adds the functions of the Bluetooth controller, and the FreeRTOS functions under it, to a CircuitPython symbol table.

The controller's esp_vhci functions and its task are found by their likeness to an Arduino sketch's that uses Bluetooth
(find_function_in_image.py). esp_vhci_host_check_send_available is the function before the first; esp_bt_controller_init, _deinit, _enable, _disable, and esp_ble_tx_power_set follow them in ESP-IDF's bt.c, so they are
the next functions in the image. The controller calls FreeRTOS through a table of wrappers (osi_funcs_ro, which starts with
its magic number); a wrapper's last indirect call is to the FreeRTOS function, or its first where it frees memory after.

usage: find_bluetooth_in_image.py ELF NM IMAGE TABLE
"""
import json
import os
import struct
import subprocess
import sys

from gen_circuitpython_symbols import APPLICATION_OFFSET, segments

LIKE = ["btdm_controller_task", "esp_vhci_host_send_packet", "esp_vhci_host_register_callback"]
FOLLOWING = ["esp_bt_controller_init", "esp_bt_controller_deinit", "esp_bt_controller_enable", "esp_bt_controller_disable",
             "esp_ble_tx_power_set"]
MAGIC = struct.pack("<II", 0xFADEBEAD, 0x0001000B)
# osi_funcs_t's index of each wrapper, and what it calls.
WRAPPED = {9: "xQueueCreateCountingSemaphore", 10: "vQueueDelete", 13: "xQueueSemaphoreTake", 14: "xQueueGenericSend",
           25: "xTaskCreatePinnedToCore", 26: "vTaskDelete"}


def main():
    elf, nm, image_path, table_path = sys.argv[1:5]
    here = os.path.dirname(os.path.abspath(__file__))
    for name in LIKE:
        subprocess.run([sys.executable, os.path.join(here, "find_function_in_image.py"), elf, nm, name, image_path, table_path], check=True)
    image = open(image_path, "rb").read()
    layout = segments(image, APPLICATION_OFFSET)

    def read(address, size):
        start, _, offset = next(part for part in layout if part[0] <= address < part[0] + part[1])
        return image[offset + address - start:offset + address - start + size]

    def word(address):
        return struct.unpack("<I", read(address, 4))[0]

    def next_function(address):
        address += 4
        while (code := read(address, 3))[0] != 0x36 or code[1] & 0xF != 1 or 0 != code[2]:  # ENTRY a1, a small frame
            address += 4
        return address

    # A wrapper's call: L32R a8 (its literal is behind it), then CALLX8 a8.
    def called(address, first):
        found = None
        for at in range(address, next_function(address)):
            code = read(at, 6)
            if 0x81 == code[0] and bytes([0xE0, 0x08, 0x00]) == code[3:6]:
                found = word((at + 3 & ~3) + ((struct.unpack("<H", code[1:3])[0] | 0xFFFF0000) << 2) & 0xFFFFFFFF)
                if first:
                    break
        return found

    table = json.load(open(table_path))
    symbols = table["symbols"]
    known = {symbol[1]: symbol[0] for symbol in symbols}
    send = known["esp_vhci_host_send_packet"]
    before = next(address for address in range(send - 4, send - 256, -4) if address == next_function(address - 4))
    added = {"esp_vhci_host_check_send_available": (before, send - before)}
    at = known["esp_vhci_host_register_callback"]
    for name in FOLLOWING:
        at = next_function(at)
        added[name] = (at, next_function(at) - at)
    place = image.find(MAGIC) if 1 == image.count(MAGIC) else -1
    if 0 > place:
        sys.exit("the table of wrappers was not found once")
    for index, name in WRAPPED.items():
        added[name] = (called(struct.unpack_from("<I", image, place + 4 * index)[0], "vQueueDelete" == name), 0)
    for name, (address, size) in added.items():
        if address is None or 0x36 != read(address, 1)[0]:
            sys.exit(f"{name} does not begin a function")
        print(f"{name}: 0x{address:08x}")
    table["symbols"] = [symbol for symbol in symbols if symbol[1] not in added]
    place = next(i for i, symbol in enumerate(table["symbols"]) if "WIFI_EVENT" == symbol[1])
    table["symbols"][place:place] = [[address, name, "", 0, size] for name, (address, size) in added.items()]
    with open(table_path, "w") as file:
        json.dump(table, file, indent=0)


if "__main__" == __name__:
    main()
