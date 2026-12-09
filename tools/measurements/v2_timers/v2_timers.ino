// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md V2 and V4: timer timing the datasheet leaves open, and DWDR without a debugger. Measures on an Arduino Uno
// (ATmega328P) or an Arduino Mega 2560 with nothing wired: the T0, ICP1, and AIN1 pins drive themselves as outputs
// (Uno: D4, D8, and D7; Mega: PD7, PD4, and D5), so nothing may be connected to them.
//
// Upload with the Arduino IDE (board: Arduino Uno, or Arduino Mega or Mega 2560), open the Serial Monitor at 115200
// baud, and copy everything it prints.

extern "C" {
uint8_t v2_first_count(uint8_t d, uint8_t n, uint8_t cs);
uint16_t v2_tsm(uint8_t cs);
uint16_t v2_ctc(uint8_t value, uint8_t n, uint8_t running);
uint8_t v2_t0(uint8_t rising);
uint16_t v2_icp(uint8_t rising);
void v2_ain1_set(uint8_t high);
void v2_ain1_release(void);
uint8_t v2_ac(uint8_t n);
uint8_t v2_ac_fast(void);
#if !defined(__AVR_ATmega2560__)
uint8_t v2_dwdr(uint8_t value);
uint8_t v2_dwdr_read(void);
#endif
}

static void printHex(uint8_t value)
{
    if (0x10 > value)
    {
        Serial.print('0');
    }
    Serial.print(value, HEX);
}

static void printHex16(uint16_t value)
{
    printHex(value >> 8);
    printHex(value & 0xFF);
}

// Prints label, then TCNT0 after n = 0 to last cycles, as hex bytes.
static void firstCountRow(const char *label, uint8_t d, uint8_t cs, uint8_t last)
{
    Serial.print(label);
    for (uint8_t n = 0; last >= n; ++n)
    {
        Serial.print(' ');
        printHex(v2_first_count(d, n, cs));
    }
    Serial.println();
}

static void ctcRow(const char *label, uint8_t value, uint8_t running)
{
    Serial.print(label);
    for (uint8_t n = 0; 10 >= n; ++n)
    {
        uint16_t result = v2_ctc(value, n, running);
        Serial.print(' ');
        printHex(result & 0xFF);
        Serial.print('/');
        Serial.print((result >> 8) & 0x07, HEX);
    }
    Serial.println();
}

// Prints, for each of the 8 cycles after the edge, whether TCNT0 had counted it (1) or not (0).
static void t0Row(const char *label, uint8_t rising)
{
    uint8_t counted = v2_t0(rising);
    Serial.print(label);
    for (uint8_t k = 0; 8 > k; ++k)
    {
        Serial.print(' ');
        Serial.print((counted >> k) & 1);
    }
    Serial.println();
}

// Prints the first n (0 to 79) at which ACO reads changed after AIN1 flips from startHigh, or "none".
static void acRow(const char *label, uint8_t startHigh)
{
    int first = -1;
    for (uint8_t n = 0; 79 >= n && 0 > first; ++n)
    {
        v2_ain1_set(startHigh);
        delayMicroseconds(200);
        uint8_t before = ACSR & (1 << ACO);
        uint8_t after = v2_ac(n) & (1 << ACO);
        if (before != after)
        {
            first = n;
        }
    }
    v2_ain1_release();
    Serial.print(label);
    if (0 > first)
    {
        Serial.println(" none");
    }
    else
    {
        Serial.print(" n=");
        Serial.println(first);
    }
}

// Prints ACO as read in each of the 8 cycles after AIN1 flips from startHigh.
static void acFastRow(const char *label, uint8_t startHigh)
{
    v2_ain1_set(startHigh);
    delayMicroseconds(200);
    uint8_t aco = v2_ac_fast();
    v2_ain1_release();
    Serial.print(label);
    for (uint8_t k = 0; 8 > k; ++k)
    {
        Serial.print(' ');
        Serial.print((aco >> k) & 1);
    }
    Serial.println();
}

void setup()
{
    Serial.begin(115200);
    while (!Serial)
    {
    }
    delay(200);
#if defined(__AVR_ATmega2560__)
    Serial.println(F("V2 timer timing on the ATmega2560"));
#else
    Serial.println(F("V2 timer timing on the ATmega328P"));
#endif
    Serial.println(F("first count: TCNT0 n cycles after the clock select, n = 0 up"));
    firstCountRow("clk/1 d=0:", 0, 1, 6);
    char label[16];
    for (uint8_t d = 0; 9 >= d; ++d)
    {
        snprintf(label, sizeof label, "clk/8 d=%u:", d);
        firstCountRow(label, d, 2, 14);
    }
    Serial.print(F("clk/64, first n with TCNT0 1, for d = 0 to 72 by 8:"));
    for (uint8_t d = 0; 72 >= d; d += 8)
    {
        uint8_t n = 0;
        while (80 > n && 0 == v2_first_count(d, n, 3))
        {
            ++n;
        }
        Serial.print(' ');
        Serial.print(n);
    }
    Serial.println();

    uint16_t tsm1 = v2_tsm(1);
    uint16_t tsm8 = v2_tsm(2);
    Serial.print(F("TSM clk/1: held "));
    printHex(tsm1 & 0xFF);
    Serial.print(F(", released "));
    printHex(tsm1 >> 8);
    Serial.print(F("; TSM clk/8: held "));
    printHex(tsm8 & 0xFF);
    Serial.print(F(", released "));
    printHex(tsm8 >> 8);
    Serial.println();

    Serial.println(F("CTC, OCR0A 5, clk/1: TCNT0/TIFR0 n cycles after the TCNT0 write, n = 0 up"));
    ctcRow("stopped, TCNT0=5:", 5, 0);
    ctcRow("stopped, TCNT0=4:", 4, 0);
    ctcRow("running, TCNT0=5:", 5, 1);
    ctcRow("running, TCNT0=4:", 4, 1);

    Serial.println(F("T0: counted by the read 1 to 8 cycles after the edge"));
    t0Row("rising:", 1);
    t0Row("falling:", 0);

    Serial.print(F("ICP1 at clk/1, edge 10 cycles after the start: rising ICR1="));
    printHex16(v2_icp(1));
    Serial.print(F(", falling ICR1="));
    printHex16(v2_icp(0));
    Serial.println();

    ACSR = (1 << ACBG);
    delay(2);
    Serial.println(F("Analog comparator, bandgap against AIN1: first n at which ACO changed"));
    acRow("AIN1 falling (ACO 0 to 1):", 1);
    acRow("AIN1 rising (ACO 1 to 0):", 0);
    Serial.println(F("ACO read 1 to 8 cycles after AIN1 flips"));
    acFastRow("AIN1 falling:", 1);
    acFastRow("AIN1 rising:", 0);
    ACSR = (1 << ACD);

#if !defined(__AVR_ATmega2560__)
    Serial.print(F("V4 DWDR (I/O 0x31): reset "));
    printHex(v2_dwdr_read());
    Serial.print(F(", after 0x55 "));
    printHex(v2_dwdr(0x55));
    Serial.print(F(", after 0xAA "));
    printHex(v2_dwdr(0xAA));
    Serial.print(F(", after 0x00 "));
    printHex(v2_dwdr(0x00));
    Serial.println();
#endif
    Serial.println(F("done"));
}

void loop()
{
}
