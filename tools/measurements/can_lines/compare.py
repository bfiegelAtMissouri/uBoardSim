# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Condenses can_lines's printout: for each test, the TX level in each bit (0 dominant, 1 recessive), then the changes of the other values,
each with its bit and, after a point, its hundredths of a bit. With two files, prints the tests that differ."""
import re, sys
def read(path):
    tests, out, name = {}, [], None
    for line in open(path):
        line = line.rstrip()
        m = re.match(r'\[(.*)\]$', line)
        if m: name = m[1]; events = []; continue
        m = re.match(r'\s*(\d+) t(\d) r(\d) (.*)', line)
        if name and m: events.append((int(m[1]), int(m[2]), int(m[3]), m[4])); continue
        if name and line.startswith(' end'):
            text, level, at, state, rows = '', 1, 0, None, []
            for t, tx, rx, rest in events:
                if tx != level:
                    bit = round(t / 100); text += str(level) * (bit - at); level, at = tx, bit
                fields = {m[0]: m[1] for m in re.findall(r'(st|ir|rec|tec|m|lost|ecc)([0-9a-f]+)\b', rest)}
                interrupts, now = int(fields['ir'], 16), {k: fields[k] for k in ('st', 'rec', 'tec', 'm')}
                extra = [f'{k}{fields[k]}' for k in ('lost', 'ecc') if k in fields]
                if now == state and not interrupts & ~1: continue
                if not t: state = now; rows.append([0, interrupts, now, extra]); continue
                state = now
                # The program reads one register after another: what changed at one sample point is one row.
                if rows and rows[-1][0] and t // 10 - rows[-1][0] // 10 <= 1: rows[-1][1:] = [rows[-1][1] | interrupts, now, rows[-1][3] + extra]
                else: rows.append([t, interrupts, now, extra])
            tests[name] = [text + str(level)] + [f'{t/100:.1f}: ' + ' '.join([f'{k}{v}' for k, v in now.items()] + ([f'ir{ir:02x}'] if ir else []) + extra) for t, ir, now, extra in rows if t] + [line.strip()]
            name = None; continue
        if line: tests[line if ':' not in line else line.split(':')[0]] = [line]
    return tests
a = read(sys.argv[1])
b = read(sys.argv[2]) if 2 < len(sys.argv) else None
def alike(x, y):
    a, b = re.match(r'(\d+\.\d): (.*)', x), re.match(r'(\d+\.\d): (.*)', y)
    if a and b: return a[2] == b[2] and .25 > abs(float(a[1]) - float(b[1]))
    # The last bit of a test may be cut.
    return x == y or set(x + y) <= {'0', '1'} and 2 > abs(len(x) - len(y)) and (x[:-1].startswith(y[:-1]) or y[:-1].startswith(x[:-1]))
for name, lines in a.items():
    if b is None: print(f'[{name}]'); print('\n'.join('  ' + l for l in lines)); continue
    other = b.get(name, [])
    if len(lines) != len(other) or any(not alike(x, y) for x, y in zip(lines, other)):
        print(f'[{name}]')
        for i in range(max(len(lines), len(other))):
            x, y = lines[i] if i < len(lines) else '-', other[i] if i < len(other) else '-'
            print('  ', x if alike(x, y) else f'A {x}\n   B {y}')
