#!/usr/bin/env python3
"""Generates the ESP32-S3 vector extension (PIE) encoding table and its decoder golden test.

src/UBoardSim.Xtensa/XtensaPie.cs gets the table rows (between the "Encodings =" line and the closing "];") and the
PieOp enum. Each instruction's encoding comes from Espressif's toolchain, not from the Technical Reference Manual:

1. The opcode bits: the configuration overlay's encode function for the instruction (Opcode_<name>_encode_fns in
   lib/xtensa_esp32s3.so, built from espressif/xtensa-overlays, core esp32s3), called through ctypes. A 24-bit
   instruction's slot buffer is the instruction word. For a 32-bit instruction (op0 14 or 15) the script finds a word
   by disassembling random 32-bit words.
2. The operands: every bit of that word is flipped in turn and the word disassembled with xtensa-esp32s3-elf-objdump.
   A flip that changes the mnemonic is an opcode bit; one that changes one operand gives that operand's bit and its
   weight (an immediate's top bit has a negative weight when the field is signed).
3. The check: random words built from the table must disassemble to the predicted mnemonic and operands, no two
   entries may overlap, and every 24-bit word of op0 0 and 4 and a million random 32-bit words must be a table entry
   exactly when objdump gives a vector instruction.

tests/XtensaGolden/pie.txt.gz: 24 random words of each instruction and objdump's text, which the test suite compares
with uBoardSim's disassembly. One line per word: word (hex) <tab> objdump's text.

Usage: python3 tools/gen_xtensa_pie.py TOOLCHAIN   (TOOLCHAIN is the xtensa-esp-elf folder of Espressif's toolchain,
with bin/ and lib/xtensa_esp32s3.so; tested with esp-15.2.0_20251204). The full 24-bit check takes several minutes.
"""
import ctypes
import gzip
import json
import os
import random
import re
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
TABLE = os.path.join(HERE, '..', 'src', 'UBoardSim.Xtensa', 'XtensaPie.cs')
GOLDEN = os.path.join(HERE, '..', 'tests', 'XtensaGolden', 'pie.txt.gz')
TOOLCHAIN = sys.argv[1]
AS = os.path.join(TOOLCHAIN, 'bin', 'xtensa-esp32s3-elf-as')
OBJDUMP = os.path.join(TOOLCHAIN, 'bin', 'xtensa-esp32s3-elf-objdump')
OVERLAY = ctypes.CDLL(os.path.join(TOOLCHAIN, 'lib', 'xtensa_esp32s3.so'))
ENCODE = ctypes.CFUNCTYPE(None, ctypes.POINTER(ctypes.c_uint32))
SLOTS = 4  # Inst (24-bit), Inst16a, Inst16b, and the 32-bit format's slot.
SYMBOL = re.compile(r'^[0-9a-f]+ <s(\d+)>:')
LINE = re.compile(r'\s*[0-9a-f]+:\s+[0-9a-f]+\s+(\S+)\s*(.*)$')
NON_EE = ['ld.qr', 'st.qr', 'mv.qr']


def mnemonics():
    """The vector instructions: the overlay's ee.* opcode names and the compiler's LD.QR, ST.QR, and MV.QR."""
    strings = subprocess.run(['strings', os.path.join(TOOLCHAIN, 'lib', 'xtensa_esp32s3.so')],
                             check=True, capture_output=True, text=True).stdout.split()
    return sorted(set(s for s in strings if re.fullmatch(r'ee\.[a-z0-9_.]+', s)) | set(NON_EE))


def slot_encodings(name):
    table = (ctypes.c_void_p * SLOTS).in_dll(OVERLAY, 'Opcode_' + name.replace('.', '_') + '_encode_fns')
    result = {}
    for slot in range(SLOTS):
        if table[slot]:
            buffer = (ctypes.c_uint32 * 4)()
            ENCODE(table[slot])(buffer)
            result[slot] = buffer[0]
    return result


