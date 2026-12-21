// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md G19 and V4 on an ATtiny84A powered and programmed by an MPLAB PICkit 5 over ISP, factory fuses (internal
// 8 MHz RC, CKDIV8; the program clears the prescaler). G19: each case of gen_cases.py runs twice, between a known
// pattern in r0 to r31 and SREG (rN = N with SREG 0x00, then rN = 0x80 + N with SREG 0x40) and a capture of the
// registers, SREG, SP, and a 64-byte scratch buffer, as the Arduino sketch in ../g19_opcodes does; Timer/Counter1,
// counting the CPU clock, times each run. Then DWDR (V4) and three watchdog runs: a 16 ms watchdog with a 48 ms loop
// of NOP, of WDR, and of 0x95B8, to see whether 0x95B8 resets the watchdog.
//
// The PICkit powers the chip only while avrdude runs, and leaves it about 110 ms to run after each session, so the
// program keeps its place in EEPROM and every avrdude session advances it. Records, from EEPROM address 0:
//   [run][n][n pairs (what, value)][0x00]
// run is case * 2 + pattern, 0xE0 for DWDR, 0xE8 to 0xEA for the watchdog runs (NOP, WDR, 0x95B8). The run byte is
// written before the run starts; n, written last, commits the record. A record whose n is 0xFF at the next start
// means the chip reset during the run: the program then writes the pair (0x80, MCUSR). n = 0xFE means the run ended
// with too little time left to record it, and the run repeats. what: 0 to 31 a register that changed (r24 and r25
// against the skip markers 0x22 and 0x11), 32 SREG, 33 the change in SP, 34 Timer/Counter1's count when it is not
// 13, 64 + i scratch byte i; for DWDR, 0 the reading at reset and 1 the reading after writing 0x5A; 0x81 the number
// of changes when more than 12 (only the first 12 are kept). When the EEPROM is full the program stops; decode.py
// writes a record (0xFD, 1, 0x82, last run, 0) to a cleared EEPROM to continue after the last run.
//   python3 gen_cases.py
//   avr-gcc -mmcu=attiny84a -Os -Wl,--section-start=.g19land=0x1E08 -o g19_attiny.elf g19_attiny.c g19_cases.S
//   avr-objcopy -O ihex g19_attiny.elf g19_attiny.hex
//   avrdude -c pickit5_isp -p t84a -x vtarg=5.0 -B 10 -e -U flash:w:g19_attiny.hex:i
//   python3 decode.py (reads the EEPROM until the program finishes, and prints the results)
// The program changes no fuses or lock bits, and SPM does nothing with SELFPRGEN unprogrammed.

#include <avr/io.h>
#include <avr/interrupt.h>
#include <avr/pgmspace.h>
#include <stdbool.h>

#include "g19_cases.h"

extern uint8_t g19_after[35];
extern uint8_t g19_pattern[33];
extern uint8_t g19_scratch[64];
extern uint16_t g19_savedSp;
extern uint8_t g19_timer[2];

#define RUN_DWDR 0xE0
#define RUN_WATCHDOG_NOP 0xE8
#define RUN_WATCHDOG_WDR 0xE9
#define RUN_WATCHDOG_95B8 0xEA
#define RUN_END 0xEB
#define RUN_CONTINUE 0xFD
#define NOT_RECORDED 0xFE
#define ERASED 0xFF
#define MAX_PAIRS 12
#define EEPROM_BYTES 512
// The chip loses power about 110 ms after it starts; every write must finish by this time.
#define LAST_WRITE_MS 95

uint8_t resetCause __attribute__((section(".noinit")));

// Saves MCUSR and stops the watchdog, which a watchdog reset leaves running at its shortest period.
void earlyInit(void) __attribute__((naked, used, section(".init3")));
void earlyInit(void)
{
    resetCause = MCUSR;
    MCUSR = 0;
    WDTCSR = (1 << WDCE) | (1 << WDE);
    WDTCSR = 0;
}

static uint8_t overflows;
static uint8_t pairs[2 * (MAX_PAIRS + 1)];
static uint8_t pairCount;

// Milliseconds since the program started, from Timer/Counter0 at the CPU clock / 1024 (128 us a count); called at
// least every 32 ms.
static uint16_t elapsedMs(void)
{
    if (TIFR0 & (1 << TOV0))
    {
        TIFR0 = 1 << TOV0;
        ++overflows;
    }
    uint16_t counts = ((uint16_t)overflows << 8) | TCNT0;
    return (uint16_t)(((uint32_t)counts * 128) / 1000);
}

static uint8_t readByte(uint16_t address)
{
    while (EECR & (1 << EEPE))
    {
        elapsedMs();
    }
    EEAR = address;
    EECR = 1 << EERE;
    return EEDR;
}

