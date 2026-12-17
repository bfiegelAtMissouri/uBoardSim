// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of a Seeed XIAO ESP32C3 on the breadboard, built with the Arduino-ESP32 core: D10 drives an LED, changing
// every 50 ms; D7 is high while a pushbutton pulls D6 (with its pull-up on) low; D5 makes 1 kHz PWM at 25 percent
// duty with analogWrite; and 'r' on Serial (the USB serial port) prints analogRead(A0) and millis().
void setup() {
  Serial.begin(115200);
  pinMode(D10, OUTPUT);
  pinMode(D6, INPUT_PULLUP);
  pinMode(D7, OUTPUT);
  analogWriteFrequency(D5, 1000);
  analogWrite(D5, 64);
}

void loop() {
  static unsigned long last = 0;
  static bool on = false;
  if (millis() - last >= 50) {
    last += 50;
    on = !on;
    digitalWrite(D10, on);
  }
  digitalWrite(D7, !digitalRead(D6));
  if (Serial.available() && 'r' == Serial.read()) {
    Serial.print(analogRead(A0));
    Serial.print(',');
    Serial.println(millis());
  }
}