def disassemble(words, length):
    """(mnemonic, operands) for each word, each disassembled on its own (a symbol per word restarts decoding)."""
    with tempfile.TemporaryDirectory() as folder:
        source = os.path.join(folder, 'w.s')
        with open(source, 'w') as f:
            f.write('.text\n')
            for k, word in enumerate(words):
                f.write('s%d: .byte %s\n' % (k, ','.join(str(b) for b in word.to_bytes(4, 'little')[:length])))
        obj = os.path.join(folder, 'w.o')
        subprocess.run([AS, '-o', obj, source], check=True)
        output = subprocess.run([OBJDUMP, '-d', obj], check=True, capture_output=True, text=True).stdout
    texts = {}
    current = None
    for line in output.splitlines():
        match = SYMBOL.match(line)
        if match:
            current = int(match.group(1))
            continue
        match = LINE.match(line)
        if match and current is not None and current not in texts:
            operands = [x.strip() for x in match.group(2).split(',')] if match.group(2).strip() else []
            texts[current] = (match.group(1), operands)
    return [texts.get(k, ('?', [])) for k in range(len(words))]


def parse(token):
    match = re.fullmatch(r'([a-z]+)(\d+)', token)
    if match:
        return match.group(1), int(match.group(2))
    value = int(token, 0)
    return 'imm', value - (1 << 32) if value >= 1 << 31 else value


def sample_32bit(names):
    """A word for each 32-bit instruction, from random words of op0 14."""
    random.seed(1)
    found = {}
    while len(found) < len(names):
        words = [(random.getrandbits(32) & ~0xF) | 0xE for _ in range(20000)]
        for word, (mnemonic, _) in zip(words, disassemble(words, 4)):
            if mnemonic in names and mnemonic not in found:
                found[mnemonic] = word
    return found


def probe(name, length, base):
    mnemonic, texts = disassemble([base], length)[0]
    assert mnemonic == name, (name, hex(base), mnemonic)
    bits = ([0] if 4 == length else []) + list(range(4, 8 * length))
    operands = [{'kind': kind, 'base': value, 'bits': []} for kind, value in map(parse, texts)]
    mask = 0xE if 4 == length else 0xF
    for bit, (flipped, flipped_texts) in zip(bits, disassemble([base ^ (1 << bit) for bit in bits], length)):
        changed = [k for k, (a, b) in enumerate(zip(texts, flipped_texts)) if a != b]
        if flipped != name or len(flipped_texts) != len(texts) or 1 != len(changed):
            if not (flipped == name and not changed):
                mask |= 1 << bit
            continue
        k = changed[0]
        kind, value = parse(flipped_texts[k])
        assert kind == operands[k]['kind'], (name, bit)
        delta = value - operands[k]['base']
        operands[k]['bits'].append((bit, delta if 0 == (base >> bit) & 1 else -delta))
    for operand in operands:
        operand['base'] -= sum(weight for bit, weight in operand['bits'] if (base >> bit) & 1)
        assert 0 == operand['base'], (name, operand)
        operand['bits'].sort(key=lambda b: abs(b[1]))
    return {'name': name, 'length': length, 'mask': mask, 'match': base & mask, 'operands': operands}


def predict(entry, word):
    return [sum(weight for bit, weight in o['bits'] if (word >> bit) & 1) for o in entry['operands']]


