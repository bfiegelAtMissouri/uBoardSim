#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes tests/RiscVGolden/disassembly.txt: llvm-objdump's text (no aliases) for a sample of RV32 encodings with the
extensions the RISC-V core implements (M, A, C, Zba, Zbb, Zbs, Zbkb, Zcb, Zcmp). Each line holds the address, the
instruction (4 hexadecimal digits for a 16-bit one), and the text, or <unknown> where llvm-objdump decodes nothing.

Needs llvm-objcopy and llvm-objdump (LLVM 18 was used). Run from the repository folder:
    python3 tools/gen_riscv_golden.py
"""
import os
import random
import re
import struct
import subprocess
import tempfile

ATTRIBUTES = '+m,+a,+c,+zba,+zbb,+zbs,+zbkb,+zcb,+zcmp'
OUTPUT = os.path.join('tests', 'RiscVGolden', 'disassembly.txt')


def words32(rng):
    """A sample of 32-bit encodings: every major opcode and funct3 with random fields, every funct7 of OP and OP-IMM,
    the unary forms of OP-IMM, and the SYSTEM instructions."""
    words = []
    for opcode in range(32):
        for funct3 in range(8):
            for _ in range(6):
                words.append((rng.getrandbits(17) << 15) | (funct3 << 12) | (rng.getrandbits(5) << 7) | (opcode << 2) | 3)
    for opcode in (0x13, 0x33):
        for funct7 in range(128):
            for funct3 in range(8):
                words.append((funct7 << 25) | (rng.getrandbits(10) << 15) | (funct3 << 12) | (rng.getrandbits(5) << 7) | opcode)
    for funct7 in (0x04, 0x14, 0x30, 0x34):
        for funct3 in (1, 5):
            for shamt in range(32):
                words.append((funct7 << 25) | (shamt << 20) | (rng.getrandbits(5) << 15) | (funct3 << 12) | (rng.getrandbits(5) << 7) | 0x13)
    for funct5 in range(32):
        for ordering in range(4):
            words.append((funct5 << 27) | (ordering << 25) | (rng.getrandbits(15) << 7) & ~(7 << 12) | (2 << 12) | 0x2F)
            words.append((funct5 << 27) | (ordering << 25) | (rng.getrandbits(5) << 15) | (2 << 12) | (rng.getrandbits(5) << 7) | 0x2F)
    words += [0x00000073, 0x00100073, 0x30200073, 0x10500073, 0x0000100F, 0x0FF0000F, 0x8330000F, 0x0000000F]
    for csr in (0x300, 0x301, 0x304, 0x305, 0x306, 0x310, 0x320, 0x340, 0x341, 0x342, 0x343, 0x344, 0x3A0, 0x3BF, 0x7A0,
                0x7E0, 0x803, 0xB00, 0xB80, 0xB03, 0xC00, 0xC01, 0xC82, 0xF11, 0xF14, 0xF15, 0xBE0):
        for funct3 in (1, 2, 3, 5, 6, 7):
            words.append((csr << 20) | (rng.getrandbits(5) << 15) | (funct3 << 12) | (rng.getrandbits(5) << 7) | 0x73)
    return words


def parcels16(rng):
    """A sample of 16-bit encodings: each quadrant and funct3 with random fields, and the Zcb and Zcmp groups."""
    parcels = []
    for quadrant in range(3):
        for funct3 in range(8):
            for _ in range(60):
                parcels.append((funct3 << 13) | (rng.getrandbits(11) << 2) | quadrant)
    for _ in range(200):
        parcels.append(0x8000 | (rng.getrandbits(11) << 2))
        parcels.append(0x9C01 | (rng.getrandbits(10) << 2) & 0x3FC)
        parcels.append(0xA002 | (rng.getrandbits(11) << 2))
    for parcel in range(0xB802, 0xC000, 4):
        parcels.append(parcel)
    parcels += [0x0000, 0x0001, 0x9002, 0x8082, 0x4501, 0x0101, 0x6101, 0x6105]
    return parcels


def disassemble(data):
    with tempfile.TemporaryDirectory() as folder:
        raw = os.path.join(folder, 'code.bin')
        elf = os.path.join(folder, 'code.o')
        with open(raw, 'wb') as file:
            file.write(data)
        subprocess.run(['llvm-objcopy', '-I', 'binary', '-O', 'elf32-littleriscv', raw, elf], check=True)
        output = subprocess.run(['llvm-objdump', '-D', '-j', '.data', '-M', 'no-aliases', '--mattr=' + ATTRIBUTES, elf], check=True,
                                capture_output=True, text=True).stdout
    lines = []
    for line in output.splitlines():
        match = re.match(r'\s*([0-9a-f]+):\s+((?:[0-9a-f]{2} )+)\s*(.*)$', line)
        if not match:
            continue
        address = int(match.group(1), 16)
        encoded = bytes.fromhex(match.group(2).replace(' ', ''))
        text = re.sub(r'(0x[0-9a-f]+) <[^>]*>$', r'\1', match.group(3)).replace('\t', ' ').strip()
        lines.append((address, encoded, text))
    return lines


def main():
    rng = random.Random(1)
    # 32-bit instructions first, then each 16-bit parcel followed by C.NOP, so that every instruction keeps its own
    # address and llvm-objdump stays in step.
    data = b''.join(struct.pack('<I', word) for word in words32(rng))
    for parcel in parcels16(rng):
        data += struct.pack('<HH', parcel, 0x0001)
    out = []
    for address, encoded, text in disassemble(data):
        if 2 == len(encoded) and b'\x01\x00' == encoded and 2 == address % 4:
            continue
        value = int.from_bytes(encoded, 'little')
        digits = 4 if 2 == len(encoded) else 8
        if 4 == len(encoded) and 3 != (value & 3):
            # llvm-objdump shows an undecodable 16-bit parcel as 4 bytes; keep only its first parcel.
            value &= 0xFFFF
            digits = 4
        out.append(f'{address:08x} {value:0{digits}x} {text}')
    os.makedirs(os.path.dirname(OUTPUT), exist_ok=True)
    with open(OUTPUT, 'w') as file:
        file.write('\n'.join(out) + '\n')


if __name__ == '__main__':
    main()
