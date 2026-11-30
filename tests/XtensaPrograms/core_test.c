/*
 * A test of the Xtensa core: integer, 64-bit, floating point, and double arithmetic, recursion deep enough to spill
 * register windows, variable-length arrays (MOVSP), loops, switch tables, and (on the Xtensa build) timer interrupts.
 * The same file is compiled for the build computer; both builds must print the same text. The noipa attribute keeps the
 * compiler from turning the recursive functions into loops.
 */
#include <stdint.h>

#ifdef __XTENSA__
#include <stddef.h>
#define OUTPUT (*(volatile uint8_t *)0x60000000)
static void put_char(char c) { OUTPUT = (uint8_t)c; }

/* The Xtensa build links only libgcc, not a C library: these are the two library functions the compiler calls. */
float __ieee754_sqrtf(float);
float sqrtf(float x) { return __ieee754_sqrtf(x); }

void *memcpy(void *destination, const void *source, size_t count)
{
    uint8_t *to = destination;
    const uint8_t *from = source;
    while (count--) *to++ = *from++;
    return destination;
}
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

static uint32_t random_state = 0x12345678;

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

static uint32_t float_bits(float f)
{
    union { float f; uint32_t u; } u;
    u.f = f;
    return u.u;
}

static float bits_float(uint32_t b)
{
    union { float f; uint32_t u; } u;
    u.u = b;
    return u.f;
}

static uint32_t double_hash(double d)
{
    union { double d; uint64_t u; } u;
    u.d = d;
    return (uint32_t)u.u ^ (uint32_t)(u.u >> 32);
}

/* A random float that is finite (not a NaN or an infinity). */
static float random_float(void)
{
    for (;;)
    {
        uint32_t b = next_random();
        if (0x7F800000 != (b & 0x7F800000)) return bits_float(b);
    }
}

static int is_nan(float f)
{
    return f != f;
}

static uint32_t test_integers(void)
{
    uint32_t hash = 0;
    for (int i = 0; 2000 > i; ++i)
    {
        uint32_t a = next_random();
        uint32_t b = next_random();
        int32_t sa = (int32_t)a;
        int32_t sb = (int32_t)b;
        uint32_t shift = b & 31;
        hash = mix(hash, a + b);
        hash = mix(hash, a - b);
        hash = mix(hash, a * b);
        hash = mix(hash, (uint32_t)(((uint64_t)a * b) >> 32));
        hash = mix(hash, (uint32_t)(((int64_t)sa * sb) >> 32));
        hash = mix(hash, a / (b | 1));
        hash = mix(hash, a % (b | 1));
        if (0 != sb && !(INT32_MIN == sa && -1 == sb))
        {
            hash = mix(hash, (uint32_t)(sa / sb));
            hash = mix(hash, (uint32_t)(sa % sb));
        }
        hash = mix(hash, (uint32_t)(sa / ((sb >> 20) | 1)));
        hash = mix(hash, a << shift);
        hash = mix(hash, a >> shift);
        hash = mix(hash, (uint32_t)(sa >> shift));
        hash = mix(hash, (a << shift) | (a >> ((32 - shift) & 31)));
        hash = mix(hash, 0 == a ? 32 : (uint32_t)__builtin_clz(a));
        hash = mix(hash, 0 == a ? 32 : (uint32_t)__builtin_ctz(a));
        hash = mix(hash, (uint32_t)__builtin_popcount(a));
        hash = mix(hash, (uint32_t)__builtin_clrsb(sa));
        hash = mix(hash, sa < sb ? (uint32_t)sa : (uint32_t)sb);
        hash = mix(hash, a > b ? a : b);
        hash = mix(hash, (uint32_t)(0 > sa ? -sa : sa));
        hash = mix(hash, (uint32_t)(int8_t)a);
        hash = mix(hash, (uint32_t)(int16_t)b);
        hash = mix(hash, (uint32_t)(uint16_t)a * (uint16_t)b);
        hash = mix(hash, (uint32_t)((int16_t)a * (int16_t)b));
        hash = mix(hash, __builtin_bswap32(a));
        hash = mix(hash, (a >> 7) & 0x3FF);
        int32_t clamped = 32767 < sa ? 32767 : -32768 > sa ? -32768 : sa;
        hash = mix(hash, (uint32_t)clamped);
        hash = mix(hash, (uint32_t)(sa < sb) + 2 * (uint32_t)(a < b) + 4 * (uint32_t)(a == b));
    }
    return hash;
}

