// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// More of the ESP32-S3's floating point unit: DIVN.S over the exponents that MKDADJ.S's scale comes in, which NaN the
// instructions with three operands give, and the library's division and square root with any operands in each rounding mode.
// Each value is the result's bits and FSR in hexadecimal.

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

typedef Outcome (*Operation)(uint32_t, uint32_t, uint32_t);
struct Named { const char* name; Operation run; };
static const Named threes[] = { { "madd", maddS }, { "msub", msubS }, { "maddn", maddnS }, { "divn", divnS } };

static String line;
static void add(Outcome o) { char text[20]; snprintf(text, sizeof text, " %lx/%lx", (unsigned long)o.bits, (unsigned long)o.flags); line += text; }
static void begin(const char* name, const char* what, uint32_t value) { char text[48]; snprintf(text, sizeof text, "%s %s %lx:", name, what, (unsigned long)value); line = text; }
static void finish() { Serial.println(line); Serial.flush(); delay(2); }
static void mode(uint32_t m) { asm volatile("wur.fcr %0\n rur.fcr a15" : : "a"(m) : "a15"); }

static uint32_t state = 0x12345678;
static uint32_t next() { state ^= state << 13; state ^= state >> 17; state ^= state << 5; return state; }

static float asFloat(uint32_t bits) { float value; memcpy(&value, &bits, 4); return value; }

// The square root sequence of the Xtensa instruction set's floating point option.
static Outcome IRAM_ATTR squareRoot(uint32_t a)
{
    Outcome o;
    uint32_t zero = 0;
    asm volatile("wfr f1, %3\n wur.fsr %2\n rur.fsr a15\n"
        "sqrt0.s f2, f1\n"
        "const.s f3, 0\n"
        "maddn.s f3, f2, f2\n"
        "nexp01.s f4, f1\n"
        "const.s f0, 3\n"
        "addexp.s f4, f0\n"
        "maddn.s f0, f3, f4\n"
        "nexp01.s f3, f1\n"
        "neg.s f5, f3\n"
        "maddn.s f2, f0, f2\n"
        "const.s f0, 0\n"
        "const.s f6, 0\n"
        "const.s f7, 0\n"
        "maddn.s f0, f5, f2\n"
        "maddn.s f6, f2, f4\n"
        "const.s f4, 3\n"
        "maddn.s f7, f4, f2\n"
        "maddn.s f3, f0, f0\n"
        "maddn.s f4, f6, f2\n"
        "neg.s f2, f7\n"
        "maddn.s f0, f3, f2\n"
        "maddn.s f7, f4, f7\n"
        "mksadj.s f2, f1\n"
        "nexp01.s f1, f1\n"
        "maddn.s f1, f0, f0\n"
        "neg.s f3, f7\n"
        "addexpm.s f0, f2\n"
        "addexp.s f3, f2\n"
        "divn.s f0, f1, f3\n"
        "rur.fsr %1\n rfr %0, f0\n" : "=&a"(o.bits), "=&a"(o.flags) : "a"(zero), "a"(a) : "f0", "f1", "f2", "f3", "f4", "f5", "f6", "f7", "a15");
    return o;
}

static Outcome divide(uint32_t a, uint32_t b)
{
    Outcome o;
    uint32_t zero = 0;
    volatile float x = asFloat(a), y = asFloat(b), q;
    asm volatile("wur.fsr %0" : : "a"(zero));
    q = x / y;
    asm volatile("rur.fsr %0" : "=a"(o.flags));
    float result = q;
    memcpy(&o.bits, &result, 4);
    return o;
}

void setup()
{
    Serial.begin(115200);
    delay(6000);
    line.reserve(4096);
    Serial.println("S3Float2");
    mode(0);
    for (uint32_t e = 0; 256 > e; e += 16) { begin("divn", "r", e); for (uint32_t k = e; e + 16 > k; ++k) add(divnS(k << 23 | 0x00300001, 0x33812345, 0x3F900000)); finish(); }
    for (uint32_t e = 0; 256 > e; e += 16) { begin("divn", "b", e); for (uint32_t k = e; e + 16 > k; ++k) add(divnS(0x3FB00001, 0x3E812345, k << 23 | 0x00100000)); finish(); }
    for (uint32_t e = 0; 256 > e; e += 16) { begin("divn", "a", e); for (uint32_t k = e; e + 16 > k; ++k) add(divnS(0x3FB00001, k << 23 | 0x00012345, 0x3F900000)); finish(); }
    // The codes for results that are zero, infinite, and not a number: the exponent 96 above the bias.
    for (uint32_t r : { 0x6F800000u, 0xEF800000u, 0x6FC01234u, 0xEFC01234u, 0x6F912345u, 0x70000000u, 0x6F000000u })
        { begin("divn", "special", r); for (uint32_t j = 0; 32 > j; ++j) add(divnS(r, 0x00000000, ((127 + 8 * j) & 0xFF) << 23 | 0x00300000)); finish(); }
    static const uint32_t nans[] = { 0x7FC00001, 0xFFC00002, 0x7F800003, 0x3F800000, 0x00000000, 0x7F800000 };
    for (auto& op : threes) for (uint32_t r : nans) for (uint32_t a : nans) { char what[12]; snprintf(what, sizeof what, "%lx", (unsigned long)r); begin(op.name, what, a); for (uint32_t b : nans) add(op.run(r, a, b)); finish(); }
    for (uint32_t m = 0; 4 > m; ++m)
    {
        mode(m);
        for (int n = 0; 8 > n; ++n) { begin("divide", m ? 1 == m ? "m1" : 2 == m ? "m2" : "m3" : "m0", state); for (int k = 0; 8 > k; ++k) { uint32_t a = next(), b = next(); add(divide(a, b)); } finish(); }
        for (int n = 0; 8 > n; ++n) { begin("near", m ? 1 == m ? "m1" : 2 == m ? "m2" : "m3" : "m0", state); for (int k = 0; 8 > k; ++k) { uint32_t a = next() & 0x83FFFFFF, b = (next() & 0x81FFFFFF) | 0x3F000000; add(divide(a, b)); } finish(); }
        for (int n = 0; 8 > n; ++n) { begin("root", m ? 1 == m ? "m1" : 2 == m ? "m2" : "m3" : "m0", state); for (int k = 0; 8 > k; ++k) add(squareRoot(next() & 0x7FFFFFFF)); finish(); }
    }
    mode(0);
    Serial.println("end");
}
void loop() { delay(1000); }
