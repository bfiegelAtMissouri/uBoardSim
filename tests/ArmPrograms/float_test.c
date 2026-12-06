/*
 * A test of the Cortex-M33's single-precision floating-point unit: arithmetic, square root, fused multiply-add,
 * conversions, rounding, minimum and maximum, comparisons, and half precision. The same file is compiled for the
 * build computer; both builds must print the same text, so it avoids results whose bits C leaves open (the sign of a
 * NaN, conversions out of range) and is compiled without contracting a * b + c into a fused operation.
 */
#include <stdint.h>

#ifdef __arm__
#define OUTPUT (*(volatile uint32_t *)0x40000000)
static void put_char(char c) { OUTPUT = (uint8_t)c; }
#else
#include <stdio.h>
static void put_char(char c) { putchar(c); }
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

static uint32_t bits(float value)
{
    union { float f; uint32_t u; } pun = { value };
    return pun.u;
}

static float from_bits(uint32_t value)
{
    union { uint32_t u; float f; } pun = { value };
    return pun.f;
}

static uint32_t random_state = 0x2468ACE1;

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

/* A float with a random sign and fraction and an exponent within +/- 2^20, so the operations stay finite. */
static float random_float(void)
{
    uint32_t r = next_random();
    uint32_t exponent = 127 - 20 + (r >> 8) % 41;
    return from_bits((r & 0x80000000) | exponent << 23 | (next_random() & 0x7FFFFF));
}

static volatile float sink;

static uint32_t test_arithmetic(void)
{
    uint32_t hash = 0;
    for (int i = 0; 3000 > i; ++i)
    {
        float a = random_float(), b = random_float(), c = random_float();
        hash = mix(hash, bits(a + b));
        hash = mix(hash, bits(a - b));
        hash = mix(hash, bits(a * b));
        hash = mix(hash, bits(a / b));
        hash = mix(hash, bits(a * b + c));
        hash = mix(hash, bits(c - a * b));
        hash = mix(hash, bits(-(a * b)));
        hash = mix(hash, bits(__builtin_fmaf(a, b, c)));
        hash = mix(hash, bits(__builtin_fmaf(-a, b, c)));
        hash = mix(hash, bits(__builtin_sqrtf(a < 0 ? -a : a)));
        hash = mix(hash, bits(__builtin_fabsf(a)));
    }
    return hash;
}

static uint32_t test_conversions(void)
{
    uint32_t hash = 0;
    for (int i = 0; 3000 > i; ++i)
    {
        float a = random_float() * 1000.0f;
        int32_t integer = (int32_t)next_random() >> (next_random() & 31);
        uint32_t whole = next_random() >> (next_random() & 31);
        hash = mix(hash, (uint32_t)(int32_t)a);
        if (0 <= a) hash = mix(hash, (uint32_t)a);
        hash = mix(hash, bits((float)integer));
        hash = mix(hash, bits((float)whole));
        hash = mix(hash, bits(__builtin_floorf(a)));
        hash = mix(hash, bits(__builtin_ceilf(a)));
        hash = mix(hash, bits(__builtin_roundf(a)));
        hash = mix(hash, bits(__builtin_truncf(a)));
        hash = mix(hash, bits(__builtin_rintf(a)));
        hash = mix(hash, (uint32_t)(int32_t)__builtin_roundf(a));
        hash = mix(hash, bits(__builtin_fminf(a, (float)integer)));
        hash = mix(hash, bits(__builtin_fmaxf(a, (float)integer)));
        _Float16 half = (_Float16)a;
        hash = mix(hash, bits((float)half));
    }
    return hash;
}

static uint32_t test_comparisons(void)
{
    uint32_t hash = 0;
    float nan = from_bits(0x7FC00001);
    float infinity = from_bits(0x7F800000);
    float values[] = { -infinity, -2.5f, -0.0f, 0.0f, 1.0f, 3.25f, infinity, nan };
    for (int i = 0; 8 > i; ++i)
        for (int j = 0; 8 > j; ++j)
        {
            float a = values[i], b = values[j];
            uint32_t flags = (a < b) | (a <= b) << 1 | (a == b) << 2 | (a != b) << 3 | (a >= b) << 4 | (a > b) << 5
                | __builtin_isunordered(a, b) << 6;
            hash = mix(hash, flags);
            hash = mix(hash, bits(a > b ? a : b));
        }
    sink = nan;
    hash = mix(hash, __builtin_isnan(sink + 1.0f));
    hash = mix(hash, __builtin_isnan(infinity - infinity));
    hash = mix(hash, bits(1.0f / infinity));
    hash = mix(hash, bits(-1.0f / 0.0f));
    hash = mix(hash, bits(from_bits(0x00800000) / 3.0f));
    hash = mix(hash, bits(from_bits(0x7F7FFFFF) * 2.0f));
    return hash;
}

int main(void)
{
    report("arithmetic", test_arithmetic());
    report("conversions", test_conversions());
    report("comparisons", test_comparisons());
    put_string("done\n");
    return 0;
}
