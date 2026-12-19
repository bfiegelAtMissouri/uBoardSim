"""Generates the instruction test-vector programs (tests/Hc11Golden/cpu/CPUnn.asm).

Each program runs in Full Memory mode. For every test vector it sets the registers, the condition codes, and the
memory operand, executes one instruction, and stores the results in a 16-byte row:

    +0 CCR  +1 A  +2 B  +3 X  +5 Y  +7 SP  +9 operand bytes (2)  +11 E cycles for the whole vector (TCNT difference)
    +13 stack bytes $0FEE-$0FF0

The stack is set with LDS #$0FF0 once, and later from memory
(LDS SPTOP), because Wookie takes its stack base from the last "LDS #value" line in a program and reports
"stack undefined" or "Stack underflow" for any other stack top. Rows start at $1100; the program starts at $3000. Each program has fewer than 2,000 lines, because Wookie
misnumbers listing lines from line 2047 on in longer files. A byte $A5 after the last row marks a complete run. The programs are run in Wookie and the
result rows are saved as the golden data; the tests run the same programs in the simulator and compare every row.

The instruction list comes from the M68HC11 reference guide table (tools/instruction_set_erg.json); this script
does not use the simulator's code. Usage: python3 gen_cpu.py <output folder>
"""
import json, os, random, sys

HERE = os.path.dirname(os.path.abspath(__file__))
TABLE = json.load(open(os.path.join(HERE, "..", "instruction_set_erg.json")))

RESULTS = 0x1100
STACK_BASE = 0x0FF0
PROGRAM = 0x3000
VECTORS_PER_PROGRAM = 60
EDGE8 = [0x00, 0x01, 0x7F, 0x80, 0x81, 0xFF, 0xFE, 0x0F, 0x10, 0xF0, 0x99, 0x09, 0x90, 0x55, 0xAA]
EDGE16 = [0x0000, 0x0001, 0x7FFF, 0x8000, 0x8001, 0xFFFF, 0xFFFE, 0x00FF, 0x0100, 0x1234]

# Instructions not tested here: STOP ends every program; WAI waits for an interrupt; TEST is illegal outside test
# mode; SWI is tested in its own program (gen_programs.py).
SKIP = {"STOP", "WAI", "TEST", "SWI"}
SIXTEEN = {"LDD", "STD", "ADDD", "SUBD", "CPD", "LDX", "STX", "CPX", "LDY", "STY", "CPY", "LDS", "STS", "JMP", "JSR"}
ALU8 = {"ADCA", "ADCB", "ADDA", "ADDB", "SBCA", "SBCB", "SUBA", "SUBB", "CMPA", "CMPB", "ANDA", "ANDB", "ORAA",
        "ORAB", "EORA", "EORB", "BITA", "BITB", "ABA", "SBA", "CBA"}
MANY = {"DAA": 72, "MUL": 24, "IDIV": 28, "FDIV": 28, "ADDD": 16, "SUBD": 16, "CPD": 16, "CPX": 12, "CPY": 12}


def rnd8(r):
    return r.choice(EDGE8) if r.random() < 0.4 else r.randrange(256)


def rnd16(r):
    if r.random() < 0.3:
        return r.choice(EDGE16)
    if r.random() < 0.3:
        return (rnd8(r) << 8) | rnd8(r)
    return r.randrange(0x10000)


def vector_count(mn, mode):
    if mn in MANY:
        return MANY[mn]
    if mn in ALU8:
        return 16
    if mode == "REL" or mn.startswith("BR"):
        return 14
    if mn in ("JMP", "JSR", "BSR", "RTS", "NOP"):
        return 3
    return 10


class Program:
    def __init__(self):
        self.lines = []
        self.vectors = []
        self.label = 0

    def emit(self, text):
        self.lines.append("\t" + text)

    def new_label(self):
        self.label += 1
        return f"L{self.label}"


def operand_text(mn, mode, v):
    """Assembler operand for the instruction under test, and the address of its memory operand (or None)."""
    if mode == "IMM":
        if mn in SIXTEEN:
            return f"#${v['imm']:04X}", None
        return f"#${v['imm'] & 0xFF:02X}", None
    if mode == "DIR":
        return f"${v['addr']:02X}", v["addr"]
    if mode == "EXT":
        return f"${v['addr']:04X}", v["addr"]
    if mode == "IND,X":
        return f"{v['off']},X", v["x"] + v["off"]
    if mode == "IND,Y":
        return f"{v['off']},Y", v["y"] + v["off"]
    return "", None


