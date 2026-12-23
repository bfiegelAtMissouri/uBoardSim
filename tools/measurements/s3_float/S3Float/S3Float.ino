// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ESP32-S3's floating point unit: what each arithmetic instruction gives and which flags it sets in FSR, for every pair of a
// list of special operands and in each rounding mode, and the steps of the division and square root sequences (DIV0.S, SQRT0.S,
// RECIP0.S, RSQRT0.S, NEXP01.S, MKDADJ.S, MKSADJ.S, ADDEXP.S, ADDEXPM.S, MADDN.S, and DIVN.S), whose results the instruction set
// reference does not give. Each value is the result's bits and FSR in hexadecimal.

static const uint32_t special[] = { 0x00000000, 0x80000000, 0x00000001, 0x80000001, 0x007FFFFF, 0x00800000, 0x80800000, 0x00800001, 0x33800000, 0x3F800000, 0xBF800000, 0x3FC00000,
    0x40490FDB, 0x7F000000, 0x7F7FFFFF, 0xFF7FFFFF, 0x7F800000, 0xFF800000, 0x7FC00000, 0x7FC01234, 0x7F801234, 0xFFC00001 };
constexpr int Specials = sizeof special / sizeof special[0];

struct Outcome { uint32_t bits, flags; };

#define TWO(name, text) static Outcome IRAM_ATTR name(uint32_t r, uint32_t a, uint32_t b) { Outcome o; uint32_t zero = 0; \
    asm volatile("wfr f1, %3\n wfr f2, %4\n wfr f3, %5\n wur.fsr %2\n rur.fsr a15\n" text "\n rur.fsr %1\n rfr %0, f1\n" \
        : "=&a"(o.bits), "=&a"(o.flags) : "a"(zero), "a"(r), "a"(a), "a"(b) : "f1", "f2", "f3", "a15"); return o; }
#define INTEGER(name, text) static Outcome IRAM_ATTR name(uint32_t r, uint32_t a, uint32_t b) { Outcome o; uint32_t zero = 0; \
    asm volatile("wfr f2, %3\n wur.fsr %2\n rur.fsr a15\n" text "\n rur.fsr %1\n" \
        : "=&a"(o.bits), "=&a"(o.flags) : "a"(zero), "a"(a) : "f2", "a15"); return o; }
#define COMPARE(name, text) static Outcome IRAM_ATTR name(uint32_t r, uint32_t a, uint32_t b) { Outcome o; uint32_t zero = 0; \
    asm volatile("wfr f2, %3\n wfr f3, %4\n wur.fsr %2\n rur.fsr a15\n" text " b0, f2, f3\n rur.fsr %1\n movi %0, 0\n movi a15, 1\n movt %0, a15, b0\n" \
        : "=&a"(o.bits), "=&a"(o.flags) : "a"(zero), "a"(a), "a"(b) : "f2", "f3", "a15", "b0"); return o; }
#define FROM(name, text) static Outcome IRAM_ATTR name(uint32_t r, uint32_t a, uint32_t b) { Outcome o; uint32_t zero = 0; \
    asm volatile("wur.fsr %2\n rur.fsr a15\n" text "\n rur.fsr %1\n rfr %0, f1\n" : "=&a"(o.bits), "=&a"(o.flags) : "a"(zero), "a"(a) : "f1", "a15"); return o; }

TWO(addS, "add.s f1, f2, f3")
TWO(subS, "sub.s f1, f2, f3")
TWO(mulS, "mul.s f1, f2, f3")
TWO(maddS, "madd.s f1, f2, f3")
TWO(msubS, "msub.s f1, f2, f3")
TWO(maddnS, "maddn.s f1, f2, f3")
TWO(divnS, "divn.s f1, f2, f3")
TWO(addexpS, "addexp.s f1, f2")
TWO(addexpmS, "addexpm.s f1, f2")
TWO(mkdadjS, "mkdadj.s f1, f2")
TWO(mksadjS, "mksadj.s f1, f2")
TWO(div0S, "div0.s f1, f2")
TWO(sqrt0S, "sqrt0.s f1, f2")
TWO(recip0S, "recip0.s f1, f2")
TWO(rsqrt0S, "rsqrt0.s f1, f2")
TWO(nexp01S, "nexp01.s f1, f2")
TWO(absS, "abs.s f1, f2")
TWO(negS, "neg.s f1, f2")
INTEGER(roundS, "round.s %0, f2, 0")
INTEGER(truncS, "trunc.s %0, f2, 0")
INTEGER(ceilS, "ceil.s %0, f2, 0")
INTEGER(floorS, "floor.s %0, f2, 0")
INTEGER(utruncS, "utrunc.s %0, f2, 0")
INTEGER(trunc15S, "trunc.s %0, f2, 15")
COMPARE(oeqS, "oeq.s")
COMPARE(oltS, "olt.s")
COMPARE(oleS, "ole.s")
COMPARE(ueqS, "ueq.s")
COMPARE(ultS, "ult.s")
COMPARE(uleS, "ule.s")
COMPARE(unS, "un.s")
FROM(floatS, "float.s f1, %3, 0")
FROM(float15S, "float.s f1, %3, 15")
FROM(ufloatS, "ufloat.s f1, %3, 0")

