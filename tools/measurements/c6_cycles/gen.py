# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Writes the ESP32-C6's versions of the ESP32-C3's sketches (../c3_cycles) into the folder given: python3 gen.py FOLDER
import pathlib, sys

source = pathlib.Path(__file__).parent.parent / "c3_cycles"
folder = pathlib.Path(sys.argv[1])


def change(text, *changes):
    for old, new in changes:
        assert old in text, old
        text = text.replace(old, new)
    return text


def row(number, name, setup, body, repeats=32):
    return f'MEASURE({number}, "{setup}", "{body}", {repeats}, "")\n', f'  {{"{name}", {number}, {repeats}}},\n'


# The registers read: each only gives its value. Those written: GPIO_OUT_W1TC with no pin, and a register's own value.
extra = [row(f"e{i}", f"read {name}", f"li t1,{address:#x}\\n", "lw t0,0(t1)") for i, (name, address) in enumerate([
    ("UART0", 0x6000001C), ("SPI1's W0", 0x60003058), ("SPI1's CMD", 0x60003000), ("SPI1's CTRL", 0x60003008), ("SPI1's USER", 0x60003018), ("SPI1's W15", 0x60003094), ("SPI0's CTRL", 0x60002008), ("GDMA", 0x60080060), ("IO_MUX", 0x60090004), ("HP_SYSTEM", 0x60095000), ("INTPRI", 0x600C5000),
    ("PLIC", 0x20001000), ("CLINT", 0x20001800), ("PMU", 0x600B0000), ("LP_CLKRST", 0x600B0400), ("EFUSE", 0x600B0844), ("LP_TIMER", 0x600B0C00), ("LP_IO", 0x600B2000)])]
extra += [
    row("a0", "write SPI1's W0", "li t1,0x60003058\\n lw t2,0(t1)\\n", "sw t2,0(t1)"),
    row("b0", "write SPI1's USER", "li t1,0x60003018\\n lw t2,0(t1)\\n", "sw t2,0(t1)"),
    row("b1", "write SPI1's USER2", "li t1,0x60003020\\n lw t2,0(t1)\\n", "sw t2,0(t1)"),
    row("a1", "write PLIC", "li t1,0x20001000\\n lw t2,0(t1)\\n", "sw t2,0(t1)"),
    row("a2", "amoadd.w", "mv t1,%2\\n", "amoadd.w t0,%4,(t1)"),
    row("a3", "amoadd.w, use", "mv t1,%2\\n", "amoadd.w t0,%4,(t1)\\n add t2,t0,t0"),
    row("a4", "amoswap.w", "mv t1,%2\\n", "amoswap.w t0,%4,(t1)"),
    row("a5", "lr.w, sc.w", "mv t1,%2\\n", "lr.w t0,(t1)\\n sc.w t2,t0,(t1)"),
    row("a6", "lr.w", "mv t1,%2\\n", "lr.w t0,(t1)"),
    row("a7", "lw at an odd halfword", "mv t1,%2\\n", "lw t0,2(t1)"),
    row("a8", "sw at an odd halfword", "mv t1,%2\\n", "sw t0,2(t1)"),
]

text = (source / "InstructionTimes" / "InstructionTimes.ino").read_text()
text = change(text, ("an ESP32-C3's", "an ESP32-C6's"), ("0x6000403c", "0x6009103c"), ("0x6000403C", "0x6009103C"), ("0x6000400C", "0x6009100C"),
              ("0x60023000", "0x6000a000"), ("0x6001f000", "0x60008000"), ("0x600c2100", "0x60010000"), ("0x600C2194", "0x60010000"),
              ("read INTERRUPT", "read INTMTX"), ("write INTERRUPT", "write INTMTX"),
              ("0x600c4000", "0x600c8004"), ("0x600C4000", "0x600C8004"), ("ICACHE_CTRL", "CACHE_L1_CACHE_CTRL"), ("0x600c0060", "0x60096110"), ("read SYSTEM", "read PCR"),
              ("0x60008050", "0x600b1000"), ("0x60008054", "0x600b1004"), ("read RTC_CNTL", "read LP_AON"), ("write RTC_CNTL_STORE1", "write LP_AON_STORE1"),
              ("0x50001f00", "0x50003f00"), ("RTC fast memory", "LP SRAM"), ("0x60043014", "0x6000f014"), ("0x600c1000", "0x60098000"), ("read SENSITIVE", "read TEE"),
              ("// 64 KB of the flash", "// 128 KB of the flash"), ("CachedTable[16384]", "CachedTable[32768]"), ("half the cache", "a quarter of the cache"),
              ("Rounds(CachedTable, count, 512, cycles)", "Rounds(CachedTable, count, 2048, cycles)"), ("lines 2 KB apart", "lines 8 KB apart"),
              ("{4, 7, 8, 9, 10, 12, 16}", "{2, 3, 4, 5, 6, 8, 16}"),
              ("__attribute__((noinline, aligned(4096)))", "__attribute__((noinline, aligned(32)))"),   # the C6's linker script takes no more in code
              ("\nstatic const Row rows[]", "".join(e[0] for e in extra) + "\nstatic const Row rows[]"),
              ("\n};\n\n// Code in the flash", "\n" + "".join(e[1] for e in extra) + "};\n\n// Code in the flash"))
(folder / "InstructionTimes").mkdir(parents=True, exist_ok=True)
(folder / "InstructionTimes" / "InstructionTimes.ino").write_text(text)
text = change((source / "LineArrival" / "LineArrival.ino").read_text(), ("an ESP32-C3's", "an ESP32-C6's"),
              (r'"ax\"\n.balign 4096\n.global Stubs', r'"ax\"\n.balign 32\n.global Stubs'), (r"stub word\n .balign 256", r"stub word"),
              (r"jr t0\n .endm", r"jr t0\n .rept 62-\\word\n nop\n .endr\n .endm"))
(folder / "LineArrival").mkdir(parents=True, exist_ok=True)
(folder / "LineArrival" / "LineArrival.ino").write_text(text)
