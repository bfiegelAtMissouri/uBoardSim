// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md G19 and V5 on an ATtiny2313A powered and programmed by an MPLAB PICkit 5 over ISP, factory fuses (internal
// 8 MHz RC, CKDIV8; the program clears the prescaler). G19: each case of gen_cases.py runs twice, between a known
// pattern in r0 to r31 and SREG (rN = N with SREG 0x00, then rN = 0x80 + N with SREG 0x40) and a capture of the
// registers, SREG, SP, and a 24-byte scratch buffer, as ../g19_attiny does on the ATtiny84A; Timer/Counter1, counting
// the CPU clock, times each run. Then V5, the two I/O addresses the datasheet lists as reserved (0x1F, and 0x27,
// which is DWDR on the ATtiny24/44/84), and three watchdog runs: a 16 ms watchdog with a 48 ms loop of NOP, of WDR,
// and of 0x95B8.
//
// The records, the EEPROM scheme, and the power windows are those of ../g19_attiny/g19_attiny.c, with these
// differences: the EEPROM holds 128 bytes and a record at most 6 pairs; only r25 (0x11) marks a skip, and r24 is 0 unless
// the opcode lands on the landing label (0x77); Timer/Counter1 gives 16 for a NOP; scratch byte
// i is what 64 + i; the V5 run (0xE0) records what 0 and 1, the reading of 0x1F at reset and after writing 0x5A, and 2
// and 3, the same for 0x27.
//   python3 gen_cases.py
//   avr-gcc -mmcu=attiny2313a -Os -Wl,--section-start=.g19land=0x7FC -o g19_attiny2313a.elf g19_attiny2313a.c
//     g19_cases.S
//   avr-objcopy -O ihex -R .eeprom g19_attiny2313a.elf g19_attiny2313a.hex
//   avrdude -c pickit5_isp -p t2313a -x vtarg=5.0 -B 10 -e -U flash:w:g19_attiny2313a.hex:i
//   python3 decode.py (reads the EEPROM until the program finishes, and prints the results)
// The program changes no fuses or lock bits, and SPM does nothing with SELFPRGEN unprogrammed.

#include <avr/io.h>
#include <avr/interrupt.h>
#include <avr/pgmspace.h>
#include <stdbool.h>

#include "g19_cases.h"

extern uint8_t g19_regs[35];
extern uint8_t g19_scratch[24];
extern uint8_t g19_savedSp;
extern uint8_t g19_timer[2];

#define RUN_RESERVED_IO 0xE0
#define RUN_WATCHDOG_NOP 0xE8
#define RUN_WATCHDOG_WDR 0xE9
#define RUN_WATCHDOG_95B8 0xEA
#define RUN_END 0xEB
#define RUN_CONTINUE 0xFD
#define NOT_RECORDED 0xFE
#define ERASED 0xFF
#define MAX_PAIRS 6
#define RECORD_ROOM (3 + 2 * (MAX_PAIRS + 1))
#define EEPROM_BYTES 128
#define NOP_TIME 16
// Timer/Counter0 at the CPU clock / 1024 counts every 128 us.
#define COUNTS_PER_8_MS 63
#define COUNTS_PER_48_MS 375
// The chip loses power about 110 ms after it starts; every write must finish by 95 ms.
#define LAST_WRITE_COUNTS 742
#define START_LIMIT_COUNTS (LAST_WRITE_COUNTS - 156)
// About 2 ms a write.
#define WRITE_COUNTS 16

uint8_t resetCause __attribute__((section(".noinit")));

// Saves MCUSR and stops the watchdog, which a watchdog reset leaves running at its shortest period.
void earlyInit(void) __attribute__((naked, used, section(".init3")));
void earlyInit(void)
{
    resetCause = MCUSR;
    MCUSR = 0;
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 0;
}

static uint8_t overflows;
static uint8_t pairs[2 * (MAX_PAIRS + 1)];
static uint8_t pairCount;

// Timer/Counter0 counts (128 us each) since the program started; called at least every 32 ms.
static uint16_t elapsed(void)
{
    if (TIFR & (1 << TOV0))
    {
        TIFR = 1 << TOV0;
        ++overflows;
    }
    return ((uint16_t)overflows << 8) | TCNT0;
}

