# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes PieCases.h, the instructions that S3Pie runs: every PIE instruction of src/UBoardSim.Xtensa/XtensaPie.cs with random
operands, eight times. With "more", those that S3PieMore runs: every shift amount, rounding with any amount, every bit reversal
width, and instructions whose registers coincide. usage: gen_pie_cases.py XtensaPie.cs PieCases.h [more]"""

import random
import re
import sys

VARIANTS = 8
source = open(sys.argv[1]).read()
source = source[source.index("PieEncoding[] Encodings"):]
operand = re.compile(r"(Q|A|F)\(([\d, ]+)\)|Imm\((\d+), (true|false), ([\d, ]+)\)")
entry = re.compile(r'new\(PieOp\.(\w+), "([\w.]+)", (\d), 0x(\w+), 0x(\w+)(?:, \[(.*?)\])?\)(?=,\s*\n|\s*\n)', re.S)
# Instructions whose address is an address register plus an immediate, not afterwards increased by it.
offset_first = {"LD_QR", "ST_QR"}
memory = re.compile(r"LD|ST_|STF|STXQ|SRCQ_128|VST")


def encode(op, match, fields, registers=range(8), floats=range(16), pick=None):
    word = int(match, 16)
    for kind, bits, scale, signed, immediate_bits in operand.findall(fields or ""):
        positions = [int(b) for b in (bits or immediate_bits).split(",")]
        if "Q" == kind:
            value = random.choice(registers)
        elif "A" == kind:
            low = 4 if memory.search(op) else 8
            value = random.randrange(low, low + (4 if 4 == low else 8)) if pick is None else low + random.randrange(2)
        elif "F" == kind:
            value = random.choice(floats)
        elif op in offset_first:
            value = random.choice([-3, -2, -1, 0, 1, 2, 3]) & ((1 << len(positions)) - 1)
        else:
            value = random.randrange(1 << len(positions))
        for k, position in enumerate(positions):
            word = word & ~(1 << position) | (value >> k & 1) << position
    return word


encodings = entry.findall(source)
short = lambda name: name[3:] if name.startswith("ee.") else name


def more():
    """(name, word, length, SAR or -1, FFT_BIT_WIDTH or -1, a8 to a15 or None)"""
    by_name = {short(e[1]): e for e in encodings}
    by_sar = "vmul.s8 vmul.s16 vmul.u8 vmul.u16 cmul.s16 fft.cmul.s16.ld.xp fft.cmul.s16.st.xp fft.ams.s16.ld.incp vsl.32 vsr.32".split()
    by_register = "vrelu.s8 vrelu.s16 vprelu.s8 vprelu.s16 srs.accx srcmb.s8.qacc srcmb.s16.qacc".split()
    for amount in range(64):
        for name in by_sar + by_register:
            op, mnemonic, length, mask, match, fields = by_name[name]
            for flag in (0, 1) if name.startswith("sr") else (0,):
                word = encode(op, match, fields)
                if name.startswith("sr"):
                    position = int(operand.findall(fields)[-1][4])
                    word = word & ~(1 << position) | flag << position
                yield name, word, int(length), amount if name in by_sar else -1, -1, amount if name in by_register else None
        for name in "srs.accx srcmb.s8.qacc srcmb.s16.qacc".split():
            op, mnemonic, length, mask, match, fields = by_name[name]
            word = encode(op, match, fields) | 1 << int(operand.findall(fields)[-1][4])
            yield name, word, int(length), -1, -1, random.randrange(1 << 27) << 5 | random.randrange(12)
            yield name, word, int(length), -1, -1, 1 << random.randrange(5, 32) | random.randrange(6)
        op, mnemonic, length, mask, match, fields = by_name["bitrev"]
        yield "bitrev", encode(op, match, fields), int(length), -1, amount & 15, None
    for op, mnemonic, length, mask, match, fields in encodings:
        kinds = [k[0] for k in operand.findall(fields or "")]
        if 2 <= kinds.count("Q") or 2 <= kinds.count("F") or 2 <= kinds.count("A"):
            for k in range(6):
                yield short(mnemonic), encode(op, match, fields, range(2 + k % 2), range(3), 2), int(length), -1, -1, None


def write_code(out, words):
    out.write('#ifdef __ASSEMBLER__\n    .section .text.pie_cases, "ax"\n')
    for n, (word, length) in enumerate(words):
        out.write("    .align 4\npie_case_%d: .byte %s\n    j pie_finish\n" % (n, ", ".join("0x%02x" % (word >> 8 * k & 255) for k in range(length))))
    out.write('    .section .rodata.pie_cases, "a"\n    .align 4\n    .global pie_cases\npie_cases:\n')
    out.writelines("    .long pie_case_%d\n" % n for n in range(len(words)))


random.seed(3)
if 3 < len(sys.argv):
    cases = list(more())
    with open(sys.argv[2], "w") as out:
        out.write("// SPDX-License-Identifier: MIT\n// Copyright (c) 2026 Brian Fiegel.\n//\n// Written by gen_pie_cases.py.\n#define CASES %d\n" % len(cases))
        write_code(out, [(word, length) for name, word, length, *rest in cases])
        out.write("#else\nstruct PieCase { const char* name; int8_t sar, width; bool amounts; uint32_t amount; };\nstatic const PieCase pieSettings[] = {\n")
        for name, word, length, sar, width, amount in cases:
            out.write('    { "%s", %d, %d, %s, 0x%x },\n' % (name, sar, width, "false" if amount is None else "true", amount or 0))
        out.write("};\n#endif\n")
    print(len(cases), "cases")
    sys.exit()
cases, names = [], []
for variant in range(VARIANTS):
    for op, mnemonic, length, mask, match, fields in encodings:
        cases.append((encode(op, match, fields), int(length)))
        names.append(mnemonic)
with open(sys.argv[2], "w") as out:
    out.write("// SPDX-License-Identifier: MIT\n// Copyright (c) 2026 Brian Fiegel.\n//\n// Written by gen_pie_cases.py.\n#define CASES %d\n#define DISTINCT %d\n" % (len(cases), len(encodings)))
    write_code(out, cases)
    out.write("#else\nstatic const char* const pieNames[] = {\n")
    for n in range(0, len(encodings), 4):
        out.write("    " + " ".join('"%s",' % name[3:] if name.startswith("ee.") else '"%s",' % name for name in names[n:n + 4]) + "\n")
    out.write("};\n#endif\n")
print(len(encodings), "instructions,", len(cases), "cases")
