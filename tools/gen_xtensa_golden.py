#!/usr/bin/env python3
"""Generates the Xtensa decoder golden test in tests/XtensaGolden.

instructions.txt.gz: instruction words disassembled by xtensa-esp32s3-elf-objdump. The words are every 16-bit encoding
(op0 8 to 13) and, for every combination of the op0 (0 to 7), op1, op2, and r fields of the 24-bit encodings, four
words with random s and t fields. Word number k is at address 4 * k. One line per word:
    word (6 hex digits) <tab> objdump's text
where the text is "illegal" for an encoding objdump does not know, "vector" for an instruction of the ESP32-S3 vector
extension (not emulated), and otherwise objdump's text with symbol names and literal values removed.

The test suite decodes the same words with uBoardSim and compares the text.

Usage: python3 tools/gen_xtensa_golden.py   (from the repository folder; needs xtensa-esp32s3-elf-as, -objcopy, and
-objdump from Espressif's toolchain on the PATH)
"""
import gzip
import os
import random
import re
import subprocess
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
GOLDEN = os.path.join(HERE, '..', 'tests', 'XtensaGolden')
LINE = re.compile(r'\s+([0-9a-f]+):\t([0-9a-f]+)\s*\t(.*)$')
SYMBOL = re.compile(r'([0-9a-f]+) <w(\d+)>:')


def disassemble(words):
    """objdump's text for each word, each disassembled on its own (one symbol per word restarts the decoding)."""
    with tempfile.TemporaryDirectory() as folder:
        source = os.path.join(folder, 'w.s')
        with open(source, 'w') as f:
            f.write('.text\n')
            for k, word in enumerate(words):
                f.write('w%d: .byte %s\n' % (k, ','.join(str(b) for b in word.to_bytes(4, 'little'))))
        obj = os.path.join(folder, 'w.o')
        stripped = os.path.join(folder, 'w2.o')
        subprocess.run(['xtensa-esp32s3-elf-as', '--no-transform', '-o', obj, source], check=True)
        # Without the property tables objdump treats the bytes as instructions, not data.
        subprocess.run(['xtensa-esp32s3-elf-objcopy', '-R', '.xt.prop', '-R', '.xtensa.info', obj, stripped],
                       check=True)
        output = subprocess.run(['xtensa-esp32s3-elf-objdump', '-D', '-z', stripped],
                                check=True, capture_output=True, text=True).stdout
    texts = {}
    current = None
    for line in output.splitlines():
        match = SYMBOL.match(line)
        if match:
            current = int(match.group(2))
            continue
        match = LINE.match(line)
        if match and current is not None and current not in texts:
            texts[current] = match.group(3)
    return [texts[k] for k in range(len(words))]


def is_vector(text):
    mnemonic = text.split('\t')[0]
    return (mnemonic.startswith('ee.') or 'mv.qr' == mnemonic or re.search(r'\bq[0-7]\b', text) is not None)


def normalize(text):
    if text.startswith('.byte'):
        return 'illegal'
    if is_vector(text):
        return 'vector'
    text = re.sub(r' <[^>]*>', '', text)
    return re.sub(r' \([^)]*\)$', '', text)


def main():
    random.seed(20261129)
    words = []
    for op0 in range(8, 14):
        for fields in range(4096):
            words.append(op0 | (fields << 4))
    for op0 in range(8):
        for high in range(4096):
            for _ in range(4):
                words.append(op0 | (random.randrange(256) << 4) | (high << 12))
    texts = disassemble(words)
    os.makedirs(GOLDEN, exist_ok=True)
    with gzip.open(os.path.join(GOLDEN, 'instructions.txt.gz'), 'wt', newline='\n') as f:
        for word, text in zip(words, texts):
            f.write('%06x\t%s\n' % (word, normalize(text)))


if __name__ == '__main__':
    main()
