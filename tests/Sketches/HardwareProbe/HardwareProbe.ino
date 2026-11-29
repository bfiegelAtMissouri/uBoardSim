// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Measures, on a real Arduino Uno or Mega 2560 with nothing connected, behavior that the datasheet leaves undefined:
//   1. The fuses and lock bits, and what LPM (ELPM on the Mega) reads from the boot loader section, which the
//      Arduino boot loader's lock bits (0x0F) forbid the application to read.
//   2. ADC results right after a reference change (AVCC to the internal 1.1 V and back), converting the 1.1 V
//      bandgap channel. On the Mega also: the differential channel ADC0 - ADC0 at 10x right after a switch from a
//      single-ended channel, before the 125 us settling time.
//   3. Whether changing ACIS1:0 or ACD sets the analog comparator's ACI flag. The comparator compares the bandgap
//      (ACBG) with AIN1, which the sketch drives low or high (D7 on the Uno, D5 on the Mega).
// The sketch drives A0 low, A1 high, and AIN1; leave those pins unconnected. Open the Serial Monitor at 115200 baud,
// press the reset button, and copy everything it prints.

#include <avr/boot.h>
#include <avr/pgmspace.h>

#if defined(__AVR_ATmega2560__)
const uint32_t BOOT_START = 0x3E000;      // BOOTSZ1:0 = 00 (high fuse 0xD8): 4096 words
const uint8_t BANDGAP_MUX = 0x1E;          // MUX5:0 = 011110: 1.1 V
const uint8_t AIN1_PIN = 5;                // PE3
const uint8_t INTERNAL_1V1 = _BV(REFS1);  // REFS1:0 = 10
#else
const uint32_t BOOT_START = 0x7E00;       // BOOTSZ1:0 = 11 (high fuse 0xDE): 256 words
const uint8_t BANDGAP_MUX = 0x0E;          // MUX3:0 = 1110: 1.1 V
const uint8_t AIN1_PIN = 7;                // PD7
const uint8_t INTERNAL_1V1 = _BV(REFS1) | _BV(REFS0);
#endif
const uint8_t AVCC_REFERENCE = _BV(REFS0);

const int SAMPLES = 60;
uint16_t values[SAMPLES];
uint32_t times[SAMPLES];

void PrintHex(uint8_t value)
{
  if (0x10 > value)
  {
    Serial.print('0');
  }
  Serial.print(value, HEX);
}

uint8_t ReadFlash(uint32_t address)
{
#if defined(__AVR_ATmega2560__)
  return pgm_read_byte_far(address);
#else
  return pgm_read_byte((uint16_t)address);
#endif
}

void PrintFlash(const __FlashStringHelper *label, uint32_t start, int count)
{
  Serial.print(label);
  Serial.print(start, HEX);
  Serial.print(':');
  for (int i = 0; count > i; ++i)
  {
    Serial.print(' ');
    PrintHex(ReadFlash(start + i));
  }
  Serial.println();
}

void ProbeFlash()
{
  cli();
  uint8_t low = boot_lock_fuse_bits_get(GET_LOW_FUSE_BITS);
  uint8_t high = boot_lock_fuse_bits_get(GET_HIGH_FUSE_BITS);
  uint8_t extended = boot_lock_fuse_bits_get(GET_EXTENDED_FUSE_BITS);
  uint8_t lock = boot_lock_fuse_bits_get(GET_LOCK_BITS);
  sei();
  const uint8_t fuses[] = {low, high, extended, lock};
  Serial.print(F("fuses low high extended lock:"));
  for (uint8_t value : fuses)
  {
    Serial.print(' ');
    PrintHex(value);
  }
  Serial.println();
  PrintFlash(F("flash app 0x"), 0, 16);
  PrintFlash(F("flash boot 0x"), BOOT_START, 32);
  PrintFlash(F("flash boot end 0x"), BOOT_START + 0x100 - 16, 16);
}

uint16_t Convert()
{
  ADCSRA |= _BV(ADSC);
  while (ADCSRA & _BV(ADSC))
  {
  }
  return ADC;
}

void SetChannel(uint8_t reference, uint8_t mux)
{
#if defined(__AVR_ATmega2560__)
  ADCSRB = (ADCSRB & ~_BV(MUX5)) | ((mux & 0x20) ? _BV(MUX5) : 0);
#endif
  ADMUX = reference | (mux & 0x1F);
}

void RecordConversions()
{
  for (int i = 0; SAMPLES > i; ++i)
  {
    times[i] = micros();
    values[i] = Convert();
  }
}

void PrintConversions(const __FlashStringHelper *label, uint32_t start, bool isSigned)
{
  Serial.print(label);
  Serial.print(F(" (us after the change: result)"));
  for (int i = 0; SAMPLES > i; ++i)
  {
    Serial.print(0 == i % 6 ? F("\n  ") : F("  "));
    Serial.print(times[i] - start);
    Serial.print(':');
    if (isSigned)
    {
      Serial.print((int16_t)(values[i] << 6) >> 6);
    }
    else
    {
      Serial.print(values[i]);
    }
  }
  Serial.println();
}

void PrintLater(const __FlashStringHelper *label, uint32_t start)
{
  Serial.print(label);
  const uint16_t marks[] = {20, 50, 100, 200, 500};
  Serial.print(F(" later (ms after the change: result):"));
  for (uint16_t ms : marks)
  {
    while (millis() - start / 1000 < ms)
    {
    }
    Serial.print(' ');
    Serial.print(ms);
    Serial.print(':');
    Serial.print(Convert());
  }
  Serial.println();
}

