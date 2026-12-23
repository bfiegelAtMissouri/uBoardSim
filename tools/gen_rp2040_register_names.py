#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes the RP2040's register and field names for uCSim (src/UBoardSim.Ucsim/Arm/rp2040.names) from the pico-sdk.

For each header in HEADERS, arm-none-eabi-gcc reads it as an assembly program does and lists the macros (chip_headers.py). A
register's _ACCESS text, and a field's _RESET, whose value the register's own _RESET has, are left out.

usage: gen_rp2040_register_names.py GCC SDK   (from the repository folder)
  GCC  arm-none-eabi-gcc
  SDK  the pico-sdk's folder
"""
import os
import re
import sys

import chip_headers

HEADERS = ["hardware/platform_defs.h"] + [f"hardware/regs/{name}.h" for name in (
    "addressmap", "intctrl", "sio", "io_bank0", "pads_bank0", "resets", "timer", "pwm", "uart", "m0plus", "clocks", "watchdog", "adc", "spi",
    "i2c", "dma", "dreq", "pio", "rtc", "psm", "rosc", "xosc", "pll", "sysinfo", "syscfg", "vreg_and_chip_reset", "busctrl", "xip")]
SKIP = re.compile(r"^_[A-Z]|_ACCESS$|_DEFINED$")


def main():
    gcc, sdk = sys.argv[1:3]
    registers = set()

    def keep(name, body):
        if name.endswith("_OFFSET"):
            registers.add(name[:-len("_OFFSET")])
        return not SKIP.search(name) and not (name.endswith("_RESET") and name[:-len("_RESET")] not in registers)

    chip_headers.write(gcc, [os.path.join(sdk, "src", "rp2040", "hardware_regs", "include")], HEADERS, keep,
                       os.path.join("src", "UBoardSim.Ucsim", "Arm", "rp2040.names"))


if "__main__" == __name__:
    main()
