# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
import re, json, sys
lines = open(sys.argv[1], encoding='utf-8').read().splitlines()
start = next(i for i,l in enumerate(lines) if 'Table 1. Instruction Set (Sheet 1 of 8)' in l)
mode_re = re.compile(r'\s(INH|IMM|DIR|EXT|IND,X|IND,Y|REL)\s+(?:(18|1A|CD)\s+)?([0-9A-F]{2})\s+(.*)$')
FLAG = r'(?:\u2014|∆|0|1|↓|⇑|↑|⇓|↑)'
rows = []; cur = None
for l in lines[start:]:
    if 'Sheet' in l and 'Table 1' not in l and cur and len(rows) > 300: break
    m = mode_re.search(l)
    head = re.match(r'^\s{0,10}([A-Z]{2,5})(?:\s|\(|$)', l)
    if head and head.group(1) not in ('INH','IMM','DIR','EXT','REL'):
        cur = head.group(1)
    if not m or not cur: continue
    mode, pre, op, rest = m.groups()
    toks = rest.split()
    # operand tokens until a pure number (cycles)
    operand = []; cycles = None; i = 0
    while i < len(toks):
        if re.fullmatch(r'\d+(\*\*)?|\d+\*?', toks[i]): cycles = toks[i]; i += 1; break
        operand.append(toks[i]); i += 1
    flags = ''.join(toks[i:])
    rows.append(dict(mn=cur, mode=mode, pre=pre, op=op, operand=' '.join(operand), cycles=cycles, flags=flags))
json.dump(rows, open(sys.argv[2],'w'), indent=0, ensure_ascii=False)
print(len(rows))
mns = sorted(set(r['mn'] for r in rows)); print(len(mns)); print(' '.join(mns))
