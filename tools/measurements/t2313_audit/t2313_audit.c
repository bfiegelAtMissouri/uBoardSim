// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Register-level facts about the ATtiny2313A that its datasheet leaves out or that the simulator assumed, measured on
// an ATtiny2313A powered and programmed by an MPLAB PICkit 5 over ISP, with no other wiring, at 8 MHz (internal RC,
// CLKPR 0). The records, the EEPROM scheme, and the power windows are those of ../g19_attiny2313a: from EEPROM address
// 0, [run][n][n pairs (what, value)][0x00], each session advancing the program; decode.py prints them. Runs:
//   0x00-0x07  Every I/O register (0x00 to 0x3F) as read at the start of .init0, eight a run: what = address.
//   0x08       Software reads: RFLB at Z = 0 to 3 (what 0x10 + Z: low fuse, lock bits, extended fuse, high fuse), and
//              SPMCSR = RSIG | SPMEN (0x21) at Z = 0 to 5 (what Z).
//   0x10-      Writable bits: each register of PROBES is written with its mask and read (what = address), then
//              written with 0 and read (what = 0x40 + address), then given back its value.
//   0x30       16-bit registers: written high byte then low byte with 0xFFFF and read low then high (what 0x80 + n
//              low, 0x90 + n high; n = 0 TCNT1, 1 OCR1A, 2 OCR1B, 3 ICR1, in normal mode, Timer/Counter1 stopped);
//              OCR1AH written alone with 0x12 after OCR1A = 0 (what 0xA0 OCR1AH, 0xA1 OCR1AL); ICR1 written as
//              0x3456 in mode 14 (WGM13:11, ICR1 as TOP), read back (what 0xA2 low, 0xA3 high).
//   0x31       SPH (I/O 0x3E) at the start (what 0), after writing 0x01 (what 1), and SPL after it (what 2), with
//              SPH then written back; PIND written with 0x40 (what 3: PORTD after, what 4: PORTD after a second write).
//   0x32       Data space past RAMEND (0xDF): a 16-byte buffer B filled with 0xA0 + i, read at B + 0x80, B + 0x100, and
//              B + 0x200 (what 0x10, 0x20, 0x30 + i for i = 0, 1) and at 0xE0 and 0xE1 (what 0x40 + i); then 0x5A
//              written to B + 8 + 0x100 and 0xC3 to B + 9 + 0x200, and B[8] and B[9] read (what 0x50, 0x51); what
//              0x52 is B's address.
//   0x33       Analog comparator, the bandgap (ACBG) against AIN1 (PB1, driven by its own output): ACO read in the 8
//              cycles after PB1 falls (what 0, 1, 2: three runs) and rises (what 3, 4, 5); bit k is the read k + 1
//              cycles after the OUT.
//   0x34, 0x35 EEPROM busy time at address 127, in Timer/Counter1 counts at the CPU clock / 8 (low what m, high
//              0x10 + m): m = 0 erase only, 1 write only, 2 erase and write; 0x35 repeats m = 2 with OSCCAL 0x20 below
//              its calibrated value (m = 3, with what 4 the OSCCAL used), to see what times the write.
//   Build and run:
//   avr-gcc -mmcu=attiny2313a -Os -fno-inline-small-functions -o t2313_audit.elf t2313_audit.c
//   avr-objcopy -O ihex -R .eeprom t2313_audit.elf t2313_audit.hex
//   avrdude -c pickit5_isp -p t2313a -x vtarg=5.0 -B 10 -e -U flash:w:t2313_audit.hex:i
//   python3 decode.py
// The program changes no fuses or lock bits.

#include <avr/io.h>
#include <avr/interrupt.h>
#include <avr/pgmspace.h>
#include <stdbool.h>

