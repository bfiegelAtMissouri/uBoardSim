// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// UHCI, the bridge between a UART and the DMA, on an ESP32-C3 or ESP32-C6: ESP-IDF's driver on UART1 looped back inside the chip, the ways a
// frame ends, separators and escapes, and the packets with headers. Nothing is wired.
#include <Arduino.h>
#include <driver/uart.h>
#include <driver/uhci.h>
#include <esp_heap_caps.h>
#include <esp_timer.h>
#include <soc/uart_reg.h>
#include <soc/uhci_reg.h>

static String printed;
static uhci_controller_handle_t bridge;
static uint8_t *output, *input;
static const size_t InputSize = 2048;

struct Event {
  uint32_t at, size, offset;
  bool whole;
};
static volatile int events;
static Event seen[24];
static volatile uint32_t sentAt;
static uint32_t start;

static void line(const char *format, ...) {
  char text[300];
  va_list list;
  va_start(list, format);
  vsnprintf(text, sizeof text, format, list);
  va_end(list);
  printed += text;
  printed += '\n';
}

static bool IRAM_ATTR received(uhci_controller_handle_t, const uhci_rx_event_data_t *data, void *) {
  if (24 > events) seen[events] = {(uint32_t)esp_timer_get_time() - start, (uint32_t)data->recv_size, (uint32_t)(data->data - input), (bool)data->flags.totally_received};
  events = events + 1;
  return false;
}

static bool IRAM_ATTR sent(uhci_controller_handle_t, const uhci_tx_done_event_data_t *, void *) {
  sentAt = (uint32_t)esp_timer_get_time() - start;
  return false;
}

static void drain() {
  while (0 != (REG_READ(UART_STATUS_REG(1)) & UART_RXFIFO_CNT_M)) REG_READ(UART_FIFO_REG(1));
}

static void idleBits(uint32_t bits) {
#if CONFIG_IDF_TARGET_ESP32C6
  REG_SET_FIELD(UART_IDLE_CONF_SYNC_REG(1), UART_RX_IDLE_THRHD, bits);
  REG_WRITE(UART_REG_UPDATE_REG(1), 1);
#else
  REG_SET_FIELD(UART_IDLE_CONF_REG(1), UART_RX_IDLE_THRHD, bits);
  REG_SET_BIT(UART_ID_REG(1), 1u << 31);
#endif
}

static void open(bool idle, bool length, bool lineBreak, size_t most) {
  uhci_controller_config_t config = {};
  config.uart_port = UART_NUM_1;
  config.tx_trans_queue_depth = 4;
  config.max_transmit_size = 1024;
  config.max_receive_internal_mem = InputSize;
  config.dma_burst_size = 0;
  config.max_packet_receive = most;
  config.rx_eof_flags.idle_eof = idle;
  config.rx_eof_flags.length_eof = length;
  config.rx_eof_flags.rx_brk_eof = lineBreak;
  drain();
  esp_err_t error = uhci_new_controller(&config, &bridge);
  if (ESP_OK != error) line("uhci_new_controller: %s", esp_err_to_name(error));
  uhci_event_callbacks_t callbacks = {};
  callbacks.on_rx_trans_event = received;
  callbacks.on_tx_trans_done = sent;
  uhci_register_event_callbacks(bridge, &callbacks, nullptr);
}

static void receive() {
  esp_err_t error = uhci_receive(bridge, input, InputSize);
  if (ESP_OK != error) line("uhci_receive: %s", esp_err_to_name(error));
}

static void report(const char *name) {
  uint32_t total = 0, sum = 0;
  line("%s: sent after %lu us, %d events", name, sentAt, events);
  for (int n = 0; events > n && 24 > n; ++n) {
    line("  %lu us: %lu bytes at %lu%s", seen[n].at, seen[n].size, seen[n].offset, seen[n].whole ? ", the end" : "");
    total += seen[n].size;
  }
  for (uint32_t n = 0; total > n && InputSize > n; ++n) sum = sum * 31 + input[n];
  if (0 < total) {
    String text = "  the first:";
    char byte[4];
    for (uint32_t n = 0; min(total, 24ul) > n; ++n) {
      snprintf(byte, sizeof byte, " %02x", input[n]);
      text += byte;
    }
    printed += text + "\n";
  }
  line("  %lu bytes, their sum %08lx, UHCI INT_RAW %lx", total, sum, REG_READ(UHCI_INT_RAW_REG(0)));
  REG_WRITE(UHCI_INT_CLR_REG(0), 0x1FF);
}

