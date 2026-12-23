// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of an Arduino Nano ESP32 on the breadboard, built with the Arduino-ESP32 core and the board's default options
// (USB mode "Normal mode (TinyUSB)", pin numbering "By Arduino pin"): D2 drives an LED, changing every 50 ms; D4 is high
// while a pushbutton pulls D3 (with its pull-up on) low; D5 makes 1 kHz PWM at 25 percent duty with analogWrite; B0 (LED_RED)
// and B1 (LED_GREEN) are left as inputs. Letters on Serial, the USB port:
//   r  prints analogRead(A0) and millis()
//   i  prints a BME280's chip ID, read with Wire on A4 (SDA) and A5 (SCL)
//   s  sends a byte with SPI and prints what comes back (D11 wired to D12)
//   u  sends text on Serial0 (D1, TX) and prints what comes back on D0 (RX)
//   l  lights LED_BUILTIN and the RGB LED's blue; o puts them out
//   b  prints the levels of B0 and B1
#include <SPI.h>
#include <Wire.h>

void setup() {
  Serial.begin(115200);
  Serial0.begin(9600);
  pinMode(D2, OUTPUT);
  pinMode(D3, INPUT_PULLUP);
  pinMode(D4, OUTPUT);
  analogWriteFrequency(D5, 1000);
  analogWrite(D5, 64);
  pinMode(LED_RED, INPUT);
  pinMode(LED_GREEN, INPUT);
}

static int ChipId() {
  Wire.begin();
  Wire.beginTransmission(0x77);
  Wire.write(0xD0);
  if (0 != Wire.endTransmission(false) || 1 != Wire.requestFrom(0x77, 1)) return -1;
  return Wire.read();
}

static int SpiLoop(int value) {
  SPI.begin();
  SPI.beginTransaction(SPISettings(1000000, MSBFIRST, SPI_MODE0));
  int back = SPI.transfer(value);
  SPI.endTransaction();
  SPI.end();
  return back;
}

static String UartLoop() {
  while (Serial0.available()) Serial0.read();
  Serial0.print("nano\n");
  return Serial0.readStringUntil('\n');
}

// The RGB LED's colors light when their pins are low.
static void Lights(bool lit) {
  pinMode(LED_BUILTIN, OUTPUT);
  digitalWrite(LED_BUILTIN, lit);
  pinMode(LED_BLUE, OUTPUT);
  digitalWrite(LED_BLUE, !lit);
  Serial.println(lit ? "l" : "o");
}

void loop() {
  static unsigned long last = millis();
  static bool on = false;
  if (millis() - last >= 50) {
    last += 50;
    on = !on;
    digitalWrite(D2, on);
  }
  digitalWrite(D4, !digitalRead(D3));
  if (!Serial.available()) return;
  switch (Serial.read()) {
    case 'r': Serial.printf("r %d,%lu\n", analogRead(A0), millis()); break;
    case 'i': Serial.printf("i %02x\n", ChipId()); break;
    case 's': Serial.printf("s %02x\n", SpiLoop(0xA5)); break;
    case 'u': Serial.printf("u %s\n", UartLoop().c_str()); break;
    case 'b': Serial.printf("b %d%d\n", digitalRead(LED_RED), digitalRead(LED_GREEN)); break;
    case 'l': Lights(true); break;
    case 'o': Lights(false); break;
  }
}
