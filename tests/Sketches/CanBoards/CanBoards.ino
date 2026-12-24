// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Boards on a CAN bus, each through a transceiver, with ESP-IDF's TWAI driver at 500 kbit/s. Every board runs this program: it
// sends a frame with its count every 20 ms and prints the frames it receives, and every 100 ms its error counters.
// A Feather ESP32-S3 has TX on D5 and RX on D6 and sends identifier 0x100; a XIAO ESP32C3 has TX on D2 and RX on D3 and sends
// the extended identifier 0x1ABCDE.

#include "driver/twai.h"

#if CONFIG_IDF_TARGET_ESP32C3
static const gpio_num_t Tx = (gpio_num_t)D2, Rx = (gpio_num_t)D3;
static const uint32_t Identifier = 0x1ABCDE;
static const bool Extended = true;
#else
static const gpio_num_t Tx = GPIO_NUM_5, Rx = GPIO_NUM_6;
static const uint32_t Identifier = 0x100;
static const bool Extended = false;
#endif

static uint32_t count, last, turns;

void setup() {
  Serial.begin(115200);
  twai_general_config_t general = TWAI_GENERAL_CONFIG_DEFAULT(Tx, Rx, TWAI_MODE_NORMAL);
  twai_timing_config_t timing = TWAI_TIMING_CONFIG_500KBITS();
  twai_filter_config_t filter = TWAI_FILTER_CONFIG_ACCEPT_ALL();
  bool started = ESP_OK == twai_driver_install(&general, &timing, &filter) && ESP_OK == twai_start();
  Serial.println(started ? "CAN started" : "CAN failed");
}

void loop() {
  twai_message_t heard;
  while (ESP_OK == twai_receive(&heard, 0)) {
    uint32_t number = heard.data[0] | heard.data[1] << 8;
    Serial.printf("heard %s%lx: %u bytes, count %lu\n", heard.extd ? "x" : "", (unsigned long)heard.identifier, heard.data_length_code,
                   (unsigned long)number);
  }
  if (20 <= millis() - last) {
    last = millis();
    twai_message_t frame = {};
    frame.extd = Extended;
    frame.identifier = Identifier;
    frame.data_length_code = 8;
    frame.data[0] = count;
    frame.data[1] = count >> 8;
    for (int i = 2; 8 > i; ++i) frame.data[i] = 0xFF;
    if (ESP_OK == twai_transmit(&frame, 0)) ++count;
    if (0 == ++turns % 5) {
      twai_status_info_t status;
      twai_get_status_info(&status);
      Serial.printf("sent %lu, state %d, errors %lu %lu, bus errors %lu, lost %lu\n", (unsigned long)count, status.state,
                     (unsigned long)status.tx_error_counter, (unsigned long)status.rx_error_counter, (unsigned long)status.bus_error_count,
                     (unsigned long)status.arb_lost_count);
    }
  }
}