static void begin() {
  events = 0;
  sentAt = 0;
  memset(input, 0, InputSize);
  start = esp_timer_get_time();
}

static void frame(const char *name, size_t size) {
  begin();
  receive();
  uhci_transmit(bridge, output, size);
  delay(30);
  report(name);
}

static void fifo(const char *name) {
  String text = String(name) + ":";
  char byte[4];
  while (0 != (REG_READ(UART_STATUS_REG(1)) & UART_RXFIFO_CNT_M)) {
    snprintf(byte, sizeof byte, " %02x", (unsigned)(REG_READ(UART_FIFO_REG(1)) & 0xFF));
    text += byte;
  }
  printed += text + "\n";
}

static void registers(const char *name) {
  String text = String(name) + ":";
  char value[24];
  for (int offset = 0; 0x80 >= offset; offset += 4) {
    uint32_t read = REG_READ(REG_UHCI_BASE(0) + offset);
    if (0 == read) continue;
    snprintf(value, sizeof value, " %x=%lx", offset, read);
    text += value;
  }
  printed += text + "\n";
}

static void quick(const char *name, uint32_t word0, uint32_t word1) {
  REG_WRITE(REG_UHCI_BASE(0) + 0x34, word0);
  REG_WRITE(REG_UHCI_BASE(0) + 0x38, word1);
  REG_WRITE(UHCI_QUICK_SENT_REG(0), 1u << 3);
  delay(2);
  fifo(name);
}

