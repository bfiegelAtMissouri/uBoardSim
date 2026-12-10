// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Exercises Adafruit's DRV2605L haptic motor driver breakout (product 2305) with an ERM motor, on an Arduino Uno, with
// the Adafruit_DRV2605 library: VIN to 5V, GND to GND, SDA to A4, SCL to A5, IN to D2. It prints to the Serial
// Monitor at 115200 baud, so the same sketch can be run on the bench and in the simulator and the output compared.
//   1. STATUS (0xE0 for a DRV2605L: DEVICE_ID 7) and MODE after begin().
//   2. A strong click (effect 1) by go(), and how long GO stays set.
//   3. Real-time playback at 0x40 (half drive), then off.
//   4. The external edge trigger: a pulse on IN plays a Strong Buzz (effect 14); how long GO stays set.

#include <Wire.h>
#include <Adafruit_DRV2605.h>

const uint8_t TRIGGER_PIN = 2;
const uint8_t GO_REGISTER = 0x0C;

Adafruit_DRV2605 haptic;

uint8_t readRegister(uint8_t reg) {
  Wire.beginTransmission(DRV2605_ADDR);
  Wire.write(reg);
  Wire.endTransmission(false);
  Wire.requestFrom((uint8_t)DRV2605_ADDR, (uint8_t)1);
  return Wire.read();
}

// Waits for GO to clear, up to two seconds; returns how long it took in milliseconds.
unsigned long waitForGo() {
  unsigned long start = millis();
  while (0 != (readRegister(GO_REGISTER) & 0x01) && 2000 > millis() - start) {
  }
  return millis() - start;
}

void setup() {
  Serial.begin(115200);
  pinMode(TRIGGER_PIN, OUTPUT);
  digitalWrite(TRIGGER_PIN, LOW);
  Wire.begin();
  Serial.print("STATUS 0x");
  Serial.println(readRegister(DRV2605_REG_STATUS), HEX);
  if (!haptic.begin()) {
    Serial.println("DRV2605 not found");
    while (true) {
    }
  }
  Serial.print("MODE 0x");
  Serial.println(readRegister(DRV2605_REG_MODE), HEX);

  haptic.selectLibrary(1);
  haptic.setMode(DRV2605_MODE_INTTRIG);
  haptic.setWaveform(0, 1);
  haptic.setWaveform(1, 0);
  haptic.go();
  Serial.print("click GO ms ");
  Serial.println(waitForGo());

  haptic.setMode(DRV2605_MODE_REALTIME);
  haptic.setRealtimeValue(0x40);
  delay(500);
  haptic.setRealtimeValue(0x00);
  Serial.println("RTP done");

  haptic.setWaveform(0, 14);
  haptic.setWaveform(1, 0);
  haptic.setMode(DRV2605_MODE_EXTTRIGEDGE);
  digitalWrite(TRIGGER_PIN, HIGH);
  delayMicroseconds(10);
  digitalWrite(TRIGGER_PIN, LOW);
  Serial.print("edge GO ms ");
  Serial.println(waitForGo());
  Serial.println("done");
}

void loop() {
}
