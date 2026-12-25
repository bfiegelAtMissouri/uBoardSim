// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// SPI between two boards: a Pico, the controller, and a Pico 2, a device. Wire GP17 (CS) to GP17, GP18 (SCK) to GP18, the Pico's GP19
// (TX) to the Pico 2's GP16 (RX), the Pico 2's GP19 (TX) to the Pico's GP16 (RX), and GND to GND. The Pico sends 14 characters with
// CS low throughout, in mode 1 (in mode 0 the device takes one character for each fall of CS), and prints what comes back.
// Arduino-Pico 6.5.0.

#if defined(PICO_RP2350)
#include <SPISlave.h>

const char answer[] = "FROM A PICO 2.";
char text[64];
volatile unsigned length;

void received(uint8_t *data, size_t count)
{
    for (size_t i = 0; i < count && sizeof text - 1 > length; ++i) text[length++] = data[i];
}

void sent() { SPISlave.setData((const uint8_t *)answer, sizeof answer - 1); }

void setup()
{
    Serial.begin(115200);
    SPISlave.setRX(16);
    SPISlave.setCS(17);
    SPISlave.setSCK(18);
    SPISlave.setTX(19);
    SPISlave.onDataRecv(received);
    SPISlave.onDataSent(sent);
    SPISlave.begin(SPISettings(1000000, MSBFIRST, SPI_MODE1));
}

void loop()
{
    delay(500);
    Serial.printf("device: \"%s\"\n", text);
}
#else
#include <SPI.h>

void setup()
{
    Serial.begin(115200);
    SPI.setRX(16);
    SPI.setSCK(18);
    SPI.setTX(19);
    pinMode(17, OUTPUT);
    digitalWrite(17, HIGH);
    SPI.begin();
    delay(300);
}

void loop()
{
    char text[] = "over the wires";
    SPI.beginTransaction(SPISettings(1000000, MSBFIRST, SPI_MODE1));
    digitalWrite(17, LOW);
    SPI.transfer(text, sizeof text - 1);
    digitalWrite(17, HIGH);
    SPI.endTransaction();
    Serial.printf("controller: \"%s\"\n", text);
    delay(200);
}
#endif
