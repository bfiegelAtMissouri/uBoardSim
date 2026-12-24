#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes the chips' register, bit, and vector names (src/UBoardSim.Core/Devices/<chip>.names) from avr-libc.

For each chip, avr-gcc reads <avr/io.h> as an assembly program does and lists the macros in order; the ones from the
chip's own header, avr/common.h, and avr/portpins.h are written as "NAME body", one to a line.

usage: gen_avr_device_names.py AVR_GCC   (from the repository folder)
"""
import os
import re
import subprocess
import sys
import tempfile

CHIPS = ["atmega48", "atmega48pa", "atmega88pa", "atmega168pa", "atmega328p", "atmega2560", "attiny24", "attiny44",
         "attiny84", "attiny25", "attiny45", "attiny85", "attiny2313a", "attiny4313", "atmega4809"]
# What a program does not use: include guards, fuse and signature values, and the headers' own bookkeeping.
SKIP = re.compile(r"^(_AVR_|_IO|__|SIGNATURE_|FUSE|LFUSE|HFUSE|EFUSE|SPM_PAGESIZE_|_AVR|SLEEP_MODE_|.*_vect_num$)")


def main():
    gcc = sys.argv[1]
    folder = os.path.join("src", "UBoardSim.Core", "Devices")
    os.makedirs(folder, exist_ok=True)
    with tempfile.TemporaryDirectory() as temporary:
        source = os.path.join(temporary, "io.S")
        with open(source, "w") as file:
            file.write("#include <avr/io.h>\n")
        for chip in CHIPS:
            text = subprocess.run([gcc, "-mmcu=" + chip, "-dD", "-E", source], capture_output=True, text=True, check=True).stdout
            here, names = "", {}
            for line in text.splitlines():
                marker = re.match(r'# \d+ "([^"]*)"', line)
                if marker:
                    here = os.path.basename(marker[1])
                    continue
                if not (here.startswith("io") and "io.h" != here or here in ("common.h", "portpins.h")):
                    continue
                removed = re.match(r"#undef (\w+)", line)
                if removed:
                    names.pop(removed[1], None)
                found = re.match(r"#define (\w+)(?: (.*))?$", line)
                if found and not SKIP.match(found[1]):
                    names[found[1]] = re.sub(r"\s+", " ", (found[2] or "").strip())
            with open(os.path.join(folder, chip + ".names"), "w") as file:
                file.writelines(f"{name} {body}".rstrip() + "\n" for name, body in names.items())
            print(chip, len(names))


if "__main__" == __name__:
    main()
