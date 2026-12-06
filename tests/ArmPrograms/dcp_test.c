/*
 * A test of the RP2350's double-precision coprocessor through pico-sdk's canned sequences (dcp_ops.S): addition,
 * subtraction, multiplication, division, square root, comparison, and the conversions, on random doubles and on zeros,
 * infinities, NaNs, and subnormals. The same file is compiled for the build computer, where the functions are the
 * C operators with subnormal inputs and outputs flushed to zero, as the coprocessor does; both builds must print the
 * same text. Results are hashed with every NaN taken as the same value, since C leaves a NaN's bits open.
 */
#include <stdint.h>

#ifdef __arm__
#define OUTPUT (*(volatile uint32_t *)0x40000000)
#define CPACR (*(volatile uint32_t *)0xE000ED88)
static void put_char(char c) { OUTPUT = (uint8_t)c; }

uint64_t dcp_add(uint64_t a, uint64_t b);
uint64_t dcp_sub(uint64_t a, uint64_t b);
uint64_t dcp_mul(uint64_t a, uint64_t b);
uint64_t dcp_div(uint64_t a, uint64_t b);
uint64_t dcp_sqrt(uint64_t a);
uint32_t dcp_cmp(uint64_t a, uint64_t b);
int32_t dcp_d2i(uint64_t a);
int32_t dcp_d2i_round(uint64_t a);
uint32_t dcp_d2u(uint64_t a);
uint64_t dcp_i2d(int32_t a);
uint64_t dcp_u2d(uint32_t a);
uint32_t dcp_d2f(uint64_t a);
uint64_t dcp_f2d(uint32_t a);
uint64_t dcp_fxprod(uint32_t a, uint32_t b);
uint32_t dcp_fadd(uint32_t a, uint32_t b);
uint32_t dcp_fmul(uint32_t a, uint32_t b);
uint32_t dcp_fdiv(uint32_t a, uint32_t b);
uint32_t dcp_engaged(uint64_t a, uint64_t b);
#else
#include <stdio.h>
static void put_char(char c) { putchar(c); }

static double d(uint64_t bits)
{
    union { uint64_t u; double f; } pun = { bits };
    return pun.f;
}

static uint64_t u(double value)
{
    union { double f; uint64_t u; } pun = { value };
    return pun.u;
}

static float f(uint32_t bits)
{
    union { uint32_t u; float f; } pun = { bits };
    return pun.f;
}

static uint32_t uf(float value)
{
    union { float f; uint32_t u; } pun = { value };
    return pun.u;
}

static void flush_to_zero(void)
{
#if defined(__x86_64__) || defined(__i386__)
    uint32_t csr;
    __asm__ volatile ("stmxcsr %0" : "=m" (csr));
    csr |= 0x8040;  /* FTZ and DAZ */
    __asm__ volatile ("ldmxcsr %0" : : "m" (csr));
#elif defined(__aarch64__)
    uint64_t fpcr;
    __asm__ volatile ("mrs %0, fpcr" : "=r" (fpcr));
    __asm__ volatile ("msr fpcr, %0" : : "r" (fpcr | 1 << 24));
#endif
}

static uint64_t dcp_add(uint64_t a, uint64_t b) { return u(d(a) + d(b)); }
static uint64_t dcp_sub(uint64_t a, uint64_t b) { return u(d(a) - d(b)); }
static uint64_t dcp_mul(uint64_t a, uint64_t b) { return u(d(a) * d(b)); }
static uint64_t dcp_div(uint64_t a, uint64_t b) { return u(d(a) / d(b)); }
static uint64_t dcp_sqrt(uint64_t a) { return u(__builtin_sqrt(d(a))); }

static uint32_t dcp_cmp(uint64_t a, uint64_t b)
{
    double x = d(a), y = d(b);
    uint32_t flags = x != x || y != y ? 1u << 28 : x == y ? 3u << 29 : x > y ? 1u << 29 : 0;
    return flags | 1u << 31;
}

static int32_t saturate(double x)
{
    if (x != x) return 0;
    if (2147483647.0 <= x) return 2147483647;
    if (-2147483648.0 >= x) return -2147483647 - 1;
    return (int32_t)x;
}

static int32_t dcp_d2i(uint64_t a) { return saturate(__builtin_trunc(d(a))); }
static int32_t dcp_d2i_round(uint64_t a) { return saturate(__builtin_rint(d(a))); }

static uint32_t dcp_d2u(uint64_t a)
{
    double x = __builtin_trunc(d(a));
    if (x != x || 0 >= x) return 0;
    if (4294967295.0 <= x) return 4294967295u;
    return (uint32_t)x;
}

static uint64_t dcp_i2d(int32_t a) { return u((double)a); }
static uint64_t dcp_u2d(uint32_t a) { return u((double)a); }
static uint32_t dcp_d2f(uint64_t a) { return uf((float)d(a)); }
static uint64_t dcp_f2d(uint32_t a) { return u((double)f(a)); }
static uint64_t dcp_fxprod(uint32_t a, uint32_t b) { return u((double)f(a) * (double)f(b)); }
static uint32_t dcp_fadd(uint32_t a, uint32_t b) { return uf(f(a) + f(b)); }
static uint32_t dcp_fmul(uint32_t a, uint32_t b) { return uf(f(a) * f(b)); }
static uint32_t dcp_fdiv(uint32_t a, uint32_t b) { return uf(f(a) / f(b)); }
static uint32_t dcp_engaged(uint64_t a, uint64_t b) { (void)a; (void)b; return 2; }
#endif

static void put_string(const char *s)
{
    while (*s) put_char(*s++);
}

