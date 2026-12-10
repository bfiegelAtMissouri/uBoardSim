// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md RP2350-5: Cortex-M33 instruction timing on the RP2350, for fitting the simulator's cycle model. Each pattern
// is a loop that runs ITERATIONS times from SRAM with interrupts off. Unless stated otherwise the loop is the listed
// body followed by "subs r0, r0, #1; bne 1b". SysTick runs on the processor clock (CLKSOURCE 1, reload 0xFFFFFF); the
// loop is bracketed by two reads of SYST_CVR made inside the same asm block, so a total is 10,000 times the cycles per
// iteration plus the second read and the final not-taken BNE. Nothing is subtracted. Drag rp2350_timing.uf2 onto the
// RP2350 drive, open the board's serial port, and copy what it prints; it repeats every 3 seconds.
//
// Registers inside a loop: r0 is the counter, r1 points to a 2 KB buffer in SRAM, r12 holds the SYST_CVR address;
// r2 to r6 and s0 to s3 are scratch.

#include <stdio.h>
#include "pico/stdlib.h"
#include "hardware/clocks.h"
#include "hardware/sync.h"
#include "hardware/structs/systick.h"

#define ITERATIONS 10000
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
            : "r0", "r1", "r2", "r3", "r4", "r5", "r6", "r12", "lr", "s0", "s1", "s2", "s3", "cc", "memory");          \
        restore_interrupts(irq);                                                                                        \
        return (start - end) & 0x00FFFFFF;                                                                              \
    }

#define LOOP(body) "1:\n" body "subs r0, r0, #1\nbne 1b\n2:\n"
#define SKIP_TAIL(code) "b 4f\n" code "4:\n"

