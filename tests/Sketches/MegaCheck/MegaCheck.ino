// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Exercises the Arduino Mega 2560's peripherals through the Arduino core: Serial to Serial3, analogRead on A0 to
// A15, analogWrite on Timer/Counter0, 3, 4, and 5, attachInterrupt on INT4 and INT5, a pin change interrupt on A8,
// the EEPROM above 1 KB, and digitalWrite on D22 to D37.
#include <EEPROM.h>

volatile unsigned int risingCount = 0;   // INT4 on D2
volatile unsigned int fallingCount = 0;  // INT5 on D3
volatile unsigned int pcintCount = 0;    // PCINT16 on A8

void onRising() { ++risingCount; }
void onFalling() { ++fallingCount; }

ISR(PCINT2_vect) { ++pcintCount; }

void echo(HardwareSerial &port, int offset)
{
  while (port.available()) {
    int c = port.read();
    port.write((char)(c + offset));
  }
}

void setup()
{
  Serial.begin(115200);
  Serial1.begin(9600);
  Serial2.begin(19200);
  Serial3.begin(57600);
  pinMode(LED_BUILTIN, OUTPUT);
  for (int pin = 22; 37 >= pin; ++pin) {
    pinMode(pin, OUTPUT);
  }
  pinMode(2, INPUT);
  pinMode(3, INPUT);
  attachInterrupt(digitalPinToInterrupt(2), onRising, RISING);
  attachInterrupt(digitalPinToInterrupt(3), onFalling, FALLING);
  PCMSK2 |= _BV(PCINT16);
  PCICR |= _BV(PCIE2);
  analogWrite(5, 64);    // OC3A
  analogWrite(6, 128);   // OC4A
  analogWrite(46, 192);  // OC5A
  analogWrite(13, 32);   // OC0A
  EEPROM.write(4000, 0x5A);
  Serial.println("MEGA READY");
}

void loop()
{
  echo(Serial1, 1);
  echo(Serial2, 2);
  echo(Serial3, 3);
  if (Serial.available()) {
    int command = Serial.read();
    if ('a' == command) {
      for (int channel = 0; 16 > channel; ++channel) {
        Serial.print(analogRead(A0 + channel));
        Serial.print(15 > channel ? ',' : '\n');
      }
    } else if ('i' == command) {
      Serial.print(risingCount);
      Serial.print(',');
      Serial.print(fallingCount);
      Serial.print(',');
      Serial.println(pcintCount);
    } else if ('e' == command) {
      Serial.println(EEPROM.read(4000), HEX);
    } else if ('m' == command) {
      Serial.println(millis());
    } else if ('w' == command) {
      for (int pin = 22; 37 >= pin; ++pin) {
        digitalWrite(pin, 0 == (pin & 1) ? HIGH : LOW);
      }
      Serial.println("WROTE");
    }
  }
}
