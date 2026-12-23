# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Prints an LTR-390UV's interrupt status under several thresholds, and when a result is ready after each kind of register write.
Run it on a Feather ESP32-S3 TFT with the board on its STEMMA QT connector. It writes only the registers the data sheet describes:
writing those from 0x1B to 0x20 and 0x27 to 0x2E moved the chip to another I2C address (0x52) until a software reset there."""
import time

import board

ADDRESS = 0x53
FULL = (0xFF, 0xFF, 0x0F)
i2c = board.I2C()
while not i2c.try_lock():
    pass


def read(register, count=1):
    data = bytearray(count)
    i2c.writeto_then_readfrom(ADDRESS, bytes([register]), data)
    return int.from_bytes(data, "little")


def write(register, *values):
    i2c.writeto(ADDRESS, bytes([register]) + bytes(values))


def statuses(name):
    """The status of each of eight results."""
    read(7)
    seen = []
    while len(seen) < 8:
        status = read(7)
        if status & 8:
            seen.append(hex(status))
    print(name, "result", read(0x0D, 3), *seen)


def ready(name, *values):
    while not read(7) & 8:
        pass
    time.sleep(0.03)
    if values:
        write(*values)
    start = time.monotonic_ns()
    times = []
    while len(times) < 4:
        if read(7) & 8:
            times.append((time.monotonic_ns() - start) // 100000 / 10)
    print(name, *times)


write(0x00, 0x10)
time.sleep(0.05)
print("status after a software reset", hex(read(7)))
write(0x00, 0x02)
statuses("no thresholds")
write(0x21, 1, 0, 0)
statuses("upper 1, interrupt off")
write(0x19, 0x14)
statuses("upper 1, interrupt on")
write(0x1A, 0x30)
statuses("persistence 3")
write(0x1A, 0x00)
write(0x19, 0x34)
statuses("source UV, in light mode")
write(0x19, 0x14)
write(0x21, *FULL)
write(0x24, *FULL)
statuses("lower at its maximum")
write(0x24, 0, 0, 0)
ready("nothing written")
ready("gain", 0x05, 0x01)
ready("rate", 0x04, 0x22)
ready("interrupt settings", 0x19, 0x14)
ready("threshold", 0x21, 0xFF)
write(0x00, 0x10)
i2c.unlock()
