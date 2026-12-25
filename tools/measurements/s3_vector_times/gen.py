# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
#
# Writes the rows of VectorTimes.ino: python3 gen.py VectorTimes/Rows.h
# A row is a name, a setup, and a body, which is repeated. %2 is an address of 16 bytes' alignment, %3 and %4 are numbers.
import sys

rows = [("empty", "", "", 1), ("nop", "", "_nop", 32)]


def alone(name, body, setup=""):
    rows.append((name, setup, body, 32))


def after(name, first, second, setup="", gaps=(0, 1, 2)):
    """An instruction and one that uses its result, with other instructions between."""
    for gap in gaps:
        rows.append((f"{name}, {gap} between", setup, "\\n ".join([first] + ["_nop"] * gap + [second]), 32))


VLD, VST = "ee.vld.128.ip q0,%2,0", "ee.vst.128.ip q0,%2,0"
ADD, MUL, MAC = "ee.vadds.s16 q1,q0,q2", "ee.vmul.s16 q1,q0,q2", "ee.vmulas.s16.accx q0,q2"
QACC = "ee.vmulas.s16.qacc q0,q2"
for name, body in [
        ("zero.q", "ee.zero.q q0"), ("vld.128.ip", VLD), ("vst.128.ip", VST), ("vld.l.64.ip", "ee.vld.l.64.ip q0,%2,0"), ("vst.l.64.ip", "ee.vst.l.64.ip q0,%2,0"),
        ("vldbc.16.ip", "ee.vldbc.16.ip q0,%2,0"), ("vldbc.32", "ee.vldbc.32 q0,%2"), ("vldhbc.16.incp", "ee.vldhbc.16.incp q0,q1,a8"), ("ldf.128.ip", "ee.ldf.128.ip f3,f2,f1,f0,%2,0"),
        ("ldf.64.ip", "ee.ldf.64.ip f1,f0,%2,0"), ("stf.128.ip", "ee.stf.128.ip f3,f2,f1,f0,%2,0"), ("vadds.s16", "ee.vadds.s16 q1,q0,q2"), ("vadds.s16 chained", "ee.vadds.s16 q1,q1,q2"),
        ("vmul.s16", MUL), ("vmul.s16 chained", "ee.vmul.s16 q1,q1,q2"), ("vmulas.s16.accx", MAC), ("vmulas.s8.accx", "ee.vmulas.s8.accx q0,q2"), ("vmulas.s16.qacc", QACC),
        ("vsmulas.s16.qacc", "ee.vsmulas.s16.qacc q0,q2,1"), ("cmul.s16", "ee.cmul.s16 q1,q0,q2,0"), ("cmul.s16 chained", "ee.cmul.s16 q1,q1,q2,0"), ("vrelu.s16", "ee.vrelu.s16 q0,%3,%4"),
        ("vprelu.s16", "ee.vprelu.s16 q1,q0,q2,%4"), ("vcmp.gt.s16", "ee.vcmp.gt.s16 q1,q0,q2"), ("vmax.s16 chained", "ee.vmax.s16 q1,q1,q2"), ("orq chained", "ee.orq q1,q1,q2"),
        ("vsr.32 chained", "ee.vsr.32 q1,q1"), ("src.q", "ee.src.q q1,q0,q2"), ("src.q.qup", "ee.src.q.qup q1,q0,q2"), ("vzip.16", "ee.vzip.16 q0,q1"), ("vunzip.16", "ee.vunzip.16 q0,q1"),
        ("movi.32.a", "ee.movi.32.a q0,a8,1"), ("movi.32.q", "ee.movi.32.q q0,%4,1"), ("srs.accx", "ee.srs.accx a8,%4,0"), ("srcmb.s16.qacc", "ee.srcmb.s16.qacc q1,%4,0"),
        ("zero.accx", "ee.zero.accx"), ("zero.qacc", "ee.zero.qacc"), ("mov.s16.qacc", "ee.mov.s16.qacc q0"), ("ldqa.s16.128.ip", "ee.ldqa.s16.128.ip %2,0"),
        ("ld.accx.ip", "ee.ld.accx.ip %2,0"), ("st.accx.ip", "ee.st.accx.ip %2,0"), ("ld.qacc_h.l.128.ip", "ee.ld.qacc_h.l.128.ip %2,0"), ("st.qacc_h.l.128.ip", "ee.st.qacc_h.l.128.ip %2,0"),
        ("fft.r2bf.s16", "ee.fft.r2bf.s16 q3,q4,q0,q1,0"), ("fft.cmul.s16.ld.xp", "ee.fft.cmul.s16.ld.xp q0,%2,a8,q3,q1,q2,0"), ("bitrev", "ee.bitrev q0,a8"), ("clr_bit_gpio_out", "ee.clr_bit_gpio_out 0"),
        ("get_gpio_in", "ee.get_gpio_in a8"), ("wur.sar_byte", "wur.sar_byte %4"), ("rur.accx_0", "rur.accx_0 a8"), ("wsr.sar", "wsr.sar %4"), ("vmulas.s16.accx.ld.ip", "ee.vmulas.s16.accx.ld.ip q3,%2,0,q0,q2"),
        ("vmulas.s16.accx.ld.ip.qup", "ee.vmulas.s16.accx.ld.ip.qup q3,%2,0,q0,q2,q1,q4"), ("vadds.s16.ld.incp", "ee.vadds.s16.ld.incp q3,a8,q1,q0,q2"), ("vadds.s16.st.incp", "ee.vadds.s16.st.incp q3,a8,q1,q0,q2")]:
    alone(name, body, "movi a8,0\\n" if ".xp" in name else "mov a8,%2\\n" if "incp" in name else "")

