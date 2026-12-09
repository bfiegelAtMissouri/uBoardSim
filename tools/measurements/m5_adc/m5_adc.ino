// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// GAPS.md M5: whether a conversion's timing depends on the phase of the ADC clock when the program starts it, for the
// first conversion after ADEN and for a later one, at ADC prescalers 2, 8, and 128. Measures on an Arduino Uno
// (ATmega328P) or an Arduino Mega 2560 with nothing wired (the ADC converts whatever channel 0 reads).
//
// Upload with the Arduino IDE, open the Serial Monitor at 115200 baud, and copy everything it prints.

extern "C" uint32_t m5_convert(uint8_t adps, uint8_t d, uint8_t second);

// Prints, for each d, the conversion's start and the interrupt's TCNT1 as start/end in decimal.
static void row(const char *label, uint8_t adps, uint8_t second, uint8_t step, uint8_t last)
{
    Serial.print(label);
    for (uint16_t d = 0; last >= d; d += step)
    {
        Serial.flush();
        uint32_t result = m5_convert(adps, (uint8_t)d, second);
        Serial.print(' ');
        Serial.print((uint16_t)(result & 0xFFFF));
        Serial.print('/');
        Serial.print((uint16_t)(result >> 16));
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
    Serial.println(F("M5 ADC clock phase on the ATmega2560"));
#else
    Serial.println(F("M5 ADC clock phase on the ATmega328P"));
#endif
    Serial.println(F("TCNT1 at the start (ADSC write) / at the ADC interrupt, for d = 0 up; ADEN at TCNT1 about 2"));
    row("first /2:", 1, 0, 1, 5);
    row("first /8:", 3, 0, 1, 17);
    row("first /128:", 7, 0, 9, 135);
    row("second /2:", 1, 1, 1, 5);
    row("second /8:", 3, 1, 1, 17);
    row("second /128:", 7, 1, 9, 135);
    ADCSRA = (1 << ADEN) | 7;
    Serial.println(F("done"));
}

void loop()
{
}
