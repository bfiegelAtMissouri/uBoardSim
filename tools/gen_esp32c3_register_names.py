#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes the ESP32-C3's register and field names for uCSim (src/UBoardSim.Ucsim/RiscV/esp32c3.names) from ESP-IDF.

For each header in HEADERS, riscv32-esp-elf-gcc reads it as an assembly program does and lists the macros (chip_headers.py).

usage: gen_esp32c3_register_names.py GCC INCLUDE   (from the repository folder)
  GCC      riscv32-esp-elf-gcc
  INCLUDE  the "include" folder of the ESP32-C3's Arduino or ESP-IDF libraries (it has soc/esp32c3 and esp_common)
"""
import os
import re
import sys

import chip_headers

HEADERS = ["soc/soc.h", "soc/gpio_reg.h", "soc/io_mux_reg.h", "soc/gpio_sig_map.h", "soc/uart_reg.h", "soc/timer_group_reg.h",
           "soc/systimer_reg.h", "soc/ledc_reg.h", "soc/interrupt_core0_reg.h", "soc/system_reg.h", "soc/usb_serial_jtag_reg.h", "soc/apb_saradc_reg.h",
           "soc/spi_reg.h", "soc/i2c_reg.h", "soc/rmt_reg.h", "soc/rtc_cntl_reg.h"]
# Include guards, C code (register access from C, attributes, casts), and what is wider than the assembler's constants.
SKIP = re.compile(r"^(_|__)|_H_?$")
C_CODE = re.compile(r"\b(volatile|uint32_t|do|static_assert|__attribute__|ETS_\w+|sizeof)\b|ULL\b|\{")


def main():
    gcc, include = sys.argv[1:3]
    folders = [os.path.join(include, "soc", "esp32c3", "register"), os.path.join(include, "soc", "esp32c3", "include"),
               os.path.join(include, "esp_common", "include")]
    chip_headers.write(gcc, folders, HEADERS, lambda name, body: not SKIP.search(name) and not C_CODE.search(body),
                       os.path.join("src", "UBoardSim.Ucsim", "RiscV", "esp32c3.names"))


if "__main__" == __name__:
    main()