def make_vector(r, mn, mode):
    v = {"a": rnd8(r), "b": rnd8(r), "x": rnd16(r), "y": rnd16(r), "ccr": r.randrange(0x80),
         "m0": rnd8(r), "m1": rnd8(r), "imm": rnd16(r), "off": r.randrange(256)}
    if mode == "DIR":
        v["addr"] = r.randrange(0x00, 0xF0)
    elif mode == "EXT":
        v["addr"] = r.randrange(0x0100, 0x0EFE)
    if mode == "IND,X":
        v["x"] = r.randrange(0x0100, 0x0E00)
    if mode == "IND,Y":
        v["y"] = r.randrange(0x0100, 0x0E00)
    if mn == "DAA":
        v["ccr"] = (v["ccr"] & ~0x21) | r.choice([0x00, 0x01, 0x20, 0x21])
    if mn in ("TXS", "TYS"):
        v["x"] = r.randrange(0x0F10, 0x0FE0)
        v["y"] = r.randrange(0x0F10, 0x0FE0)
    if mn == "LDS":
        sp = r.randrange(0x0F10, 0x0FE0)
        if mode == "IMM":
            sp = STACK_BASE     # Wookie takes its stack base from the last LDS #value in the program (see quirks)
        v["imm"] = sp
        v["m0"], v["m1"] = sp >> 8, sp & 0xFF
    if mn in ("FDIV", "IDIV") and r.random() < 0.15:
        v["x"] = 0
    return v


def emit_vector(p, mn, mode, v):
    n = len(p.vectors)
    row = RESULTS + 16 * n
    v["row"] = row
    p.vectors.append({"mn": mn, "mode": mode, **v})
    p.lines.append(f"* vector {n}: {mn} {mode}")
    p.emit("LDS\tSPTOP")
    p.emit("LDD\t$100E")
    p.emit(f"STD\t${row + 11:04X}")

    operand, mem = operand_text(mn, mode, v)
    if mem is None:
        mem = 0x0EFE          # an otherwise unused location, captured for every vector
    for k, val in ((0, v["m0"]), (1, v["m1"])):
        p.emit(f"LDAA\t#${val:02X}")
        p.emit(f"STAA\t${mem + k:04X}")

    target = p.new_label()
    done = p.new_label()
    # Values pulled from the stack by the instruction under test.
    if mn in ("PULA", "PULB", "INS"):
        p.emit(f"LDAA\t#${v['m0']:02X}")
        p.emit("PSHA")
    elif mn in ("PULX", "PULY"):
        p.emit(f"LDX\t#${(v['m0'] << 8) | v['m1']:04X}")
        p.emit("PSHX")
    elif mn == "RTS":
        p.emit(f"LDX\t#{target}")
        p.emit("PSHX")
    elif mn == "RTI":
        p.emit(f"LDX\t#{target}")
        p.emit("PSHX")
        p.emit(f"LDX\t#${rnd16(random.Random(n)):04X}")       # Y
        p.emit("PSHX")
        p.emit(f"LDX\t#${(v['m0'] << 8) | v['m1']:04X}")      # X
        p.emit("PSHX")
        p.emit(f"LDAA\t#${v['b']:02X}")                       # pulled into A
        p.emit("PSHA")
        p.emit(f"LDAA\t#${v['a']:02X}")                       # pulled into B
        p.emit("PSHA")
        p.emit(f"LDAA\t#${(v['ccr'] ^ 0x3F) & 0xFF:02X}")     # CCR (bit 7 S may be set)
        p.emit("PSHA")

    x_text = f"#${v['x']:04X}"
    y_text = f"#${v['y']:04X}"
    if mn in ("JMP", "JSR") and mode in ("IND,X", "IND,Y"):
        dest = target if mn == "JMP" else "STUB"
        if mode == "IND,X":
            x_text = f"#{dest}-{v['off']}"
        else:
            y_text = f"#{dest}-{v['off']}"
    p.emit(f"LDX\t{x_text}")
    p.emit(f"LDY\t{y_text}")
    p.emit(f"LDAB\t#${v['b']:02X}")
    p.emit(f"LDAA\t#${v['a']:02X}")
    p.emit("PSHA")
    p.emit(f"LDAA\t#${v['ccr']:02X}")
    p.emit("TAP")
    p.emit("PULA")

    # The instruction under test.
    is_branch = mode == "REL" and mn not in ("BSR",)
    if mn in ("BRSET", "BRCLR"):
        p.emit(f"{mn}\t{operand} ${v['imm'] & 0xFF:02X} {target}")
        p.emit(f"BRA\t{done}")
        p.lines.append(f"{target}\tDES")
        p.lines.append(f"{done}\tNOP")
    elif mn in ("BSET", "BCLR"):
        p.emit(f"{mn}\t{operand} ${v['imm'] & 0xFF:02X}")
    elif is_branch:
        p.emit(f"{mn}\t{target}")
        p.emit(f"BRA\t{done}")
        p.lines.append(f"{target}\tDES")
        p.lines.append(f"{done}\tNOP")
    elif mn == "BSR":
        p.emit(f"BSR\t{target}")
        p.emit(f"BRA\t{done}")
        p.lines.append(f"{target}\tRTS")
        p.lines.append(f"{done}\tNOP")
    elif mn == "JMP":
        p.emit(f"JMP\t{target if mode == 'EXT' else operand}")
        p.lines.append(f"{target}\tNOP")
    elif mn == "JSR":
        dest = {"DIR": "$F8", "EXT": "STUB"}.get(mode, operand)
        p.emit(f"JSR\t{dest}")
    elif mn in ("RTS", "RTI"):
        p.emit(mn)
        p.lines.append(f"{target}\tNOP")
    else:
        p.emit(f"{mn}\t{operand}".rstrip())

    # Capture: CCR, A, SP, X, and Y here; the rest in the CAPTURE subroutine (shorter programs), which runs on a
    # separate stack at $0F80 so that it does not change the stack bytes being captured.
    p.emit("PSHA")
    p.emit("TPA")
    p.emit(f"STAA\t${row:04X}")
    p.emit("PULA")
    p.emit(f"STAA\t${row + 1:04X}")
    p.emit(f"STS\t${row + 7:04X}")
    p.emit(f"STX\t${row + 3:04X}")
    p.emit(f"STY\t${row + 5:04X}")
    p.emit("LDS\tSPCAPT")
    p.emit(f"LDX\t#${row:04X}")
    p.emit(f"LDY\t#${mem:04X}")
    p.emit("JSR\tCAPTURE")