static uint32_t test_64_bit(void)
{
    uint32_t hash = 0;
    for (int i = 0; 500 > i; ++i)
    {
        uint64_t a = ((uint64_t)next_random() << 32) | next_random();
        uint64_t b = ((uint64_t)next_random() << (next_random() & 31)) | 1;
        int64_t sa = (int64_t)a;
        int64_t sb = (int64_t)b;
        hash = mix(hash, (uint32_t)(a + b) ^ (uint32_t)((a + b) >> 32));
        hash = mix(hash, (uint32_t)(a * b) ^ (uint32_t)((a * b) >> 32));
        hash = mix(hash, (uint32_t)(a / b) ^ (uint32_t)((a / b) >> 32));
        hash = mix(hash, (uint32_t)(a % b));
        if (-1 != sb) hash = mix(hash, (uint32_t)(sa / sb) ^ (uint32_t)((uint64_t)(sa % sb) >> 32));
        hash = mix(hash, (uint32_t)(a >> (b & 63)) ^ (uint32_t)(a << (b & 63)));
        hash = mix(hash, (uint32_t)(sa >> (b & 63)));
        hash = mix(hash, (uint32_t)(sa < sb));
    }
    return hash;
}

static uint32_t test_floats(void)
{
    uint32_t hash = 0;
    for (int i = 0; 2000 > i; ++i)
    {
        float a = random_float();
        float b = random_float();
        float c = random_float();
        float results[] = { a + b, a - b, a * b, a / b, __builtin_fmaf(a, b, c), __builtin_fmaf(-a, b, c),
                            __builtin_sqrtf(0 > a ? -a : a), -a, 0 > a ? -a : a };
        for (unsigned k = 0; sizeof results / sizeof results[0] > k; ++k)
            hash = mix(hash, is_nan(results[k]) ? 0x7FC00000 : float_bits(results[k]));
        hash = mix(hash, (uint32_t)(a < b) + 2 * (uint32_t)(a <= b) + 4 * (uint32_t)(a == b));
        float scaled = a;
        while (2147483520.0f < scaled || -2147483520.0f > scaled) scaled *= 0.25f;
        hash = mix(hash, (uint32_t)(int32_t)scaled);
        hash = mix(hash, 0 <= scaled ? (uint32_t)scaled : 0);
        int32_t n = (int32_t)next_random();
        hash = mix(hash, float_bits((float)n));
        hash = mix(hash, float_bits((float)(uint32_t)n));
    }
    // Values near the edges: infinities, zeros, subnormals.
    float edge[] = { 0.0f, -0.0f, 1e-45f, 1e-40f, 3.4e38f, 1.0f / 0.0f, -1.0f / 0.0f, 1.0f, 3.0f };
    for (unsigned j = 0; sizeof edge / sizeof edge[0] > j; ++j)
        for (unsigned k = 0; sizeof edge / sizeof edge[0] > k; ++k)
        {
            float x = edge[j];
            float y = edge[k];
            float results[] = { x + y, x - y, x * y, x / y, __builtin_fmaf(x, y, x) };
            for (unsigned m = 0; sizeof results / sizeof results[0] > m; ++m)
                hash = mix(hash, is_nan(results[m]) ? 0x7FC00000 : float_bits(results[m]));
        }
    return hash;
}

static uint32_t test_doubles(void)
{
    uint32_t hash = 0;
    double sum = 0;
    for (int i = 1; 300 > i; ++i)
    {
        double a = (double)(int32_t)next_random() / (double)(next_random() | 1);
        double b = (double)next_random() * 1e-3;
        sum += a * b - a / (b + 1.0);
        hash = mix(hash, double_hash(a + b));
        hash = mix(hash, double_hash(a * b));
        hash = mix(hash, double_hash(a / (b + 0.5)));
        hash = mix(hash, (uint32_t)(int32_t)(a * 1000.0));
        hash = mix(hash, float_bits((float)a));
        hash = mix(hash, double_hash((double)random_float()));
    }
    return mix(hash, double_hash(sum));
}

