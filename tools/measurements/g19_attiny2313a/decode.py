# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Reads g19_attiny2313a.c's records from the ATtiny2313A's EEPROM until the program finishes, and prints them in the
# form of ../g19_opcodes's measured files. Every avrdude session lets the program run about 110 ms more. When the
# EEPROM is full, this keeps what it holds and writes a cleared EEPROM with a record that continues after the last
# run.
#   python3 decode.py [work folder, default ../../../out/g19_attiny2313a]

import os
import subprocess
import sys

from gen_cases import CASES, CONTROLS, RESERVED

AVRDUDE = ["/opt/homebrew/bin/avrdude", "-c", "pickit5_isp", "-p", "t2313a", "-x", "vtarg=5.0", "-B", "10", "-q", "-q"]
RUN_RESERVED_IO = 0xE0
WATCHDOG_RUNS = {0xE8: "NOP", 0xE9: "WDR", 0xEA: "0x95B8"}
LAST_RUN = 0xEA
RUN_CONTINUE = 0xFD
EEPROM_BYTES = 128
MAX_PAIRS = 6
NOP_TIME = 16


def read_eeprom(work):
    path = os.path.join(work, "eeprom.bin")
    subprocess.run(AVRDUDE + ["-U", f"eeprom:r:{path}:r"], check=True)
    return open(path, "rb").read()


def parse(image):
    """Returns the committed records (run, pairs) and whether the program stopped for want of room."""
    records = []
    at = 0
    while EEPROM_BYTES > at + 3 + 2 * (MAX_PAIRS + 1):
        run = image[at]
        n = image[at + 1]
        if 0xFF == run or MAX_PAIRS + 1 < n or 0xFF == image[at + 2 + 2 * n]:
            return records, False
        pairs = [(image[at + 2 + 2 * i], image[at + 3 + 2 * i]) for i in range(n)]
        if RUN_CONTINUE != run:
            records.append((run, pairs))
        at += 3 + 2 * n
    return records, True


def hex2(value):
    return f"{value:02X}"


def describe(run, pairs):
    if RUN_RESERVED_IO == run:
        values = dict(pairs)
        return (f"I/O 0x1F at reset 0x{hex2(values[0])}, after writing 0x5A 0x{hex2(values[1])}; "
                f"I/O 0x27 at reset 0x{hex2(values[2])}, after writing 0x5A 0x{hex2(values[3])}")
    if run in WATCHDOG_RUNS:
        name = WATCHDOG_RUNS[run]
        if pairs and 0x80 == pairs[0][0]:
            return f"watchdog 16 ms, 48 ms loop of {name}: reset (MCUSR after 0x{hex2(pairs[0][1])})"
        return f"watchdog 16 ms, 48 ms loop of {name}: no reset"
    opcodes, mode, description = CASES[run >> 1]
    pattern = run & 1
    base = 0x80 if pattern else 0x00
    sreg = 0x40 if pattern else 0x00
    words = " ".join(f"{opcode:04X}" for opcode in opcodes)
    text = f"{words} {'B' if pattern else 'A'} "
    if pairs and 0x80 == pairs[0][0]:
        return text + f"the chip reset (MCUSR after 0x{hex2(pairs[0][1])})  ({description})"
    parts = []
    time = NOP_TIME
    values = dict(pairs)
    if 0x77 == values.get(24):
        parts.append("returned or jumped to the landing label")
    elif 24 in values or 25 in values:
        r25 = values.get(25, 0x11)
        r24 = values.get(24, 0x00)
        note = " (skipped one word)" if 0 == r25 and 0 == r24 else ""
        parts.append(f"skip marker r25 {hex2(r25)}{note}" + ("" if 24 not in values else f", r24 00->{hex2(r24)}"))
    for what, value in pairs:
        if 24 > what or (26 <= what and 32 > what):
            if 26 <= what and 0 != mode:
                parts.append(f"r{what} (a pointer) now {hex2(value)}")
            else:
                parts.append(f"r{what} {hex2(base + what)}->{hex2(value)}")
        elif 32 == what:
            parts.append(f"SREG {hex2(sreg)}->{hex2(value)}")
        elif 33 == what:
            parts.append(f"SP changed by {value - 256 if 128 <= value else value}")
        elif 34 == what:
            time = value
        elif 64 <= what and 128 > what:
            parts.append(f"scratch[{what - 64}] {hex2(0xC0 + what - 64)}->{hex2(value)}")
        elif 0x81 == what:
            parts.append(f"({value} changes; the first {MAX_PAIRS} kept)")
    if not parts:
        parts.append("as NOP")
    return text + "; ".join(parts + [f"t={time}"]) + f"  ({description})"


def main():
    work = sys.argv[1] if 1 < len(sys.argv) else os.path.join(os.path.dirname(__file__),
                                                              "../../../out/g19_attiny2313a")
    kept = []
    last_count = -1
    stalls = 0
    while True:
        records, full = parse(read_eeprom(work))
        runs = kept + records
        print(f"{len(runs)} runs recorded", file=sys.stderr)
        if runs and LAST_RUN == runs[-1][0]:
            break
        if full:
            kept = runs
            image = bytearray([0xFF] * EEPROM_BYTES)
            image[0:5] = bytes([RUN_CONTINUE, 1, 0x82, runs[-1][0], 0x00])
            path = os.path.join(work, "continue.bin")
            open(path, "wb").write(image)
            subprocess.run(AVRDUDE + ["-U", f"eeprom:w:{path}:r"], check=True)
            last_count = -1
            continue
        stalls = stalls + 1 if len(runs) == last_count else 0
        if 10 < stalls:
            sys.exit("no progress in 10 sessions")
        last_count = len(runs)
    print("G19 undefined opcodes on the ATtiny2313A (MPLAB PICkit 5, 5.0 V, internal 8 MHz RC, CLKPR 0)")
    for run, pairs in runs:
        if 2 * len(CONTROLS) == run:
            print("Reserved opcodes:")
        if 2 * (len(CONTROLS) + len(RESERVED)) == run:
            print("Instructions the ATtiny2313A lacks:")
        if RUN_RESERVED_IO == run:
            print("V5 (reserved I/O addresses):")
        if 0xE8 == run:
            print("Watchdog:")
        print(describe(run, pairs))


if "__main__" == __name__:
    main()