def write_program(p, path, title):
    out = [f"* {title}", "* Generated by tools/measurements/wookie/goldens/gen_cpu.py. Run in Full Memory mode.",
           f"\tORG\t${PROGRAM:04X}", f"\tLDS\t#${STACK_BASE:04X}", "\tLDX\t#$0F00", "INIT\tCLR\t0,X", "\tINX",
           "\tCPX\t#$1000", "\tBNE\tINIT", "\tCLR\t$0EFE", "\tCLR\t$0EFF"]
    out += p.lines
    end = RESULTS + 16 * len(p.vectors)
    out += ["\tLDAA\t#$A5", f"\tSTAA\t${end:04X}", "\tCLRA", "\tTAP", "\tSTOP",
            "* CAPTURE: X = result row, Y = operand address; stores B, the operand bytes, the cycles, and the stack bytes",
            "CAPTURE\tSTAB\t2,X", "\tLDAA\t0,Y", "\tSTAA\t9,X", "\tLDAA\t1,Y", "\tSTAA\t10,X",
            "\tLDD\t$100E", "\tSUBD\t11,X", "\tSTD\t11,X",
            "\tLDAA\t$0FEE", "\tSTAA\t13,X", "\tLDAA\t$0FEF", "\tSTAA\t14,X", "\tLDAA\t$0FF0", "\tSTAA\t15,X",
            "\tRTS",
            f"SPTOP\tFDB\t${STACK_BASE:04X}", "SPCAPT\tFDB\t$0F80",
            "STUB\tRTS", "\tORG\t$00F8", "\tRTS", "\tEND"]
    with open(path, "w", newline="\r\n") as f:
        f.write("\n".join(out) + "\n")


def main(folder):
    os.makedirs(folder, exist_ok=True)
    r = random.Random(1)
    forms = [(e["mn"], e["mode"]) for e in TABLE if e["mn"] not in SKIP]
    vectors = []
    for mn, mode in forms:
        for _ in range(vector_count(mn, mode)):
            vectors.append((mn, mode, make_vector(r, mn, mode)))
    programs = []
    for start in range(0, len(vectors), VECTORS_PER_PROGRAM):
        p = Program()
        for mn, mode, v in vectors[start:start + VECTORS_PER_PROGRAM]:
            emit_vector(p, mn, mode, v)
        programs.append(p)
    manifest = {}
    for k, p in enumerate(programs, 1):
        name = f"CPU{k:02d}"
        write_program(p, os.path.join(folder, name + ".asm"), f"{name}: instruction test vectors")
        manifest[name] = {"rows": RESULTS, "count": len(p.vectors),
                          "vectors": [{k2: v[k2] for k2 in ("mn", "mode", "a", "b", "x", "y", "ccr", "m0", "m1", "imm", "off")}
                                      for v in p.vectors]}
    json.dump(manifest, open(os.path.join(folder, "cpu_manifest.json"), "w"), indent=0)
    print(f"{len(vectors)} vectors in {len(programs)} programs")


if __name__ == "__main__":
    main(sys.argv[1])
