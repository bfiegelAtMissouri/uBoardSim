// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Exercises the Arduino Nano Every through its Arduino core: Serial (the USB port) and Serial1 (D0 and D1), analogRead on
// A0 to A7, analogWrite on TCA0 and TCB0, attachInterrupt on D2 and D3, digitalWrite through the ATmega328P's register names,
// SPI, Wire, EEPROM, tone, micros, and delay.
#include <EEPROM.h>
#include <SPI.h>
#include <Wire.h>

volatile unsigned int risingCount = 0;   // D2
volatile unsigned int fallingCount = 0;  // D3

void onRising() { ++risingCount; }
void onFalling() { ++fallingCount; }

void setup()
{
  Serial.begin(115200);
  Serial1.begin(9600);
  pinMode(LED_BUILTIN, OUTPUT);
  pinMode(2, INPUT_PULLUP);
  pinMode(3, INPUT_PULLUP);
  pinMode(7, OUTPUT);
  attachInterrupt(digitalPinToInterrupt(2), onRising, RISING);
  attachInterrupt(digitalPinToInterrupt(3), onFalling, FALLING);
  analogWrite(9, 64);   // TCA0
  analogWrite(6, 192);  // TCB0
  EEPROM.write(200, 0x5A);
  Serial.println("NANO EVERY READY");
}

void loop()
{
  if (Serial1.available()) {
    Serial1.write((char)(Serial1.read() + 1));
  }
  if (!Serial.available()) {
    return;
  }
  switch (Serial.read()) {
    case 'a':
      for (int channel = 0; 8 > channel; ++channel) {
        Serial.print(analogRead(A0 + channel));
        Serial.print(7 > channel ? ',' : '\n');
      }
      break;
    case 'i':
      Serial.print(risingCount);
      Serial.print(',');
      Serial.println(fallingCount);
      break;
    case 'e':
      Serial.println(EEPROM.read(200), HEX);
      break;
    case 'm':
      Serial.println(millis());
      break;
    case 'd': {
      digitalWrite(7, HIGH);
      unsigned long start = micros();
      delay(20);
      unsigned long taken = micros() - start;
      digitalWrite(7, LOW);
      Serial.println(taken);
      break;
    }
    case 'l':
      PORTB |= 0x20;  // D13, as on an ATmega328P
      Serial.println("LIT");
      break;
    case 's':
      SPI.begin();
      SPI.beginTransaction(SPISettings(4000000, MSBFIRST, SPI_MODE0));
      Serial.println(SPI.transfer(0xA7), HEX);
      SPI.endTransaction();
      SPI.end();
      break;
    case 'w':
      Wire.begin();
      for (int address = 8; 0x78 > address; ++address) {
        Wire.beginTransmission(address);
        if (0 == Wire.endTransmission()) {
          Serial.print(address, HEX);
          Serial.print(' ');
        }
      }
      Serial.println("SCANNED");
      break;
    case 't':
      tone(4, 1000, 50);
      Serial.println("TONE");
      break;
  }
}