void setup() {
  Serial.begin(115200);
  output = (uint8_t *)heap_caps_calloc(1, 1024, MALLOC_CAP_DMA);
  input = (uint8_t *)heap_caps_calloc(1, InputSize, MALLOC_CAP_DMA);
  for (int n = 0; 1024 > n; ++n) output[n] = n * 7;
  uart_config_t config = {};
  config.baud_rate = 1000000;
  config.data_bits = UART_DATA_8_BITS;
  config.stop_bits = UART_STOP_BITS_1;
  config.source_clk = UART_SCLK_DEFAULT;
  uart_param_config(UART_NUM_1, &config);
  uart_set_loop_back(UART_NUM_1, true);

  open(true, false, false, 0);
  registers("opened, ending frames when idle");
  frame("10 bytes", 10);
  frame("300 bytes", 300);
  frame("1000 bytes", 1000);
  idleBits(1000);
  frame("100 bytes with RX_IDLE_THRHD 1000", 100);
  idleBits(256);
  // Bytes that came before the receiver ran.
  begin();
  uhci_transmit(bridge, output, 20);
  delay(5);
  line("20 bytes without a receiver: %lu in the FIFO", REG_READ(UART_STATUS_REG(1)) & UART_RXFIFO_CNT_M);
  receive();
  delay(5);
  report("then a receiver");
  begin();
  uhci_transmit(bridge, output, 5);
  delay(5);
  report("and 5 more");
  // Two transmissions waiting at once.
  drain();
  begin();
  receive();
  uhci_transmit(bridge, output, 50);
  uhci_transmit(bridge, output + 50, 60);
  delay(20);
  report("50 and 60 bytes");
  uhci_wait_all_tx_transaction_done(bridge, 100);
  uhci_del_controller(bridge);

  open(false, true, false, 16);
  registers("opened, ending frames after 16 bytes");
  frame("40 bytes", 40);
  drain();
  frame("16 bytes", 16);
  uhci_wait_all_tx_transaction_done(bridge, 100);
  uhci_del_controller(bridge);

  open(false, false, true, 0);
  registers("opened, ending frames at a break");
  begin();
  receive();
  uhci_transmit(bridge, output, 12);
  delay(5);
  report("12 bytes");
  REG_WRITE(UART_INT_CLR_REG(1), UART_BRK_DET_INT_CLR);
  uart_set_line_inverse(UART_NUM_1, UART_SIGNAL_TXD_INV);
  delayMicroseconds(100);
  uart_set_line_inverse(UART_NUM_1, UART_SIGNAL_INV_DISABLE);
  delay(5);
  report("and a break");
  uhci_del_controller(bridge);

  // Separators and escapes, seen in the UART's FIFO.
  open(true, false, false, 0);
  fifo("left in the FIFO");
  const uint8_t special[] = {1, 0xC0, 0xDB, 0x11, 0x13, 2};
  memcpy(output, special, sizeof special);
  uint32_t plain = REG_READ(UHCI_CONF0_REG(0)), escapes = REG_READ(UHCI_ESCAPE_CONF_REG(0));
  begin();
  uhci_transmit(bridge, output, sizeof special);
  delay(3);
  fifo("as the driver sets it");
  REG_WRITE(UHCI_ESCAPE_CONF_REG(0), 0xFF);
  begin();
  uhci_transmit(bridge, output, sizeof special);
  delay(3);
  fifo("every escape");
  REG_WRITE(UHCI_CONF0_REG(0), plain | UHCI_SEPER_EN);
  begin();
  uhci_transmit(bridge, output, sizeof special);
  delay(3);
  fifo("and separators");
  line("INT_RAW %lx", REG_READ(UHCI_INT_RAW_REG(0)));
  REG_WRITE(UHCI_INT_CLR_REG(0), 0x1FF);
  REG_WRITE(UHCI_CONF0_REG(0), (plain | UHCI_SEPER_EN) & ~UHCI_UART_IDLE_EOF_EN);
  frame("a frame there and back", sizeof special);

  // The quick-send registers, without and with headers.
  REG_WRITE(UHCI_CONF0_REG(0), (plain | UHCI_SEPER_EN) & ~UHCI_HEAD_EN);
  quick("a quick packet without a header", 0x00005041, 0x44434241);
  REG_WRITE(UHCI_CONF0_REG(0), plain | UHCI_SEPER_EN | UHCI_HEAD_EN | UHCI_ENCODE_CRC_EN | UHCI_CRC_REC_EN);
  REG_WRITE(UHCI_CONF1_REG(0), 0x3F & ~UHCI_CRC_DISABLE);
  quick("one with a header, 5 bytes", 0x00005081, 0x44434241);
  quick("one with a CRC, 5 bytes", 0x000050C1, 0x44434241);
  registers("with headers");
  // Packets received from a decoder that starts anew: good ones of sequence numbers 0 and 1, the second with a CRC, and one of a wrong number.
  uint32_t packets = REG_READ(UHCI_CONF0_REG(0));
  REG_WRITE(UHCI_CONF0_REG(0), packets | UHCI_RX_RST | UHCI_TX_RST);
  REG_WRITE(UHCI_CONF0_REG(0), packets);
  REG_WRITE(UHCI_INT_CLR_REG(0), 0x1FF);
  for (uint32_t header : {0x00005080u, 0x000050C1u, 0x000050C5u}) {
    begin();
    receive();
    REG_WRITE(REG_UHCI_BASE(0) + 0x34, header);
    REG_WRITE(UHCI_QUICK_SENT_REG(0), 1u << 3);
    delay(3);
    report("a packet received");
    line("  STATE0 %lx, RX_HEAD %lx", REG_READ(UHCI_STATE0_REG(0)), REG_READ(UHCI_RX_HEAD_REG(0)));
  }
  REG_WRITE(UHCI_CONF0_REG(0), plain);
  REG_WRITE(UHCI_ESCAPE_CONF_REG(0), escapes);
}

void loop() {
  delay(1500);
  Serial.println("UhciFrames");
  Serial.print(printed);
  Serial.println("end");
}
