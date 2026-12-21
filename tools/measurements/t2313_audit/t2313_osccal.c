// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The ATtiny2313A's internal RC oscillator against OSCCAL, and two follow-ups to t2313_audit.c, on the same setup
// (MPLAB PICkit 5, no other wiring) and with the same records (see t2313_audit.c). Runs:
//   0x00-0x7F  OSCCAL = run: Timer/Counter1 counts at the CPU clock / 8 over one 16 ms watchdog period (what 0 low,
//              1 high). The watchdog oscillator is the reference; OSCCAL is back at its calibrated value before any
//              EEPROM write.
//   0x80       The data space at 0x100 and up: GPIOR0 (data 0x33) = 0x3C and the SRAM byte at 0xB3 = 0x96, then 0x133
//              read (what 0): 0x3C if 0x100 + A repeats the I/O registers, 0x96 if it repeats SRAM every 0x80 bytes.
//   0x81       I/O 0x1F as the program started (what 0), and after writing 0x01 (what 1).
//   0x82       A 16 ms watchdog reset: the record that the next start completes holds (0x80, MCUSR) and (0x81, I/O 0x1F
//              at that start).
// Run with the low fuse at 0x64 (the 8 MHz oscillator) and again at 0x62 (4 MHz); CKDIV8 is cleared by CLKPR.
//   avr-gcc -mmcu=attiny2313a -Os -fno-inline-small-functions -o t2313_osccal.elf t2313_osccal.c
//   avr-objcopy -O ihex -R .eeprom t2313_osccal.elf t2313_osccal.hex
//   avrdude -c pickit5_isp -p t2313a -x vtarg=5.0 -B 10 -e -U flash:w:t2313_osccal.hex:i
//   python3 decode_osccal.py WORK_FOLDER 8 61 (low fuse 0x64), or 4 64 (low fuse 0x62)
// The program changes no fuses or lock bits.

#include <avr/io.h>
#include <avr/interrupt.h>
#include <stdbool.h>

#define RUN_CURVE_LAST 0x7F
#define RUN_HIGH_DATA 0x80
#define RUN_1F 0x81
#define RUN_WATCHDOG_RESET 0x82
#define RUN_END 0x83
#define RUN_CONTINUE 0xFD
#define NOT_RECORDED 0xFE
#define ERASED 0xFF
#define MAX_PAIRS 4
#define RECORD_ROOM (3 + 2 * (MAX_PAIRS + 1))
#define EEPROM_BYTES 128
#define LAST_WRITE_COUNTS 742
#define START_LIMIT_COUNTS (LAST_WRITE_COUNTS - 156)
#define WRITE_COUNTS 16
// One 16 ms watchdog period in Timer/Counter0 counts (128 us).
#define WATCHDOG_COUNTS 125

uint8_t resetCause __attribute__((section(".noinit")));
uint8_t io1fAtStart __attribute__((section(".noinit")));

void captureIo(void) __attribute__((naked, used, section(".init0")));
void captureIo(void)
{
    __asm__ volatile("in r24, 0x1F\n sts io1fAtStart, r24\n" ::: "r24");
}

void earlyInit(void) __attribute__((naked, used, section(".init3")));
void earlyInit(void)
{
    resetCause = MCUSR;
    MCUSR = 0;
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 0;
}

static uint8_t overflows;
static uint16_t extraCounts;
static uint8_t pairs[2 * (MAX_PAIRS + 1)];
static uint8_t pairCount;

// Timer/Counter0 counts (128 us each at the calibrated clock) since the program started, plus the time the curve's
// runs spent with Timer/Counter0 stopped.
static uint16_t elapsed(void)
{
    if (TIFR & (1 << TOV0))
    {
        TIFR = 1 << TOV0;
        ++overflows;
    }
    return (((uint16_t)overflows << 8) | TCNT0) + extraCounts;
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

static void waitWatchdogFlag(void)
{
    while (!(WDTCR & (1 << WDIF)))
    {
    }
    WDTCR = (1 << WDIF) | (1 << WDIE);
}

// Times one 16 ms watchdog period at OSCCAL = value, with Timer/Counter0 stopped.
static void runCurve(uint8_t value)
{
    uint8_t calibrated = OSCCAL;
    uint8_t tccr0b = TCCR0B;
    TCCR0B = 0;
    WDTCR = (1 << WDIF) | (1 << WDIE); // interrupt mode, 16 ms; interrupts stay disabled
    OSCCAL = value;
    waitWatchdogFlag();
    uint16_t start = TCNT1;
    waitWatchdogFlag();
    uint16_t counts = TCNT1 - start;
    OSCCAL = calibrated;
    WDTCR = 1 << WDIF;
    TCCR0B = tccr0b;
    extraCounts += 2 * WATCHDOG_COUNTS;
    addPair(0, counts & 0xFF);
    addPair(1, counts >> 8);
}

static void runHighData(void)
{
    GPIOR0 = 0x3C;
    uint8_t saved = *(volatile uint8_t *)0xB3;
    *(volatile uint8_t *)0xB3 = 0x96;
    uint8_t value = *(volatile uint8_t *)0x133;
    *(volatile uint8_t *)0xB3 = saved;
    addPair(0, value);
}

static void run1f(void)
{
    uint8_t value;
    __asm__ volatile("ldi r24, 1\n out 0x1F, r24\n in %0, 0x1F\n" : "=r"(value) :: "r24");
    addPair(0, io1fAtStart);
    addPair(1, value);
}

static void runWatchdogReset(void)
{
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 1 << WDE;
    for (;;)
    {
    }
}

int main(void)
{
    cli();
    CLKPR = 1 << CLKPCE;
    CLKPR = 0;
    TCCR0A = 0;
    TCCR0B = (1 << CS02) | (1 << CS00);
    TCCR1A = 0;
    TCCR1B = 1 << CS11;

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
            writeByte(at + 4, 0x81);
            writeByte(at + 5, io1fAtStart);
            writeByte(at + 6, 0x00);
            writeByte(at + 1, 2);
            next = run + 1;
            at += 7;
            continue;
        }
        if (MAX_PAIRS + 1 < n || ERASED == readByte(at + 2 + 2 * n))
        {
            for (uint8_t i = 1; RECORD_ROOM > i; ++i)
            {
                writeByte(at + i, ERASED);
            }
            next = run;
            started = true;
            break;
        }
        next = RUN_CONTINUE == run ? readByte(at + 3) + 1 : run + 1;
        at += 3 + 2 * n;
    }

    while (RUN_END != next && EEPROM_BYTES > at + RECORD_ROOM)
    {
        if (START_LIMIT_COUNTS < elapsed() + (RUN_CURVE_LAST >= next ? 2 * WATCHDOG_COUNTS : 0))
        {
            break;
        }
        // The watchdog reset needs a window that began at power-on, to record the start after it.
        if (RUN_WATCHDOG_RESET == next && (0 != (resetCause & (1 << WDRF)) || 63 < elapsed()))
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
        if (RUN_CURVE_LAST >= next)
        {
            runCurve(next);
        }
        else if (RUN_HIGH_DATA == next)
        {
            runHighData();
        }
        else if (RUN_1F == next)
        {
            run1f();
        }
        else
        {
            runWatchdogReset();
        }
        uint8_t kept = MAX_PAIRS < pairCount ? MAX_PAIRS : pairCount;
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
        ++next;
        started = false;
    }
    for (;;)
    {
    }
}