#define RUN_DUMP_LAST 0x07
#define RUN_SOFTWARE_READS 0x08
#define RUN_PROBES 0x10
#define RUN_SIXTEEN_BIT 0x30
#define RUN_SPH_PIN 0x31
#define RUN_DATA_SPACE 0x32
#define RUN_COMPARATOR 0x33
#define RUN_EEPROM 0x34
#define RUN_EEPROM_OSCCAL 0x35
#define RUN_END 0x36
#define RUN_CONTINUE 0xFD
#define NOT_RECORDED 0xFE
#define ERASED 0xFF
#define MAX_PAIRS 12
#define RECORD_ROOM (3 + 2 * (MAX_PAIRS + 1))
// Address 127 is the EEPROM timing run's.
#define EEPROM_BYTES 127
#define PROBES_PER_RUN 5
#define LAST_WRITE_COUNTS 742
#define START_LIMIT_COUNTS (LAST_WRITE_COUNTS - 156)
#define WRITE_COUNTS 16

// The I/O registers as the program started, and the data space run's buffer after the dump runs.
uint8_t ioAtStart[64] __attribute__((section(".noinit")));

// Copies I/O 0x00 to 0x3F into ioAtStart before the C runtime changes any.
void captureIo(void) __attribute__((naked, used, section(".init0")));
void captureIo(void)
{
#define CAPTURE(n) "in r24, " #n "\n sts ioAtStart + " #n ", r24\n"
#define CAPTURE8(n) CAPTURE(n + 0) CAPTURE(n + 1) CAPTURE(n + 2) CAPTURE(n + 3) CAPTURE(n + 4) CAPTURE(n + 5) \
    CAPTURE(n + 6) CAPTURE(n + 7)
    __asm__ volatile(CAPTURE8(0) CAPTURE8(8) CAPTURE8(16) CAPTURE8(24) CAPTURE8(32) CAPTURE8(40) CAPTURE8(48)
                     CAPTURE8(56) ::: "r24");
}

// Stops the watchdog, which a watchdog reset leaves running at its shortest period.
void earlyInit(void) __attribute__((naked, used, section(".init3")));
void earlyInit(void)
{
    MCUSR = 0;
    WDTCR = (1 << WDCE) | (1 << WDE);
    WDTCR = 0;
}

// The registers probed for writable bits, with the value written in place of 0xFF where a bit must not be set:
// EECR without EEPE, CLKPR without CLKPCE. Not probed: the port registers (the ISP pins), UDR, WDTCR (done apart),
// SPL, SREG, and 0x27 (DWDR, measured by ../g19_attiny2313a).
struct Probe { uint8_t address; uint8_t mask; };
static const struct Probe PROBES[] PROGMEM = {
    {0x00, 0xFF}, {0x01, 0xFF}, {0x02, 0xFF}, {0x03, 0xFF}, {0x04, 0xFF},
    {0x05, 0xFF}, {0x06, 0xFF}, {0x07, 0xFF}, {0x08, 0xFF}, {0x09, 0xFF},
    {0x0A, 0xFF}, {0x0B, 0xFF}, {0x0D, 0xFF}, {0x0E, 0xFF}, {0x0F, 0xFF},
    {0x13, 0xFF}, {0x14, 0xFF}, {0x15, 0xFF}, {0x1C, 0xFD}, {0x1D, 0xFF},
    {0x1E, 0xFF}, {0x1F, 0xFF}, {0x20, 0xFF}, {0x21, 0xFF}, {0x22, 0xFF},
    {0x23, 0xFF}, {0x26, 0x7F}, {0x2E, 0xFF}, {0x2F, 0xFF}, {0x30, 0xFF},
    {0x31, 0xFF}, {0x32, 0xFF}, {0x33, 0xFF}, {0x34, 0xFF}, {0x35, 0xFF},
    {0x36, 0xFF}, {0x37, 0xFF}, {0x38, 0xFF}, {0x39, 0xFF}, {0x3A, 0xFF},
    {0x3B, 0xFF}, {0x3C, 0xFF},
};
#define PROBE_COUNT (sizeof PROBES / sizeof PROBES[0])
#define PROBE_RUNS ((PROBE_COUNT + PROBES_PER_RUN - 1) / PROBES_PER_RUN)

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