static void put_hex(uint32_t value)
{
    for (int shift = 28; 0 <= shift; shift -= 4) put_char("0123456789abcdef"[(value >> shift) & 15]);
}

static void report(const char *name, uint32_t value)
{
    put_string(name);
    put_char(' ');
    put_hex(value);
    put_char('\n');
}

static uint32_t random_state = 0x13579BDF;

static uint32_t next_random(void)
{
    uint32_t x = random_state;
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    random_state = x;
    return x;
}

static uint32_t mix(uint32_t hash, uint32_t value)
{
    hash ^= value;
    hash *= 0x01000193;
    return hash ^ (hash >> 15);
}

static uint32_t mix64(uint32_t hash, uint64_t value)
{
    /* Every NaN hashes the same. */
    if (0x7FF0000000000000u == (value & 0x7FF0000000000000u) && 0 != (value & 0xFFFFFFFFFFFFFu))
        value = 0x7FF8000000000000u;
    return mix(mix(hash, (uint32_t)value), (uint32_t)(value >> 32));
}

static uint32_t mix32f(uint32_t hash, uint32_t value)
{
    if (0x7F800000u == (value & 0x7F800000u) && 0 != (value & 0x7FFFFFu)) value = 0x7FC00000u;
    return mix(hash, value);
}

/* A double with a random sign and fraction and an exponent within +/- 2^60; one in sixteen is a special value. */
static uint64_t random_double(void)
{
    static const uint64_t special[] = {
        0, 0x8000000000000000u, 0x7FF0000000000000u, 0xFFF0000000000000u, 0x7FF8000000000001u,
        0x000FFFFFFFFFFFFFu, 0x0010000000000000u, 0x7FEFFFFFFFFFFFFFu,
    };
    uint32_t r = next_random();
    if (0 == (r & 15)) return special[(r >> 4) & 7];
    uint64_t exponent = 1023 - 60 + (r >> 8) % 121;
    return (uint64_t)(r & 0x80000000) << 32 | exponent << 52 | ((uint64_t)next_random() << 32 | next_random()) >> 12;
}

static uint32_t random_single(void)
{
    uint32_t r = next_random();
    uint32_t exponent = 127 - 30 + (r >> 8) % 61;
    return (r & 0x80000000) | exponent << 23 | (next_random() & 0x7FFFFF);
}

static uint32_t test_arithmetic(void)
{
    uint32_t hash = 0;
    for (int i = 0; 2000 > i; ++i)
    {
        uint64_t a = random_double(), b = random_double();
        hash = mix64(hash, dcp_add(a, b));
        hash = mix64(hash, dcp_sub(a, b));
        hash = mix64(hash, dcp_mul(a, b));
        hash = mix64(hash, dcp_div(a, b));
        hash = mix64(hash, dcp_sqrt(a & 0x7FFFFFFFFFFFFFFFu));
        hash = mix(hash, dcp_cmp(a, b));
    }
    return hash;
}

/* Products and quotients near the ends of the exponent range, where results overflow or flush to zero. */
static uint32_t test_range(void)
{
    uint32_t hash = 0;
    for (int i = 0; 1000 > i; ++i)
    {
        uint64_t a = random_double(), b = random_double();
        uint64_t big = (a & 0x800FFFFFFFFFFFFFu) | (uint64_t)(2000 + next_random() % 46) << 52;
        uint64_t small = (b & 0x800FFFFFFFFFFFFFu) | (uint64_t)(1 + next_random() % 46) << 52;
        hash = mix64(hash, dcp_mul(big, big));
        hash = mix64(hash, dcp_mul(small, small));
        hash = mix64(hash, dcp_div(small, big));
        hash = mix64(hash, dcp_div(big, small));
        hash = mix64(hash, dcp_sub(small, small ^ 1));
    }
    return hash;
}

static uint32_t test_conversions(void)
{
    uint32_t hash = 0;
    for (int i = 0; 2000 > i; ++i)
    {
        uint64_t a = random_double();
        uint64_t scaled = dcp_mul(a, 0x4000000000000000u);
        int32_t integer = (int32_t)next_random() >> (next_random() & 31);
        uint32_t whole = next_random() >> (next_random() & 31);
        uint32_t x = random_single(), y = random_single();
        hash = mix(hash, (uint32_t)dcp_d2i(scaled));
        hash = mix(hash, (uint32_t)dcp_d2i_round(scaled));
        hash = mix(hash, dcp_d2u(scaled));
        hash = mix64(hash, dcp_i2d(integer));
        hash = mix64(hash, dcp_u2d(whole));
        hash = mix32f(hash, dcp_d2f(a));
        hash = mix64(hash, dcp_f2d(x));
        hash = mix64(hash, dcp_fxprod(x, y));
        hash = mix32f(hash, dcp_fadd(x, y));
        hash = mix32f(hash, dcp_fmul(x, y));
        hash = mix32f(hash, dcp_fdiv(x, y));
    }
    /* Halfway cases for rounding to an integer. */
    hash = mix(hash, (uint32_t)dcp_d2i_round(0x4004000000000000u));     /* 2.5 */
    hash = mix(hash, (uint32_t)dcp_d2i_round(0xC00C000000000000u));     /* -3.5 */
    hash = mix(hash, (uint32_t)dcp_d2i(0xC00C000000000000u));
    return hash;
}

int main(void)
{
#ifdef __arm__
    CPACR |= 3u << 8;   /* coprocessor 4, the secure DCP */
    report("engaged", dcp_engaged(0x3FF0000000000000u, 0x4000000000000000u));
#else
    flush_to_zero();
    report("engaged", 2);
#endif
    report("arithmetic", test_arithmetic());
    report("range", test_range());
    report("conversions", test_conversions());
    put_string("done\n");
    return 0;
}
