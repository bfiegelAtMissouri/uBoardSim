// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// A check of the Adafruit Feather ESP32-S3 TFT's and Reverse TFT's UARTs and I2C, built with the Arduino-ESP32 core
// (Hardware CDC on boot: CDCOnBoot=cdc, USBMode=hwcdc). Serial is the USB port.
// 'b', with TX wired to RX, D6 wired to D5, and a BME280 module on SCL and SDA: Serial1 (UART1, RX and TX) at 115200
// baud and Serial2 (UART2, RX on D5, TX on D6) at 9600 baud send "uart1" and "uart2"; what arrived, the BME280's chip ID
// (register 0xD0 at address 0x77), and the result of addressing 0x50, where nothing answers, print as
//   u1=<received>,u2=<received>,id=<chip ID in hex>,write=<endTransmission result>,none=<endTransmission result>
// 'm', with nothing wired: UART1's pins and a floating RX, UART1's TX read back by its own receiver through the GPIO
// matrix with the time ten bytes take at two baud rates, and the time of reads of the board's MAX17048 fuel gauge
// (address 0x36, register 0x08, two bytes) and of an address nothing answers at two I2C clocks, with the controller's
// timing registers. Registers: ESP32-S3 TRM, GPIO matrix, IO MUX, and I2C chapters.
#include <Wire.h>

static const int FreeRx = 5, FreeTx = 6; // D5 and D6
static const uint32_t GpioBase = 0x60004000, IoMuxBase = 0x60009000, I2c0Base = 0x60013000;
static const int Uart1Signal = 15;
static volatile uint32_t &Reg(uint32_t address) { return *(volatile uint32_t *)address; }

static String ReadAll(HardwareSerial &port) {
  String text;
  while (port.available()) {
    text += (char)port.read();
  }
  return text;
}

static void Wired() {
  Serial1.begin(115200, SERIAL_8N1, RX, TX);
  Serial2.begin(9600, SERIAL_8N1, FreeRx, FreeTx);
  delay(5);
  ReadAll(Serial1);
  ReadAll(Serial2);
  Serial1.print("uart1");
  Serial2.print("uart2");
  Serial1.flush();
  Serial2.flush();
  delay(10);
  String u1 = ReadAll(Serial1), u2 = ReadAll(Serial2);
  Serial1.end();
  Serial2.end();
  Wire.begin();
  Wire.beginTransmission(0x77);
  Wire.write(0xD0);
  int write = Wire.endTransmission(false);
  int id = -1;
  if (1 == Wire.requestFrom(0x77, 1)) {
    id = Wire.read();
  }
  Wire.beginTransmission(0x50);
  int none = Wire.endTransmission();
  Serial.printf("u1=%s,u2=%s,id=%X,write=%d,none=%d\n", u1.c_str(), u2.c_str(), id, write, none);
}

static void MeasureUart(uint32_t baud) {
  Serial1.begin(baud, SERIAL_8N1, FreeRx, FreeTx);
  delay(20);
  int floating = Serial1.available();
  ReadAll(Serial1);
  Serial.printf("uart %lu: rx IO_MUX=0x%04lX level=%d bytes=%d, tx IO_MUX=0x%04lX OUT_SEL=0x%03lX, IN_SEL=0x%02lX\n",
                (unsigned long)baud, (unsigned long)Reg(IoMuxBase + 4 + 4 * FreeRx),
                (int)(1 & (Reg(GpioBase + 0x3C) >> FreeRx)), floating, (unsigned long)Reg(IoMuxBase + 4 + 4 * FreeTx),
                (unsigned long)Reg(GpioBase + 0x554 + 4 * FreeTx),
                (unsigned long)Reg(GpioBase + 0x154 + 4 * Uart1Signal));
  // U1RXD from the TX pin, whose input is enabled.
  Reg(IoMuxBase + 4 + 4 * FreeTx) |= 1 << 9;
  Reg(GpioBase + 0x154 + 4 * Uart1Signal) = 0x80 | FreeTx;
  delay(5);
  ReadAll(Serial1);
  uint32_t start = micros();
  Serial1.print("0123456789");
  Serial1.flush();
  uint32_t sent = micros() - start;
  delay(20);
  String back = ReadAll(Serial1);
  Serial.printf("uart %lu: ten bytes sent in %lu us, back=%s\n", (unsigned long)baud, (unsigned long)sent, back.c_str());
  Serial1.end();
}

static void MeasureI2c(uint32_t clock) {
  Wire.begin(SDA, SCL, clock);
  Wire.setClock(clock);
  for (int pass = 0; 2 > pass; ++pass) { // the first pass fills the instruction cache
    uint32_t start = micros();
    Wire.beginTransmission(0x36);
    Wire.write(0x08);
    int write = Wire.endTransmission();
    uint32_t wrote = micros() - start;
    start = micros();
    int count = Wire.requestFrom(0x36, 2);
    uint32_t read = micros() - start;
    int high = Wire.read(), low = Wire.read();
    start = micros();
    Wire.beginTransmission(0x50);
    int none = Wire.endTransmission();
    uint32_t refused = micros() - start;
    if (0 == pass) continue;
    Serial.printf("i2c %lu: write=%d in %lu us, read=%d (%02X %02X) in %lu us, none=%d in %lu us\n",
                  (unsigned long)clock, write, (unsigned long)wrote, count, high & 255, low & 255, (unsigned long)read,
                  none, (unsigned long)refused);
  }
  Serial.printf("i2c %lu: SDA IO_MUX=0x%04lX PIN=0x%lX, LOW=%lu HIGH=0x%lX HOLD=%lu SAMPLE=%lu START=%lu,%lu STOP=%lu,%lu CLK=0x%lX\n",
                (unsigned long)clock, (unsigned long)Reg(IoMuxBase + 4 + 4 * SDA),
                (unsigned long)Reg(GpioBase + 0x74 + 4 * SDA), (unsigned long)Reg(I2c0Base),
                (unsigned long)Reg(I2c0Base + 0x38), (unsigned long)Reg(I2c0Base + 0x30), (unsigned long)Reg(I2c0Base + 0x34),
                (unsigned long)Reg(I2c0Base + 0x40), (unsigned long)Reg(I2c0Base + 0x44), (unsigned long)Reg(I2c0Base + 0x48),
                (unsigned long)Reg(I2c0Base + 0x4C), (unsigned long)Reg(I2c0Base + 0x54));
  Wire.end();
}

static void Measure() {
  Serial.println("== feather_bus");
  MeasureUart(9600);
  MeasureUart(115200);
  MeasureI2c(100000);
  MeasureI2c(400000);
  Serial.println("== end");
}

void setup() { Serial.begin(115200); }

void loop() {
  if (!Serial.available()) {
    return;
  }
  char command = Serial.read();
  if ('b' == command) Wired();
  if ('m' == command) Measure();
}