// Writes a byte with an erase only, a write only, or both, whichever the old value needs.
static void writeByte(uint16_t address, uint8_t value)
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

static void runCase(uint8_t caseIndex, uint8_t pattern)
{
    struct G19Case entry;
    memcpy_P(&entry, &G19_TABLE[caseIndex], sizeof entry);
    const uint8_t base = 0 == pattern ? 0x00 : 0x80;
    const uint8_t sreg = 0 == pattern ? 0x00 : 0x40;
    const uint16_t scratch = (uint16_t)g19_scratch;
    for (uint8_t reg = 0; 32 > reg; ++reg)
    {
        g19_pattern[reg] = base + reg;
    }
    g19_pattern[24] = 0;
    g19_pattern[25] = 0;
    if (entry.mode)
    {
        for (uint8_t pair = 0; 3 > pair; ++pair)
        {
            uint16_t pointer = scratch + 16 * (pair + 1);
            g19_pattern[26 + 2 * pair] = pointer & 0xFF;
            g19_pattern[27 + 2 * pair] = pointer >> 8;
        }
    }
    g19_pattern[32] = sreg;
    for (uint8_t index = 0; 64 > index; ++index)
    {
        g19_scratch[index] = 0xC0 + index;
    }

    entry.run();

    for (uint8_t reg = 0; 32 > reg; ++reg)
    {
        if (2 == entry.mode && 30 <= reg)
        {
            continue; // Z held the landing label's address
        }
        uint8_t expected = 24 == reg ? 0x22 : 25 == reg ? 0x11 : g19_pattern[reg];
        if (expected != g19_after[reg])
        {
            addPair(reg, g19_after[reg]);
        }
    }
    if (sreg != g19_after[32])
    {
        addPair(32, g19_after[32]);
    }
    uint16_t sp = g19_after[33] | (uint16_t)g19_after[34] << 8;
    int16_t spChange = (int16_t)(sp - g19_savedSp) + 2;
    if (0 != spChange)
    {
        addPair(33, (uint8_t)spChange);
    }
    uint8_t time = g19_timer[1] - g19_timer[0];
    if (13 != time)
    {
        addPair(34, time);
    }
    for (uint8_t index = 0; 64 > index; ++index)
    {
        if ((uint8_t)(0xC0 + index) != g19_scratch[index])
        {
            addPair(64 + index, g19_scratch[index]);
        }
    }
}

static void runDwdr(void)
{
    uint8_t atReset, afterWrite;
    __asm__ volatile("in %0, %1" : "=r"(atReset) : "I"(_SFR_IO_ADDR(DWDR)));
    __asm__ volatile("out %0, %1" :: "I"(_SFR_IO_ADDR(DWDR)), "r"((uint8_t)0x5A));
    __asm__ volatile("in %0, %1" : "=r"(afterWrite) : "I"(_SFR_IO_ADDR(DWDR)));
    addPair(0, atReset);
    addPair(1, afterWrite);
}

// Runs a 48 ms loop with the watchdog at 16 ms (system reset mode), the loop's opcode about every 100 us.
static void runWatchdog(uint8_t run)
{
    WDTCSR = (1 << WDCE) | (1 << WDE);
    WDTCSR = 1 << WDE;
    __asm__ volatile("wdr");
    uint16_t start = elapsedMs();
    while (48 > (uint16_t)(elapsedMs() - start))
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
    WDTCSR = (1 << WDCE) | (1 << WDE);
    WDTCSR = 0;
}

static uint8_t nextRun(uint8_t run)
{
    if (2 * G19_CASES - 1 == run)
    {
        return RUN_DWDR;
    }
    if (RUN_DWDR == run)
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
    uint16_t at = 0;
    uint8_t next = 0;
    bool started = false;
    while (EEPROM_BYTES > at + 3 + 2 * (MAX_PAIRS + 1))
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
            for (uint8_t i = 1; 3 + 2 * (MAX_PAIRS + 1) > i; ++i)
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

    while (RUN_END != next && EEPROM_BYTES > at + 3 + 2 * (MAX_PAIRS + 1))
    {
        // A watchdog run needs most of a window: one that began at power-on, not after a watchdog reset late in it.
        bool watchdogRun = RUN_WATCHDOG_NOP <= next;
        if (watchdogRun ? 0 != (resetCause & (1 << WDRF)) || 8 < elapsedMs() : LAST_WRITE_MS - 20 < elapsedMs())
        {
            break;
        }
        if (!started)
        {
            writeByte(at, next);
        }
        while (EECR & (1 << EEPE))
        {
            elapsedMs();
        }
        pairCount = 0;
        if (RUN_DWDR == next)
        {
            runDwdr();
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
        // About 2 ms a write: the pairs, the 0x00 that ends them, and n.
        if (LAST_WRITE_MS < elapsedMs() + 2 * (2 * kept + 2))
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