after("vld, vadds", VLD, ADD)
after("vld, vmul", VLD, MUL)
after("vld, vmulas.accx", VLD, MAC)
after("vld, vst its value", VLD, "ee.vst.128.ip q0,%2,16")
after("vld, orq", VLD, "ee.orq q1,q0,q2")
after("vld, movi.32.a", VLD, "ee.movi.32.a q0,a8,1")
after("vld, src.q", VLD, "ee.src.q q1,q0,q2")
after("vld, vzip", VLD, "ee.vzip.16 q0,q1")
after("vldbc, vmul", "ee.vldbc.16.ip q0,%2,0", MUL)
after("vadds, vmul", "ee.vadds.s16 q0,q3,q4", MUL)
after("vadds, vst its value", "ee.vadds.s16 q0,q3,q4", VST)
after("vadds, movi.32.a", "ee.vadds.s16 q0,q3,q4", "ee.movi.32.a q0,a8,1")
after("vmul, vadds", MUL, "ee.vadds.s16 q3,q1,q2")
after("vmul, vmul", MUL, "ee.vmul.s16 q3,q1,q2")
after("vmul, vst its value", MUL, "ee.vst.128.ip q1,%2,0")
after("vmul, movi.32.a", MUL, "ee.movi.32.a q1,a8,1")
after("vcmp, andq", "ee.vcmp.gt.s16 q1,q0,q2", "ee.andq q3,q1,q2")
after("cmul, vadds", "ee.cmul.s16 q1,q0,q2,0", "ee.vadds.s16 q3,q1,q2")
after("fft.r2bf, vadds", "ee.fft.r2bf.s16 q3,q4,q0,q1,0", "ee.vadds.s16 q5,q3,q2")
after("srcmb, vadds", "ee.srcmb.s16.qacc q1,%4,0", "ee.vadds.s16 q3,q1,q2")
after("vmulas.accx, srs.accx", MAC, "ee.srs.accx a8,%4,0", gaps=(0, 1, 2, 3))
after("vmulas.qacc, srcmb", QACC, "ee.srcmb.s16.qacc q1,%4,0", gaps=(0, 1, 2, 3))
after("vmulas.accx, rur.accx_0", MAC, "rur.accx_0 a8", gaps=(0, 1, 2, 3))
after("vmulas.accx, st.accx", MAC, "ee.st.accx.ip %2,0")
after("vmulas.qacc, st.qacc_h", QACC, "ee.st.qacc_h.l.128.ip %2,0")
after("zero.accx, vmulas.accx", "ee.zero.accx", MAC)
after("ld.accx, vmulas.accx", "ee.ld.accx.ip %2,0", MAC)
after("srs.accx, add", "ee.srs.accx a8,%4,0", "add a9,a8,a8")
after("movi.32.a, add", "ee.movi.32.a q0,a8,1", "add a9,a8,a8")
after("movi.32.q, vadds", "ee.movi.32.q q0,%4,1", ADD)
after("vld its address, l32i", VLD, "l32i a8,%2,0")
after("l32i, vld at it", "l32i a8,%2,0", "ee.vld.128.ip q0,a8,0", "s32i %2,%2,0\\n")
after("l32i, movi.32.q", "l32i a8,%2,0", "ee.movi.32.q q0,a8,1")
after("add, vld at it", "addi a8,%2,0", "ee.vld.128.ip q0,a8,0")
after("wsr.sar, vmul", "wsr.sar %4", MUL)
after("wsr.sar, vsr.32", "wsr.sar %4", "ee.vsr.32 q1,q0")
after("wur.sar_byte, src.q", "wur.sar_byte %4", "ee.src.q q1,q0,q2")
after("vmulas.ld, use of the load", "ee.vmulas.s16.accx.ld.ip q3,%2,0,q0,q2", "ee.vadds.s16 q1,q3,q2")
after("vadds.ld, use of the sum", "ee.vadds.s16.ld.incp q3,a8,q1,q0,q2", "ee.vmul.s16 q4,q1,q2", "mov a8,%2\\n")
after("ldf, add.s", "ee.ldf.64.ip f1,f0,%2,0", "add.s f2,f0,f1")
after("add.s, stf", "add.s f0,f4,f5", "ee.stf.64.ip f1,f0,%2,0", gaps=(0, 1, 2, 3))
after("bitrev, use", "ee.bitrev q0,a8", ADD)
for name, first in [("vadds of others", "ee.vadds.s16 q3,q4,q2"), ("vadds of its register", "ee.vadds.s16 q3,q1,q2"), ("vadds to its register", "ee.vadds.s16 q1,q3,q2"), ("orq of its register", "ee.orq q3,q1,q2"),
                    ("vst of its register", "ee.vst.128.ip q1,%2,0"), ("mov.s16.qacc", "ee.mov.s16.qacc q0"), ("zero.qacc", "ee.zero.qacc"), ("ldqa", "ee.ldqa.s16.128.ip %2,0"), ("vsmulas.qacc", "ee.vsmulas.s16.qacc q0,q2,1"),
                    ("ld.qacc_h.l", "ee.ld.qacc_h.l.128.ip %2,0")]:
    after(name + ", srcmb", first, "ee.srcmb.s16.qacc q1,%4,0", gaps=(0, 1))