typedef Outcome (*Operation)(uint32_t, uint32_t, uint32_t);
struct Named { const char* name; Operation run; };
static const Named pairs[] = { { "add", addS }, { "sub", subS }, { "mul", mulS }, { "oeq", oeqS }, { "olt", oltS }, { "ole", oleS }, { "ueq", ueqS }, { "ult", ultS }, { "ule", uleS }, { "un", unS } };
static const Named threes[] = { { "madd", maddS }, { "msub", msubS }, { "maddn", maddnS }, { "divn", divnS } };
static const Named changes[] = { { "addexp", addexpS }, { "addexpm", addexpmS }, { "mkdadj", mkdadjS } };
static const Named singles[] = { { "mksadj", mksadjS }, { "div0", div0S }, { "sqrt0", sqrt0S }, { "recip0", recip0S }, { "rsqrt0", rsqrt0S }, { "nexp01", nexp01S }, { "abs", absS }, { "neg", negS },
    { "round", roundS }, { "trunc", truncS }, { "ceil", ceilS }, { "floor", floorS }, { "utrunc", utruncS }, { "trunc15", trunc15S } };
static const Named integers[] = { { "float", floatS }, { "float15", float15S }, { "ufloat", ufloatS } };

static String line;
static void add(Outcome o) { char text[20]; snprintf(text, sizeof text, " %lx/%lx", (unsigned long)o.bits, (unsigned long)o.flags); line += text; }
static void begin(const char* name, const char* what, uint32_t value) { char text[48]; snprintf(text, sizeof text, "%s %s %lx:", name, what, (unsigned long)value); line = text; }
static void finish() { Serial.println(line); Serial.flush(); delay(2); }
static void mode(uint32_t m) { asm volatile("wur.fcr %0\n rur.fcr a15" : : "a"(m) : "a15"); }

static uint32_t state = 0x12345678;
static uint32_t next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; }

