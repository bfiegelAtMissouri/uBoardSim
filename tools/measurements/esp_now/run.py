# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Drives two boards that run tests/Sketches/EspNowBoards through steps.txt and prints what each answers.
# Usage: python3 run.py PORT_OF_A PORT_OF_B
import pathlib
import sys
import time

import serial

boards = {letter: serial.Serial(port, 115200, timeout=0.05) for letter, port in zip("AB", sys.argv[1:3])}


def ask(letter, line, patience=20):
    boards[letter].write((line + "\n").encode())
    text, end = "", time.time() + patience
    while time.time() < end and not text.endswith("\n.\n"):
        text += boards[letter].read(400).decode(errors="replace").replace("\r", "")
    return text[:-2].rstrip("\n") if text.endswith("\n.\n") else text + "(no end)"


time.sleep(1)
for board in boards.values():
    board.reset_input_buffer()
for letter in "AB":
    ask(letter, "wifi")
address = {letter: ask(letter, "mac").split("\n")[-1] for letter in "AB"}
for letter in "AB":
    ask(letter, "off")
    for name, mac in [*address.items(), ("C", "02:00:00:00:00:77"), ("*", "*")]:
        ask(letter, f"name {name} {mac}")
for step in pathlib.Path(__file__).with_name("steps.txt").read_text().splitlines():
    if not step or "#" == step[0]:
        continue
    print(step)
    for answer in ask(step[0], step[2:]).split("\n"):
        print("   ", answer)
    time.sleep(0.05)
