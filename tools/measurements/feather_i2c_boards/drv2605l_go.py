# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Prints how long a DRV2605L's GO bit reads 1 for the effects of a library, for diagnostics, and for auto-calibration. Run it on a
Feather ESP32-S3 TFT with the board on its STEMMA QT connector. It prints only at the end: CircuitPython draws what is printed on
the TFT, which holds the polling up."""
import time

import board

LIBRARY = 1
i2c = board.I2C()
while not i2c.try_lock():
    pass


def read(register):
    data = bytearray(1)
    i2c.writeto_then_readfrom(0x5A, bytes([register]), data)
    return data[0]


def write(register, *values):
    i2c.writeto(0x5A, bytes([register]) + bytes(values))


def go(*sequence):
    if sequence:
        write(0x04, *sequence)
    write(0x0C, 1)
    start = time.monotonic_ns()
    while read(0x0C) & 1:
        pass
    return "%.1f" % ((time.monotonic_ns() - start) / 1e6)


before = {register: read(register) for register in (0x18, 0x19, 0x1A, 0x1D, 0x1E, 0x03, 0x01)}
write(0x01, 0)
write(0x1A, before[0x1A] & 0x7F)  # an ERM
write(0x1D, before[0x1D] | 0x20)  # driven in open loop
write(0x03, LIBRARY)
time.sleep(0.5)
lines = ["library %d: " % LIBRARY + " ".join("%d:%s" % (effect, go(effect, 0)) for effect in range(1, 124))]
write(0x01, 6)
lines.append("diagnostics " + go())
for setting in range(4):
    write(0x1E, before[0x1E] & 0xCE | setting << 4)
    write(0x01, 7)
    lines.append("calibration %d: %s" % (setting, go()))
write(0x01, 0)
for register, value in before.items():
    write(register, value)
i2c.unlock()
print("\n".join(lines))
