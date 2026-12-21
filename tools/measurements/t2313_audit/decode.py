# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Reads t2313_audit.c's records from the ATtiny2313A's EEPROM until the program finishes, and prints them. Every
# avrdude session lets the program run about 110 ms more. When the EEPROM is full, this keeps what it holds and writes
# a cleared EEPROM with a record that continues after the last run.
#   python3 decode.py [work folder, default ../../../out/t2313_audit]

import os
import subprocess
import sys

AVRDUDE = ["/opt/homebrew/bin/avrdude", "-c", "pickit5_isp", "-p", "t2313a", "-x", "vtarg=5.0", "-B", "10", "-q", "-q"]
LAST_RUN = 0x35
RUN_CONTINUE = 0xFD
EEPROM_BYTES = 128
RECORD_BYTES = 127
MAX_PAIRS = 12

NAMES = {
    0x00: "USIBR", 0x01: "DIDR", 0x02: "UBRRH", 0x03: "UCSRC", 0x04: "PCMSK1", 0x05: "PCMSK2", 0x06: "PRR",
    0x07: "BODCR", 0x08: "ACSR", 0x09: "UBRRL", 0x0A: "UCSRB", 0x0B: "UCSRA", 0x0C: "UDR", 0x0D: "USICR",
    0x0E: "USISR", 0x0F: "USIDR", 0x10: "PIND", 0x11: "DDRD", 0x12: "PORTD", 0x13: "GPIOR0", 0x14: "GPIOR1",
    0x15: "GPIOR2", 0x16: "PINB", 0x17: "DDRB", 0x18: "PORTB", 0x19: "PINA", 0x1A: "DDRA", 0x1B: "PORTA",
    0x1C: "EECR", 0x1D: "EEDR", 0x1E: "EEAR", 0x1F: "(0x1F)", 0x20: "PCMSK", 0x21: "WDTCR", 0x22: "TCCR1C",
    0x23: "GTCCR", 0x24: "ICR1L", 0x25: "ICR1H", 0x26: "CLKPR", 0x27: "DWDR", 0x28: "OCR1BL", 0x29: "OCR1BH",
    0x2A: "OCR1AL", 0x2B: "OCR1AH", 0x2C: "TCNT1L", 0x2D: "TCNT1H", 0x2E: "TCCR1B", 0x2F: "TCCR1A", 0x30: "TCCR0A",
    0x31: "OSCCAL", 0x32: "TCNT0", 0x33: "TCCR0B", 0x34: "MCUSR", 0x35: "MCUCR", 0x36: "OCR0A", 0x37: "SPMCSR",
    0x38: "TIFR", 0x39: "TIMSK", 0x3A: "EIFR", 0x3B: "GIMSK", 0x3C: "OCR0B", 0x3D: "SPL", 0x3E: "SPH (0x3E)",
    0x3F: "SREG",
}
SIXTEEN = ["TCNT1", "OCR1A", "OCR1B", "ICR1"]


def read_eeprom(work):
    path = os.path.join(work, "eeprom.bin")
    subprocess.run(AVRDUDE + ["-U", f"eeprom:r:{path}:r"], check=True)
    return open(path, "rb").read()


def parse(image):
    """Returns the committed records (run, pairs) and whether the program stopped for want of room."""
    records = []
    at = 0
    while RECORD_BYTES > at + 3 + 2 * (MAX_PAIRS + 1):
        run = image[at]
        n = image[at + 1]
        if 0xFF == run or MAX_PAIRS + 1 < n or 0xFF == image[at + 2 + 2 * n]:
            return records, False
        pairs = [(image[at + 2 + 2 * i], image[at + 3 + 2 * i]) for i in range(n)]
        if RUN_CONTINUE != run:
            records.append((run, pairs))
        at += 3 + 2 * n
    return records, True


def describe(run, pairs):
    values = dict(pairs)
    if pairs and 0x80 == pairs[0][0] and run not in (0x30,):
        return f"run 0x{run:02X}: the chip reset (MCUSR 0x{pairs[0][1]:02X})"
    if 0x07 >= run:
        return "I/O at start: " + ", ".join(f"{NAMES[a]} {v:02X}" for a, v in pairs)
    if 0x08 == run:
        fuses = ", ".join(f"{name} {values[0x10 + z]:02X}"
                          for z, name in enumerate(["low fuse", "lock", "extended fuse", "high fuse"]))
        row = " ".join(f"{values[z]:02X}" for z in range(6))
        return f"RFLB: {fuses}; SPMCSR 0x21 (RSIG | SPMEN) at Z = 0 to 5: {row}"
    if 0x10 <= run < 0x30:
        parts = []
        for what, value in pairs:
            if 0x40 > what:
                parts.append(f"{NAMES[what]} after mask {value:02X}, after 0 {values[0x40 + what]:02X}")
        return "Writable bits: " + "; ".join(parts)
    if 0x30 == run:
        parts = [f"{SIXTEEN[n]} 0xFFFF reads {values[0x90 + n]:02X}{values[0x80 + n]:02X}" for n in range(4)]
        parts.append(f"OCR1AH alone 0x12 (OCR1A 0): OCR1AH reads {values[0xA0]:02X}, OCR1AL {values[0xA1]:02X}")
        parts.append(f"ICR1 0x3456 in mode 14 reads {values[0xA3]:02X}{values[0xA2]:02X}")
        return "16-bit: " + "; ".join(parts)
    if 0x31 == run:
        return (f"SPH (0x3E) {values[0]:02X}, after writing 0x01 {values[1]:02X} (SPL {values[2]:02X}); "
                f"PIND = 0x40: PORTD {values[3]:02X}, again {values[4]:02X}")
    if 0x32 == run:
        return (f"Data space: buffer B at 0x{values[0x52]:02X} holding A0, A1, ... read at B + 0x80 "
                f"{values[0x10]:02X} {values[0x11]:02X}, B + 0x100 {values[0x20]:02X} {values[0x21]:02X}, B + 0x200 "
                f"{values[0x30]:02X} {values[0x31]:02X}; 0xE0, 0xE1 read {values[0x40]:02X} {values[0x41]:02X}; "
                f"after writing 0x5A to B + 8 + 0x100 and 0xC3 to B + 9 + 0x200, B[8] reads {values[0x50]:02X} "
                f"and B[9] {values[0x51]:02X}")
    if 0x33 == run:
        falling = " ".join(f"{values[i]:08b}"[::-1] for i in range(3))
        rising = " ".join(f"{values[3 + i]:08b}"[::-1] for i in range(3))
        return f"ACO in cycles 1 to 8 after AIN1 falls: {falling}; after it rises: {rising}"
    if 0x34 == run:
        names = ["erase only", "write only", "erase and write"]
        return "EEPROM busy (CPU clock / 8 counts): " + ", ".join(
            f"{names[m]} {values[0x10 + m] << 8 | values[m]}" for m in range(3))
    if 0x35 == run:
        return (f"EEPROM erase and write with OSCCAL 0x{values[4]:02X}: "
                f"{values[0x13] << 8 | values[3]} counts")
    return f"run 0x{run:02X}: {pairs}"


def main():
    work = sys.argv[1] if 1 < len(sys.argv) else os.path.join(os.path.dirname(__file__), "../../../out/t2313_audit")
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
    print("ATtiny2313A register audit (MPLAB PICkit 5, 5.0 V, internal 8 MHz RC, CLKPR 0)")
    for run, pairs in runs:
        print(describe(run, pairs))


if "__main__" == __name__:
    main()
