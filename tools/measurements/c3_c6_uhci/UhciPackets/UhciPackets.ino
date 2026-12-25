// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// UHCI's packets with headers (HEAD_EN) on an ESP32-C3 or ESP32-C6, from UART1 to itself inside the chip. ESP-IDF's driver cannot go on after a
// bad packet, so each case runs after a restart, and RTC memory keeps the printout. Nothing is wired.
#include <Arduino.h>
#include <driver/uart.h>
#include <driver/uhci.h>
#include <esp_heap_caps.h>
#include <soc/uart_reg.h>
#include <soc/uhci_reg.h>

static const uint32_t Magic = 0x55484349;
RTC_NOINIT_ATTR static uint32_t magic, step_;
RTC_NOINIT_ATTR static char printed[4000];

static uhci_controller_handle_t bridge;
static uint8_t *output, *input;
static volatile int events;
static volatile uint32_t size, whole;

static void line(const char *format, ...) {
  size_t used = strlen(printed);
  va_list list;
  va_start(list, format);
  vsnprintf(printed + used, sizeof printed - used, format, list);
  va_end(list);
}

static bool IRAM_ATTR received(uhci_controller_handle_t, const uhci_rx_event_data_t *data, void *) {
  size = data->recv_size;
  whole = data->flags.totally_received;
  events = events + 1;
  return false;
}

struct Case {
  const char *name;
  uint32_t conf0, conf1;
  uint8_t packets;
  uint8_t bytes[2][10];
};

static const uint32_t Plain = UHCI_SEPER_EN | UHCI_HEAD_EN, Head = Plain | UHCI_LEN_EOF_EN, Crc = UHCI_ENCODE_CRC_EN | UHCI_CRC_REC_EN;
// Headers of a 5-byte payload: unreliable, reliable with the sequence numbers 0 and 1, and with a CRC.
#define PACKET(first) {first, 0x50, 0, 0, 0x41, 0x42, 0x43, 0x44, 0x45}
static const Case Cases[] = {
  {"no checks, unreliable", Head, 0x10, 1, {PACKET(0x00)}},
  {"no checks, unreliable, header saved", Head, 0x18, 1, {PACKET(0x00)}},
  {"no checks, reliable 0", Head, 0x10, 1, {PACKET(0x80)}},
  {"no checks, idle EOF", Head | UHCI_UART_IDLE_EOF_EN, 0x10, 1, {PACKET(0x00)}},
  {"no checks, without LEN_EOF_EN", Plain, 0x10, 1, {PACKET(0x00)}},
  {"checksum", Head, 0x11, 1, {PACKET(0x00)}},
  {"sequence, unreliable", Head, 0x13, 1, {PACKET(0x00)}},
  {"sequence, reliable 0", Head, 0x13, 1, {PACKET(0x80)}},
  {"sequence, reliable 1", Head, 0x13, 1, {PACKET(0x81)}},
  {"sequence, reliable 0 and 1", Head, 0x13, 2, {PACKET(0x80), PACKET(0x81)}},
  {"CRC enabled, packet without", Head | Crc, 0x11, 1, {PACKET(0x00)}},
  {"CRC enabled, packet with", Head | Crc, 0x11, 1, {PACKET(0x40)}},
  {"CRC sent, not checked", Head | UHCI_ENCODE_CRC_EN, 0x11, 1, {PACKET(0x40)}},
  {"every check, idle EOF, header saved", Head | Crc | UHCI_UART_IDLE_EOF_EN, 0x3B, 1, {PACKET(0x80)}},
};

static void run(const struct Case &test);
static void run(const struct Case &test) {
  output = (uint8_t *)heap_caps_calloc(1, 64, MALLOC_CAP_DMA);
  input = (uint8_t *)heap_caps_calloc(1, 256, MALLOC_CAP_DMA);
  uart_config_t config = {};
  config.baud_rate = 1000000;
  config.data_bits = UART_DATA_8_BITS;
  config.stop_bits = UART_STOP_BITS_1;
  config.source_clk = UART_SCLK_DEFAULT;
  uart_param_config(UART_NUM_1, &config);
  uart_set_loop_back(UART_NUM_1, true);
  uhci_controller_config_t link = {};
  link.uart_port = UART_NUM_1;
  link.tx_trans_queue_depth = 4;
  link.max_transmit_size = 64;
  link.max_receive_internal_mem = 256;
  link.rx_eof_flags.idle_eof = 1;
  uhci_new_controller(&link, &bridge);
  uhci_event_callbacks_t callbacks = {};
  callbacks.on_rx_trans_event = received;
  uhci_register_event_callbacks(bridge, &callbacks, nullptr);
  while (0 != (REG_READ(UART_STATUS_REG(1)) & UART_RXFIFO_CNT_M)) REG_READ(UART_FIFO_REG(1));
  REG_WRITE(UHCI_CONF0_REG(0), UHCI_CLK_EN | UHCI_UART1_CE | test.conf0);
  REG_WRITE(UHCI_CONF1_REG(0), test.conf1);
  REG_WRITE(UHCI_ESCAPE_CONF_REG(0), 0xFF);
  line("%s:", test.name);
  for (int n = 0; test.packets > n; ++n) {
    events = 0;
    memset(input, 0, 256);
    REG_WRITE(UHCI_INT_CLR_REG(0), 0x1FF);
    memcpy(output, test.bytes[n], 9);
    esp_err_t error = uhci_receive(bridge, input, 256);
    uhci_transmit(bridge, output, 9);
    delay(3);
    uint32_t state = REG_READ(UHCI_STATE0_REG(0));
    line(" %s %d events, %lu bytes%s, INT_RAW %lx, STATE0 %lx, RX_HEAD %lx, in memory", ESP_OK == error ? "" : "not started,", events, size,
         whole ? " whole" : "", REG_READ(UHCI_INT_RAW_REG(0)), state, REG_READ(UHCI_RX_HEAD_REG(0)));
    for (int at = 0; 12 > at; ++at) line(" %02x", input[at]);
  }
  line("\n");
}

void setup() {
  Serial.begin(115200);
  if (Magic != magic) {
    magic = Magic;
    step_ = 0;
    printed[0] = 0;
  }
  if (sizeof Cases / sizeof Cases[0] > step_) {
    run(Cases[step_++]);
    esp_restart();
  }
}

void loop() {
  delay(1500);
  Serial.println("UhciPackets");
  Serial.print(printed);
  Serial.println("end");
}
