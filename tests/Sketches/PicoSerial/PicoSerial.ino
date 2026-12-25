// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Serial2 on GP4 (TX) and GP5 (RX) between two Picos, or between two boards of this kind: each sends a line a tenth of a second and
// shows on USB the lines it receives. Arduino-Pico 6.5.0.

void setup()
{
    Serial.begin(115200);
    Serial2.setTX(4);
    Serial2.setRX(5);
    Serial2.begin(115200);
}

void loop()
{
    static uint32_t sent, last;
    if (100 <= millis() - last)
    {
        last = millis();
        Serial2.printf("line %lu of the serial link\n", (unsigned long)++sent);
    }
    while (Serial2.available()) Serial.write(Serial2.read());
}