__attribute__((noipa)) static uint32_t fibonacci(uint32_t n)
{
    return 2 > n ? n : fibonacci(n - 1) + fibonacci(n - 2);
}

__attribute__((noipa)) static uint32_t ackermann(uint32_t m, uint32_t n)
{
    if (0 == m) return n + 1;
    if (0 == n) return ackermann(m - 1, 1);
    return ackermann(m - 1, ackermann(m, n - 1));
}

/* Many live values across the recursive call, so each frame uses most of its window. */
__attribute__((noipa)) static uint32_t deep(uint32_t depth, uint32_t a, uint32_t b, uint32_t c)
{
    if (0 == depth) return a ^ b ^ c;
    uint32_t x = a * 3 + depth;
    uint32_t y = b ^ (a >> 3);
    uint32_t z = c + (b << 1);
    uint32_t w = x ^ y ^ z;
    uint32_t r = deep(depth - 1, y, z, w);
    return r + x - y * z + w;
}

__attribute__((noipa)) static uint32_t sum_array(uint32_t count)
{
    uint32_t values[count];
    for (uint32_t i = 0; count > i; ++i) values[i] = i * i + count;
    uint32_t total = 0;
    for (uint32_t i = 0; count > i; ++i) total += values[i] ^ (total >> 3);
    return total;
}

static uint32_t test_calls(void)
{
    uint32_t hash = 0;
    hash = mix(hash, fibonacci(20));
    hash = mix(hash, ackermann(2, 30));
    hash = mix(hash, deep(300, 1, 2, 3));
    for (uint32_t n = 1; 64 > n; n += 7) hash = mix(hash, sum_array(n));
    return hash;
}

__attribute__((noipa)) static uint32_t classify(uint32_t n)
{
    switch (n % 13)
    {
    case 0: return n * 7;
    case 1: return n ^ 0x55;
    case 2: return n + 1000;
    case 3: return n >> 2;
    case 4: return ~n;
    case 5: return n * n;
    case 6: return n - 17;
    case 7: return n | 0x8000;
    case 8: return n & 0xFF;
    case 9: return n << 3;
    case 10: return 12345;
    case 11: return n / 3;
    default: return 0;
    }
}

static uint8_t buffer_a[1024];
static uint8_t buffer_b[1024];

static uint32_t test_loops(void)
{
    uint32_t hash = 0;
    for (uint32_t i = 0; sizeof buffer_a > i; ++i) buffer_a[i] = (uint8_t)next_random();
    for (uint32_t offset = 0; 7 > offset; ++offset)
    {
        for (uint32_t i = 0; 1000 > i; ++i) buffer_b[i + offset] = buffer_a[i];
        for (uint32_t i = 0; sizeof buffer_b > i; ++i) hash = mix(hash, buffer_b[i]);
    }
    for (uint32_t i = 0; 500 > i; ++i) hash = mix(hash, classify(next_random()));
    uint16_t *halves = (uint16_t *)buffer_a;
    for (uint32_t i = 0; 200 > i; ++i) hash = mix(hash, halves[i] + (uint32_t)(int16_t)halves[i + 1]);
    return hash;
}

#ifdef __XTENSA__
extern volatile uint32_t xt_interrupt_count;

static uint32_t test_interrupts(void)
{
    uint32_t now;
    __asm__ volatile("rsr %0, ccount" : "=r"(now));
    uint32_t compare = now + 2000;
    __asm__ volatile("wsr %0, ccompare0" : : "r"(compare));
    uint32_t enable = 1u << 6;
    __asm__ volatile("wsr %0, intenable; rsync" : : "r"(enable));
    volatile uint32_t work = 0;
    for (uint32_t i = 0; 20000 > i; ++i) work = mix(work, i);
    uint32_t zero = 0;
    __asm__ volatile("wsr %0, intenable; rsync" : : "r"(zero));
    return 5 <= xt_interrupt_count ? 1 : 0;
}
#else
static uint32_t test_interrupts(void)
{
    return 1;
}
#endif

int main(void)
{
    report("integers", test_integers());
    report("64-bit", test_64_bit());
    report("floats", test_floats());
    report("doubles", test_doubles());
    report("calls", test_calls());
    report("loops", test_loops());
    report("interrupts", test_interrupts());
    put_string("done\n");
    return 0;
}
