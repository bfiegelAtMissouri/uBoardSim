# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Derive what the 68HC11 does in the instruction goldens (tests/Hc11Golden/cpu) and the interrupt-latency probes
(tests/Hc11Golden/probes/P_lat_*, P_irqlat_*) from what Wookie 2.3.6 did.

Each NAME.wookie holds Wookie's results. Where Wookie differs from the Motorola documents (M68HC11RM Rev. 6.1 and
M68HC11ERG Rev. 2.1; tools/measurements/wookie/WookieQuirks.md lists the differences), this script works out the
documented result from the program's inputs and writes the bytes that change to NAME.spec. The tests then run every
golden with Hc11Behavior.Specification and require Wookie's results with NAME.spec's bytes in their place
(Hc11WookieGoldenTests). Nothing here comes from the simulator: the inputs are read from the program text and the
rules are the manual's.

Before it uses a rule, the script checks it against Wookie's results: every bit that the quirk does not explain must
match what Wookie recorded, so a wrong input or a wrong rule stops the script.

For the latency probes, a timing model takes each instruction's E cycles from the guide
(tools/hc11_opcodes/instruction_set_erg.json). Two constants the programs do not show (TCNT when the loop starts, and
how far into the routine TCNT is read) are found by requiring the model, with Wookie's interrupt timing, to give every
TCNT value and return address Wookie recorded; the model then gives the guide's timing with the same constants. One set
fits all 144 interrupts recorded: TCNT is 2 at the first instruction, and RTIF comes at multiples of the RTI period
counted in E cycles from reset (TCNT 2, 8194, ...), 8 E cycles early in Wookie.

