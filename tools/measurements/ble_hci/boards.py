# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Gives commands to boards that run tests/Sketches/BleBoards and prints what each says.
Usage: boards.py a=PORT b=PORT < script, where a line is "a SECONDS COMMAND"."""
import os, sys, time, tty, select
boards = {}
for word in sys.argv[1:]:
    name, port = word.split("=")
    boards[name] = os.open(port, os.O_RDWR | os.O_NOCTTY | os.O_NONBLOCK); tty.setraw(boards[name])
def listen(seconds):
    said = {name: b"" for name in boards}; end = time.time() + seconds
    while time.time() < end:
        for fd in select.select(list(boards.values()), [], [], .05)[0]:
            for name, own in boards.items():
                if own == fd:
                    try: said[name] += os.read(fd, 4096)
                    except BlockingIOError: pass
    for name, text in said.items():
        for line in text.decode("utf-8", "replace").splitlines():
            if line.strip(): print(f"{name}: {line.strip()}", flush=True)
listen(1)
for line in sys.stdin:
    if not line.strip(): continue
    who, seconds, command = line.strip().split(" ", 2)
    os.write(boards[who], (command + "\n").encode()); listen(float(seconds))
