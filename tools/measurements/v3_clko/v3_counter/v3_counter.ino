// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Counts the edges on D5 (Timer1's T1 input) while D2 is high, on an Arduino Uno, for ../v3_clko.c: after N + 1 short pulses,
// the long one is mode N. Prints the mode, how long D2 was high, and CLKO's rising edges in that time.

static volatile uint16_t overflows;
ISR(TIMER1_OVF_vect) { ++overflows; }

static uint32_t edges() {
  noInterrupts();
  uint16_t low = TCNT1, high = overflows;
  if (TIFR1 & _BV(TOV1) && low < 0x8000) ++high;
  interrupts();
  return (uint32_t)high << 16 | low;
}

void setup() {
  Serial.begin(115200);
  pinMode(2, INPUT);
  pinMode(5, INPUT);
  TCCR1A = 0;
  TCCR1B = _BV(CS12) | _BV(CS11) | _BV(CS10);  // T1, rising edge
  TIMSK1 = _BV(TOIE1);
}

void loop() {
  static uint8_t pulses;
  while (digitalRead(2)) {}
  while (!digitalRead(2)) {}
  uint32_t start = micros(), before = edges();
  while (digitalRead(2)) {}
  uint32_t length = micros() - start, count = edges() - before;
  if (length < 5000) {
    ++pulses;
    return;
  }
  Serial.print(F("mode "));
  Serial.print(pulses - 1);
  Serial.print(F(": "));
  Serial.print(length);
  Serial.print(F(" us, "));
  Serial.print(count);
  Serial.println(F(" edges"));
  pulses = 0;
}
