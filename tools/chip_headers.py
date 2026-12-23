# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes the macros of a chip's register headers in the form uCSim reads (src/UBoardSim.Ucsim/Gnu/ChipHeaders.cs).

The file has a line "@soc/gpio_reg.h" before each header's macros, then "+soc/soc.h" for each header it includes, then
"NAME body" or "NAME(parameters) body" for each macro.
"""
import os
import re
import subprocess
import tempfile


def write(gcc, folders, headers, keep, path):
    """Has gcc read each header as an assembly program does, and writes the macros for which keep(name, body) is true.
    folders are the include folders; headers from anywhere else are left out."""
    macros, nested = {}, {}
    with tempfile.TemporaryDirectory() as temporary:
        source = os.path.join(temporary, "names.S")
        for header in headers:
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
                if found and stack and stack[-1] and keep(found[1], found[2] or ""):
                    macros[stack[-1]][found[1]] = re.sub(r"\s+", " ", found[2] or "").strip()
    with open(path, "w") as file:
        for name in sorted(macros):
            file.write(f"@{name}\n")
            file.writelines(f"+{other}\n" for other in nested[name])
            file.writelines(f"{macro} {body}".rstrip() + "\n" for macro, body in macros[name].items())
            print(name, len(macros[name]), nested[name])
