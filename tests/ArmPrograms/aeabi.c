/*
 * The run-time helpers the compiler calls on the Cortex-M0+, which has no divide instruction, no 64-bit shifts, and no
 * count-leading-zeros instruction, so that the test programs need no C library. Division is shift and subtract.
 */
#include <stdint.h>

typedef struct { uint64_t quotient; uint64_t remainder; } udivmod64;

static udivmod64 divide64(uint64_t numerator, uint64_t denominator)
{
    udivmod64 result = { 0, 0 };
    if (0 == denominator) return result;
    for (int bit = 63; 0 <= bit; --bit)
    {
        result.remainder = (result.remainder << 1) | ((numerator >> bit) & 1);
        if (result.remainder >= denominator)
        {
            result.remainder -= denominator;
            result.quotient |= (uint64_t)1 << bit;
        }
    }
    return result;
}

static uint32_t divide32(uint32_t numerator, uint32_t denominator, uint32_t *remainder)
{
    uint32_t quotient = 0, rest = 0;
    for (int bit = 31; 0 <= bit; --bit)
    {
        rest = (rest << 1) | ((numerator >> bit) & 1);
        if (rest >= denominator)
        {
            rest -= denominator;
            quotient |= 1u << bit;
        }
    }
    *remainder = rest;
    return quotient;
}

uint32_t __aeabi_uidiv(uint32_t numerator, uint32_t denominator)
{
    uint32_t remainder;
    return divide32(numerator, denominator, &remainder);
}

/* The quotient in r0 and the remainder in r1: a 64-bit return value. */
uint64_t __aeabi_uidivmod(uint32_t numerator, uint32_t denominator)
{
    uint32_t remainder;
    uint32_t quotient = divide32(numerator, denominator, &remainder);
    return (uint64_t)remainder << 32 | quotient;
}

int32_t __aeabi_idiv(int32_t numerator, int32_t denominator)
{
    uint32_t remainder;
    uint32_t quotient = divide32(0 > numerator ? -(uint32_t)numerator : (uint32_t)numerator,
                                 0 > denominator ? -(uint32_t)denominator : (uint32_t)denominator, &remainder);
    return (0 > numerator) != (0 > denominator) ? -(int32_t)quotient : (int32_t)quotient;
}

uint64_t __aeabi_idivmod(int32_t numerator, int32_t denominator)
{
    int32_t quotient = __aeabi_idiv(numerator, denominator);
    int32_t remainder = numerator - quotient * denominator;
    return (uint64_t)(uint32_t)remainder << 32 | (uint32_t)quotient;
}

/* The quotient in r0 and r1 and the remainder in r2 and r3, which C cannot return: these call the C helpers and
 * load the remainder from the stack. */
void unsigned_divide64(uint64_t numerator, uint64_t denominator, udivmod64 *result)
{
    *result = divide64(numerator, denominator);
}

void signed_divide64(int64_t numerator, int64_t denominator, udivmod64 *result)
{
    udivmod64 magnitude = divide64(0 > numerator ? -(uint64_t)numerator : (uint64_t)numerator,
                                   0 > denominator ? -(uint64_t)denominator : (uint64_t)denominator);
    result->quotient = (0 > numerator) != (0 > denominator) ? -magnitude.quotient : magnitude.quotient;
    result->remainder = 0 > numerator ? -magnitude.remainder : magnitude.remainder;
}

__asm__(
    "    .syntax unified\n"
    "    .thumb\n"
    "    .text\n"
    "    .global __aeabi_uldivmod\n"
    "    .thumb_func\n"
    "__aeabi_uldivmod:\n"
    "    push {r4, lr}\n"
    "    sub sp, #24\n"
    "    add r4, sp, #8\n"
    "    str r4, [sp]\n"
    "    bl unsigned_divide64\n"
    "    ldr r0, [sp, #8]\n"
    "    ldr r1, [sp, #12]\n"
    "    ldr r2, [sp, #16]\n"
    "    ldr r3, [sp, #20]\n"
    "    add sp, #24\n"
    "    pop {r4, pc}\n"
    "    .global __aeabi_ldivmod\n"
    "    .thumb_func\n"
    "__aeabi_ldivmod:\n"
    "    push {r4, lr}\n"
    "    sub sp, #24\n"
    "    add r4, sp, #8\n"
    "    str r4, [sp]\n"
    "    bl signed_divide64\n"
    "    ldr r0, [sp, #8]\n"
    "    ldr r1, [sp, #12]\n"
    "    ldr r2, [sp, #16]\n"
    "    ldr r3, [sp, #20]\n"
    "    add sp, #24\n"
    "    pop {r4, pc}\n");

uint64_t __aeabi_lmul(uint64_t a, uint64_t b)
{
    uint32_t a0 = (uint32_t)a, a1 = (uint32_t)(a >> 32), b0 = (uint32_t)b, b1 = (uint32_t)(b >> 32);
    uint32_t a0l = a0 & 0xFFFF, a0h = a0 >> 16, b0l = b0 & 0xFFFF, b0h = b0 >> 16;
    uint32_t low = a0l * b0l;
    uint32_t middle1 = a0h * b0l, middle2 = a0l * b0h;
    uint32_t high = a0h * b0h;
    uint32_t carry = 0;
    uint32_t sum = low + (middle1 << 16);
    carry += sum < low;
    uint32_t result_low = sum + (middle2 << 16);
    carry += result_low < sum;
    uint32_t result_high = high + (middle1 >> 16) + (middle2 >> 16) + carry + a0 * b1 + a1 * b0;
    return (uint64_t)result_high << 32 | result_low;
}

uint64_t __aeabi_llsl(uint64_t value, int shift)
{
    uint32_t low = (uint32_t)value, high = (uint32_t)(value >> 32);
    if (32 <= shift) return (uint64_t)(low << (shift - 32)) << 32;
    if (0 == shift) return value;
    return (uint64_t)(high << shift | low >> (32 - shift)) << 32 | (low << shift);
}

uint64_t __aeabi_llsr(uint64_t value, int shift)
{
    uint32_t low = (uint32_t)value, high = (uint32_t)(value >> 32);
    if (32 <= shift) return high >> (shift - 32);
    if (0 == shift) return value;
    return (uint64_t)(high >> shift) << 32 | (low >> shift | high << (32 - shift));
}

int64_t __aeabi_lasr(int64_t value, int shift)
{
    uint32_t low = (uint32_t)value;
    int32_t high = (int32_t)((uint64_t)value >> 32);
    if (32 <= shift) return (int64_t)(high >> (shift - 32));
    if (0 == shift) return value;
    return (int64_t)((uint64_t)(uint32_t)(high >> shift) << 32 | (low >> shift | (uint32_t)high << (32 - shift)));
}

int __clzsi2(uint32_t value)
{
    int count = 0;
    for (uint32_t bit = 0x80000000u; 0 != bit && 0 == (value & bit); bit >>= 1) ++count;
    return count;
}

int __ctzsi2(uint32_t value)
{
    int count = 0;
    for (uint32_t bit = 1; 0 != bit && 0 == (value & bit); bit <<= 1) ++count;
    return count;
}

int __popcountsi2(uint32_t value)
{
    int count = 0;
    for (; 0 != value; value &= value - 1) ++count;
    return count;
}
