// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Two boards on one SPI bus with ESP-IDF's drivers: the one whose role pin is wired to ground is the device (a slave), the other the
// controller. They exchange the same list of transactions in every clock mode, without DMA and with it, and each compares what it received
// with what the other has to send. Wire clock to clock, MOSI to MOSI, MISO to MISO, select to select, ready to ready, and the grounds.
// The device changes the ready line's level each time it is ready for the next transaction.

#include "driver/gpio.h"
#include "driver/spi_master.h"
#include "driver/spi_slave.h"
#include "esp_heap_caps.h"

#if CONFIG_IDF_TARGET_ESP32S3
static const int clockPin = 12, mosiPin = 11, misoPin = 13, selectPin = 10, readyPin = 9, rolePin = 6;   // a Feather's D12, D11, D13, D10, D9, D6
#else
static const int clockPin = D4, mosiPin = D5, misoPin = D0, selectPin = D10, readyPin = D1, rolePin = D2;   // a XIAO
#endif

static const int lengths[2][4] = {{1, 3, 20, 64}, {4, 20, 64, 200}};   // without DMA, and with it
static const int speeds[4] = {1000000, 4000000, 10000000, 20000000};
static uint8_t *out, *in;
static bool isDevice;

static uint8_t byteOf(bool fromDevice, int step, int n) { return (fromDevice ? 0x5B : 0xA7) + 37 * step + 11 * n + (n >> 5); }

static volatile int waitsFor;

static void showReady(spi_slave_transaction_t *) { gpio_set_level((gpio_num_t)readyPin, waitsFor & 1); }

static void device(bool dma, int mode, spi_bus_config_t &bus)
{
  spi_slave_interface_config_t settings = {};
  settings.spics_io_num = selectPin;
  settings.queue_size = 1;
  settings.mode = mode;
  settings.post_setup_cb = showReady;
  ESP_ERROR_CHECK(spi_slave_initialize(SPI2_HOST, &bus, &settings, dma ? SPI_DMA_CH_AUTO : SPI_DMA_DISABLED));
  gpio_pullup_en((gpio_num_t)selectPin);   // the line floats until the controller drives it
}

static void exchange(int length, size_t &bits, spi_device_handle_t controller)
{
  ++waitsFor;
  if (isDevice) {
    spi_slave_transaction_t work = {};
    work.length = 8 * length;
    work.tx_buffer = out;
    work.rx_buffer = in;
    ESP_ERROR_CHECK(spi_slave_transmit(SPI2_HOST, &work, portMAX_DELAY));
    bits = work.trans_len;
    return;
  }
  while ((waitsFor & 1) != digitalRead(readyPin)) delay(1);
  spi_transaction_t work = {};
  work.length = 8 * length;
  work.tx_buffer = out;
  work.rx_buffer = in;
  ESP_ERROR_CHECK(spi_device_transmit(controller, &work));
  bits = work.length;
}

void setup()
{
  Serial.begin(115200);
  pinMode(rolePin, INPUT_PULLUP);
  delay(20);
  isDevice = 0 == digitalRead(rolePin);
  pinMode(readyPin, isDevice ? OUTPUT : INPUT_PULLDOWN);
  if (isDevice) pinMode(selectPin, INPUT_PULLUP);
  out = (uint8_t *)heap_caps_malloc(200, MALLOC_CAP_DMA);
  in = (uint8_t *)heap_caps_malloc(200, MALLOC_CAP_DMA);
  delay(1500);
  int good = 0, step = 0;
  for (int dma = 0; 2 > dma; ++dma) {
    for (int mode = 0; 4 > mode; ++mode) {
      spi_bus_config_t bus = {};
      bus.mosi_io_num = mosiPin;
      bus.miso_io_num = misoPin;
      bus.sclk_io_num = clockPin;
      bus.quadwp_io_num = bus.quadhd_io_num = -1;
      if (isDevice) device(dma, mode, bus);
      else ESP_ERROR_CHECK(spi_bus_initialize(SPI2_HOST, &bus, SPI_DMA_CH_AUTO));
      for (int n = 0; 4 > n; ++n, ++step) {
        int length = lengths[dma][n];
        spi_device_handle_t controller = NULL;
        if (!isDevice) {
          spi_device_interface_config_t settings = {};
          settings.mode = mode;
          settings.clock_speed_hz = speeds[n];
          settings.spics_io_num = selectPin;
          settings.queue_size = 1;
          ESP_ERROR_CHECK(spi_bus_add_device(SPI2_HOST, &settings, &controller));
        }
        for (int at = 0; 200 > at; ++at) out[at] = byteOf(isDevice, step, at), in[at] = 0;
        size_t bits = 0;
        exchange(length, bits, controller);
        int wrong = 0;
        for (int at = 0; length > at; ++at) wrong += byteOf(!isDevice, step, at) != in[at];
        if (0 == wrong && 8 * length == (int)bits) ++good;
        else Serial.printf("mode %d, DMA %d, %d bytes at %d Hz: %d wrong, %d bits, first %02x %02x %02x\n", mode, dma, length, speeds[n], wrong, (int)bits, in[0], in[1], in[2]);
        if (!isDevice) spi_bus_remove_device(controller);
      }
      if (isDevice) spi_slave_free(SPI2_HOST);
      else spi_bus_free(SPI2_HOST);
    }
  }
  Serial.printf("%s: %d of %d transactions right\n", isDevice ? "device" : "controller", good, step);
}

void loop() { delay(1000); }
