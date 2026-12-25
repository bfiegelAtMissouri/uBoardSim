// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of a bare ESP32-S3, C3, or C6 on the breadboard, built for Espressif's development modules with the Arduino-ESP32 core: GPIO10
// drives an LED, changing every 50 ms, and an r on Serial prints analogReadMilliVolts(GPIO3), the flash's size in bytes, and millis().
static const int Led = 10, Analog = 3;

void setup() {
  Serial.begin(115200);
  pinMode(Led, OUTPUT);
}

void loop() {
  static unsigned long changed = 0;
  if (50 <= millis() - changed) {
    changed += 50;
    digitalWrite(Led, !digitalRead(Led));
  }
  if ('r' == Serial.read()) Serial.printf("%d,%u,%lu\n", (int)analogReadMilliVolts(Analog), (unsigned)ESP.getFlashChipSize(), millis());
}
