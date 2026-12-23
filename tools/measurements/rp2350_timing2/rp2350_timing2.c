// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-5 and RP2350-16: Cortex-M33 instruction timing on the RP2350 beyond tools/measurements/rp2350_timing:
// accesses to the peripherals, dual issue, the instructions the first program left out, and division by many operands.
// Each pattern is a loop that runs ITERATIONS times from SRAM with interrupts off: the listed body followed by
// "subs r0, r0, #1; bne 1b". SysTick runs on the processor clock; the loop is bracketed by two reads of SYST_CVR made
// inside the same asm block, so a total is 1,000 times the cycles per iteration plus the second read and the final
// not-taken BNE. Nothing is subtracted. Nothing is wired. Built with pico-sdk (cmake -DPICO_BOARD=pico2_w); load
// rp2350_timing2.uf2, open the board's USB serial port, and copy what it prints; it repeats every 3 seconds.
//
// Registers inside a loop: r0 is the counter, r1 points to a 2 KB buffer in SRAM, r12 holds the SYST_CVR address, r4
// holds the address a peripheral pattern names; the others are scratch.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/adc.h"
#include "hardware/clocks.h"
#include "hardware/resets.h"
#include "hardware/sync.h"
#include "hardware/watchdog.h"
#include "hardware/structs/systick.h"

#define ITERATIONS 1000
#define STRINGIFY_VALUE(x) #x
#define STRINGIFY(x) STRINGIFY_VALUE(x)

static uint32_t buffer[512] __attribute__((aligned(8)));

static void systick_start(void)
{
    systick_hw->csr = 0;
    systick_hw->rvr = 0x00FFFFFF;
    systick_hw->cvr = 0;
    systick_hw->csr = 5;
}

// The loop starts 4 bytes after an 8-byte boundary in every pattern (the first SYST_CVR read is a 4-byte LDR.W).
#define TIMED_LOOP(name, setup, loop, tail)                                                                             \
    static uint32_t __no_inline_not_in_flash_func(name)(void)                                                          \
    {                                                                                                                   \
        uint32_t start, end;                                                                                            \
        uint32_t irq = save_and_disable_interrupts();                                                                   \
        systick_start();                                                                                                \
        __asm volatile("mov r1, %[address]\n"                                                                           \
                       "movw r12, #0xE018\n"                                                                            \
                       "movt r12, #0xE000\n"                                                                            \
                       "movw r0, #" STRINGIFY(ITERATIONS) "\n"                                                          \
                       setup                                                                                            \
                       ".p2align 3\n"                                                                                   \
                       "ldr.w %[start], [r12]\n"                                                                        \
                       loop                                                                                             \
                       "ldr.w %[end], [r12]\n"                                                                          \
                       tail                                                                                             \
            : [start] "=&r"(start), [end] "=&r"(end)                                                                    \
            : [address] "r"(buffer)                                                                                     \
            : "r0", "r1", "r2", "r3", "r4", "r5", "r6", "r12", "lr", "r7", "s0", "s1", "s2", "s3", "s4", "s5", "s6", "s7", "cc", "memory");          \
        __asm volatile("clrex\ncpsid i");                                                                              \
        restore_interrupts(irq);                                                                                        \
        return (start - end) & 0x00FFFFFF;                                                                              \
    }

#define LOOP(body) "1:\n" body "subs r0, r0, #1\nbne 1b\n2:\n"
#define SKIP_TAIL(code) "b 4f\n" code "4:\n"

