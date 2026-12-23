#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes the ESP32-C3's register and field names for uCSim (src/UBoardSim.Ucsim/RiscV/esp32c3.names) from ESP-IDF.

For each header in HEADERS, riscv32-esp-elf-gcc reads it as an assembly program does and lists the macros. The file has a
line "@soc/gpio_reg.h" before each header's macros, then "+soc/soc.h" for each header it includes, then "NAME body" or
"NAME(parameters) body" for each macro.

usage: gen_esp32c3_register_names.py GCC INCLUDE   (from the repository folder)
  GCC      riscv32-esp-elf-gcc
  INCLUDE  the "include" folder of the ESP32-C3's Arduino or ESP-IDF libraries (it has soc/esp32c3 and esp_common)
"""
import os
import re
import subprocess
import sys
import tempfile

HEADERS = ["soc/soc.h", "soc/gpio_reg.h", "soc/io_mux_reg.h", "soc/gpio_sig_map.h", "soc/uart_reg.h", "soc/timer_group_reg.h",
           "soc/systimer_reg.h", "soc/ledc_reg.h", "soc/interrupt_core0_reg.h", "soc/system_reg.h", "soc/usb_serial_jtag_reg.h"]
# Include guards, C code (register access from C, attributes, casts), and what is wider than the assembler's constants.
SKIP = re.compile(r"^(_|__)|_H_?$")
C_CODE = re.compile(r"\b(volatile|uint32_t|do|static_assert|__attribute__|ETS_\w+|sizeof)\b|ULL\b|\{")


def main():
    gcc, include = sys.argv[1:3]
    folders = [os.path.join(include, "soc", "esp32c3", "register"), os.path.join(include, "soc", "esp32c3", "include"),
               os.path.join(include, "esp_common", "include")]
    macros, nested = {}, {}
    with tempfile.TemporaryDirectory() as temporary:
        source = os.path.join(temporary, "names.S")
        for header in HEADERS:
            with open(source, "w") as file:
                file.write(f'#include "{header}"\n')
            text = subprocess.run([gcc, "-E", "-dD", *("-I" + folder for folder in folders), source],
                                  capture_output=True, text=True, check=True).stdout
            stack = []
            for line in text.splitlines():
                marker = re.match(r'# \d+ "([^"]*)"((?: \d)*)', line)
                if marker:
                    name = next((os.path.relpath(marker[1], folder) for folder in folders if marker[1].startswith(folder + os.sep)), None)
                    if "1" in marker[2].split():
                        if name and stack and stack[-1] and name not in nested[stack[-1]]:
                            nested[stack[-1]].append(name)
                        stack.append(name)
                        if name and name not in macros:
                            macros[name], nested[name] = {}, []
                    elif "2" in marker[2].split():
                        stack.pop()
                    continue
                found = re.match(r"#define (\w+(?:\([^)]*\))?)(?: (.*))?$", line)
                if found and stack and stack[-1] and not SKIP.search(found[1]) and not C_CODE.search(found[2] or ""):
                    macros[stack[-1]][found[1]] = re.sub(r"\s+", " ", found[2] or "").strip()
    with open(os.path.join("src", "UBoardSim.Ucsim", "RiscV", "esp32c3.names"), "w") as file:
        for name in sorted(macros):
            file.write(f"@{name}\n")
            file.writelines(f"+{other}\n" for other in nested[name])
            file.writelines(f"{macro} {body}".rstrip() + "\n" for macro, body in macros[name].items())
            print(name, len(macros[name]), nested[name])


if "__main__" == __name__:
    main()