// Each entry: function name, printed description, setup (before the first SYST_CVR read), loop, code after the loop.
#define PATTERNS(X)                                                                                                     \
    X(t_base, "(empty body)", "", LOOP(""), "")                                                                         \
    X(t_nop1, "nop", "", LOOP("nop\n"), "")                                                                             \
    X(t_nop2, "nop; nop", "", LOOP("nop\nnop\n"), "")                                                                   \
    X(t_nop3, "nop; nop; nop", "", LOOP("nop\nnop\nnop\n"), "")                                                         \
    X(t_adds_indep, "adds r2,r2,#1; adds r3,r3,#1", "", LOOP("adds r2, r2, #1\nadds r3, r3, #1\n"), "")                 \
    X(t_adds_dep, "adds r2,r2,#1; adds r2,r2,#1", "", LOOP("adds r2, r2, #1\nadds r2, r2, #1\n"), "")                   \
    X(t_mov_adds, "mov r2,r3; adds r4,r4,#1", "", LOOP("mov r2, r3\nadds r4, r4, #1\n"), "")                            \
    X(t_mov_adds_dep, "mov r2,r3; adds r2,r2,#1", "", LOOP("mov r2, r3\nadds r2, r2, #1\n"), "")                        \
    X(t_adds_addw, "adds r2,r2,#1; add.w r3,r3,#1", "", LOOP("adds r2, r2, #1\nadd.w r3, r3, #1\n"), "")                \
    X(t_addw_addw, "add.w r2,r2,#1; add.w r3,r3,#1", "", LOOP("add.w r2, r2, #1\nadd.w r3, r3, #1\n"), "")              \
    X(t_beq_nop, "beq(not taken); nop", "", LOOP("beq 2f\nnop\n"), "")                                                  \
    X(t_nop_beq, "nop; beq(not taken)", "", LOOP("nop\nbeq 2f\n"), "")                                                  \
    X(t_nop_beq_nop, "nop; beq(not taken); nop", "", LOOP("nop\nbeq 2f\nnop\n"), "")                                    \
    X(t_subs_cmp_bne, "loop is: subs r0,r0,#1; cmp r0,#0; bne", "", "1:\nsubs r0, r0, #1\ncmp r0, #0\nbne 1b\n", "")   \
    X(t_subs_mov_bne, "loop is: subs r0,r0,#1; mov r2,r3; bne", "", "1:\nsubs r0, r0, #1\nmov r2, r3\nbne 1b\n", "")   \
    X(t_subs_beq_b, "loop is: subs r0,r0,#1; beq(not taken); b", "", "1:\nsubs r0, r0, #1\nbeq 2f\nb 1b\n2:\n", "")    \
    X(t_subs_beq_nop_b, "loop is: subs r0,r0,#1; beq(not taken); nop; b", "",                                           \
        "1:\nsubs r0, r0, #1\nbeq 2f\nnop\nb 1b\n2:\n", "")                                                             \
    X(t_b16, "b(16-bit, to next instruction)", "", LOOP("b 3f\n3:\n"), "")                                              \
    X(t_bw, "b.w(to next instruction)", "", LOOP("b.w 3f\n3:\n"), "")                                                   \
    X(t_ldr, "ldr r2,[r1]", "", LOOP("ldr r2, [r1]\n"), "")                                                             \
    X(t_ldr_use1, "ldr r2,[r1]; adds r2,r2,#1", "", LOOP("ldr r2, [r1]\nadds r2, r2, #1\n"), "")                        \
    X(t_ldr_nop, "ldr r2,[r1]; nop", "", LOOP("ldr r2, [r1]\nnop\n"), "")                                               \
    X(t_ldr_use2, "ldr r2,[r1]; nop; adds r2,r2,#1", "", LOOP("ldr r2, [r1]\nnop\nadds r2, r2, #1\n"), "")              \
    X(t_ldr_nop2, "ldr r2,[r1]; nop; nop", "", LOOP("ldr r2, [r1]\nnop\nnop\n"), "")                                    \
    X(t_ldr_use3, "ldr r2,[r1]; nop; nop; adds r2,r2,#1", "", LOOP("ldr r2, [r1]\nnop\nnop\nadds r2, r2, #1\n"), "")    \
    X(t_ldr_indep, "ldr r2,[r1]; adds r3,r3,#1", "", LOOP("ldr r2, [r1]\nadds r3, r3, #1\n"), "")                       \
    X(t_ldr_chase, "ldr r2,[r2]; ldr r2,[r2] (r2 = &buffer[0] = buffer[0])", "str r1, [r1]\nmov r2, r1\n",              \
        LOOP("ldr r2, [r2]\nldr r2, [r2]\n"), "")                                                                       \
    X(t_ldrw, "ldr.w r2,[r1,#1024]", "", LOOP("ldr.w r2, [r1, #1024]\n"), "")                                           \
    X(t_ldrb, "ldrb r2,[r1,#1]", "", LOOP("ldrb r2, [r1, #1]\n"), "")                                                   \
    X(t_ldrh, "ldrh r2,[r1,#2]", "", LOOP("ldrh r2, [r1, #2]\n"), "")                                                   \
    X(t_ldr_sp, "ldr r2,[sp]", "", LOOP("ldr r2, [sp]\n"), "")                                                          \
    X(t_ldr_literal, "ldr r2,=0x12345678 (literal pool)", "", LOOP("ldr r2, =0x12345678\n"), SKIP_TAIL(".ltorg\n"))    \
    X(t_ldr3, "ldr r2,[r1]; ldr r3,[r1,#4]; ldr r4,[r1,#8]", "", LOOP("ldr r2, [r1]\nldr r3, [r1, #4]\nldr r4, [r1, #8]\n"), "") \
    X(t_ldr_str_use, "ldr r2,[r1]; str r2,[r1,#4]", "", LOOP("ldr r2, [r1]\nstr r2, [r1, #4]\n"), "")                   \
    X(t_str_ldr, "str r2,[r1]; ldr r3,[r1]", "", LOOP("str r2, [r1]\nldr r3, [r1]\n"), "")                              \
    X(t_str, "str r2,[r1]", "", LOOP("str r2, [r1]\n"), "")                                                             \
    X(t_str4, "str r2,[r1,#4]", "", LOOP("str r2, [r1, #4]\n"), "")                                                     \
    X(t_str8, "str r2,[r1,#8]", "", LOOP("str r2, [r1, #8]\n"), "")                                                     \
    X(t_str12, "str r2,[r1,#12]", "", LOOP("str r2, [r1, #12]\n"), "")                                                  \
    X(t_str2, "str r2,[r1]; str r3,[r1,#4]", "", LOOP("str r2, [r1]\nstr r3, [r1, #4]\n"), "")                          \
    X(t_ldrd, "ldrd r2,r3,[r1]", "", LOOP("ldrd r2, r3, [r1]\n"), "")                                                   \
    X(t_strd, "strd r2,r3,[r1]", "", LOOP("strd r2, r3, [r1]\n"), "")                                                   \
    X(t_ldm1, "ldm.w r1,{r2}", "", LOOP(".inst.w 0xE8910004\n"), "")                                                    \
    X(t_ldm2, "ldm.w r1,{r2,r3}", "", LOOP("ldmia.w r1, {r2, r3}\n"), "")                                               \
    X(t_ldm4, "ldm.w r1,{r2-r5}", "", LOOP("ldmia.w r1, {r2, r3, r4, r5}\n"), "")                                       \
    X(t_stm1, "stm.w r1,{r2}", "", LOOP(".inst.w 0xE8810004\n"), "")                                                    \
    X(t_stm2, "stm.w r1,{r2,r3}", "", LOOP("stmia.w r1, {r2, r3}\n"), "")                                               \
    X(t_stm4, "stm.w r1,{r2-r5}", "", LOOP("stmia.w r1, {r2, r3, r4, r5}\n"), "")                                       \
    X(t_push_pop1, "push {r4}; pop {r4}", "", LOOP("push {r4}\npop {r4}\n"), "")                                        \
    X(t_push_pop4, "push {r4-r7}; pop {r4-r7}", "", LOOP("push {r4-r7}\npop {r4-r7}\n"), "")                            \
    X(t_bl_bx, "bl f; f: bx lr", "", LOOP("bl 5f\n"), SKIP_TAIL("5:\nbx lr\n"))                                         \
    X(t_bl_push_pop_pc, "bl f; f: push {lr}; pop {pc}", "", LOOP("bl 5f\n"), SKIP_TAIL("5:\npush {lr}\npop {pc}\n"))    \
    X(t_blx_reg, "blx r4; f: bx lr", "adr.w r4, 5f\norr r4, r4, #1\n", LOOP("blx r4\n"), SKIP_TAIL("5:\nbx lr\n"))      \
    X(t_bx_next, "bx r4 (to next instruction)", "adr.w r4, 3f\norr r4, r4, #1\n", LOOP("bx r4\n3:\n"), "")              \
    X(t_mov_pc_next, "mov pc,r4 (to next instruction)", "adr.w r4, 3f\n", LOOP("mov pc, r4\n3:\n"), "")                 \
    X(t_ldr_pc_next, "ldr pc,[r1,#4] (to next instruction)", "adr.w r4, 3f\norr r4, r4, #1\nstr r4, [r1, #4]\n",        \
        LOOP("ldr pc, [r1, #4]\n3:\n"), "")                                                                             \
    X(t_cbz_taken, "cbz r2 (r2 = 0, taken, skips nop); nop", "movs r2, #0\n", LOOP("cbz r2, 3f\nnop\n3:\n"), "")        \
    X(t_cbz_not, "cbz r2 (r2 = 1, not taken); nop", "movs r2, #1\n", LOOP("cbz r2, 3f\nnop\n3:\n"), "")                 \
    X(t_cmp_mov_mov, "cmp r2,#0; mov r3,r4; mov r3,r5", "movs r2, #0\n", LOOP("cmp r2, #0\nmov r3, r4\nmov r3, r5\n"), "") \
    X(t_cmp_ite, "cmp r2,#0; ite eq; moveq r3,r4; movne r3,r5", "movs r2, #0\n",                                         \
        LOOP("cmp r2, #0\nite eq\nmoveq r3, r4\nmovne r3, r5\n"), "")                                                   \
    X(t_muls, "muls r2,r3,r2", "movs r3, #3\n", LOOP("muls r2, r3, r2\n"), "")                                          \
    X(t_muls_use, "muls r2,r3,r2; adds r2,r2,#1", "movs r3, #3\n", LOOP("muls r2, r3, r2\nadds r2, r2, #1\n"), "")      \
    X(t_mulw, "mul r2,r3,r4 (32-bit)", "", LOOP("mul r2, r3, r4\n"), "")                                                \
    X(t_mla, "mla r2,r3,r4,r2", "", LOOP("mla r2, r3, r4, r2\n"), "")                                                   \
    X(t_umull, "umull r2,r3,r4,r5", "", LOOP("umull r2, r3, r4, r5\n"), "")                                             \
    X(t_udiv_100_7, "udiv r2,r3,r4 (100/7)", "movs r3, #100\nmovs r4, #7\n", LOOP("udiv r2, r3, r4\n"), "")             \
    X(t_udiv_100_7_use, "udiv r2,r3,r4 (100/7); adds r2,r2,#1", "movs r3, #100\nmovs r4, #7\n",                         \
        LOOP("udiv r2, r3, r4\nadds r2, r2, #1\n"), "")                                                                 \
    X(t_udiv_7_100, "udiv r2,r3,r4 (7/100)", "movs r3, #7\nmovs r4, #100\n", LOOP("udiv r2, r3, r4\n"), "")             \
    X(t_udiv_max_1, "udiv r2,r3,r4 (0xFFFFFFFF/1)", "mvn r3, #0\nmovs r4, #1\n", LOOP("udiv r2, r3, r4\n"), "")         \
    X(t_udiv_max_3, "udiv r2,r3,r4 (0xFFFFFFFF/3)", "mvn r3, #0\nmovs r4, #3\n", LOOP("udiv r2, r3, r4\n"), "")         \
    X(t_udiv_max_65536, "udiv r2,r3,r4 (0xFFFFFFFF/0x10000)", "mvn r3, #0\nmov r4, #0x10000\n",                         \
        LOOP("udiv r2, r3, r4\n"), "")                                                                                  \
    X(t_sdiv_m100_7, "sdiv r2,r3,r4 (-100/7)", "mvn r3, #99\nmovs r4, #7\n", LOOP("sdiv r2, r3, r4\n"), "")             \
    X(t_apb_read, "ldr r2,[r4] (r4 = TIMER0 TIMERAWL 0x400B0028)", "movw r4, #0x0028\nmovt r4, #0x400B\n",              \
        LOOP("ldr r2, [r4]\n"), "")                                                                                     \
    X(t_apb_write, "str r2,[r4] (r4 = WATCHDOG SCRATCH0 0x400D800C, its own value)",                                    \
        "movw r4, #0x800C\nmovt r4, #0x400D\nldr r2, [r4]\n", LOOP("str r2, [r4]\n"), "")                               \
    X(t_sio_read, "ldr r2,[r4] (r4 = SIO GPIO_IN 0xD0000004)", "movw r4, #0x0004\nmovt r4, #0xD000\n",                  \
        LOOP("ldr r2, [r4]\n"), "")                                                                                     \
    X(t_sio_write, "str r2,[r4] (r4 = SIO GPIO_OUT_SET 0xD0000018, r2 = 0)",                                            \
        "movw r4, #0x0018\nmovt r4, #0xD000\nmovs r2, #0\n", LOOP("str r2, [r4]\n"), "")                                \
    X(t_scratch_x_read, "ldr r2,[r4] (r4 = SRAM8 0x20080100)", "movw r4, #0x0100\nmovt r4, #0x2008\n",                  \
        LOOP("ldr r2, [r4]\n"), "")                                                                                     \
    X(t_scratch_x_write, "str r2,[r4] (r4 = SRAM8 0x20080100)", "movw r4, #0x0100\nmovt r4, #0x2008\n",                 \
        LOOP("str r2, [r4]\n"), "")                                                                                     \
    X(t_vmov_r_s, "vmov r2,s1", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n", LOOP("vmov r2, s1\n"), "")                   \
    X(t_vadd, "vadd.f32 s0,s1,s2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n", LOOP("vadd.f32 s0, s1, s2\n"), "")        \
    X(t_vadd_indep, "vadd.f32 s0,s1,s2; vadd.f32 s3,s1,s2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n",                  \
        LOOP("vadd.f32 s0, s1, s2\nvadd.f32 s3, s1, s2\n"), "")                                                         \
    X(t_vadd_dep, "vadd.f32 s0,s1,s2; vadd.f32 s3,s0,s2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n",                    \
        LOOP("vadd.f32 s0, s1, s2\nvadd.f32 s3, s0, s2\n"), "")                                                         \
    X(t_vmul, "vmul.f32 s0,s1,s2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n", LOOP("vmul.f32 s0, s1, s2\n"), "")        \
    X(t_vldr, "vldr s0,[r1]", "", LOOP("vldr s0, [r1]\n"), "")                                                          \
    X(t_vldr_use, "vldr s0,[r1]; vadd.f32 s3,s0,s2", "vmov.f32 s2, #2.25\n",                                            \
        LOOP("vldr s0, [r1]\nvadd.f32 s3, s0, s2\n"), "")                                                               \
    X(t_vdiv, "vdiv.f32 s0,s1,s2", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n", LOOP("vdiv.f32 s0, s1, s2\n"), "")        \
    X(t_vdiv_use, "vdiv.f32 s0,s1,s2; vmov r2,s0", "vmov.f32 s1, #1.5\nvmov.f32 s2, #2.25\n",                           \
        LOOP("vdiv.f32 s0, s1, s2\nvmov r2, s0\n"), "")                                                                 \
    X(t_vsqrt, "vsqrt.f32 s0,s1", "vmov.f32 s1, #2.25\n", LOOP("vsqrt.f32 s0, s1\n"), "")                               \
    X(t_vsqrt_use, "vsqrt.f32 s0,s1; vmov r2,s0", "vmov.f32 s1, #2.25\n", LOOP("vsqrt.f32 s0, s1\nvmov r2, s0\n"), "")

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

int main(void)
{
    stdio_init_all();
    sleep_ms(500);
    for (unsigned i = 0; PATTERN_COUNT > i; ++i)
    {
        cycles[i] = patterns[i].measure();
    }
    for (;;)
    {
        printf("RP2350 timing, clk_sys %lu Hz, %d iterations from SRAM, SysTick cycles per loop total\n",
            (unsigned long)clock_get_hz(clk_sys), ITERATIONS);
        for (unsigned i = 0; PATTERN_COUNT > i; ++i)
        {
            printf("%2u %8lu  %s\n", i, (unsigned long)cycles[i], patterns[i].description);
            sleep_ms(10);
        }
        printf("done\n\n");
        sleep_ms(3000);
    }
}
