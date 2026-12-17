// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of a Raspberry Pi Pico or Pico 2 on the breadboard, built with the Arduino-Pico core: GP15 drives an LED,
// changing every 50 ms; GP16 is high while a pushbutton pulls GP14 (with its pull-up on) low; and 'r' on Serial (the
// USB serial port) prints analogRead(A0) at 12 bits and millis().
void setup() {
  Serial.begin(115200);
  pinMode(15, OUTPUT);
  pinMode(14, INPUT_PULLUP);
  pinMode(16, OUTPUT);
  analogReadResolution(12);
}

void loop() {
  static unsigned long last = 0;
  static bool on = false;
  if (millis() - last >= 50) {
    last += 50;
    on = !on;
    digitalWrite(15, on);
  }
  digitalWrite(16, !digitalRead(14));
  if (Serial.available() && 'r' == Serial.read()) {
    Serial.print(analogRead(A0));
    Serial.print(',');
    Serial.println(millis());
  }
}