void ProbeReferenceChange()
{
  ADCSRA = _BV(ADEN) | _BV(ADPS2) | _BV(ADPS1) | _BV(ADPS0); // ADC clock 125 kHz
  SetChannel(AVCC_REFERENCE, BANDGAP_MUX);
  delay(500);
  Convert();
  Serial.print(F("adc bandgap with AVCC, settled: "));
  Serial.println(Convert());

  uint32_t start = micros();
  SetChannel(INTERNAL_1V1, BANDGAP_MUX);
  RecordConversions();
  PrintConversions(F("adc AVCC to 1.1 V"), start, false);
  PrintLater(F("adc AVCC to 1.1 V"), start);

  delay(500);
  start = micros();
  SetChannel(AVCC_REFERENCE, BANDGAP_MUX);
  RecordConversions();
  PrintConversions(F("adc 1.1 V to AVCC"), start, false);
  PrintLater(F("adc 1.1 V to AVCC"), start);
}

#if defined(__AVR_ATmega2560__)
void ProbeDifferential()
{
  const uint8_t A1_SINGLE = 0x01;          // ADC1, driven high
  const uint8_t ADC0_ADC0_10X = 0x08;      // MUX5:0 = 001000, A0 driven low
  for (int repeat = 0; 2 > repeat; ++repeat)
  {
    SetChannel(AVCC_REFERENCE, A1_SINGLE);
    delay(50);
    Convert();
    uint32_t start = micros();
    SetChannel(AVCC_REFERENCE, ADC0_ADC0_10X);
    RecordConversions();
    PrintConversions(F("adc A1 single to ADC0-ADC0 10x"), start, true);
  }
  // Starting the conversion 125 us after the change instead of at once.
  SetChannel(AVCC_REFERENCE, A1_SINGLE);
  delay(50);
  Convert();
  uint32_t start = micros();
  SetChannel(AVCC_REFERENCE, ADC0_ADC0_10X);
  delayMicroseconds(125);
  RecordConversions();
  PrintConversions(F("adc A1 single to ADC0-ADC0 10x, first conversion after 125 us"), start, true);
}
#endif

// ACSR bits are the same on both chips.
const uint8_t MODE_NAMES[] = {0, 2, 3}; // ACIS1:0: toggle, falling, rising

bool AciAfter(uint8_t value)
{
  ACSR = value;
  delayMicroseconds(20);
  return 0 != (ACSR & _BV(ACI));
}

void ClearAci(uint8_t value)
{
  ACSR = value | _BV(ACI);
  delayMicroseconds(20);
}

void ProbeComparator()
{
  ADCSRB &= ~_BV(ACME); // AIN1 is the negative input
  pinMode(AIN1_PIN, OUTPUT);
  for (uint8_t level = 0; 2 > level; ++level)
  {
    digitalWrite(AIN1_PIN, level);
    ACSR = _BV(ACBG);
    delay(10);
    ClearAci(_BV(ACBG));
    Serial.print(F("comparator AIN1 "));
    Serial.print(level ? F("high") : F("low"));
    Serial.print(F(": ACO "));
    Serial.println(0 != (ACSR & _BV(ACO)));
    Serial.print(F("  ACIS change from-to: ACI"));
    for (uint8_t from : MODE_NAMES)
    {
      for (uint8_t to : MODE_NAMES)
      {
        if (from == to)
        {
          continue;
        }
        ACSR = _BV(ACBG) | from;
        delayMicroseconds(20);
        ClearAci(_BV(ACBG) | from);
        bool before = 0 != (ACSR & _BV(ACI));
        bool after = AciAfter(_BV(ACBG) | to);
        Serial.print(F("  "));
        Serial.print(from);
        Serial.print('-');
        Serial.print(to);
        Serial.print(':');
        Serial.print(before);
        Serial.print(after);
      }
    }
    Serial.println();
    Serial.print(F("  ACD in mode: ACI after ACD=1, ACO while ACD=1, ACI after ACD=0"));
    for (uint8_t mode : MODE_NAMES)
    {
      ACSR = _BV(ACBG) | mode;
      delay(2);
      ClearAci(_BV(ACBG) | mode);
      bool off = AciAfter(_BV(ACD) | _BV(ACBG) | mode);
      bool output = 0 != (ACSR & _BV(ACO));
      ClearAci(_BV(ACD) | _BV(ACBG) | mode);
      bool on = AciAfter(_BV(ACBG) | mode);
      Serial.print(F("  "));
      Serial.print(mode);
      Serial.print(':');
      Serial.print(off);
      Serial.print(output);
      Serial.print(on);
    }
    Serial.println();
  }
  // A check that the comparator sees the pin: in toggle mode, changing AIN1 sets ACI.
  ACSR = _BV(ACBG);
  digitalWrite(AIN1_PIN, LOW);
  delay(2);
  ClearAci(_BV(ACBG));
  digitalWrite(AIN1_PIN, HIGH);
  delayMicroseconds(20);
  Serial.print(F("comparator check: ACI after AIN1 low to high in toggle mode: "));
  Serial.println(0 != (ACSR & _BV(ACI)));
  pinMode(AIN1_PIN, INPUT);
}

void setup()
{
  Serial.begin(115200);
  delay(2000);
  Serial.println(F("HardwareProbe 1"));
#if defined(__AVR_ATmega2560__)
  Serial.println(F("board: Mega 2560"));
#else
  Serial.println(F("board: Uno"));
#endif
  pinMode(A0, OUTPUT);
  digitalWrite(A0, LOW);
  pinMode(A1, OUTPUT);
  digitalWrite(A1, HIGH);
  ProbeFlash();
  ProbeReferenceChange();
#if defined(__AVR_ATmega2560__)
  ProbeDifferential();
#endif
  ProbeComparator();
  Serial.println(F("done"));
}

void loop()
{
}
