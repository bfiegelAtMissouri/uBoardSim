/*
 * A test of the Cortex-M0+ core: integer and 64-bit arithmetic (through the run-time helpers in aeabi.c on the ARM
 * build), recursion, loops, switch tables, and (on the ARM build) the SysTick interrupt, SVC, and PendSV, with a
 * handler running on the main stack while the program runs on the process stack (start.S switches to it). The same
 * file is compiled for the build computer; both builds must print the same text. The noinline attribute keeps the
 * recursive functions as calls of their own.
 */
#include <stdint.h>

#ifdef __ARM_ARCH_6M__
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
        hash = mix(hash, sa < sb ? (uint32_t)sa : (uint32_t)sb);
        hash = mix(hash, a > b ? a : b);
        hash = mix(hash, (uint32_t)(0 > sa ? -sa : sa));
        hash = mix(hash, (uint32_t)(int8_t)a);
        hash = mix(hash, (uint32_t)(int16_t)b);
        hash = mix(hash, (uint32_t)(uint16_t)a * (uint16_t)b);
        hash = mix(hash, (uint32_t)((int16_t)a * (int16_t)b));
        hash = mix(hash, __builtin_bswap32(a));
        hash = mix(hash, (uint32_t)__builtin_bswap16((uint16_t)a));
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

__attribute__((noinline)) static uint32_t fibonacci(uint32_t n)
{
    return 2 > n ? n : fibonacci(n - 1) + fibonacci(n - 2);
}

__attribute__((noinline)) static uint32_t ackermann(uint32_t m, uint32_t n)
{
    if (0 == m) return n + 1;
    if (0 == n) return ackermann(m - 1, 1);
    return ackermann(m - 1, ackermann(m, n - 1));
}

__attribute__((noinline)) static uint32_t sum_of_digits(uint32_t value, uint32_t depth)
{
    uint32_t local[8];
    for (uint32_t i = 0; 8 > i; ++i) local[i] = value + i * depth;
    uint32_t sum = 0;
    for (uint32_t i = 0; 8 > i; ++i) sum += local[i] % 10;
    return 0 == depth ? sum : sum + sum_of_digits(value / 3 + 1, depth - 1);
}

static uint32_t test_calls(void)
{
    uint32_t hash = 0;
    hash = mix(hash, fibonacci(20));
    hash = mix(hash, ackermann(2, 3));
    hash = mix(hash, ackermann(3, 3));
    hash = mix(hash, sum_of_digits(123456789, 40));
    return hash;
}

__attribute__((noinline)) static uint32_t classify(uint32_t value)
{
    switch (value % 11)
    {
        case 0: return value * 3;
        case 1: return value ^ 0x5A5A5A5A;
        case 2: return value + 17;
        case 3: return value >> 3;
        case 4: return value << 2;
        case 5: return ~value;
        case 6: return value - 99;
        case 7: return value | 0x80000001;
        case 8: return value & 0x0FF00FF0;
        case 9: return value * value;
        default: return 42;
    }
}

static uint32_t test_loops(void)
{
    uint32_t hash = 0;
    uint8_t sieve[1000];
    for (int i = 0; 1000 > i; ++i) sieve[i] = 1;
    for (int i = 2; 1000 > i * i; ++i)
        if (sieve[i])
            for (int j = i * i; 1000 > j; j += i) sieve[j] = 0;
    for (int i = 2; 1000 > i; ++i)
        if (sieve[i]) hash = mix(hash, (uint32_t)i);
    for (uint32_t i = 0; 300 > i; ++i) hash = mix(hash, classify(next_random()));
    uint16_t half[64];
    for (int i = 0; 64 > i; ++i) half[i] = (uint16_t)next_random();
    for (int pass = 0; 64 > pass; ++pass)
        for (int i = 0; 63 - pass > i; ++i)
            if (half[i] > half[i + 1])
            {
                uint16_t t = half[i];
                half[i] = half[i + 1];
                half[i + 1] = t;
            }
    for (int i = 0; 64 > i; ++i) hash = mix(hash, half[i]);
    return hash;
}

#ifdef __ARM_ARCH_6M__
#define SYST_CSR (*(volatile uint32_t *)0xE000E010)
#define SYST_RVR (*(volatile uint32_t *)0xE000E014)
#define SYST_CVR (*(volatile uint32_t *)0xE000E018)
#define ICSR (*(volatile uint32_t *)0xE000ED04)

static volatile uint32_t ticks, supervisor_calls, pend_sv_calls, handler_on_main_stack;

void SysTick_Handler(void) { ++ticks; }

void PendSV_Handler(void) { ++pend_sv_calls; }

void SVC_Handler(void)
{
    uint32_t sp;
    uint32_t psp;
    __asm__ volatile("mov %0, sp" : "=r"(sp));
    __asm__ volatile("mrs %0, psp" : "=r"(psp));
    if (sp != psp) handler_on_main_stack = 1;
    ++supervisor_calls;
}

static uint32_t test_interrupts(void)
{
    SYST_RVR = 999;
    SYST_CVR = 0;
    SYST_CSR = 7;
    while (10 > ticks) __asm__ volatile("wfi");
    SYST_CSR = 0;
    __asm__ volatile("svc #0");
    __asm__ volatile("svc #1");
    ICSR = 1u << 28;
    __asm__ volatile("isb");
    uint32_t control;
    __asm__ volatile("mrs %0, control" : "=r"(control));
    return (10 <= ticks) + 2 * (2 == supervisor_calls) + 4 * (1 == pend_sv_calls) + 8 * handler_on_main_stack
        + 16 * (2 == control);
}
#else
static uint32_t test_interrupts(void) { return 31; }
#endif

int main(void)
{
    report("integers", test_integers());
    report("64-bit", test_64_bit());
    report("calls", test_calls());
    report("loops", test_loops());
    report("interrupts", test_interrupts());
    put_string("done\n");
    return 0;
}
