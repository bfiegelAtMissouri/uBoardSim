// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// What a board drives on a pin, counted and timed by the same chip on the same pin with nothing wired, driven by letters on
// Serial, for the Adafruit Feather ESP32-S3 TFT and the Seeed XIAO ESP32C3, built with the Arduino-ESP32 core.
//   1  a 1 kHz LEDC wave, a quarter high, for 100 ms   2  a 100 kHz one for 100 ms   3  a 1 MHz one for 10 ms
//      each: PCNT's count of rising edges (where the chip has it), attachInterrupt's (not at 1 MHz), and three periods as
//      the RMT receiver timed them, in ticks of 100 ns
//   w  the 100 kHz wave, counted and timed on a second pin (D5; D3 on the XIAO) wired to the first
//   s  PCNT's count of the falling edges of 16 bytes 0x55 from Serial1
#include <driver/gpio.h>
#include <driver/rmt_rx.h>
#include <soc/soc_caps.h>
#if SOC_PCNT_SUPPORTED
#include <driver/pulse_cnt.h>
#endif

#if CONFIG_IDF_TARGET_ESP32C3
static const int Pin = D2, WiredPin = D3;
#else
static const int Pin = 6, WiredPin = 5;  // D6 and D5
#endif

static volatile uint32_t interrupts;
static void IRAM_ATTR OnEdge() { interrupts = interrupts + 1; }

#if SOC_PCNT_SUPPORTED
static pcnt_unit_handle_t unit;
static pcnt_channel_handle_t channel;

static void StartCounter(int pin, bool falling) {
  pcnt_unit_config_t unitConfig = {};
  unitConfig.low_limit = -1;
  unitConfig.high_limit = 32000;
  pcnt_new_unit(&unitConfig, &unit);
  pcnt_chan_config_t channelConfig = {};
  channelConfig.edge_gpio_num = pin;
  channelConfig.level_gpio_num = -1;
  channelConfig.flags.io_loop_back = Pin == pin;  // it makes the pin an output too, which must not drive the wired pin
  pcnt_new_channel(unit, &channelConfig, &channel);
  pcnt_channel_set_edge_action(channel, falling ? PCNT_CHANNEL_EDGE_ACTION_HOLD : PCNT_CHANNEL_EDGE_ACTION_INCREASE,
                               falling ? PCNT_CHANNEL_EDGE_ACTION_INCREASE : PCNT_CHANNEL_EDGE_ACTION_HOLD);
  pcnt_unit_enable(unit);
}

static int StopCounter() {
  int count = 0;
  pcnt_unit_stop(unit);
  pcnt_unit_get_count(unit, &count);
  pcnt_unit_disable(unit);
  pcnt_del_channel(channel);
  pcnt_del_unit(unit);
  return count;
}
#endif

static volatile size_t received;
static bool IRAM_ATTR OnReceived(rmt_channel_handle_t, const rmt_rx_done_event_data_t *data, void *) {
  received = data->num_symbols;
  return false;
}

static void Wave(uint32_t hz, uint32_t milliseconds, int listener) {
  static rmt_symbol_word_t symbols[RMT_SYMBOLS_PER_CHANNEL_BLOCK];
  // ESP-IDF's receiver, not Arduino's rmtInit, from which ledcAttach would take the pin. The listeners come first, since they
  // make the pin an input; ledcAttach then drives it, and its input is turned on again.
  rmt_channel_handle_t receiver;
  rmt_rx_channel_config_t receiverConfig = {};
  receiverConfig.gpio_num = (gpio_num_t)listener;
  receiverConfig.clk_src = RMT_CLK_SRC_DEFAULT;
  receiverConfig.resolution_hz = 10000000;
  receiverConfig.mem_block_symbols = RMT_SYMBOLS_PER_CHANNEL_BLOCK;
  rmt_new_rx_channel(&receiverConfig, &receiver);
  rmt_rx_event_callbacks_t callbacks = {.on_recv_done = OnReceived};
  rmt_rx_register_event_callbacks(receiver, &callbacks, nullptr);
  rmt_enable(receiver);
#if SOC_PCNT_SUPPORTED
  StartCounter(listener, false);
#endif
  uint8_t bits = 1000000 > hz ? 6 : 4;
  ledcAttach(Pin, hz, bits);
  ledcWrite(Pin, 1 << (bits - 2));
  gpio_input_enable((gpio_num_t)listener);
  delay(5);
  if (1000000 > hz) attachInterrupt(listener, OnEdge, RISING);
  interrupts = 0;
#if SOC_PCNT_SUPPORTED
  pcnt_unit_clear_count(unit);
  pcnt_unit_start(unit);
#endif
  delay(milliseconds);
#if SOC_PCNT_SUPPORTED
  int count = StopCounter();
#else
  int count = -1;
#endif
  uint32_t seen = interrupts;
  detachInterrupt(listener);
  received = 0;
  rmt_receive_config_t range = {.signal_range_min_ns = 0, .signal_range_max_ns = 3000000};
  rmt_receive(receiver, symbols, sizeof symbols, &range);
  delay(60);
  ledcWrite(Pin, 0);  // the line goes idle, which ends the frame if the memory has not filled
  delay(10);
  Serial.printf("%lu Hz: pcnt %d interrupts %lu rmt %s %u:", (unsigned long)hz, count, (unsigned long)seen, received ? "done" : "waits", (unsigned)received);
  for (int i = 1; 4 > i; ++i) Serial.printf(" %u/%u", symbols[i].level0 ? symbols[i].duration0 : symbols[i].duration1, symbols[i].duration0 + symbols[i].duration1);
  Serial.println();
  ledcDetach(Pin);
  rmt_disable(receiver);
  rmt_del_channel(receiver);
}

static void SerialEdges() {
#if SOC_PCNT_SUPPORTED
  StartCounter(Pin, true);
  Serial1.begin(115200, SERIAL_8N1, -1, Pin);
  gpio_input_enable((gpio_num_t)Pin);
  delay(2);
  pcnt_unit_clear_count(unit);
  pcnt_unit_start(unit);
  for (int i = 0; 16 > i; ++i) Serial1.write(0x55);
  Serial1.flush();
  delay(2);
  Serial.printf("serial: pcnt %d\n", StopCounter());
  Serial1.end();
#else
  Serial.println("serial: no pcnt");
#endif
}

void setup() { Serial.begin(115200); }

void loop() {
  switch (Serial.read()) {
    case '1': Wave(1000, 100, Pin); break;
    case '2': Wave(100000, 100, Pin); break;
    case '3': Wave(1000000, 10, Pin); break;
    case 'w': Wave(100000, 100, WiredPin); break;
    case 's': SerialEdges(); break;
  }
  delay(1);
}