def check(entries):
    for a in range(len(entries)):
        for b in range(a + 1, len(entries)):
            x, y = entries[a], entries[b]
            common = x['mask'] & y['mask']
            assert x['length'] != y['length'] or (x['match'] & common) != (y['match'] & common), (x['name'], y['name'])
    random.seed(2)
    for entry in entries:
        words = [entry['match'] | (random.getrandbits(8 * entry['length']) & ~entry['mask']) for _ in range(300)]
        for word, (mnemonic, texts) in zip(words, disassemble(words, entry['length'])):
            assert mnemonic == entry['name'] and [parse(t)[1] for t in texts] == predict(entry, word), hex(word)
    by_length = {3: [e for e in entries if 3 == e['length']], 4: [e for e in entries if 4 == e['length']]}

    def ours(word, length):
        return next((e['name'] for e in by_length[length] if e['match'] == word & e['mask']), '')

    random.seed(3)
    spaces = [(3, [(x << 4) | op0 for op0 in (0, 4) for x in range(1 << 20)]),
              (4, [(random.getrandbits(28) << 4) | random.choice((0xE, 0xF)) for _ in range(1000000)])]
    for length, space in spaces:
        for start in range(0, len(space), 40000):
            chunk = space[start:start + 40000]
            for word, (mnemonic, _) in zip(chunk, disassemble(chunk, length)):
                vector = mnemonic.startswith('ee.') or mnemonic in NON_EE
                assert ours(word, length) == (mnemonic if vector else ''), hex(word)


def identifier(name):
    return (name[3:] if name.startswith('ee.') else name).replace('.', '_').upper()


def operand_text(operand):
    bits = ', '.join(str(bit) for bit, _ in operand['bits'])
    if 'imm' == operand['kind']:
        scale = abs(operand['bits'][0][1])
        signed = 'true' if 0 > operand['bits'][-1][1] else 'false'
        return 'Imm(%d, %s, %s)' % (scale, signed, bits)
    return '%s(%s)' % (operand['kind'].upper(), bits)


def row(entry):
    head = '        new(PieOp.%s, "%s", %d, 0x%X, 0x%X, [' % (
        identifier(entry['name']), entry['name'], entry['length'], entry['mask'], entry['match'])
    parts = [operand_text(o) for o in entry['operands']]
    line = head + ', '.join(parts) + ']),'
    if len(line) <= 120:
        return [line]
    lines, current = [head], '           '
    for k, part in enumerate(parts):
        piece = ' ' + part + (']),' if len(parts) - 1 == k else ',')
        if len(current) + len(piece) > 120:
            lines.append(current)
            current = '           '
        current += piece
    return lines + [current]


def write_table(entries):
    with open(TABLE) as f:
        text = f.read()
    names = [identifier(e['name']) for e in entries]
    lines, current = [], '   '
    for name in names:
        if len(current) + len(name) + 2 > 120:
            lines.append(current)
            current = '   '
        current += ' ' + name + ','
    enum = '\n'.join(lines + [current])
    text = re.sub(r'(public enum PieOp\n\{\n).*?(\n\})', lambda m: m.group(1) + enum + m.group(2), text, flags=re.S)
    rows = '\n'.join(line for e in entries for line in row(e))
    text = re.sub(r'(Encodings =\n    \[\n).*?(\n    \];)', lambda m: m.group(1) + rows + m.group(2), text, flags=re.S)
    with open(TABLE, 'w', newline='\n') as f:
        f.write(text)


def write_golden(entries):
    random.seed(4)
    with gzip.open(GOLDEN, 'wt', newline='\n') as f:
        for entry in entries:
            words = [entry['match'] | (random.getrandbits(8 * entry['length']) & ~entry['mask']) for _ in range(24)]
            for word, (mnemonic, texts) in zip(words, disassemble(words, entry['length'])):
                f.write('%x\t%s\n' % (word, mnemonic + ('\t' + ', '.join(texts) if texts else '')))


def main():
    names = mnemonics()
    encodings = {name: slot_encodings(name) for name in names}
    words32 = sample_32bit([n for n in names if 0 not in encodings[n]])
    entries = []
    for name in names:
        if 0 in encodings[name]:
            entries.append(probe(name, 3, encodings[name][0]))
        else:
            entries.append(probe(name, 4, words32[name]))
    check(entries)
    write_table(entries)
    write_golden(entries)
    print('%d instructions' % len(entries))


if __name__ == '__main__':
    main()
