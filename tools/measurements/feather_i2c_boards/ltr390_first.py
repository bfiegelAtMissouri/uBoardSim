# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Prints an LTR-390UV's status and data registers from power-up through its first conversions, with a change of mode at
several times. Copy to a Feather ESP32-S3 TFT as code.py, with the board on its STEMMA QT connector."""
import time

import board
import busio
import digitalio
import displayio

displayio.release_displays()
time.sleep(2)
power = digitalio.DigitalInOut(board.TFT_I2C_POWER)
power.switch_to_output(True)


def read(register, count):
    data = bytearray(count)
    i2c.writeto_then_readfrom(0x53, bytes([register]), data)
    return int.from_bytes(data, "little")


for change_ms in (5, 60, 130):
    power.value = False
    time.sleep(0.5)
    power.value = True
    time.sleep(0.2)
    i2c = busio.I2C(board.SCL, board.SDA)
    i2c.try_lock()
    print("found", [hex(address) for address in i2c.scan()])
    print("mode changed at %d ms: before, light %d, UV %d" % (change_ms, read(0x0D, 3), read(0x10, 3)))
    i2c.writeto(0x53, bytes([0x00, 0x0A]))  # enabled, UV
    start = time.monotonic_ns()
    changed = False
    lines = []
    while True:
        now = (time.monotonic_ns() - start) // 1_000_000
        if 500 <= now:
            break
        if not changed and change_ms <= now:
            i2c.writeto(0x53, bytes([0x00, 0x02]))  # enabled, light
            changed = True
            lines.append("  %3d ms: light mode" % now)
        status = read(0x07, 1)
        if status:
            lines.append("  %3d ms: status %02x, light %d, UV %d" % (now, status, read(0x0D, 3), read(0x10, 3)))
        time.sleep(0.002)
    print("\n".join(lines))
    i2c.unlock()
    i2c.deinit()

# A finished reading left unread, then a change of mode, and the same mode written again part of the way through; then how
# long each board takes to answer after power-up.
i2c = busio.I2C(board.SCL, board.SDA)
i2c.try_lock()
i2c.writeto(0x53, bytes([0x00, 0x0A]))
time.sleep(0.25)
i2c.writeto(0x53, bytes([0x00, 0x02]))
start = time.monotonic_ns()
print("after an unread reading and a change to light mode: status %02x, light %d" % (read(0x07, 1), read(0x0D, 3)))
time.sleep(0.05)
i2c.writeto(0x53, bytes([0x00, 0x02]))
while not read(0x07, 1) & 8:
    pass
print("same mode written again at 50 ms: ready at %d ms" % ((time.monotonic_ns() - start) // 1_000_000))
i2c.unlock()
i2c.deinit()
power.value = False
time.sleep(0.5)
power.value = True
start = time.monotonic_ns()
i2c = None
while i2c is None:
    try:
        i2c = busio.I2C(board.SCL, board.SDA)
    except RuntimeError:  # the pull-ups are not up yet
        pass
i2c.try_lock()
seen = {}
while time.monotonic_ns() - start < 8_000_000_000:
    for address in i2c.scan():
        if address not in seen:
            seen[address] = (time.monotonic_ns() - start) // 1_000_000
print("answers after power-up, ms:", {hex(address): seen[address] for address in seen})
print("done")