static void startWrite(uint8_t address, uint8_t value, uint8_t mode)
{
    EEAR = address;
    EECR = mode;
    EEDR = value;
    EECR = mode | (1 << EEMPE);
    EECR |= 1 << EEPE;
}

// Writes a byte with an erase only, a write only, or both, whichever the old value needs.
static void writeByte(uint8_t address, uint8_t value)
{
    uint8_t old = readByte(address);
    if (old == value)
    {
        return;
    }
    startWrite(address, value, value == (old & value) ? (1 << EEPM1) : ERASED == value ? (1 << EEPM0) : 0);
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

static uint8_t lpmWith(uint8_t spmcsr, uint8_t z)
{
    uint8_t value;
    __asm__ volatile("mov r30, %1\n ldi r31, 0\n out %2, %3\n lpm %0, Z\n"
                     : "=r"(value) : "r"(z), "I"(_SFR_IO_ADDR(SPMCSR)), "r"(spmcsr) : "r30", "r31");
    return value;
}

static void runDump(uint8_t group)
{
    for (uint8_t i = 0; 8 > i; ++i)
    {
        addPair(8 * group + i, ioAtStart[8 * group + i]);
    }
}

static void runSoftwareReads(void)
{
    for (uint8_t z = 0; 4 > z; ++z)
    {
        addPair(0x10 + z, lpmWith((1 << RFLB) | (1 << SPMEN), z));
    }
    for (uint8_t z = 0; 6 > z; ++z)
    {
        addPair(z, lpmWith(0x21, z));
    }
}

static void runProbes(uint8_t first)
{
    uint8_t savedTccr0b = TCCR0B;
    uint8_t savedPortb = PORTB;
    for (uint8_t index = first; PROBE_COUNT > index && first + PROBES_PER_RUN > index; ++index)
    {
        uint8_t address = pgm_read_byte(&PROBES[index].address);
        uint8_t mask = pgm_read_byte(&PROBES[index].mask);
        volatile uint8_t *reg = (volatile uint8_t *)(0x20 + address);
        uint8_t original = *reg;
        *reg = mask;
        uint8_t afterMask = *reg;
        *reg = 0;
        uint8_t afterZero = *reg;
        *reg = original;
        if (0x21 == address)
        {
            WDTCR = (1 << WDCE) | (1 << WDE);
            WDTCR = 0;
        }
        addPair(address, afterMask);
        addPair(0x40 + address, afterZero);
    }
    TCCR0B = savedTccr0b;
    PORTB = savedPortb;
}

static void runSixteenBit(void)
{
    TCCR1B = 0;
    TCCR1A = 0;
    for (uint8_t n = 0; 4 > n; ++n)
    {
        // TCNT1L, OCR1AL, OCR1BL, ICR1L
        volatile uint8_t *low = (volatile uint8_t *)(uint16_t)(3 == n ? 0x44 : 0x4C - 2 * n);
        low[1] = 0xFF;
        low[0] = 0xFF;
        uint8_t l = low[0];
        uint8_t h = low[1];
        addPair(0x80 + n, l);
        addPair(0x90 + n, h);
    }
    OCR1AH = 0;
    OCR1AL = 0;
    OCR1AH = 0x12;
    uint8_t h = OCR1AH;
    uint8_t l = OCR1AL;
    addPair(0xA0, h);
    addPair(0xA1, l);
    TCCR1A = 1 << WGM11;
    TCCR1B = (1 << WGM13) | (1 << WGM12);
    ICR1H = 0x34;
    ICR1L = 0x56;
    l = ICR1L;
    h = ICR1H;
    addPair(0xA2, l);
    addPair(0xA3, h);
    TCCR1A = 0;
    TCCR1B = 1 << CS11;
}

static void runSphPin(void)
{
    uint8_t before, after, spl;
    __asm__ volatile(
        "in %0, 0x3E\n"
        "ldi r24, 1\n"
        "out 0x3E, r24\n"
        "in %1, 0x3E\n"
        "in %2, 0x3D\n"
        "out 0x3E, %0\n"
        : "=&r"(before), "=&r"(after), "=&r"(spl) :: "r24");
    addPair(0, before);
    addPair(1, after);
    addPair(2, spl);
    uint8_t portd = PORTD;
    PIND = 0x40;
    addPair(3, PORTD);
    PIND = 0x40;
    addPair(4, PORTD);
    PORTD = portd;
}

static void runDataSpace(void)
{
    // Every access happens before the pairs are recorded: a write past RAMEND may land on the program's variables.
    volatile uint8_t *buffer = (volatile uint8_t *)ioAtStart;
    for (uint8_t i = 0; 16 > i; ++i)
    {
        buffer[i] = 0xA0 + i;
    }
    uint8_t reads[8];
    for (uint8_t k = 0; 3 > k; ++k)
    {
        volatile uint8_t *alias = (volatile uint8_t *)((uint16_t)buffer + (0x80 << k));
        reads[2 * k] = alias[0];
        reads[2 * k + 1] = alias[1];
    }
    reads[6] = *(volatile uint8_t *)0xE0;
    reads[7] = *(volatile uint8_t *)0xE1;
    // Write 0x5A at buffer[8] + 0x100 and 0xC3 at buffer[9] + 0x200 (in SRAM whether the data space repeats every
    // 0x80 or 0x100 bytes), and read buffer[8] and buffer[9].
    *(volatile uint8_t *)((uint16_t)buffer + 8 + 0x100) = 0x5A;
    *(volatile uint8_t *)((uint16_t)buffer + 9 + 0x200) = 0xC3;
    uint8_t written8 = buffer[8];
    uint8_t written9 = buffer[9];
    for (uint8_t k = 0; 3 > k; ++k)
    {
        addPair(0x10 * (k + 1), reads[2 * k]);
        addPair(0x10 * (k + 1) + 1, reads[2 * k + 1]);
    }
    addPair(0x40, reads[6]);
    addPair(0x41, reads[7]);
    addPair(0x50, written8);
    addPair(0x51, written9);
    addPair(0x52, (uint16_t)buffer);
}

// ACO in the 8 cycles after PB1 changes to level; bit k is the read k + 1 cycles after the OUT.
static uint8_t acoAfter(uint8_t level)
{
    uint8_t a0, a1, a2, a3, a4, a5, a6, a7;
    uint8_t port = (PORTB & ~(1 << PB1)) | (level ? (1 << PB1) : 0);
    __asm__ volatile(
        "out %8, %9\n"
        "in %0, %10\n in %1, %10\n in %2, %10\n in %3, %10\n"
        "in %4, %10\n in %5, %10\n in %6, %10\n in %7, %10\n"
        : "=&r"(a0), "=&r"(a1), "=&r"(a2), "=&r"(a3), "=&r"(a4), "=&r"(a5), "=&r"(a6), "=&r"(a7)
        : "I"(_SFR_IO_ADDR(PORTB)), "r"(port), "I"(_SFR_IO_ADDR(ACSR)));
    const uint8_t aco = 1 << ACO;
    return (a0 & aco ? 0x01 : 0) | (a1 & aco ? 0x02 : 0) | (a2 & aco ? 0x04 : 0) | (a3 & aco ? 0x08 : 0)
        | (a4 & aco ? 0x10 : 0) | (a5 & aco ? 0x20 : 0) | (a6 & aco ? 0x40 : 0) | (a7 & aco ? 0x80 : 0);
}

static void waitCounts(uint8_t counts)
{
    uint16_t start = elapsed();
    while (counts > (uint16_t)(elapsed() - start))
    {
    }
}

static void runComparator(void)
{
    ACSR = 1 << ACBG;
    DDRB |= 1 << PB1;
    for (uint8_t direction = 0; 2 > direction; ++direction)
    {
        for (uint8_t repeat = 0; 3 > repeat; ++repeat)
        {
            PORTB = direction ? (PORTB & ~(1 << PB1)) : (PORTB | (1 << PB1));
            waitCounts(2);
            addPair(3 * direction + repeat, acoAfter(direction));
        }
    }
    DDRB &= ~(1 << PB1);
    PORTB &= ~(1 << PB1);
    ACSR = 1 << ACD;
}

// Times one EEPROM operation at address 127 in Timer/Counter1 counts (CPU clock / 8).
static void timeEeprom(uint8_t m, uint8_t value, uint8_t mode)
{
    while (EECR & (1 << EEPE))
    {
    }
    EEAR = 127;
    EECR = mode;
    EEDR = value;
    EECR = mode | (1 << EEMPE);
    uint16_t start = TCNT1;
    EECR |= 1 << EEPE;
    while (EECR & (1 << EEPE))
    {
    }
    uint16_t counts = TCNT1 - start;
    addPair(m, counts & 0xFF);
    addPair(0x10 + m, counts >> 8);
}

static void runEeprom(bool slowOscillator)
{
    if (slowOscillator)
    {
        uint8_t calibrated = OSCCAL;
        OSCCAL = calibrated - 0x20;
        timeEeprom(3, 0x5A, 0);
        OSCCAL = calibrated;
        addPair(4, calibrated - 0x20);
        return;
    }
    timeEeprom(0, 0xFF, 1 << EEPM0);
    timeEeprom(1, 0x55, 1 << EEPM1);
    timeEeprom(2, 0xAA, 0);
}

static uint8_t nextRun(uint8_t run)
{
    if (RUN_DUMP_LAST == run)
    {
        return RUN_SOFTWARE_READS;
    }
    if (RUN_SOFTWARE_READS == run)
    {
        return RUN_PROBES;
    }
    if (RUN_PROBES + PROBE_RUNS - 1 == run)
    {
        return RUN_SIXTEEN_BIT;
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
    TCCR1B = 1 << CS11;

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
            writeByte(at + 3, ioAtStart[0x34]);
            writeByte(at + 4, 0x00);
            writeByte(at + 1, 1);
            next = nextRun(run);
            at += 5;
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
        next = RUN_CONTINUE == run ? readByte(at + 3) : run;
        next = nextRun(next);
        at += 3 + 2 * n;
    }

    while (RUN_END != next && EEPROM_BYTES > at + RECORD_ROOM)
    {
        if (START_LIMIT_COUNTS < elapsed())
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
        if (RUN_DUMP_LAST >= next)
        {
            runDump(next);
        }
        else if (RUN_SOFTWARE_READS == next)
        {
            runSoftwareReads();
        }
        else if (RUN_SIXTEEN_BIT > next)
        {
            runProbes(PROBES_PER_RUN * (next - RUN_PROBES));
        }
        else if (RUN_SIXTEEN_BIT == next)
        {
            runSixteenBit();
        }
        else if (RUN_SPH_PIN == next)
        {
            runSphPin();
        }
        else if (RUN_DATA_SPACE == next)
        {
            runDataSpace();
        }
        else if (RUN_COMPARATOR == next)
        {
            runComparator();
        }
        else
        {
            runEeprom(RUN_EEPROM_OSCCAL == next);
        }
        uint8_t kept = MAX_PAIRS < pairCount ? MAX_PAIRS : pairCount;
        if (MAX_PAIRS < pairCount)
        {
            pairs[2 * kept] = 0x81;
            pairs[2 * kept + 1] = pairCount;
            ++kept;
        }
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
