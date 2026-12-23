# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Prints how often a PMSA003I's frame changes, in ms, and its values. Run it on a Feather ESP32-S3 TFT with the board on its
STEMMA QT connector."""
import struct
import time

import board

i2c = board.I2C()
while not i2c.try_lock():
    pass
frame = bytearray(32)
last, changed, gaps, values = None, None, [], []
start = time.monotonic_ns()
while time.monotonic_ns() - start < 25e9:
    try:
        i2c.readfrom_into(0x12, frame)
    except OSError:
        continue
    if frame[0] == 0x42 and sum(frame[:30]) == frame[30] * 256 + frame[31] and bytes(frame) != last:
        now = (time.monotonic_ns() - start) // 1000000
        if changed is not None:
            gaps.append(now - changed)
        last, changed = bytes(frame), now
        values.append(struct.unpack(">15H", last[2:]))
    time.sleep(0.005)
i2c.unlock()
print("ms between changes", gaps)
for row in values:
    print(row)
