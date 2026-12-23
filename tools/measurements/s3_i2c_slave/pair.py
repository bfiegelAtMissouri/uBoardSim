# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Runs ThingMaster at each SCL frequency against FeatherSlave, whose I2C restarts before each; 100000k leaves it as it is.

usage: pair.py FEATHER_PORT THING_PLUS_PORT FREQUENCY..."""

import sys
import time

import serial

slave = serial.Serial(sys.argv[1], 115200, timeout=0.05)
master = serial.Serial(sys.argv[2], 115200, timeout=6)
time.sleep(0.3)


def ask(command):
    slave.reset_input_buffer()
    slave.write(command)
    time.sleep(0.1)
    return slave.read(4000).decode(errors="replace").strip()


for argument in sys.argv[3:]:
    if not argument.endswith("k"):
        ask(b"r")
    master.reset_input_buffer()
    master.write(b"%d\n" % int(argument.rstrip("k")))
    print(master.readline().decode(errors="replace").strip())
    print("   ", ask(b"s"))