usage: python3 gen_spec.py [tests/Hc11Golden]
"""
import json, os, re, sys

GOLDEN = sys.argv[1] if len(sys.argv) > 1 else 'tests/Hc11Golden'
FOLDER = os.path.join(GOLDEN, 'cpu')
GUIDE = os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', '..', '..', 'hc11_opcodes', 'instruction_set_erg.json')
C, V, Z, N, H = 0x01, 0x02, 0x04, 0x08, 0x20
PATS = [0x00, 0x01, 0x20, 0x21, 0x0E, 0x0F, 0x2E, 0x2F]

# W13: E cycles in the guide minus E cycles in Wookie.
CYCLE_DELTA = {('ASLD', 'INH'): 1, ('LSLD', 'INH'): 1, ('BCLR', 'DIR'): 3, ('BSET', 'DIR'): 1, ('CPD', 'DIR'): 1,
               ('MUL', 'INH'): -1, ('SBCA', 'DIR'): 1, ('SBCB', 'DIR'): 1, ('TST', 'IND,Y'): 1}
for mode in ('IMM', 'DIR', 'EXT', 'IND,X', 'IND,Y'):
    CYCLE_DELTA[('CPX', mode)] = 1
    CYCLE_DELTA[('CPY', mode)] = 1


def number(text):
    text = text.strip().lstrip('#')
    if text.startswith('$'): return int(text[1:], 16)
    if text.startswith('%'): return int(text[1:], 2)
    return int(text) if text.isdigit() else None      # a label, as in the branch vectors; never needed


def read_wookie(path):
    """The memory blocks of a .wookie file as {address: byte}."""
    memory, address = {}, None
    for line in open(path).read().replace('\r', '').split('\n'):
        line = line.strip()
        if not line or line.startswith('#'): continue
        word = line.split()[0]
        if 'memory' == word: address = int(line.split()[1], 16)
        elif word in ('mode', 'max', 'stop', 'poke', 'register', 'display', 'display-warning'): address = None
        elif address is not None:
            for h in line.split():
                memory[address] = int(h, 16)
                address += 1
    return memory


def set_flags(cc, mask, values):
    return (cc & ~mask) | (values & mask)


def nz(r, bits=8):
    return (N if r >> (bits - 1) & 1 else 0) | (0 if r else Z)


# ---------------------------------------------------------------- the manual's rules

def sbc(x, m, carry):
    """SBCA/SBCB (M68HC11RM): R = X - M - C. Returns (result, NZVC)."""
    r = (x - m - carry) & 0xFF
    flags = nz(r) | (V if (x ^ m) & (x ^ r) & 0x80 else 0) | (C if x < m + carry else 0)
    return r, flags


def daa(a, cc):
    """DAA (M68HC11RM, DAA table): the correction follows the digits, H, and C. Returns (A, NZVC).
    The manual leaves V undefined; the simulator's Motorola behavior takes it from the binary addition of the
    correction, and this does the same."""
    hi, lo, carry, corr = a >> 4, a & 0x0F, cc & C, 0
    if cc & H or 9 < lo: corr |= 0x06
    if carry or 9 < hi or (8 < hi and 9 < lo): corr |= 0x60; carry = 1
    r = (a + corr) & 0xFF
    return r, nz(r) | (V if (a ^ r) & (corr ^ r) & 0x80 else 0) | (C if carry else 0)


def shift_v(cc):
    """ASR, LSR, ROR (M68HC11RM): V = N xor C after the shift."""
    return set_flags(cc, V, V if bool(cc & N) != bool(cc & C) else 0)


# ---------------------------------------------------------------- one-instruction vectors (CPUnn)

def vectors(source):
    """(number, mnemonic, mode, {inputs}) for each "* vector N: MNEMONIC MODE" in a gen_cpu.py program."""
    lines = source.replace('\r', '').split('\n')
    out = []
    for i, line in enumerate(lines):
        m = re.match(r'\* vector (\d+): (\S+) (\S+)$', line)
        if not m: continue
        v = {'mem': {}, 'instruction': None}
        last_a = None
        for body in lines[i + 1:]:
            if body.startswith('* vector') or body.startswith('CAPTURE'): break
            f = body.split('\t')
            op, arg = (f[1].upper(), f[2] if 2 < len(f) else '') if 1 < len(f) else ('', '')
            if 'LDD' == op and '$100E' == arg: v['started'] = True; continue
            if not v.get('started'): continue
            if 'STD' == op and 'row' not in v: v['row'] = number(arg) - 11
            elif 'LDAA' == op and arg.startswith('#'): last_a = number(arg)
            elif 'STAA' == op and v['instruction'] is None and 'a' not in v: v['mem'][number(arg)] = last_a
            elif 'LDX' == op and v['instruction'] is None: v['x'] = number(arg)
            elif 'LDY' == op and v['instruction'] is None: v['y'] = number(arg)
            elif 'LDY' == op: v['operand'] = number(arg)
            elif 'LDAB' == op and v['instruction'] is None: v['b'] = number(arg)
            elif 'PSHA' == op and v['instruction'] is None and 'a' not in v: v['a'] = last_a
            elif 'TAP' == op and v['instruction'] is None: v['cc'] = last_a
            elif 'PULA' == op and v['instruction'] is None: v['instruction'] = 'next'
            elif 'next' == v['instruction']: v['instruction'] = (op, arg)
            if 'JSR' == op: break
        out.append((int(m.group(1)), m.group(2), m.group(3), v))
    return out


def spec_vector(mn, mode, v, row):
    """The row the manual gives, from Wookie's row and the vector's inputs. Returns (row, quirks)."""
    row, quirks = list(row), set()
    cc = row[0]
    shift_quirk = {'ASR': 'W06', 'ASRA': 'W06', 'ASRB': 'W06', 'LSR': 'W07', 'LSRA': 'W07', 'LSRB': 'W07', 'LSRD': 'W07',
                   'ROR': 'W08', 'RORA': 'W08', 'RORB': 'W08'}
    if mn in shift_quirk:
        row[0] = shift_v(cc)
        quirks.add(shift_quirk[mn])
    if 'ASR' == mn and 'IND,Y' == mode:
        # W09: Wookie stores the result at X + n. The manual stores it at Y + n, where the row's operand bytes are.
        m0, m1 = v['mem'][v['operand']], v['mem'][v['operand'] + 1]
        r = (m0 >> 1) | (m0 & 0x80)
        if (r != row[9] or m1 != row[10] or v['y'] != row[5] << 8 | row[6]): quirks.add('W09')
        row[9], row[10] = r, m1
        row[5], row[6] = v['y'] >> 8, v['y'] & 0xFF
        assert cc & C == m0 & 1 and nz(r) == cc & (N | Z), ('ASR n,Y', v)
    if mn in ('EORA', 'EORB') and not ('EORB' == mn and 'IND,Y' == mode):
        result = row[1] if 'EORA' == mn else row[2]
        row[0] = set_flags(row[0], N, nz(result) & N)
        quirks.add('W05')
    if mn in ('TAB', 'TBA'):
        result = row[2] if 'TAB' == mn else row[1]
        row[0] = set_flags(row[0], N | Z | V, nz(result))
        quirks.add('W04')
    if 'BCLR' == mn:
        row[0] = set_flags(row[0], V, 0)
        quirks.add('W11')
    if mn in ('SBCA', 'SBCB'):
        x = v['a'] if 'SBCA' == mn else v['b']
        op, arg = v['instruction']
        m = number(arg) if 'IMM' == mode else v['mem'][v['operand']]
        r, flags = sbc(x, m, v['cc'] & C)
        assert r == (row[1] if 'SBCA' == mn else row[2]), ('SBC result', v)
        assert flags & (N | Z) == cc & (N | Z), ('SBC N Z', v)
        row[0] = set_flags(cc, N | Z | V | C, flags)
        quirks.add('W10')
    if 'DAA' == mn:
        a, flags = daa(v['a'], v['cc'])
        row[1] = a
        row[0] = set_flags(cc, N | Z | V | C, flags)
        row[15] = a      # the program pushes A to $0FF0, the last stack byte, after DAA
        quirks.add('W12')
    cycles = row[11] << 8 | row[12]
    if 0xFF < cycles:
        quirks.add('W14')   # Wookie's TCNT read was $100 off; the real count is under 256 E cycles
        cycles &= 0xFF
    delta = CYCLE_DELTA.get((mn, mode), 0)
    if delta: quirks.add('W13')
    cycles += delta
    row[11], row[12] = cycles >> 8, cycles & 0xFF
    return row, quirks


def spec_vectors(name, source, wookie):
    expected, quirks = dict(wookie), set()
    for n, mn, mode, v in vectors(source):
        start = v['row']
        row = [wookie[start + k] for k in range(16)]
        if 'DAA' == mn: assert row[15] == row[1], (name, n, 'DAA stack byte')
        new, q = spec_vector(mn, mode, v, row)
        if new != row: quirks |= q
        for k in range(16): expected[start + k] = new[k]
    return expected, quirks


# ---------------------------------------------------------------- exhaustive programs (X_...)

def exhaustive(name, wookie):
    """X_ programs from gen_exhaustive.py: (result, CCR) pairs at $4000 for VAL = 0-255 and the 8 patterns."""
    rules = {
        'X_ASRA': ('W06', V, lambda val, cc: shift(val >> 1 | val & 0x80, val & 1)),
        'X_ASRM': ('W06', V, lambda val, cc: shift(val >> 1 | val & 0x80, val & 1)),
        'X_LSRA': ('W07', V, lambda val, cc: shift(val >> 1, val & 1)),
        'X_LSRM': ('W07', V, lambda val, cc: shift(val >> 1, val & 1)),
        'X_RORA': ('W08', V, lambda val, cc: shift(val >> 1 | (cc & C) << 7, val & 1)),
        'X_RORM': ('W08', V, lambda val, cc: shift(val >> 1 | (cc & C) << 7, val & 1)),
        'X_LSRD': ('W07', V, lambda val, cc: lsrd(val << 8 | (val ^ 0xA5))),
        'X_EOR0': ('W05', N, lambda val, cc: logic(val)),
        'X_EOR8': ('W05', N, lambda val, cc: logic(val ^ 0x80)),
        'X_TAB': ('W04', N | Z, lambda val, cc: logic(val)),
        'X_TBA': ('W04', N | Z, lambda val, cc: logic(val)),
        'X_BCLR': ('W11', V, lambda val, cc: logic(val & 0xF0)),
        'X_SBC7': ('W10', V | C, lambda val, cc: sbc(val, 0x7F, cc & C)),
        'X_SBCF': ('W10', V | C, lambda val, cc: sbc(val, 0xFF, cc & C)),
        'X_DAA': ('W12', None, lambda val, cc: daa(val, cc)),
    }
    if name not in rules: return None
    quirk, mask, rule = rules[name]
    expected = dict(wookie)
    for p, pattern in enumerate(PATS):
        for val in range(256):
            address = 0x4000 + 2 * (p * 256 + val)
            result, flags, affected = (rule(val, pattern) + (N | Z | V | C,))[:3]
            cc = set_flags(wookie[address + 1], affected, flags)
            if mask is not None:      # DAA (no mask) differs from Wookie in A and in every flag it sets
                assert result == wookie[address], (name, val, pattern, 'result')
                assert 0 == (cc ^ wookie[address + 1]) & ~mask, (name, val, pattern, 'flags outside the quirk')
            expected[address], expected[address + 1] = result, cc
    return expected, {quirk}


def logic(r):
    """Logic instructions, transfers, and BCLR: N and Z from the value, V cleared, C unchanged."""
    return r, nz(r), N | Z | V


def shift(r, carry):
    """ASR, LSR, ROR: N and Z from the result, C from the bit shifted out, V = N xor C."""
    flags = nz(r) | (C if carry else 0)
    return r, flags | (V if bool(flags & N) != bool(carry) else 0)


def lsrd(d):
    r = d >> 1
    return r >> 8, nz(r, 16) | (C | V if d & 1 else 0)


def asr_y(wookie):
    """X_ASRY: ASR $20,Y and ASR $05,Y. The manual shifts the bytes at Y + n; Wookie stored them at X + n."""
    expected = dict(wookie)
    assert 0xC6 == wookie[0x51A0] and 0xC0 == wookie[0x5805]
    expected[0x51A0] = expected[0x5805] = 0x00
    expected[0x0320], expected[0x0405] = 0xC6, 0xC0      # $8D and $81 shifted right
    return expected, {'W09'}


def tcnt(wookie):
    """X_TCNT: LDD $100E every 30 E cycles (29 in Wookie: CPY # takes 5 in the guide, 4 in Wookie), then LDAA $100F
    and LDAA $100E 8 cycles apart every 32 E cycles (31 in Wookie: CPX # takes 4, 3 in Wookie)."""
    first = wookie[0x2000] << 8 | wookie[0x2001]

    def check(period1, period2, start2, glitch):
        out = {}
        for n in range(1024):
            t = (first + period1 * n) & 0xFFFF
            if glitch and 0 == t & 0xFF: t = (t - 0x100) & 0xFFFF      # W14
            out[0x2000 + 2 * n], out[0x2001 + 2 * n] = t >> 8, t & 0xFF
        for n in range(1024):
            t = start2 + period2 * n
            out[0x2800 + 2 * n], out[0x2801 + 2 * n] = t & 0xFF, ((t + 8) >> 8) & 0xFF
        return {a: b for a, b in out.items() if a in wookie}      # only the bytes read from Wookie's Memory window

    # The second loop's first read comes a fixed number of cycles after the first loop's last read; find it from
    # Wookie's data, then require the model to reproduce every byte Wookie recorded.
    last1 = first + 29 * 1023
    gap = (wookie[0x2800] - last1) & 0xFF
    model = check(29, 31, last1 + gap, True)
    bad = [a for a in model if model[a] != wookie[a]]
    assert not bad, ('X_TCNT model', [hex(a) for a in bad[:8]])
    expected = dict(wookie)
    expected.update(check(30, 32, first + 30 * 1023 + gap + 1, False))
    return expected, {'W13', 'W14'}


# ---------------------------------------------------------------- output

REASONS = {
    'W04': 'W04: TAB and TBA clear N and Z when the value calls for it.',
    'W05': 'W05: EORA and EORB clear N when the result is positive.',
    'W06': 'W06: ASR sets V = N xor C.',
    'W07': 'W07: LSR and LSRD set V = N xor C (that is, V = C).',
    'W08': 'W08: ROR sets V = N xor C.',
    'W09': 'W09: ASR n,Y stores the result at Y + n.',
    'W10': 'W10: SBC computes A - M - C, with C and V from that subtraction.',
    'W11': 'W11: BCLR clears V.',
    'W12': 'W12: DAA corrects by the digits, H, and C for every value of A (V, which the manual leaves undefined, comes from the binary addition of the correction).',
    'W13': 'W13: E-clock cycles from the guide.',
    'W14': 'W14: a 16-bit read of TCNT returns both bytes from the same moment.',
    'W15': 'W15: entering an interrupt routine takes 12 E cycles, an interrupt ending WAI reaches the routine 12 E cycles later, and RTIF is set at the end of each period.',
}


def write_spec(path, name, wookie, expected, quirks):
    changed = sorted(a for a in expected if expected[a] != wookie.get(a))
    if not changed:
        if os.path.exists(path): os.remove(path)
        return 0
    rows = sorted({a & ~0xF for a in changed})
    with open(path, 'w', newline='\n') as f:
        f.write(f'# {name}: where the Motorola documents give a different result than Wookie 2.3.6\n')
        f.write('# (tools/measurements/wookie/WookieQuirks.md). Written by tools/measurements/wookie/goldens/gen_spec.py.\n')
        for q in sorted(quirks): f.write(f'# {REASONS[q]}\n')
        for start in rows:
            if all(start + k in expected for k in range(16)):
                f.write(f'memory {start:04X}\n')
                f.write(' '.join(f'{expected[start + k]:02X}' for k in range(16)) + '\n')
            else:
                for a in (a for a in changed if start == a & ~0xF):
                    f.write(f'memory {a:04X}\n{expected[a]:02X}\n')
    return len(changed)


# ---------------------------------------------------------------- interrupt-latency probes

class Program:
    """Just enough of a probe program for its timing: each instruction's address, E cycles, and operand."""

    def __init__(self, source):
        table = json.load(open(GUIDE))
        self.guide = {(e['mn'], e['mode']): e for e in table}
        lines = [l.split(';')[0] for l in source.replace('\r', '').split('\n') if l and not l.startswith('*')]
        self.symbols, self.code = {}, []
        for _ in range(2):      # the second pass knows every label
            pc, self.code = 0, []
            for line in lines:
                f = line.split('\t')
                label, op, arg = f[0], (f[1].upper() if 1 < len(f) else ''), (f[2].split()[0] if 2 < len(f) and f[2].split() else '')
                if label: self.symbols[label] = pc
                if 'ORG' == op: pc = number(arg); continue
                if 'RMB' == op: pc += number(arg); continue
                if 'FCB' == op: pc += len(arg.split(',')); continue
                if 'FDB' == op: pc += 2 * len(arg.split(',')); continue
                if op in ('END', ''): continue
                mode = self.mode(op, arg)
                e = self.guide[(op, mode)]
                size = (2 if e['pre'] else 1) + (0 if 'INH' == mode else len(e['operand'].replace('—', '').split()))
                cycles = 14 if 'WAI' == op else int(e['cycles'])      # the guide gives WAI "14 + n": 14 to stack, then the wait
                self.code.append({'address': pc, 'op': op, 'mode': mode, 'arg': arg, 'cycles': cycles, 'label': label})
                pc += size

    def mode(self, op, arg):
        if not arg or (op, 'INH') in self.guide: return 'INH'
        if (op, 'REL') in self.guide: return 'REL'
        if arg.startswith('#'): return 'IMM'
        if arg.upper().endswith(',X'): return 'IND,X'
        if arg.upper().endswith(',Y'): return 'IND,Y'
        value = number(arg) if arg[0] in '$%0123456789' else self.symbols.get(arg, 0x10000)
        return 'DIR' if 0xFF >= value and (op, 'DIR') in self.guide else 'EXT'

    def at(self, label):
        return next(i for i, c in enumerate(self.code) if c['label'] == label)


def latency_model(program, source, isr_label, wookie, start, read_at, taken_at_flag, rti_phase):
    """TCNT values and return addresses the ISR records, with Wookie's interrupt timing or the guide's."""
    code = program.code
    loop, isr = program.at('LOOP'), program.at(isr_label)
    # The routine up to RTI, with BNE OUT taken (every interrupt but the last, which stops).
    isr_cycles = sum(c['cycles'] for c in code[isr:] if 'STOP' != c['op'])
    kind = 'rti' if 'FFF0' in source else 'tof' if 'FFDE' in source else 'oc2'
    entry, wai_entry, early = (11, 2, 8 if 'rti' == kind else 0) if wookie else (12, 12, 0)
    early -= rti_phase if 'rti' == kind else 0      # where the RTI divider stands against TCNT, the same in both
    toc2 = 0x1000
    period = {'rti': 8192, 'tof': 65536}.get(kind)
    count = 16 if 'N' in program.symbols else 1

    def next_flag(after):
        if 'oc2' == kind:
            t = (after - toc2) // 65536 * 65536 + toc2
            return t if t > after else t + 65536
        t = (after + early) // period * period + period - early
        return t

    loop_cycles = sum(c['cycles'] for c in code[loop:next(k for k in range(loop, len(code)) if 'BRA' == code[k]['op']) + 1])
    records, t, i = [], start + sum(c['cycles'] for c in code[:loop] if c['address'] >= 0xC000), loop
    flag = next_flag(t - 1)
    while len(records) < count:
        c = code[i]
        if 'WAI' == c['op']:
            stacked = t + c['cycles']
            start = max(flag, stacked) + wai_entry
            ret = code[i + 1]['address']
        elif flag < t or (taken_at_flag and flag == t):
            start = t + entry
            ret = c['address']
        else:
            if loop == i and flag > t + 2 * loop_cycles:      # no flag due this pass: skip whole passes of the loop
                passes = (flag - t) // loop_cycles - 1
                t += passes * loop_cycles
                continue
            t += c['cycles']
            i = loop if 'BRA' == c['op'] else i + 1
            continue
        sample = start + read_at
        if wookie and 0 == sample & 0xFF: sample -= 0x100      # W14
        records.append((sample & 0xFFFF, ret))
        if 'oc2' == kind: toc2 = (toc2 + 1234) & 0xFFFF
        t = start + isr_cycles
        flag = next_flag(t)
        i = program.code.index(next(c for c in code if c['address'] == ret))
    return records


def latency_probes(folder):
    """Every P_lat_ and P_irqlat_ probe, with one set of constants: TCNT at the first instruction, how far into the
    routine TCNT is read, and whether an interrupt whose flag is set at an instruction boundary is taken there."""
    probes = []
    for name in sorted(f[:-4] for f in os.listdir(folder) if re.match(r'P_(lat|irqlat)_.*\.asm$', f)):
        source = open(os.path.join(folder, name + '.asm'), encoding='latin-1').read()
        wookie = read_wookie(os.path.join(folder, name + '.wookie'))
        program = Program(source)
        table = 0x0100 if 'TAB' in program.symbols else 0x0000
        count = 16 if 'N' in program.symbols else 1
        recorded = [(wookie[table + 4 * n] << 8 | wookie[table + 4 * n + 1], wookie[table + 4 * n + 2] << 8 | wookie[table + 4 * n + 3])
                    for n in range(count)]
        probes.append((name, source, wookie, program, table, recorded))
    probes.sort(key=lambda probe: 'wai' not in probe[0])      # the WAI probes settle the constants fastest
    fits = [(start, read_at, at_flag, phase) for read_at in range(0, 16) for phase in range(-12, 13)
            for start in range(0, 0x100) for at_flag in (False, True)
            if all(latency_model(p, s, 'ISR', True, start, read_at, at_flag, phase) == r for _, s, _, p, _, r in probes)]
    predictions = {tuple(tuple(latency_model(p, s, 'ISR', False, *fit)) for _, s, _, p, _, _ in probes) for fit in fits}
    assert fits, 'no timing constants reproduce what Wookie recorded'
    assert 1 == len(predictions), f'{len(predictions)} different predictions fit what Wookie recorded: {fits}'
    print(f'latency probes: {len(fits)} sets of constants fit, for example {fits[0]} (TCNT at the first instruction, '
          'cycles into the routine to the TCNT read, taken when the flag is set at the boundary, RTI phase)')
    for (name, _, wookie, _, table, _), predicted in zip(probes, predictions.pop()):
        expected = dict(wookie)
        for n, (tcnt, ret) in enumerate(predicted):
            a = table + 4 * n
            expected[a], expected[a + 1], expected[a + 2], expected[a + 3] = tcnt >> 8, tcnt & 0xFF, ret >> 8, ret & 0xFF
        count = write_spec(os.path.join(folder, name + '.spec'), name, wookie, expected, {'W15'})
        if count: print(f'{name}: {count} bytes')


def main():
    latency_probes(os.path.join(GOLDEN, 'probes'))
    for wookie_file in sorted(f for f in os.listdir(FOLDER) if f.endswith('.wookie')):
        name = wookie_file[:-7]
        wookie = read_wookie(os.path.join(FOLDER, wookie_file))
        source = open(os.path.join(FOLDER, name + '.asm'), encoding='latin-1').read()
        if name.startswith('CPU'): result = spec_vectors(name, source, wookie)
        elif 'X_ASRY' == name: result = asr_y(wookie)
        elif 'X_TCNT' == name: result = tcnt(wookie)
        else: result = exhaustive(name, wookie)
        if result is None: continue
        count = write_spec(os.path.join(FOLDER, name + '.spec'), name, wookie, *result)
        if count: print(f'{name}: {count} bytes')


if __name__ == '__main__':
    main()