static uint8_t readByte(uint8_t address)
{
    while (EECR & (1 << EEPE))
    {
        elapsed();
    }
    EEAR = address;
    EECR = 1 << EERE;
    return EEDR;
}

// Writes a byte with an erase only, a write only, or both, whichever the old value needs.
static void writeByte(uint8_t address, uint8_t value)
{
    uint8_t old = readByte(address);
    if (old == value)
    {
        return;
    }
    uint8_t mode = value == (old & value) ? (1 << EEPM1) : ERASED == value ? (1 << EEPM0) : 0;
    EECR = mode;
    EEDR = value;
    EECR = mode | (1 << EEMPE);
    EECR |= 1 << EEPE;
}

static void addPair(uint8_t what, uint8_t value)
{
    if (MAX_PAIRS > pairCount)
    {
        pairs[2 * pairCount] = what;
        pairs[2 * pairCount + 1] = value;
    }
    ++pairCount;
}

// The value a case loads into register reg: the pattern, 0 in r24 and r25, and with a pointer mode X, Y, and Z
// pointing into the scratch buffer (mode 2: Z holding the landing label's word address).
static uint8_t patternValue(uint8_t reg, uint8_t base, uint8_t mode)
{
    if (24 == reg || 25 == reg)
    {
        return 0;
    }
    if (0 != mode && 26 <= reg)
    {
        uint16_t pointer = 2 == mode && 30 <= reg ? (uint16_t)g19_landing
                                                  : (uint16_t)g19_scratch + 4 + 8 * ((reg - 26) >> 1);
        return reg & 1 ? pointer >> 8 : pointer & 0xFF;
    }
    return base + reg;
}

static void runCase(uint8_t caseIndex, uint8_t pattern)
{
    const uint8_t mode = (pgm_read_byte(&G19_MODES[caseIndex >> 2]) >> (2 * (caseIndex & 3))) & 3;
    const uint8_t base = 0 == pattern ? 0x00 : 0x80;
    const uint8_t sreg = 0 == pattern ? 0x00 : 0x40;
    for (uint8_t reg = 0; 32 > reg; ++reg)
    {
        g19_regs[reg] = patternValue(reg, base, mode);
    }
    g19_regs[32] = sreg;
    for (uint8_t index = 0; 24 > index; ++index)
    {
        g19_scratch[index] = 0xC0 + index;
    }

    // G19_CASE_WORDS (5) words a case, without the multiply routine.
    uint16_t offset = caseIndex;
    offset += offset << 2;
    void (*run)(void) = (void (*)(void))((uint16_t)g19_cases + offset);
    run();

    for (uint8_t reg = 0; 32 > reg; ++reg)
    {
        uint8_t expected = 25 == reg ? 0x11 : patternValue(reg, base, mode);
        if (expected != g19_regs[reg])
        {
            addPair(reg, g19_regs[reg]);
        }
    }
    if (sreg != g19_regs[32])
    {
        addPair(32, g19_regs[32]);
    }
    uint8_t spChange = g19_regs[33] - g19_savedSp + 2;
    if (0 != spChange)
    {
        addPair(33, spChange);
    }
    uint8_t time = g19_timer[1] - g19_timer[0];
    if (NOP_TIME != time)
    {
        addPair(34, time);
    }
    for (uint8_t index = 0; 24 > index; ++index)
    {
        if ((uint8_t)(0xC0 + index) != g19_scratch[index])
        {
            addPair(64 + index, g19_scratch[index]);
        }
    }
}

// Reads I/O 0x1F and 0x27, writes 0x5A to each, and reads them again.
static void runReservedIo(void)
{
    uint8_t value;
    __asm__ volatile("in %0, 0x1F" : "=r"(value));
    addPair(0, value);
    __asm__ volatile("out 0x1F, %0" :: "r"((uint8_t)0x5A));
    __asm__ volatile("in %0, 0x1F" : "=r"(value));
    addPair(1, value);
    __asm__ volatile("in %0, 0x27" : "=r"(value));
    addPair(2, value);
    __asm__ volatile("out 0x27, %0" :: "r"((uint8_t)0x5A));
    __asm__ volatile("in %0, 0x27" : "=r"(value));
    addPair(3, value);
}

