# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
"""Differential test: run every 68HC11 opcode from many random starting states through both the
C# CPU (via `ucsim --processor hc11 difftest`) and the independent Python emulator `m68hc11` (PyPI, Apache-2.0),
and report any disagreement in registers, flags, memory writes, or cycle counts.

usage: python3 difftest.py <path-to-m68hc11.py-dir> <ucsim executable> [cases-per-opcode]
"""
import json, random, subprocess, sys, importlib

sys.path.insert(0, sys.argv[1])
m68hc11 = importlib.import_module('m68hc11')
UCSIM_EXE = sys.argv[2]
PER_OP = int(sys.argv[3]) if len(sys.argv) > 3 else 200

def pattern(seed):
    # Same formula as PatternBus in src/UBoardSim.Ucsim.Cli/Program.cs.
    return bytearray(((((a * 2654435761) & 0xFFFFFFFF) >> 13) ^ ((seed * 40503) & 0xFFFFFFFF) ^ (a >> 8)) & 0xFF
                     for a in range(0x10000))

def opcode_list():
    # (prebyte, opcode, total bytes, mnemonic) parsed from the generated C# table
    import re
    src = open(sys.argv[4] if len(sys.argv) > 4 else 'src/UBoardSim.Hc11/Hc11OpcodeTable.g.cs').read()
    out = []
    for m in re.finditer(r'new\("(\w+)", Hc11AddressingMode\.\w+, 0x(\w\w), 0x(\w\w), (\d)', src):
        out.append((int(m.group(2), 16), int(m.group(3), 16), int(m.group(4)), m.group(1)))
    return out

# Behavior that is deliberately different or undefined:
#  STOP/WAI/TEST: Wookie halts on STOP; TEST is test-mode only; WAI waits.
SKIP = {'STOP', 'WAI'}
# Flags/registers documented as undefined, compared with masks below.
CCR_MASK = {'DAA': 0xFD}  # V undefined after DAA

def run_python(tc, mem):
    cpu = m68hc11.HC11()
    cpu.mem[:] = mem
    cpu.set_regs(a=tc['a'], b=tc['b'], x=tc['x'], y=tc['y'], sp=tc['sp'], pc=tc['pc'], ccr=tc['ccr'])
    before = bytes(cpu.mem)
    illegal = False
    try:
        cpu.step()
    except m68hc11.IllegalOpcode:
        illegal = True
    writes = [[a, cpu.mem[a]] for a in range(0x10000) if cpu.mem[a] != before[a]]
    return dict(a=cpu.a, b=cpu.b, x=cpu.x, y=cpu.y, sp=cpu.sp, pc=cpu.pc, ccr=cpu.ccr,
                cycles=cpu.cycles, illegal=illegal, writes=writes)

def main():
    rng = random.Random(1)
    ops = [o for o in opcode_list() if o[3] not in SKIP]
    seen = set(); cases = []
    for pre, op, nbytes, mn in ops:
        if (pre, op) in seen: continue
        seen.add((pre, op))
        for _ in range(PER_OP):
            pc = rng.choice([0x0100, 0x2000, 0xC000, 0xF000, rng.randrange(0x10000)])
            body = ([pre] if pre else []) + [op] + [rng.randrange(256) for _ in range(nbytes - (2 if pre else 1))]
            ccr = rng.randrange(256)
            tc = dict(seed=rng.randrange(1 << 20), pc=pc, code=bytes(body).hex().upper(),
                      a=rng.randrange(256), b=rng.randrange(256), x=rng.randrange(65536),
                      y=rng.randrange(65536), sp=rng.randrange(65536), ccr=ccr)
            # Bias index registers and D toward small/edge values sometimes.
            if rng.random() < 0.2: tc['x'] = rng.choice([0, 1, 0xFFFF, 0x8000, 0x7FFF])
            if rng.random() < 0.2: tc['a'], tc['b'] = rng.choice([(0, 0), (0xFF, 0xFF), (0x80, 0), (0x7F, 0xFF)])
            cases.append((mn, tc))

    proc = subprocess.run([UCSIM_EXE, '--processor', 'hc11', 'difftest'], input='\n'.join(json.dumps(tc) for _, tc in cases),
                          capture_output=True, text=True, check=True)
    results = [json.loads(l) for l in proc.stdout.splitlines()]
    assert len(results) == len(cases)

    mismatches = {}
    for (mn, tc), cs in zip(cases, results):
        mem = pattern(tc['seed'])
        code = bytes.fromhex(tc['code'])
        for k, byte in enumerate(code): mem[(tc['pc'] + k) & 0xFFFF] = byte
        py = run_python(tc, mem)
        mask = CCR_MASK.get(mn, 0xFF)
        diffs = []
        for key in ('a', 'b', 'x', 'y', 'sp', 'pc', 'cycles', 'illegal'):
            if py[key] != cs[key]: diffs.append(f'{key}: py={py[key]} cs={cs[key]}')
        if (py['ccr'] & mask) != (cs['ccr'] & mask): diffs.append(f"ccr: py={py['ccr']:08b} cs={cs['ccr']:08b}")
        if py['writes'] != cs['writes']: diffs.append(f"writes: py={py['writes'][:4]} cs={cs['writes'][:4]}")
        if diffs:
            mismatches.setdefault(mn, []).append((tc, diffs))

    print(f'{len(cases)} cases over {len(seen)} opcodes')
    if not mismatches:
        print('no mismatches')
    for mn, lst in sorted(mismatches.items()):
        print(f'{mn}: {len(lst)} mismatches; first: {lst[0][1]}  case={lst[0][0]}')

if __name__ == '__main__':
    main()
