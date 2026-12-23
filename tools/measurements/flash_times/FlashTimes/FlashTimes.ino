// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Times what a program does to an ESP32's flash: erasing a sector and a 64 KB block, writing, and reading, in the spiffs
// partition of Arduino's default partition table, which this sketch does not otherwise use. Prints the flash chip's JEDEC ID
// and each time in microseconds, over and over, so that the printout can be read at any moment.

#include <Arduino.h>
#include <esp_flash.h>
#include <esp_partition.h>

static uint8_t buffer[4096];
static String report;

static void add(const char *what, uint32_t *times, int count) {
  uint64_t sum = 0;
  uint32_t least = UINT32_MAX, most = 0;
  for (int i = 0; i < count; ++i) {
    sum += times[i];
    least = min(least, times[i]);
    most = max(most, times[i]);
  }
  char line[120];
  snprintf(line, sizeof line, "%s: %lu us (%lu to %lu, %d times)\n", what, (unsigned long)(sum / count), (unsigned long)least, (unsigned long)most, count);
  report += line;
}

void setup() {
  Serial.begin(115200);
  uint32_t id = 0;
  esp_flash_read_id(NULL, &id);
  char line[80];
  snprintf(line, sizeof line, "%s, JEDEC ID %06lX, CPU %lu MHz\n", ESP.getChipModel(), (unsigned long)id, (unsigned long)getCpuFrequencyMhz());
  report = line;
  const esp_partition_t *partition = esp_partition_find_first(ESP_PARTITION_TYPE_DATA, ESP_PARTITION_SUBTYPE_DATA_SPIFFS, NULL);
  if (!partition) {
    report += "no spiffs partition\n";
    return;
  }
  uint32_t at = (partition->address + 0xFFFF) & ~0xFFFFu, times[16];
  for (int i = 0; i < 4096; ++i) buffer[i] = i * 31;
  auto timed = [&](auto action) {
    uint32_t start = micros();
    esp_err_t error = action();
    uint32_t took = micros() - start;
    if (ESP_OK != error) report += "error\n";
    return took;
  };
  times[0] = timed([&] { return esp_flash_erase_region(NULL, at, 0x10000); });
  add("erase 64 KB, first", times, 1);
  for (int i = 0; i < 16; ++i) times[i] = timed([&] { return esp_flash_erase_region(NULL, at + 4096 * i, 4096); });
  add("erase 4 KB, blank", times, 16);
  for (int i = 0; i < 16; ++i) times[i] = timed([&] { return esp_flash_write(NULL, buffer, at + 4096 * i, 4096); });
  add("write 4 KB", times, 16);
  for (int i = 0; i < 16; ++i) times[i] = timed([&] { return esp_flash_read(NULL, buffer, at + 4096 * i, 4096); });
  add("read 4 KB", times, 16);
  for (int i = 0; i < 16; ++i) times[i] = timed([&] { return esp_flash_erase_region(NULL, at + 4096 * i, 4096); });
  add("erase 4 KB, written", times, 16);
  for (int size : {1, 4, 16, 64, 256}) {
    for (int i = 0; i < 8; ++i) times[i] = timed([&] { return esp_flash_write(NULL, buffer, at + 0x2000 * (size > 16) + 0x1000 * (size > 64) + 512 * i + size, size); });
    snprintf(line, sizeof line, "write %d bytes", size);
    add(line, times, 8);
  }
  for (int i = 0; i < 16; ++i) esp_flash_write(NULL, buffer, at + 4096 * i, 4096);
  times[0] = timed([&] { return esp_flash_erase_region(NULL, at, 0x10000); });
  add("erase 64 KB, written", times, 1);
}

void loop() {
  Serial.print(report);
  Serial.println("end");
  delay(3000);
}
