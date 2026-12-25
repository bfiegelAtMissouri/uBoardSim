// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The checksum that an ESP32-C3 or S3's SYSTEM block computes over the RTC fast memory (RTC_FASTMEM_CONFIG and RTC_FASTMEM_CRC),
// which ESP-IDF starts before deep sleep: its value and time by address and length, beside the ROM's CRC-32 of the same words.

#include "esp_rom_crc.h"
#include "soc/soc.h"
#include "soc/system_reg.h"

static RTC_NOINIT_ATTR uint32_t words[8];

static void test(int offset, int length)
{
  uint32_t address = (((uint32_t)words - SOC_RTC_DRAM_LOW) >> 2) + offset, config = (uint32_t)length << 20 | address << 9;
  noInterrupts();
  REG_WRITE(SYSTEM_RTC_FASTMEM_CONFIG_REG, config);
  uint32_t from = ESP.getCycleCount();
  REG_WRITE(SYSTEM_RTC_FASTMEM_CONFIG_REG, config | 1u << 8);
  int turns = 0;
  while (0 == (REG_READ(SYSTEM_RTC_FASTMEM_CONFIG_REG) & 1u << 31) && 1000000 > turns) ++turns;
  uint32_t cycles = ESP.getCycleCount() - from, crc = REG_READ(SYSTEM_RTC_FASTMEM_CRC_REG);
  REG_WRITE(SYSTEM_RTC_FASTMEM_CONFIG_REG, config);
  uint32_t after = REG_READ(SYSTEM_RTC_FASTMEM_CONFIG_REG);
  interrupts();
  Serial.printf("word %d, length %d: %08lx, finish %d afterwards; ROM's of %d words %08lx, of %d %08lx\n  # %lu cycles\n", offset, length, (unsigned long)crc, (int)(after >> 31),
    length, (unsigned long)esp_rom_crc32_le(0, (uint8_t *)(words + offset), 4 * length), length + 1, (unsigned long)esp_rom_crc32_le(0, (uint8_t *)(words + offset), 4 * length + 4), (unsigned long)cycles);
}

void setup()
{
  Serial.begin(115200);
  delay(1500);
  Serial.println("RtcCrc");
  Serial.printf("at reset %08lx %08lx\n", (unsigned long)REG_READ(SYSTEM_RTC_FASTMEM_CONFIG_REG), (unsigned long)REG_READ(SYSTEM_RTC_FASTMEM_CRC_REG));
  static const uint32_t values[] = {0, 1, 0x80000000, 0x12345678, 0xFFFFFFFF, 0x9A6D35B1, 0x0F1E2D3C, 0xDEADBEEF};
  for (int n = 0; 8 > n; ++n) words[n] = values[n];
  for (int offset = 0; 8 > offset; ++offset) test(offset, 0);
  test(0, 1), test(2, 1), test(3, 2), test(0, 7);
  uint32_t from = ESP.getCycleCount();
  REG_WRITE(SYSTEM_RTC_FASTMEM_CONFIG_REG, 0x7FFu << 20);
  REG_WRITE(SYSTEM_RTC_FASTMEM_CONFIG_REG, 0x7FFu << 20 | 1u << 8);
  while (0 == (REG_READ(SYSTEM_RTC_FASTMEM_CONFIG_REG) & 1u << 31) && 10000000 > ESP.getCycleCount() - from) {}
  Serial.printf("all of it\n  # %lu cycles\n", (unsigned long)(ESP.getCycleCount() - from));
  Serial.println("end");
}

void loop() { delay(1000); }
