// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of a Seeed XIAO ESP32C3's UARTs and I2C on the breadboard, built with the Arduino-ESP32 core. Serial0
// (UART0, which reaches D6 and D7 through the IO MUX) runs at 115200 baud with D6 (TX) wired to D7 (RX); Serial1
// (UART1, through the GPIO matrix) runs at 9600 baud with D2 (TX) wired to D3 (RX); Wire runs on D4 (SDA) and D5
// (SCL) with a BME280 module. On 'b' from Serial (the USB serial port) it sends "uart0" on Serial0 and "uart1" on
// Serial1, reads back what arrived, reads the BME280's chip ID (register 0xD0 at address 0x77), and addresses 0x50,
// where nothing answers, then prints one line:
//   u0=<received>,u1=<received>,id=<chip ID in hex>,write=<endTransmission result>,none=<endTransmission result>
// For a logic analyzer, 'U' sends 0x55 on Serial1 every 10 ms until the next character.
#include <Wire.h>

static String readAll(HardwareSerial &port) {
  String text;
  while (port.available()) {
    text += (char)port.read();
  }
  return text;
}

void setup() {
  Serial.begin(115200);
  Serial0.begin(115200, SERIAL_8N1, D7, D6);
  Serial1.begin(9600, SERIAL_8N1, D3, D2);
  Wire.begin();
}

void loop() {
  static bool pattern = false;
  static unsigned long last = 0;
  if (pattern && millis() - last >= 10) {
    last = millis();
    Serial1.write(0x55);
  }
  if (!Serial.available()) {
    return;
  }
  char command = Serial.read();
  pattern = 'U' == command;
  if ('b' != command) {
    return;
  }
  readAll(Serial0);
  readAll(Serial1);
  Serial0.print("uart0");
  Serial1.print("uart1");
  Serial0.flush();
  Serial1.flush();
  delay(10);
  String u0 = readAll(Serial0);
  String u1 = readAll(Serial1);
  Wire.beginTransmission(0x77);
  Wire.write(0xD0);
  int write = Wire.endTransmission(false);
  int id = -1;
  if (1 == Wire.requestFrom(0x77, 1)) {
    id = Wire.read();
  }
  Wire.beginTransmission(0x50);
  int none = Wire.endTransmission();
  Serial.print("u0=");
  Serial.print(u0);
  Serial.print(",u1=");
  Serial.print(u1);
  Serial.print(",id=");
  Serial.print(id, HEX);
  Serial.print(",write=");
  Serial.print(write);
  Serial.print(",none=");
  Serial.println(none);
}
