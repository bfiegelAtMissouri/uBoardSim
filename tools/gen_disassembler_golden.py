#!/usr/bin/env python3
"""Generates the disassembler golden tests in tests/DisassemblerGolden.

opcodes.txt.gz: every 16-bit opcode, disassembled by avr-objdump. Each opcode is followed by a 0x0000 word (the second
word of LDS, STS, JMP, and CALL), and opcode X is at flash byte address 4 * X. One line per opcode:
    opcode (4 hex digits) <tab> number of words <tab> avr-objdump's text

<name>.lst: the avr-objdump disassembly of each HEX file in tests/AssemblerGolden and tests/Programs. One line per
instruction:
    flash byte address (hex) <tab> avr-objdump's text

The test suite disassembles the same words with uBoardSim and compares the text.

Usage: python3 tools/gen_disassembler_golden.py   (from the repository folder; needs avr-objdump)
"""
import glob
import gzip
import os
import re
import struct
import subprocess
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.join(HERE, '..')
GOLDEN = os.path.join(ROOT, 'tests', 'DisassemblerGolden')
LINE = re.compile(r'\s+([0-9a-f]+):\t([0-9a-f ]+?)\s*\t(.*)$')


def objdump(path, binary_format):
    output = subprocess.run(['avr-objdump', '-D', '-m', 'avr5', '-b', binary_format, path],
                            check=True, capture_output=True, text=True).stdout
    for line in output.splitlines():
        match = LINE.match(line)
        if match:
            yield int(match.group(1), 16), len(match.group(2).split()), match.group(3)


def main():
    os.makedirs(GOLDEN, exist_ok=True)

    with tempfile.TemporaryDirectory() as work:
        path = os.path.join(work, 'opcodes.bin')
        with open(path, 'wb') as file:
            file.write(b''.join(struct.pack('<HH', opcode, 0) for opcode in range(65536)))
        by_address = {address: (count, text) for address, count, text in objdump(path, 'binary')}
    lines = []
    for opcode in range(65536):
        count, text = by_address[4 * opcode]
        lines.append(f'{opcode:04x}\t{count // 2}\t{text}\n')
    # A fixed modification time in the gzip header keeps the file the same from one run to the next.
    with gzip.GzipFile(os.path.join(GOLDEN, 'opcodes.txt.gz'), 'wb', compresslevel=9, mtime=0) as file:
        file.write(''.join(lines).encode('ascii'))
    print('wrote opcodes.txt.gz')

    sources = sorted(glob.glob(os.path.join(ROOT, 'tests', 'AssemblerGolden', '*.hex'))
                     + glob.glob(os.path.join(ROOT, 'tests', 'Programs', '*.hex')))
    for hex_path in sources:
        name = os.path.splitext(os.path.basename(hex_path))[0]
        folder = os.path.basename(os.path.dirname(hex_path))
        listing = [f'{address:x}\t{text}\n' for address, _, text in objdump(hex_path, 'ihex')]
        out = os.path.join(GOLDEN, f'{folder}.{name}.lst')
        with open(out, 'w', encoding='ascii', newline='\n') as file:
            file.writelines(listing)
        print(f'wrote {os.path.basename(out)}, {len(listing)} instructions')


if __name__ == '__main__':
    main()