after("srcmb, vst its value", "ee.srcmb.s16.qacc q1,%4,0", "ee.vst.128.ip q1,%2,0", gaps=(0, 1))
after("srcmb, orq of others", "ee.srcmb.s16.qacc q1,%4,0", "ee.orq q3,q4,q2", gaps=(0, 1))
after("srs.accx, vmulas.accx", "ee.srs.accx a8,%4,0", MAC, gaps=(0, 1))
for name, first in [("ldqa", "ee.ldqa.s16.128.ip %2,0"), ("ld.qacc_h.l", "ee.ld.qacc_h.l.128.ip %2,0"), ("ld.qacc_h.h", "ee.ld.qacc_h.h.32.ip %2,0"), ("mov.s16.qacc", "ee.mov.s16.qacc q3"), ("vld its factor q2", "ee.vld.128.ip q2,%2,0")]:
    after(name + ", vmulas.qacc", first, QACC, gaps=(0, 1))
after("ld.accx, srs.accx", "ee.ld.accx.ip %2,0", "ee.srs.accx a8,%4,0", gaps=(0, 1))
for name, first in [("fft.cmul.ld", "ee.fft.cmul.s16.ld.xp q5,%2,a8,q0,q1,q2,0"), ("fft.ams.ld.incp", "ee.fft.ams.s16.ld.incp q5,a8,q0,q3,q1,q2,q4,0"), ("vprelu", "ee.vprelu.s16 q0,q1,q2,%4"), ("vrelu", "ee.vrelu.s16 q0,%3,%4"),
                    ("vmul.ld its product", "ee.vmul.s16.ld.incp q5,a8,q0,q1,q2"), ("vmul.ld its load", "ee.vmul.s16.ld.incp q0,a8,q5,q1,q2"), ("src.q.ld its load", "ee.src.q.ld.ip q0,%2,0,q1,q2"),
                    ("ldxq.32", "ee.ldxq.32 q0,q1,%2,0,0"), ("vld.h.64", "ee.vld.h.64.ip q0,%2,0"), ("movi.32.q", "ee.movi.32.q q0,%4,1"), ("mv.qr", "mv.qr q0,q1"), ("vsl.32", "ee.vsl.32 q0,q1"), ("slci.2q", "ee.slci.2q q1,q0,3"), ("vzip", "ee.vzip.16 q0,q1")]:
    after(name + ", vadds", first, "ee.vadds.s16 q3,q0,q2", "movi a8,0\\n" if "cmul" in name or "ldxq" in name else "mov a8,%2\\n", gaps=(0, 1))
after("fft.ams.ld.incp, its second", "ee.fft.ams.s16.ld.incp q5,a8,q3,q0,q1,q2,q4,0", "ee.vadds.s16 q3,q0,q2", "mov a8,%2\\n", gaps=(0, 1))
after("ld.ua_state, fft.r2bf", "ee.ld.ua_state.ip %2,0", "ee.src.q q1,q0,q2", gaps=(0, 1))
after("get_gpio_in, add", "ee.get_gpio_in a8", "add a9,a8,a8", gaps=(0, 1))
after("rur.accx_0, add", "rur.accx_0 a8", "add a9,a8,a8", gaps=(0, 1))
after("vmul, vmax to its product", MUL, "ee.vmax.s16 q1,q3,q4", gaps=(0, 1))
after("l32i, srs.accx by it", "l32i a8,%2,0", "ee.srs.accx a9,a8,0", gaps=(0, 1))
after("ldf.128, add.s of its last", "ee.ldf.128.ip f3,f2,f1,f0,%2,0", "add.s f4,f0,f3", gaps=(0, 1))
rows += [("vst, memw", "", VST + "\\n memw", 32), ("vst, l32i", "", VST + "\\n l32i a8,%2,0", 32)]

with open(sys.argv[1], "w") as out:
    out.write("// SPDX-License-Identifier: MIT\n// Copyright (c) 2026 Brian Fiegel.\n\n// Written by gen.py.\n")
    for n, (_, setup, body, repeats) in enumerate(rows):
        out.write(f'MEASURE(m{n}, "{setup}", "{body}", {repeats})\n')
    out.write("\nstatic const Row rows[] = {\n" + "".join(f'  {{"{name}", m{n}, {repeats}}},\n' for n, (name, _, _, repeats) in enumerate(rows)) + "};\n")
