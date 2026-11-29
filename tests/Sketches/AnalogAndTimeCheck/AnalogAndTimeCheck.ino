// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Checks a board with eight analog inputs (the Nano and the Fio) through the Arduino core: on 'r' from Serial (9600
// baud), it prints analogRead of A0 to A7, and millis.
void setup()
{
  Serial.begin(9600);
  pinMode(LED_BUILTIN, OUTPUT);
  digitalWrite(LED_BUILTIN, HIGH);
  Serial.println("READY");
}

void loop()
{
  if (Serial.available() && 'r' == Serial.read()) {
    for (int channel = 0; 8 > channel; ++channel) {
      Serial.print(analogRead(A0 + channel));
      Serial.print(',');
    }
    Serial.println(millis());
  }
}
