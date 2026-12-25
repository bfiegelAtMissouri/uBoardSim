// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The clearing of an I2C bus by SCL_SP_CONF, with the CONF_UPGATE that ESP-IDF's driver writes after it: I2C0 of an ESP32-C3 or ESP32-C6 on
// GPIO2 (SDA) and GPIO3 (SCL), and the ESP32-C6's low-power I2C on GPIO6 and GPIO7. Nothing is wired; the pads' own pull-ups hold the lines.
#include <Arduino.h>
#include <Wire.h>
#include <soc/gpio_reg.h>
#include <soc/i2c_reg.h>

static String printed;
static uint32_t base;
static int data, clock_;
#define REG(offset) (*(volatile uint32_t *)(base + (offset)))

static void line(const char *format, ...) {
  char text[200];
  va_list list;
  va_start(list, format);
  vsnprintf(text, sizeof text, format, list);
  va_end(list);
  printed += text;
  printed += '\n';
}

static uint32_t at[60];
static uint8_t levels[60];

static void IRAM_ATTR clear(const char *name, uint32_t pulses, bool update) {
  uint32_t start, last, finished = 0;
  int count = 0;
  REG(0x24) = 0xFFFFFFFF;
  portDISABLE_INTERRUPTS();
  last = REG_READ(GPIO_IN_REG);
  start = esp_cpu_get_cycle_count();
  REG(0x80) = pulses << 1 | 1;
  if (update) REG(0x04) |= 1u << 11;
  while (160 * 400 > esp_cpu_get_cycle_count() - start) {
    uint32_t now = REG_READ(GPIO_IN_REG);
    if (0 != ((now ^ last) & (1u << data | 1u << clock_)) && 60 > count) {
      at[count] = esp_cpu_get_cycle_count() - start;
      levels[count++] = (now >> clock_ & 1) << 1 | (now >> data & 1);
      last = now;
    }
    if (0 == finished && 0 == (REG(0x80) & 1)) finished = esp_cpu_get_cycle_count() - start;
  }
  portENABLE_INTERRUPTS();
  line("%s, %lu pulses, CONF_UPGATE %d: %s at %.1f us, SCL_SP_CONF %lx, INT_RAW %lx, SR %lx", name, pulses, update, finished ? "done" : "not done",
       finished / 160.0, REG(0x80), REG(0x20), REG(0x08));
  String text = "  SCL and SDA:";
  for (int n = 0; count > n; ++n) text += " " + String(at[n] / 160.0, 1) + "=" + String(levels[n] >> 1) + String(levels[n] & 1);
  printed += text + "\n";
  REG(0x80) = 0;
  REG(0x04) |= 1u << 11;
}

static void bus(TwoWire &wire, uint32_t registers, int sda, int scl) {
  base = registers;
  data = sda;
  clock_ = scl;
  line("%s, SDA GPIO%d, SCL GPIO%d", &wire == &Wire ? "I2C0" : "LP I2C", sda, scl);
  wire.begin(sda, scl, 100000);
  wire.beginTransmission(0x50);
  line("a write to nobody: %d", wire.endTransmission());
  REG(0x28) = 0;
  clear("idle", 9, false);
  clear("idle", 9, true);
  clear("idle", 0, true);
  clear("idle", 1, true);
  clear("idle", 3, true);
  // START, a byte nobody acknowledges, and END: the controller holds SCL low.
  for (uint32_t pulses : {9u, 2u}) {
    REG(0x18) |= 3u << 12;
    REG(0x18) &= ~(3u << 12);
    REG(0x1C) = 0xA0;
    REG(0x58) = 6u << 11;
    REG(0x5C) = 1u << 11 | 1;
    REG(0x60) = 4u << 11;
    REG(0x04) |= 1u << 11;
    REG(0x04) |= 1u << 5;
    delay(1);
    line("after END: SR %lx, SCL %d, SDA %d", REG(0x08), digitalRead(scl), digitalRead(sda));
    clear("held", pulses, true);
    line("then: SR %lx, SCL %d, SDA %d", REG(0x08), digitalRead(scl), digitalRead(sda));
  }
  REG(0x04) |= 1u << 10;
  wire.beginTransmission(0x50);
  uint32_t start = micros();
  int error = wire.endTransmission();
  line("a write to nobody: %d, %lu us", error, micros() - start);
  wire.end();
}

void setup() {
  Serial.begin(115200);
  setCpuFrequencyMhz(160);
  bus(Wire, REG_I2C_BASE(0), 2, 3);
#if CONFIG_IDF_TARGET_ESP32C6
  bus(Wire1, 0x600B1800, 6, 7);
#endif
}

void loop() {
  delay(1500);
  Serial.println("BusClear");
  Serial.print(printed);
  Serial.println("end");
}