// Runs a 48 ms loop with the watchdog at 16 ms (system reset mode), the loop's opcode about every 100 us.
static void runWatchdog(uint8_t run)
{
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 1 << WDE;
    __asm__ volatile("wdr");
    uint16_t start = elapsed();
    while (COUNTS_PER_48_MS > (uint16_t)(elapsed() - start))
    {
        if (RUN_WATCHDOG_WDR == run)
        {
            __asm__ volatile("wdr");
        }
        else if (RUN_WATCHDOG_95B8 == run)
        {
            __asm__ volatile(".word 0x95B8");
        }
        else
        {
            __asm__ volatile("nop");
        }
        for (volatile uint8_t delay = 0; 60 > delay; ++delay)
        {
        }
    }
    __asm__ volatile("wdr");
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 0;
}

static uint8_t nextRun(uint8_t run)
{
    if (2 * G19_CASES - 1 == run)
    {
        return RUN_RESERVED_IO;
    }
    if (RUN_RESERVED_IO == run)
    {
        return RUN_WATCHDOG_NOP;
    }
    return run + 1;
}

int main(void)
{
    cli();
    CLKPR = 1 << CLKPCE;
    CLKPR = 0;
    TCCR0A = 0;
    TCCR0B = (1 << CS02) | (1 << CS00);
    TCCR1A = 0;
    TCCR1B = 1 << CS10;

    // Find the end of the records, finishing a record that a reset interrupted.
    uint8_t at = 0;
    uint8_t next = 0;
    bool started = false;
    while (EEPROM_BYTES > at + RECORD_ROOM)
    {
        uint8_t run = readByte(at);
        if (ERASED == run)
        {
            break;
        }
        uint8_t n = readByte(at + 1);
        if (ERASED == n)
        {
            writeByte(at + 2, 0x80);
            writeByte(at + 3, resetCause);
            writeByte(at + 4, 0x00);
            writeByte(at + 1, 1);
            next = nextRun(run);
            at += 5;
            continue;
        }
        if (MAX_PAIRS + 1 < n || ERASED == readByte(at + 2 + 2 * n))
        {
            // Too little time was left to record the run, or power failed while it was recorded: run it again.
            for (uint8_t i = 1; RECORD_ROOM > i; ++i)
            {
                writeByte(at + i, ERASED);
            }
            next = run;
            started = true;
            break;
        }
        next = RUN_CONTINUE == run ? readByte(at + 3) : run;
        next = nextRun(next);
        at += 3 + 2 * n;
    }

    while (RUN_END != next && EEPROM_BYTES > at + RECORD_ROOM)
    {
        // A watchdog run needs most of a window: one that began at power-on, not after a watchdog reset late in it.
        bool watchdogRun = RUN_WATCHDOG_NOP <= next;
        if (watchdogRun ? 0 != (resetCause & (1 << WDRF)) || COUNTS_PER_8_MS < elapsed()
                        : START_LIMIT_COUNTS < elapsed())
        {
            break;
        }
        if (!started)
        {
            writeByte(at, next);
        }
        while (EECR & (1 << EEPE))
        {
            elapsed();
        }
        pairCount = 0;
        if (RUN_RESERVED_IO == next)
        {
            runReservedIo();
        }
        else if (watchdogRun)
        {
            runWatchdog(next);
        }
        else
        {
            runCase(next >> 1, next & 1);
        }
        uint8_t kept = MAX_PAIRS < pairCount ? MAX_PAIRS : pairCount;
        if (MAX_PAIRS < pairCount)
        {
            pairs[2 * kept] = 0x81;
            pairs[2 * kept + 1] = pairCount;
            ++kept;
        }
        // The pairs, the 0x00 that ends them, and n.
        if (LAST_WRITE_COUNTS < elapsed() + WRITE_COUNTS * (2 * kept + 2))
        {
            writeByte(at + 1, NOT_RECORDED);
            break;
        }
        for (uint8_t i = 0; 2 * kept > i; ++i)
        {
            writeByte(at + 2 + i, pairs[i]);
        }
        writeByte(at + 2 + 2 * kept, 0x00);
        writeByte(at + 1, kept);
        at += 3 + 2 * kept;
        next = nextRun(next);
        started = false;
    }
    for (;;)
    {
    }
}
