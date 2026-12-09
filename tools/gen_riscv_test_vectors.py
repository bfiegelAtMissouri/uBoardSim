#!/usr/bin/env python3
# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Writes tests/UBoardSim.Tests/RiscVTestVectors.cs from the riscv-tests suite
(https://github.com/riscv-software-src/riscv-tests, BSD license): the operands and results of its RV32 tests of RV32I,
M, Zba, Zbb, Zbs, and Zbkb, for RiscVTests to run on the core.

The test files are run through the C preprocessor (clang) with stand-in headers that turn each test macro into a line
this script reads; tests of pipeline bypassing become plain tests of the same values. Tests written as free-form code
(TEST_CASE) are left out. Run from the repository folder with a riscv-tests checkout:
    python3 tools/gen_riscv_test_vectors.py path/to/riscv-tests
"""
import os
import re
import subprocess
import sys
import tempfile

SUITES = ['rv32ui', 'rv32um', 'rv32uzba', 'rv32uzbb', 'rv32uzbs', 'rv32uzbkb']
OUTPUT = os.path.join('tests', 'UBoardSim.Tests', 'RiscVTestVectors.cs')

RISCV_TEST_H = r'''
#define RVTEST_RV64U
#define RVTEST_RV32U
#define RVTEST_CODE_BEGIN
#define RVTEST_CODE_END
#define RVTEST_PASS
#define RVTEST_FAIL
#define RVTEST_DATA_BEGIN @@DATA
#define RVTEST_DATA_END @@END
'''

TEST_MACROS_H = r'''
#define TEST_RR_OP(n, inst, result, a, b) @@RR|inst|result|a|b|plain
#define TEST_RR_SRC1_EQ_DEST(n, inst, result, a, b) @@RR|inst|result|a|b|rd=rs1
#define TEST_RR_SRC2_EQ_DEST(n, inst, result, a, b) @@RR|inst|result|a|b|rd=rs2
#define TEST_RR_SRC12_EQ_DEST(n, inst, result, a) @@RR|inst|result|a|a|rd=rs1=rs2
#define TEST_RR_DEST_BYPASS(n, c, inst, result, a, b) @@RR|inst|result|a|b|plain
#define TEST_RR_SRC12_BYPASS(n, c1, c2, inst, result, a, b) @@RR|inst|result|a|b|plain
#define TEST_RR_SRC21_BYPASS(n, c1, c2, inst, result, a, b) @@RR|inst|result|a|b|plain
#define TEST_RR_ZEROSRC1(n, inst, result, b) @@RR|inst|result|0|b|rs1=x0
#define TEST_RR_ZEROSRC2(n, inst, result, a) @@RR|inst|result|a|0|rs2=x0
#define TEST_RR_ZEROSRC12(n, inst, result) @@RR|inst|result|0|0|rs1=rs2=x0
#define TEST_RR_ZERODEST(n, inst, a, b) @@RR|inst|0|a|b|rd=x0
#define TEST_IMM_OP(n, inst, result, a, imm) @@IMM|inst|result|a|imm|plain
#define TEST_IMM_SRC1_EQ_DEST(n, inst, result, a, imm) @@IMM|inst|result|a|imm|rd=rs1
#define TEST_IMM_DEST_BYPASS(n, c, inst, result, a, imm) @@IMM|inst|result|a|imm|plain
#define TEST_IMM_SRC1_BYPASS(n, c, inst, result, a, imm) @@IMM|inst|result|a|imm|plain
#define TEST_IMM_ZEROSRC1(n, inst, result, imm) @@IMM|inst|result|0|imm|rs1=x0
#define TEST_IMM_ZERODEST(n, inst, a, imm) @@IMM|inst|0|a|imm|rd=x0
#define TEST_R_OP(n, inst, result, a) @@R|inst|result|a|0|plain
#define TEST_R_SRC1_EQ_DEST(n, inst, result, a) @@R|inst|result|a|0|rd=rs1
#define TEST_R_DEST_BYPASS(n, c, inst, result, a) @@R|inst|result|a|0|plain
#define TEST_BR2_OP_TAKEN(n, inst, a, b) @@BR|inst|1|a|b|plain
#define TEST_BR2_OP_NOTTAKEN(n, inst, a, b) @@BR|inst|0|a|b|plain
#define TEST_BR2_SRC12_BYPASS(n, c1, c2, inst, a, b) @@BR|inst|0|a|b|plain
#define TEST_LD_OP(n, inst, result, offset, base) @@LD|inst|result|offset|base|plain
#define TEST_LD_DEST_BYPASS(n, c, inst, result, offset, base) @@LD|inst|result|offset|base|plain
#define TEST_LD_SRC1_BYPASS(n, c, inst, result, offset, base) @@LD|inst|result|offset|base|plain
#define TEST_ST_OP(n, load, store, result, offset, base) @@ST|load|store|result|offset|base
#define TEST_CASE(...)
#define TEST_PASSFAIL
#define TEST_DATA
#define TEST_JALR_SRC1_BYPASS(...)
#define TEST_LD_ST_BYPASS(...)
#define TEST_ST_LD_BYPASS(...)
#define TEST_ST_SRC12_BYPASS(...)
#define TEST_ST_SRC21_BYPASS(...)
'''


IMMEDIATE_FORMS = {'bset': 'bseti', 'bclr': 'bclri', 'binv': 'binvi', 'bext': 'bexti', 'ror': 'rori'}


def evaluate(expression):
    expression = expression.strip()
    value = eval(re.sub(r'\b(0x[0-9a-fA-F]+|[0-9]+)[uUlL]*\b', r'\1', expression), {})
    return value & 0xFFFF_FFFF


def sign_extend_12(value):
    value &= 0xFFF
    return value - 0x1000 if value & 0x800 else value


def parse_data(lines):
    """The labels and bytes of the data section: (label offsets, bytes)."""
    labels, data = {}, bytearray()
    sizes = {'.byte': 1, '.half': 2, '.hword': 2, '.short': 2, '.word': 4, '.dword': 8, '.quad': 8}
    for line in lines:
        for statement in line.split(';'):
            statement = statement.strip()
            while True:
                match = re.match(r'([A-Za-z_][A-Za-z_0-9]*):\s*(.*)$', statement)
                if not match:
                    break
                labels[match.group(1)] = len(data)
                statement = match.group(2)
            match = re.match(r'(\.[a-z]+)\s*(.*)$', statement)
            if not match or match.group(1) not in sizes:
                continue
            size = sizes[match.group(1)]
            for item in match.group(2).split(','):
                value = eval(item.strip(), {}) & ((1 << (8 * size)) - 1)
                data += value.to_bytes(size, 'little')
    return labels, bytes(data)


def collect(suite_path, stubs):
    cases = {}
    for name in sorted(os.listdir(suite_path)):
        if not name.endswith('.S'):
            continue
        output = subprocess.run(['clang', '-E', '-P', '-x', 'assembler-with-cpp', '-D__riscv_xlen=32', '-I', stubs,
                                 os.path.join(suite_path, name)], check=True, capture_output=True, text=True).stdout
        lines = output.splitlines()
        data_lines, in_data = [], False
        for line in lines:
            if '@@DATA' in line:
                in_data = True
            elif '@@END' in line:
                in_data = False
            elif in_data:
                data_lines.append(line)
        labels, data = parse_data(data_lines)
        for line in lines:
            for marker in re.findall(r'@@(?:RR|IMM|R|BR|LD|ST)\|[^@;]*', line):
                fields = [field.strip() for field in marker[2:].split('|')]
                kind = fields[0]
                if 'ST' == kind:
                    _, load, store, result, offset, base = fields
                    case = (kind, store, load, evaluate(result), sign_extend_12(evaluate(offset)), labels[base])
                    key = store
                elif 'LD' == kind:
                    _, inst, result, offset, base = fields[:5]
                    case = (kind, inst, '', evaluate(result), sign_extend_12(evaluate(offset)), labels[base])
                    key = inst
                else:
                    _, inst, result, a, b, form = fields
                    # The suite writes the Zbs and Zbb immediate forms with the register mnemonic, which the assembler
                    # turns into the immediate instruction.
                    if 'IMM' == kind:
                        inst = IMMEDIATE_FORMS.get(inst, inst)
                    second = sign_extend_12(evaluate(b)) if 'IMM' == kind else evaluate(b)
                    case = (kind, inst, form, evaluate(result), evaluate(a), second)
                    key = inst
                entry = cases.setdefault(key, {'data': data, 'cases': []})
                if case not in entry['cases']:
                    entry['cases'].append(case)
    return cases


def csharp(cases):
    out = ['// SPDX-License-Identifier: MIT',
           '// Copyright (c) 2026 Brian Fiegel.',
           '// Generated by tools/gen_riscv_test_vectors.py from the riscv-tests suite',
           '// (https://github.com/riscv-software-src/riscv-tests, Copyright (c) 2012-2015 The Regents of the University of',
           '// California, BSD license). Do not edit.',
           '',
           'namespace UBoardSim.Tests;',
           '',
           '/// <summary>The operands and results of the riscv-tests RV32 tests of RV32I, M, Zba, Zbb, Zbs, and Zbkb, by',
           '/// instruction.</summary>',
           'static class RiscVTestVectors',
           '{',
           '    /// <summary>A test: its kind (RR register-register, IMM register-immediate, R unary, BR branch taken (A = 1) or',
           '    /// not, LD load, ST store), the registers it names (Form), the expected result, and the operands. For a load',
           '    /// or store, A is the offset and B the address of the data label from the start of <see cref="Data"/>, and',
           '    /// Form names the load that reads a store back.</summary>',
           '    public readonly record struct Case(string Kind, string Form, uint Result, long A, long B);',
           '',
           '    /// <summary>The tests of each instruction.</summary>',
           '    public static readonly Dictionary<string, Case[]> Cases = new()',
           '    {']
    for inst in sorted(cases):
        out.append(f'        ["{inst}"] =')
        out.append('        [')
        for kind, inst_name, form, result, a, b in cases[inst]['cases']:
            out.append(f'            new("{kind}", "{form}", 0x{result:08X}, {a}, {b}),')
        out.append('        ],')
    out += ['    };', '',
            '    /// <summary>The data section of the load and store tests of each instruction.</summary>',
            '    public static readonly Dictionary<string, byte[]> Data = new()',
            '    {']
    for inst in sorted(cases):
        data = cases[inst]['data']
        if any(case[0] in ('LD', 'ST') for case in cases[inst]['cases']):
            out.append(f'        ["{inst}"] = Convert.FromHexString("{data.hex().upper()}"),')
    out += ['    };', '}', '']
    return '\n'.join(out)


def main():
    root = sys.argv[1]
    with tempfile.TemporaryDirectory() as stubs:
        with open(os.path.join(stubs, 'riscv_test.h'), 'w') as file:
            file.write(RISCV_TEST_H)
        with open(os.path.join(stubs, 'test_macros.h'), 'w') as file:
            file.write(TEST_MACROS_H)
        cases = {}
        for suite in SUITES:
            for key, value in collect(os.path.join(root, 'isa', suite), stubs).items():
                entry = cases.setdefault(key, {'data': value['data'], 'cases': []})
                entry['cases'] += [case for case in value['cases'] if case not in entry['cases']]
    with open(OUTPUT, 'w') as file:
        file.write(csharp(cases))


if __name__ == '__main__':
    main()
