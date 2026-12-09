// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md V2, follow-up: when a compare match flag is set in the cycle the program clears TIFR0, which wins; and when
// a timer released from TSM first counts. Measures on an Arduino Uno (ATmega328P) or an Arduino Mega 2560 with
// nothing wired.
//
// Upload with the Arduino IDE, open the Serial Monitor at 115200 baud, and copy everything it prints.

extern "C" {
uint16_t v2b_clear(uint8_t k, uint8_t ocr0b);
uint8_t v2b_release(uint8_t n, uint8_t cs);
}

static void printHex(uint8_t value)
{
    if (0x10 > value)
    {
        Serial.print('0');
    }
    Serial.print(value, HEX);
}

static void clearRow(uint8_t ocr0b)
{
    Serial.print(F("OCR0B="));
    Serial.print(ocr0b);
    Serial.print(':');
    for (uint8_t k = 0; 13 >= k; ++k)
    {
        uint16_t result = v2b_clear(k, ocr0b);
        Serial.print(' ');
        Serial.print(result & 0x07, HEX);
        Serial.print('@');
        printHex(result >> 8);
    }
    Serial.println();
}

static void releaseRow(const char *label, uint8_t cs, uint8_t last)
{
    Serial.print(label);
    for (uint8_t n = 0; last >= n; ++n)
    {
        Serial.print(' ');
        printHex(v2b_release(n, cs));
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
    Serial.println(F("V2b timer flags on the ATmega2560"));
#else
    Serial.println(F("V2b timer flags on the ATmega328P"));
#endif
    Serial.println(F("CTC, OCR0A 5, clk/1: TIFR0@TCNT0 just after clearing TIFR0 k cycles after the start, k = 0 up"));
    clearRow(0);
    clearRow(2);
    clearRow(5);
    Serial.println(F("TSM release: TCNT0 n cycles after the release, n = 0 up"));
    releaseRow("clk/1:", 1, 6);
    releaseRow("clk/8:", 2, 20);
    Serial.println(F("done"));
}

void loop()
{
}