void setup()
{
    Serial.begin(115200);
    delay(6000);
    line.reserve(4096);
    Serial.println("S3Float");
    uint32_t fcr, fsr, all = 0xFFFFFFFF;
    asm volatile("rur.fcr %0\n rur.fsr %1" : "=a"(fcr), "=a"(fsr));
    Serial.printf("FCR %lx FSR %lx\n", (unsigned long)fcr, (unsigned long)fsr);
    asm volatile("wur.fcr %2\n rur.fcr %0\n wur.fsr %2\n rur.fsr %1" : "=&a"(fcr), "=&a"(fsr) : "a"(all));
    mode(0);
    Serial.printf("written with ones: FCR %lx FSR %lx\n", (unsigned long)fcr, (unsigned long)fsr);
    for (auto& op : pairs)
        for (uint32_t a : special) { begin(op.name, "", a); for (uint32_t b : special) add(op.run(0, a, b)); finish(); }
    static const uint32_t few[] = { 0x00000000, 0x80000000, 0x00000001, 0x3F800000, 0xBF800000, 0x7F7FFFFF, 0x7F800000, 0xFF800000, 0x7FC01234, 0x7F801234 };
    for (auto& op : threes)
        for (uint32_t r : few) for (uint32_t a : few) { char what[12]; snprintf(what, sizeof what, "%lx", (unsigned long)r); begin(op.name, what, a); for (uint32_t b : few) add(op.run(r, a, b)); finish(); }
    for (auto& op : changes)
        for (uint32_t r : special) { begin(op.name, "", r); for (uint32_t a : special) add(op.run(r, a, 0)); finish(); }
    for (auto& op : singles)
    {
        begin(op.name, "special", 0); for (uint32_t a : special) add(op.run(0x3F800000, a, 0)); finish();
    }
    static const uint32_t ends[] = { 0x3EFFFFFF, 0x3F000000, 0x3F000001, 0xBF000000, 0x3FC00000, 0x40200000, 0xBFC00000, 0x4B000001, 0x4EFFFFFF, 0x4F000000, 0xCF000000, 0xCF000001, 0x4F7FFFFF, 0x4F800000, 0x3F7FFFFF, 0xBF7FFFFF };
    for (int n = 8; 14 > n; ++n) { begin(singles[n].name, "ends", 0); for (uint32_t a : ends) add(singles[n].run(0, a, 0)); finish(); }
    static const uint32_t whole[] = { 0, 1, 0xFFFFFFFF, 0x7FFFFFFF, 0x80000000, 0x01000001, 0x01000003, 0xFF000001, 0x02000003 };
    for (auto& op : integers) for (uint32_t m = 0; 4 > m; ++m) { mode(m); begin(op.name, "mode", m); for (uint32_t a : whole) add(op.run(0, a, 0)); finish(); }
    // Rounding, overflow, and underflow in each mode.
    static const uint32_t edge[][3] = { { 0x3F800000, 0x33800000, 0x3F800000 }, { 0x7F7FFFFF, 0x7F7FFFFF, 0 }, { 0xFF7FFFFF, 0x7F7FFFFF, 0 }, { 0x00800000, 0x3F7FFFFF, 0 }, { 0x00800000, 0x3F000000, 0 }, { 0x00800001, 0x3F000000, 0 },
        { 0x80800001, 0x3F000000, 0 }, { 0x00000001, 0x3F000000, 0 }, { 0x00800000, 0x00800000, 0 }, { 0x40490FDB, 0x40490FDB, 0 }, { 0x3EAAAAAB, 0x40400000, 0xBF800000 }, { 0x3F800001, 0x3F7FFFFE, 0xBF800000 } };
    for (uint32_t m = 0; 4 > m; ++m)
    {
        mode(m);
        begin("edges", "mode", m);
        for (auto& e : edge) { add(addS(0, e[0], e[1])); add(subS(0, e[0], e[1])); add(mulS(0, e[0], e[1])); add(maddS(e[2], e[0], e[1])); add(maddnS(e[2], e[0], e[1])); }
        finish();
    }
    mode(0);
    // The first approximations, over the mantissa in 512 steps and at each step's last value, for even and odd exponents.
    for (int n = 1; 5 > n; ++n)
        for (uint32_t base : { 0x3F800000u, 0x40000000u })
            for (uint32_t step = 0; 512 > step; step += 16)
            {
                begin(singles[n].name, "table", base | step << 14);
                for (uint32_t k = step; step + 16 > k; ++k) { add(singles[n].run(0, base | k << 14, 0)); add(singles[n].run(0, base | k << 14 | 0x3FFF, 0)); }
                finish();
            }
    // Over the exponent.
    for (int n = 0; 6 > n; ++n)
        for (uint32_t e = 0; 256 > e; e += 16) { begin(singles[n].name, "exponent", e); for (uint32_t k = e; e + 16 > k; ++k) add(singles[n].run(0x3F800000, k << 23 | 0x00300001, 0)); finish(); }
    static const uint32_t exponents[] = { 0x00300001, 0x01300001, 0x02300001, 0x3F300001, 0x3FB00001, 0x40300001, 0x7E300001, 0x7EB00001, 0x7F300001, 0xBF300001 };
    for (auto& op : changes)
        for (uint32_t r : exponents) { begin(op.name, "exponents", r); for (uint32_t a : exponents) add(op.run(r, a, 0)); finish(); }
    // Any operands.
    for (auto& op : changes) for (int n = 0; 8 > n; ++n) { begin(op.name, "random", state); for (int k = 0; 8 > k; ++k) { uint32_t r = next(), a = next(); add(op.run(r, a, 0)); } finish(); }
    for (int n = 0; 6 > n; ++n) for (int m = 0; 4 > m; ++m) { begin(singles[n].name, "random", state); for (int k = 0; 8 > k; ++k) add(singles[n].run(0x3F800000, next(), 0)); finish(); }
    for (uint32_t m = 0; 4 > m; ++m)
    {
        mode(m);
        for (auto& op : threes) for (int n = 0; 4 > n; ++n)
        {
            begin(op.name, "random", state);
            for (int k = 0; 8 > k; ++k) { uint32_t r = (next() & 0x807FFFFF) | 0x3F800000, a = (next() & 0x807FFFFF) | 0x3F000000, b = (next() & 0x80FFFFFF) | 0x3F000000; add(op.run(r, a, b)); }
            finish();
        }
    }
    mode(0);
    // The library's division, with its flags.
    begin("quotients", "", 0);
    for (uint32_t a : special) for (uint32_t b : { 0x3F800000u, 0x40400000u, 0x00000000u, 0x00000001u, 0x7F7FFFFFu })
    {
        float x, y; memcpy(&x, &a, 4); memcpy(&y, &b, 4);
        uint32_t zero = 0; Outcome o; asm volatile("wur.fsr %0" : : "a"(zero));
        volatile float vx = x, vy = y; float q = vx / vy;
        asm volatile("rur.fsr %0" : "=a"(o.flags)); memcpy(&o.bits, &q, 4); add(o);
    }
    finish();
    Serial.println("end");
}
void loop() { delay(1000); }
