// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// The slave and receiver sides of a classic ESP32's serial peripherals with ESP-IDF's drivers, each beside its master on the same chip.
// Board: ESP32 Dev Module (esp32:esp32:esp32). Wires, for a DevKit: GPIO14 to GPIO18, 12 to 19, 13 to 23, and 15 to 5 for SPI.
//
// Prints a line for each check, "name: result", and "Done." at the end.

#include <Arduino.h>
#include <driver/spi_master.h>
#include <driver/spi_slave.h>

static void printBytes(const char *name, const uint8_t *bytes, size_t count) {
  Serial.printf("%s:", name);
  for (size_t i = 0; count > i; ++i) Serial.printf(" %02X", bytes[i]);
  Serial.println();
}

// SPI2 as the master and SPI3 as the slave.
static void checkSpi(int mode, bool dma, size_t length) {
  spi_bus_config_t masterBus = {};
  masterBus.sclk_io_num = 14;
  masterBus.miso_io_num = 12;
  masterBus.mosi_io_num = 13;
  masterBus.quadwp_io_num = masterBus.quadhd_io_num = -1;
  spi_bus_config_t slaveBus = masterBus;
  slaveBus.sclk_io_num = 18;
  slaveBus.miso_io_num = 19;
  slaveBus.mosi_io_num = 23;
  spi_slave_interface_config_t slave = {};
  slave.mode = mode;
  slave.spics_io_num = 5;
  slave.queue_size = 2;
  ESP_ERROR_CHECK(spi_slave_initialize(SPI3_HOST, &slaveBus, &slave, dma ? SPI_DMA_CH_AUTO : SPI_DMA_DISABLED));
  ESP_ERROR_CHECK(spi_bus_initialize(SPI2_HOST, &masterBus, dma ? SPI_DMA_CH_AUTO : SPI_DMA_DISABLED));
  spi_device_interface_config_t device = {};
  device.mode = mode;
  device.clock_speed_hz = 1000000;
  device.spics_io_num = 15;
  device.queue_size = 1;
  device.cs_ena_pretrans = 1;
  device.cs_ena_posttrans = 1;
  spi_device_handle_t handle;
  ESP_ERROR_CHECK(spi_bus_add_device(SPI2_HOST, &device, &handle));

  WORD_ALIGNED_ATTR DMA_ATTR static uint8_t toSlave[256], toMaster[256], atSlave[256], atMaster[256];
  for (int round = 0; 2 > round; ++round) {
    for (size_t i = 0; sizeof(toSlave) > i; ++i) {
      toSlave[i] = 0x11 * round + 3 * i + 1;
      toMaster[i] = 0xF0 - 5 * i - round;
      atSlave[i] = atMaster[i] = 0;
    }
    spi_slave_transaction_t answer = {};
    answer.length = 8 * length;
    answer.tx_buffer = toMaster;
    answer.rx_buffer = atSlave;
    ESP_ERROR_CHECK(spi_slave_queue_trans(SPI3_HOST, &answer, portMAX_DELAY));
    delay(1);
    spi_transaction_t question = {};
    question.length = 8 * length;
    question.tx_buffer = toSlave;
    question.rx_buffer = atMaster;
    ESP_ERROR_CHECK(spi_device_transmit(handle, &question));
    spi_slave_transaction_t *finished = nullptr;
    esp_err_t result = spi_slave_get_trans_result(SPI3_HOST, &finished, pdMS_TO_TICKS(100));
    Serial.printf("SPI mode %d %s, %u bytes: %s, %u bits, slave %s, master %s\n", mode, dma ? "DMA" : "buffer", (unsigned)length,
                  esp_err_to_name(result), (unsigned)answer.trans_len, memcmp(toSlave, atSlave, length) ? "WRONG" : "right",
                  memcmp(toMaster, atMaster, length) ? "WRONG" : "right");
    if (0 == round) printBytes("  at the slave", atSlave, 8);
    if (0 == round) printBytes("  at the master", atMaster, 8);
  }
  spi_bus_remove_device(handle);
  spi_bus_free(SPI2_HOST);
  spi_slave_free(SPI3_HOST);
}

void setup() {
  Serial.begin(115200);
  delay(100);
  for (int mode = 0; 4 > mode; ++mode) {
    checkSpi(mode, false, 16);
    checkSpi(mode, true, 200);
  }
  Serial.println("Done.");
}

void loop() { delay(1000); }