// Each entry: function name, printed description, setup (before the first SYST_CVR read), loop, code after the loop.
#define PATTERNS(X) \
    X(t0, "(empty body)", "", LOOP(""), "") \
    X(t1, "ldr r2,[SCRATCH0]", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t2, "ldr r2,[SCRATCH0]; adds", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nadds r3, r3, #1\n"), "") \
    X(t3, "ldr r2,[SCRATCH0]; adds; adds", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t4, "ldr r2,[SCRATCH0]; adds; adds; adds", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t5, "ldr r2,[SCRATCH0]; adds; adds; adds; adds", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t6, "str r2,[SCRATCH0]", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\n"), "") \
    X(t7, "str r2,[SCRATCH0]; adds", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\nadds r3, r3, #1\n"), "") \
    X(t8, "str r2,[SCRATCH0]; adds; adds", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t9, "str r2,[SCRATCH0]; adds; adds; adds", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t10, "str r2,[SCRATCH0]; adds; adds; adds; adds", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t11, "ldr; ldr SCRATCH0", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nldr r3, [r4]\n"), "") \
    X(t12, "ldr; ldr; ldr SCRATCH0", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nldr r3, [r4]\nldr r5, [r4]\n"), "") \
    X(t13, "str; str SCRATCH0", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\nstr r2, [r4]\n"), "") \
    X(t14, "ldr SCRATCH0; nop", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nnop\n"), "") \
    X(t15, "ldr SCRATCH0; adds r2 (used)", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nadds r2, r2, #1\n"), "") \
    X(t16, "adds; ldr SCRATCH0", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("adds r3, r3, #1\nldr r2, [r4]\n"), "") \
    X(t17, "ldr SCRATCH0; b to next; adds", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nb 3f\n3:\nadds r3, r3, #1\n"), "") \
    X(t18, "ldr SCRATCH0; ldr SRAM", "movw r4, #0x800C\nmovt r4, #0x400D\n", LOOP("ldr r2, [r4]\nldr r3, [r1]\n"), "") \
    X(t19, "str SCRATCH0; ldr SRAM", "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\nldr r3, [r1]\n"), "") \
    X(t20, "ldr ADC CS", "movw r4, #0x0000\nmovt r4, #0x400a\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t21, "ldr HSTX CSR", "movw r4, #0x0000\nmovt r4, #0x400c\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t22, "ldr DMA CH11 READ_ADDR", "movw r4, #0x02c0\nmovt r4, #0x5000\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t23, "str DMA CH11 READ_ADDR", "movw r4, #0x02c0\nmovt r4, #0x5000\nmovs r2, #0\n", LOOP("str r2, [r4]\n"), "") \
    X(t24, "ldr PIO0 FSTAT", "movw r4, #0x0004\nmovt r4, #0x5020\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t25, "ldr USB RAM", "movw r4, #0x0f00\nmovt r4, #0x5010\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t26, "str USB RAM", "movw r4, #0x0f00\nmovt r4, #0x5010\nmovs r2, #0\n", LOOP("str r2, [r4]\n"), "") \
    X(t27, "ldr SRAM4 word", "movw r4, #0x0100\nmovt r4, #0x2004\n", LOOP("ldr r2, [r4]\n"), "") \
    X(t28, "adds r3,r3,#1", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("adds r3, r3, #1\n"), "") \
    X(t29, "adds r3,r3,#1; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("adds r3, r3, #1\nnop\n"), "") \
    X(t30, "lsls r3,r3,#1", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("lsls r3, r3, #1\n"), "") \
    X(t31, "lsls r3,r3,#1; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("lsls r3, r3, #1\nnop\n"), "") \
    X(t32, "uxtb r3,r2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("uxtb r3, r2\n"), "") \
    X(t33, "uxtb r3,r2; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("uxtb r3, r2\nnop\n"), "") \
    X(t34, "rev r3,r2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("rev r3, r2\n"), "") \
    X(t35, "rev r3,r2; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("rev r3, r2\nnop\n"), "") \
    X(t36, "mov r3,r2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("mov r3, r2\n"), "") \
    X(t37, "mov r3,r2; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("mov r3, r2\nnop\n"), "") \
    X(t38, "movs r3,#1", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("movs r3, #1\n"), "") \
    X(t39, "movs r3,#1; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("movs r3, #1\nnop\n"), "") \
    X(t40, "add r3,r2 (high-register form)", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("add r3, r8\n"), "") \
    X(t41, "add r3,r2 (high-register form); nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("add r3, r8\nnop\n"), "") \
    X(t42, "cmp r2,#0", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("cmp r2, #0\n"), "") \
    X(t43, "cmp r2,#0; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("cmp r2, #0\nnop\n"), "") \
    X(t44, "tst r2,r2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("tst r2, r2\n"), "") \
    X(t45, "tst r2,r2; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("tst r2, r2\nnop\n"), "") \
    X(t46, "muls r3,r2,r3", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("muls r3, r2, r3\n"), "") \
    X(t47, "muls r3,r2,r3; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("muls r3, r2, r3\nnop\n"), "") \
    X(t48, "str r2,[r1]", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("str r2, [r1]\n"), "") \
    X(t49, "str r2,[r1]; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("str r2, [r1]\nnop\n"), "") \
    X(t50, "ldrb r2,[r1]", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("ldrb r2, [r1]\n"), "") \
    X(t51, "ldrb r2,[r1]; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("ldrb r2, [r1]\nnop\n"), "") \
    X(t52, "add.w r3,r3,#1", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("add.w r3, r3, #1\n"), "") \
    X(t53, "add.w r3,r3,#1; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("add.w r3, r3, #1\nnop\n"), "") \
    X(t54, "movw r3,#1", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("movw r3, #0x1234\n"), "") \
    X(t55, "movw r3,#1; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("movw r3, #0x1234\nnop\n"), "") \
    X(t56, "mul r3,r2,r2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("mul r3, r2, r2\n"), "") \
    X(t57, "mul r3,r2,r2; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("mul r3, r2, r2\nnop\n"), "") \
    X(t58, "ldr.w r2,[r1]", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("ldr.w r2, [r1]\n"), "") \
    X(t59, "ldr.w r2,[r1]; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("ldr.w r2, [r1]\nnop\n"), "") \
    X(t60, "str.w r2,[r1]", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("str.w r2, [r1]\n"), "") \
    X(t61, "str.w r2,[r1]; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("str.w r2, [r1]\nnop\n"), "") \
    X(t62, "vadd.f32 s0,s1,s2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("vadd.f32 s0, s1, s2\n"), "") \
    X(t63, "vadd.f32 s0,s1,s2; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("vadd.f32 s0, s1, s2\nnop\n"), "") \
    X(t64, "vldr s0,[r1]", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("vldr s0, [r1]\n"), "") \
    X(t65, "vldr s0,[r1]; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("vldr s0, [r1]\nnop\n"), "") \
    X(t66, "nop.w", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("nop.w\n"), "") \
    X(t67, "nop.w; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("nop.w\nnop\n"), "") \
    X(t68, "sev", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("sev\n"), "") \
    X(t69, "sev; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("sev\nnop\n"), "") \
    X(t70, "yield", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("yield\n"), "") \
    X(t71, "yield; nop", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nmovs r2, #0\n", LOOP("yield\nnop\n"), "") \
    X(t72, "nop; nop.w", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\nnop.w\n3:\n"), "") \
    X(t73, "nop; adds r3,r3,#1", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\nadds r3, r3, #1\n3:\n"), "") \
    X(t74, "nop; ldr r2,[r1]", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\nldr r2, [r1]\n3:\n"), "") \
    X(t75, "nop; cbz r2 (not taken)", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\ncbz r2, 3f\n3:\n"), "") \
    X(t76, "nop; cbz r5 (taken, to next)", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\ncbz r5, 3f\n3:\n"), "") \
    X(t77, "nop; cbnz r5 (not taken)", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\ncbnz r5, 3f\n3:\n"), "") \
    X(t78, "nop; beq.w (not taken)", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\nbeq.w 2f\n3:\n"), "") \
    X(t79, "nop; beq (not taken)", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\nbeq 2f\n3:\n"), "") \
    X(t80, "nop; yield", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\nyield\n3:\n"), "") \
    X(t81, "nop; dmb", "movs r2, #1\nmovs r5, #0\n", LOOP("nop\ndmb\n3:\n"), "") \
    X(t82, "nop; nop; nop; nop", "", LOOP("nop\nnop\nnop\nnop\n"), "") \
    X(t83, "adds; beq (not taken); nop; nop", "", LOOP("adds r3, r3, #1\nbeq 2f\nnop\nnop\n"), "") \
    X(t84, "beq.w (not taken)", "", LOOP("beq.w 2f\n"), "") \
    X(t85, "cmp r2,#1; beq.w (taken, to next)", "movs r2, #1\n", LOOP("cmp r2, #1\nbeq.w 3f\n3:\n"), "") \
    X(t86, "cmp r2,#1; beq (taken, to next)", "movs r2, #1\n", LOOP("cmp r2, #1\nbeq 3f\n3:\n"), "") \
    X(t87, "cbnz r2 (taken, to next)", "movs r2, #1\n", LOOP("cbnz r2, 3f\n3:\n"), "") \
    X(t88, "cmp r2,#0; it eq; muleq r3,r2,r3 (16-bit)", "movs r2, #0\nmovs r3, #3\n", LOOP("cmp r2, #0\nit eq\nmuleq r3, r2, r3\n"), "") \
    X(t89, "cmp r2,#0; it eq; mul not done", "movs r2, #1\nmovs r3, #3\n", LOOP("cmp r2, #0\nit eq\nmuleq r3, r2, r3\n"), "") \
    X(t90, "ldrex r2,[r1]; clrex", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrex r2, [r1]\nclrex\n"), "") \
    X(t91, "clrex", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("clrex\n"), "") \
    X(t92, "ldrex r2,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrex r2, [r1]\n"), "") \
    X(t93, "ldrex; strex r3,r2,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrex r2, [r1]\nstrex r3, r2, [r1]\n"), "") \
    X(t94, "strex r3,r2,[r1] (fails)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("strex r3, r2, [r1]\n"), "") \
    X(t95, "lda r2,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("lda r2, [r1]\n"), "") \
    X(t96, "stl r2,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("stl r2, [r1]\n"), "") \
    X(t97, "ldaex; stlex", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldaex r2, [r1]\nstlex r3, r2, [r1]\n"), "") \
    X(t98, "dmb", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("dmb\n"), "") \
    X(t99, "dsb", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("dsb\n"), "") \
    X(t100, "isb", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("isb\n"), "") \
    X(t101, "mrs r2,apsr", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mrs r2, apsr\n"), "") \
    X(t102, "mrs r2,primask", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mrs r2, primask\n"), "") \
    X(t103, "mrs r2,basepri", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mrs r2, basepri\n"), "") \
    X(t104, "mrs r2,msp", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mrs r2, msp\n"), "") \
    X(t105, "msr apsr_nzcvq,r2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("msr apsr_nzcvq, r2\n"), "") \
    X(t106, "msr basepri,r2 (0)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("msr basepri, r2\n"), "") \
    X(t107, "msr primask,r5 (1)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("msr primask, r5\n"), "") \
    X(t108, "mrs r2,control", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mrs r2, control\n"), "") \
    X(t109, "cpsid i", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("cpsid i\n"), "") \
    X(t110, "smull r2,r3,r4,r5", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("smull r2, r3, r4, r5\n"), "") \
    X(t111, "umlal r2,r3,r4,r5", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("umlal r2, r3, r4, r5\n"), "") \
    X(t112, "umaal r2,r3,r4,r5", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("umaal r2, r3, r4, r5\n"), "") \
    X(t113, "smlad r2,r3,r4,r5", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("smlad r2, r3, r4, r5\n"), "") \
    X(t114, "clz r2,r3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("clz r2, r3\n"), "") \
    X(t115, "bfi r2,r3,#4,#8", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("bfi r2, r3, #4, #8\n"), "") \
    X(t116, "ubfx r2,r3,#4,#8", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ubfx r2, r3, #4, #8\n"), "") \
    X(t117, "ssat r2,#8,r3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ssat r2, #8, r3\n"), "") \
    X(t118, "uadd8 r2,r3,r4", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("uadd8 r2, r3, r4\n"), "") \
    X(t119, "add.w r2,r3,r4,lsl #3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("add.w r2, r3, r4, lsl #3\n"), "") \
    X(t120, "lsl.w r2,r3,r5", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("lsl.w r2, r3, r5\n"), "") \
    X(t121, "movw; movt", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("movw r2, #1\nmovt r2, #2\n"), "") \
    X(t122, "ldr.w r2,[r1,r5,lsl #2]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr.w r2, [r1, r5, lsl #2]\n"), "") \
    X(t123, "ldr r2,[r1],#0 (post-indexed)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr r2, [r1], #0\n"), "") \
    X(t124, "ldrsb.w r2,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrsb.w r2, [r1]\n"), "") \
    X(t125, "ldr.w at [r1,#1] (unaligned word)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr.w r2, [r1, #1]\n"), "") \
    X(t126, "ldrh.w at [r1,#1] (unaligned, in a word)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrh.w r2, [r1, #1]\n"), "") \
    X(t127, "ldrh.w at [r1,#3] (unaligned, across words)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrh.w r2, [r1, #3]\n"), "") \
    X(t128, "str.w at [r1,#1] (unaligned word)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("str.w r2, [r1, #1]\n"), "") \
    X(t129, "vldm r1,{s0-s1}", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vldmia r1, {s0-s1}\n"), "") \
    X(t130, "vldm r1,{s0-s3}", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vldmia r1, {s0-s3}\n"), "") \
    X(t131, "vstm r1,{s0-s1}", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vstmia r1, {s0-s1}\n"), "") \
    X(t132, "vstm r1,{s0-s3}", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vstmia r1, {s0-s3}\n"), "") \
    X(t133, "vldr d0,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vldr d0, [r1]\n"), "") \
    X(t134, "vstr s0,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vstr s0, [r1]\n"), "") \
    X(t135, "vmov r2,r3,s0,s1", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmov r2, r3, s0, s1\n"), "") \
    X(t136, "vmov s0,s1,r2,r3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmov s0, s1, r2, r3\n"), "") \
    X(t137, "vmov r2,r3,d0", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmov r2, r3, d0\n"), "") \
    X(t138, "vmov s0,r2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmov s0, r2\n"), "") \
    X(t139, "vmov.f32 s0,s1", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmov.f32 s0, s1\n"), "") \
    X(t140, "vfma.f32 s0,s1,s2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vfma.f32 s0, s1, s2\n"), "") \
    X(t141, "vmla.f32 s0,s1,s2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmla.f32 s0, s1, s2\n"), "") \
    X(t142, "vfma s0; vfma s0 (dependent)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vfma.f32 s0, s1, s2\nvfma.f32 s0, s1, s2\n"), "") \
    X(t143, "vmul s0; vadd s3,s0,s2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmul.f32 s0, s1, s2\nvadd.f32 s3, s0, s2\n"), "") \
    X(t144, "vcvt.s32.f32 s0,s1", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vcvt.s32.f32 s0, s1\n"), "") \
    X(t145, "vcvt.f32.u32 s0,s3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vcvt.f32.u32 s0, s3\n"), "") \
    X(t146, "vcmp.f32 s1,s2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vcmp.f32 s1, s2\n"), "") \
    X(t147, "vcmp; vmrs apsr_nzcv,fpscr", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vcmp.f32 s1, s2\nvmrs apsr_nzcv, fpscr\n"), "") \
    X(t148, "vmrs r2,fpscr", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmrs r2, fpscr\n"), "") \
    X(t149, "vmsr fpscr,r6", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vmsr fpscr, r6\n"), "") \
    X(t150, "vabs.f32 s0,s1", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vabs.f32 s0, s1\n"), "") \
    X(t151, "vadd; vmov r2,s0", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vadd.f32 s0, s1, s2\nvmov r2, s0\n"), "") \
    X(t152, "vdiv s0; vmov.f32 s0,s1 (same register)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vdiv.f32 s0, s1, s2\nvmov.f32 s0, s1\n"), "") \
    X(t153, "vdiv s0; vadd s3,s1,s2 (independent)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vdiv.f32 s0, s1, s2\nvadd.f32 s3, s1, s2\n"), "") \
    X(t154, "vdiv s0; vdiv s3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vdiv.f32 s0, s1, s2\nvdiv.f32 s3, s1, s2\n"), "") \
    X(t155, "vdiv s0; vmrs r2,fpscr", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vdiv.f32 s0, s1, s2\nvmrs r2, fpscr\n"), "") \
    X(t156, "vdiv s0; vstr s0,[r1]", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vdiv.f32 s0, s1, s2\nvstr s0, [r1]\n"), "") \
    X(t157, "vdiv; 20 adds", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("vdiv.f32 s0, s1, s2\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\nadds r3, r3, #1\n"), "") \
    X(t158, "push {r4}; pop {r4}; adds r4", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("push {r4}\npop {r4}\nadds r4, r4, #1\n"), "") \
    X(t159, "ldrd r2,r3,[r1]; adds r3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrd r2, r3, [r1]\nadds r3, r3, #1\n"), "") \
    X(t160, "ldrd r2,r3,[r1]; adds r2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldrd r2, r3, [r1]\nadds r2, r2, #1\n"), "") \
    X(t161, "ldm r1,{r2-r5}; adds r5", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldmia.w r1, {r2-r5}\nadds r5, r5, #1\n"), "") \
    X(t162, "ldm r1,{r2-r5}; adds r2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldmia.w r1, {r2-r5}\nadds r2, r2, #1\n"), "") \
    X(t163, "ldr; ldr; adds r3 (the later)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr r2, [r1]\nldr r3, [r1, #4]\nadds r3, r3, #1\n"), "") \
    X(t164, "ldr; ldr; adds r2 (the earlier)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr r2, [r1]\nldr r3, [r1, #4]\nadds r2, r2, #1\n"), "") \
    X(t165, "ldr r2; adds r2; nop", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr r2, [r1]\nadds r2, r2, #1\nnop\n"), "") \
    X(t166, "muls r2; muls r2 (dependent)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("muls r2, r3, r2\nmuls r2, r3, r2\n"), "") \
    X(t167, "mul r2; adds r2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mul r2, r3, r4\nadds r2, r2, #1\n"), "") \
    X(t168, "umull r2,r3; adds r3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("umull r2, r3, r4, r5\nadds r3, r3, #1\n"), "") \
    X(t169, "mla r2; mla r2 (accumulating)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("mla r2, r3, r4, r2\nmla r2, r3, r4, r2\n"), "") \
    X(t170, "add.w r2,r3,r4,lsl #3; adds r2", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("add.w r2, r3, r4, lsl #3\nadds r2, r2, #1\n"), "") \
    X(t171, "ldr r2,[r1]; add.w r2,r3,r2,lsl #3", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr r2, [r1]\nadd.w r2, r3, r2, lsl #3\n"), "") \
    X(t172, "ldr r2,[r1]; str r3,[r2] ([r1] = r1)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("ldr r2, [r1]\nstr r3, [r2]\n"), "") \
    X(t173, "adds r2; ldr r3,[r2] (address just computed)", "str r1, [r1]\nstr r1, [r1, #4]\nmovs r2, #0\nmovs r3, #1\nmovs r5, #1\nmovs r6, #0\nvmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\nvmov s3, r3\nvmov.f32 s0, #1.0\n", LOOP("add.w r2, r1, #4\nldr r3, [r2]\n"), "") \
    X(t174, "tbb [pc,r2] (r2 = 0, to next)", "movs r2, #0\n", LOOP("tbb [pc, r2]\n.byte (3f - . ) / 2, 0\n3:\n"), "") \
    X(t175, "tbh [pc,r2,lsl #1] (r2 = 0, to next)", "movs r2, #0\n", LOOP("tbh [pc, r2, lsl #1]\n.short (3f - .) / 2\n3:\n"), "") \
    X(t176, "bl f; f: push {r4, lr}; pop {r4, pc}", "", LOOP("bl 5f\n"), SKIP_TAIL("5:\npush {r4, lr}\npop {r4, pc}\n"))

#define DEFINE_PATTERN(name, description, setup, loop, tail) TIMED_LOOP(name, setup, loop, tail)
PATTERNS(DEFINE_PATTERN)

typedef struct
{
    const char *description;
    uint32_t (*measure)(void);
} pattern_t;

#define TABLE_ENTRY(name, description, setup, loop, tail) {description, name},
static const pattern_t patterns[] = {PATTERNS(TABLE_ENTRY)};
#define PATTERN_COUNT (sizeof patterns / sizeof patterns[0])

static uint32_t cycles[PATTERN_COUNT];


// Division: the cycles of 16 divisions of `dividend` by `divisor`, one after another.
#define DIVIDE(name, instruction)                                                                                       \
    static uint32_t __no_inline_not_in_flash_func(name)(uint32_t dividend, uint32_t divisor)                           \
    {                                                                                                                   \
        uint32_t start, end;                                                                                            \
        __asm volatile(".p2align 3\nldr.w %[start], [%[cvr]]\n.rept 16\n" instruction " r3, %[n], %[d]\n.endr\n"      \
                       "ldr.w %[end], [%[cvr]]\n"                                                                       \
            : [start] "=&r"(start), [end] "=&r"(end)                                                                    \
            : [cvr] "r"(0xE000E018), [n] "r"(dividend), [d] "r"(divisor) : "r3", "memory");                             \
        return (start - end) & 0x00FFFFFF;                                                                              \
    }
DIVIDE(divide_unsigned, "udiv")
DIVIDE(divide_signed, "sdiv")

static const uint32_t operands[] = {0, 1, 2, 3, 5, 7, 8, 0x0F, 0x10, 0x55, 0xFF, 0x100, 0x1234, 0xFFFF, 0x10000, 0x123456,
    0xFFFFFF, 0x12345678, 0x7FFFFFFF, 0x80000000, 0xFFFFFF9C, 0xFFFFFFFF};
#define OPERANDS (sizeof operands / sizeof operands[0])
static uint16_t division[2][OPERANDS][OPERANDS];

int main(void)
{
    stdio_init_all();
    adc_init();
    unreset_block_num_wait_blocking(RESET_HSTX);
    watchdog_enable(8000, true);
    sleep_ms(500);
    for (unsigned i = 0; PATTERN_COUNT > i; ++i) cycles[i] = patterns[i].measure();
    systick_start();
    for (unsigned n = 0; OPERANDS > n; ++n)
        for (unsigned d = 0; OPERANDS > d; ++d)
        {
            uint32_t irq = save_and_disable_interrupts();
            division[0][n][d] = (uint16_t)divide_unsigned(operands[n], operands[d]);
            division[1][n][d] = (uint16_t)divide_signed(operands[n], operands[d]);
            restore_interrupts(irq);
        }
    for (;;)
    {
        sleep_ms(2000);
        watchdog_update();
        printf("RP2350 timing 2, clk_sys %lu Hz, %d iterations from SRAM, SysTick cycles per loop total\n",
            (unsigned long)clock_get_hz(clk_sys), ITERATIONS);
        for (unsigned i = 0; PATTERN_COUNT > i; ++i)
        {
            printf("%3u %8lu  %s\n", i, (unsigned long)cycles[i], patterns[i].description);
            sleep_ms(5);
        }
        watchdog_update();
        for (int s = 0; 2 > s; ++s)
        {
            printf("%s, 16 in a row; columns are divisors:", 0 == s ? "UDIV" : "SDIV");
            for (unsigned d = 0; OPERANDS > d; ++d) printf(" %lx", (unsigned long)operands[d]);
            printf("\n");
            for (unsigned n = 0; OPERANDS > n; ++n)
            {
                printf("%8lx", (unsigned long)operands[n]);
                for (unsigned d = 0; OPERANDS > d; ++d) printf(" %u", division[s][n][d]);
                printf("\n");
                sleep_ms(5);
            }
        }
        printf("== end\n");
    }
}
