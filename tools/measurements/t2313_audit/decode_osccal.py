# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Reads t2313_osccal.c's records from the ATtiny2313A's EEPROM until the program finishes, and prints them: each
# OSCCAL value's Timer/Counter1 counts (CPU clock / 8) over a 16 ms watchdog period, the frequency they give with the
# calibration byte's count taken as the oscillator's nominal frequency, and the follow-ups.
#   python3 decode_osccal.py WORK_FOLDER NOMINAL_MHZ CALIBRATION_BYTE
#   (8 61 with the low fuse at 0x64; 4 64 with it at 0x62)

import os
import subprocess
import sys

import decode

LAST_RUN = 0x82
RUN_CONTINUE = 0xFD
EEPROM_BYTES = 128


def read_eeprom(work):
    path = os.path.join(work, "eeprom.bin")
    subprocess.run(decode.AVRDUDE + ["-U", f"eeprom:r:{path}:r"], check=True)
    return open(path, "rb").read()


def parse(image):
    decode.MAX_PAIRS = 4
    decode.RECORD_BYTES = EEPROM_BYTES
    return decode.parse(image)


def collect(work):
    kept = []
    last_count = -1
    stalls = 0
    while True:
        records, full = parse(read_eeprom(work))
        runs = kept + records
        print(f"{len(runs)} runs recorded", file=sys.stderr)
        if runs and LAST_RUN == runs[-1][0]:
            return runs
        if full:
            kept = runs
            image = bytearray([0xFF] * EEPROM_BYTES)
            image[0:5] = bytes([RUN_CONTINUE, 1, 0x82, runs[-1][0], 0x00])
            path = os.path.join(work, "continue.bin")
            open(path, "wb").write(image)
            subprocess.run(decode.AVRDUDE + ["-U", f"eeprom:w:{path}:r"], check=True)
            last_count = -1
            continue
        stalls = stalls + 1 if len(runs) == last_count else 0
        if 10 < stalls:
            sys.exit("no progress in 10 sessions")
        last_count = len(runs)


def main():
    work, nominal, calibration = sys.argv[1], float(sys.argv[2]), int(sys.argv[3], 16)
    os.makedirs(work, exist_ok=True)
    runs = collect(work)
    print(f"ATtiny2313A OSCCAL against the watchdog oscillator (MPLAB PICkit 5, 5.0 V; {nominal:g} MHz oscillator)")
    counts = {}
    for run, pairs in runs:
        values = dict(pairs)
        if 0x7F >= run and 0x80 in values:
            print(f"OSCCAL 0x{run:02X}: the chip reset (MCUSR 0x{values[0x80]:02X})")
        elif 0x7F >= run:
            counts[run] = values[1] << 8 | values[0]
    print(f"Counts (CPU clock / 8) in one 16 ms watchdog period; MHz with OSCCAL 0x{calibration:02X} as {nominal:g} MHz")
    for value in sorted(counts):
        print(f"OSCCAL 0x{value:02X}: {counts[value]} {nominal * counts[value] / counts[calibration]:.3f} MHz")
    for run, pairs in runs:
        values = dict(pairs)
        if 0x80 == run:
            print(f"0x133 read 0x{values[0]:02X} (GPIOR0, data 0x33, holding 0x3C; SRAM 0xB3 holding 0x96)")
        elif 0x81 == run:
            print(f"I/O 0x1F at start 0x{values[0]:02X}, after writing 0x01 0x{values[1]:02X}")
        elif 0x82 == run:
            print(f"after a watchdog reset: MCUSR 0x{values.get(0x80, 0):02X}, I/O 0x1F 0x{values.get(0x81, 0):02X}")


if "__main__" == __name__:
    main()
