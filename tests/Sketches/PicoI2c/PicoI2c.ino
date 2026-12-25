// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Wire on GP4 (SDA) and GP5 (SCL) of a Pico, the controller, and a Pico 2, a target at 0x17, on one bus with other parts. The Pico
// scans the bus, reads register 0xD0 (the chip ID of a BME280) of 0x77, and sends the Pico 2 a text and reads it back in capitals.
// Arduino-Pico 6.5.0.

#include <Wire.h>

const int partner = 0x17;

#if defined(PICO_RP2350)
char text[32];
volatile int length, requests;

void received(int count)
{
    length = 0;
    while (Wire.available() && 31 > length) text[length++] = Wire.read();
    text[length] = 0;
}

void requested()
{
    ++requests;
    for (int i = 0; i < length; ++i) Wire.write(toupper(text[i]));
}

void setup()
{
    Serial.begin(115200);
    Wire.setSDA(4);
    Wire.setSCL(5);
    Wire.begin(partner);
    Wire.onReceive(received);
    Wire.onRequest(requested);
}

void loop()
{
    delay(500);
    Serial.printf("target: \"%s\", %d requests\n", text, requests);
}
#else
void setup()
{
    Serial.begin(115200);
    Wire.setSDA(4);
    Wire.setSCL(5);
    Wire.begin();
    delay(300);
}

void loop()
{
    static bool fast;
    Wire.setClock(fast ? 400000 : 100000);
    Serial.printf("%d kHz:", fast ? 400 : 100);
    fast = !fast;
    for (int address = 8; address < 0x78; ++address)
    {
        Wire.beginTransmission(address);
        if (0 == Wire.endTransmission()) Serial.printf(" 0x%02X", address);
    }
    Wire.beginTransmission(0x77);
    Wire.write(0xD0);
    Wire.endTransmission(false);
    Wire.requestFrom(0x77, 1);
    Serial.printf(", ID 0x%02X", Wire.read());
    Wire.beginTransmission(partner);
    Wire.print("over the wires");
    int result = Wire.endTransmission();
    int count = Wire.requestFrom(partner, 14);
    Serial.printf(", partner %d %d \"", result, count);
    while (Wire.available()) Serial.write(Wire.read());
    Serial.println("\"");
    delay(100);
}
#endif
