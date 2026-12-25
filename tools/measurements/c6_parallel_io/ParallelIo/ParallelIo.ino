// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The parallel IO controller (PARL_IO) of an ESP32-C6, through ESP-IDF's driver: its registers, what its transmitter puts on the pins and
// when, and what its receiver takes from the same pins. Nothing is wired: the receiver reads the pads the transmitter drives.
#include <Arduino.h>
#include <driver/parlio_rx.h>
#include <driver/parlio_tx.h>
#include <driver/rtc_io.h>
#include <esp_heap_caps.h>
#include <esp_timer.h>
#include <soc/gpio_reg.h>
#include <soc/parl_io_reg.h>
#include <soc/pcr_reg.h>

static const gpio_num_t DataPins[16] = {GPIO_NUM_0, GPIO_NUM_1, GPIO_NUM_2, GPIO_NUM_3, GPIO_NUM_4, GPIO_NUM_5, GPIO_NUM_6, GPIO_NUM_7,
  GPIO_NUM_15, GPIO_NUM_18, GPIO_NUM_19, GPIO_NUM_20, GPIO_NUM_21, GPIO_NUM_22, GPIO_NUM_23, GPIO_NUM_11};
static const gpio_num_t ClockPin = GPIO_NUM_10, ValidPin = GPIO_NUM_11;

static String printed;
static uint8_t *output, *input;
static volatile uint32_t sentAt, receivedAt, receivedBytes, partials, timeouts, sentCount, frames;
static uint32_t frameBytes[8];

struct Edge {
  uint32_t at, levels, state;
};
static Edge edges[400];

struct Sending {
  int width;
  uint32_t clock;
  parlio_bit_pack_order_t order;
  parlio_shift_edge_t edge;
  bool valid, gated;
  parlio_clock_source_t source;
};

enum class Ending { Soft, Level, Pulse, TwoPulses };

struct Taking {
  int width;
  Ending ending;
  int length;
  parlio_bit_pack_order_t order;
  parlio_sample_edge_t edge;
  bool startIncluded, endIncluded, inverted;
};

static void line(const char *format, ...) {
  char text[400];
  va_list list;
  va_start(list, format);
  vsnprintf(text, sizeof text, format, list);
  va_end(list);
  printed += text;
  printed += '\n';
}

static void check(const char *what, esp_err_t result) {
  if (ESP_OK != result) line("  %s: %s", what, esp_err_to_name(result));
}

static bool IRAM_ATTR sent(parlio_tx_unit_handle_t, const parlio_tx_done_event_data_t *, void *) {
  sentAt = esp_timer_get_time();
  sentCount = sentCount + 1;
  return false;
}

static bool IRAM_ATTR partial(parlio_rx_unit_handle_t, const parlio_rx_event_data_t *data, void *) {
  partials = partials + 1;
  return false;
}

static bool IRAM_ATTR received(parlio_rx_unit_handle_t, const parlio_rx_event_data_t *data, void *) {
  receivedAt = esp_timer_get_time();
  receivedBytes = data->recv_bytes;
  if (8 > frames) frameBytes[frames] = data->recv_bytes;
  frames = frames + 1;
  return false;
}

static bool IRAM_ATTR timedOut(parlio_rx_unit_handle_t, const parlio_rx_event_data_t *, void *) {
  timeouts = timeouts + 1;
  return false;
}

static void registers(const char *title) {
  String text = title;
  for (uint32_t at : {0x00, 0x04, 0x08, 0x0C, 0x10, 0x14, 0x18, 0x1C, 0x120, 0x3FC}) text += " " + String(REG_READ(DR_REG_PARL_IO_BASE + at), HEX);
  text += " / PCR";
  for (uint32_t at : {PCR_PARL_IO_CONF_REG, PCR_PARL_CLK_RX_CONF_REG, PCR_PARL_CLK_TX_CONF_REG}) text += " " + String(REG_READ(at), HEX);
  line("%s", text.c_str());
}

static parlio_tx_unit_handle_t transmitter(const Sending &sending) {
  parlio_tx_unit_config_t config = {};
  config.clk_src = sending.source;
  config.clk_in_gpio_num = GPIO_NUM_NC;
  config.output_clk_freq_hz = sending.clock;
  config.data_width = sending.width;
  for (int n = 0; 16 > n; ++n) config.data_gpio_nums[n] = n < sending.width ? DataPins[n] : GPIO_NUM_NC;
  config.clk_out_gpio_num = ClockPin;
  config.valid_gpio_num = sending.valid ? ValidPin : GPIO_NUM_NC;
  config.trans_queue_depth = 4;
  config.max_transfer_size = 4096;
  config.shift_edge = sending.edge;
  config.bit_pack_order = sending.order;
  config.flags.clk_gate_en = sending.gated;
  config.flags.io_loop_back = 1;
  parlio_tx_unit_handle_t unit = nullptr;
  check("parlio_new_tx_unit", parlio_new_tx_unit(&config, &unit));
  if (nullptr == unit) return unit;
  parlio_tx_event_callbacks_t callbacks = {};
  callbacks.on_trans_done = sent;
  check("callbacks", parlio_tx_unit_register_event_callbacks(unit, &callbacks, nullptr));
  check("enable", parlio_tx_unit_enable(unit));
  return unit;
}

static void remove(parlio_tx_unit_handle_t unit) {
  check("disable", parlio_tx_unit_disable(unit));
  check("delete", parlio_del_tx_unit(unit));
}

static void transmit(parlio_tx_unit_handle_t unit, const uint8_t *data, int bytes, uint32_t idle) {
  parlio_transmit_config_t config = {};
  config.idle_value = idle;
  check("transmit", parlio_tx_unit_transmit(unit, data, bytes * 8, &config));
}

// The levels of the 16 data pins and, in bit 16, the clock.
static uint32_t IRAM_ATTR levels(uint32_t pins) {
  uint32_t value = pins >> ClockPin & 1 ? 0x10000 : 0;
  for (int n = 0; 16 > n; ++n) value |= (pins >> DataPins[n] & 1) << n;
  return value;
}

// PARL_IO's raw interrupts, TX_READY in bit 7, and the transactions that the driver has reported from bit 8 on.
static uint32_t IRAM_ATTR state() {
  return REG_READ(PARL_IO_INT_RAW_REG) | REG_READ(PARL_IO_ST_REG) >> 24 | sentCount << 8;
}

// What is on the pins while the transmitter sends, in tenths of a clock period from the first change of the data at an edge of the clock.
static void wave(const char *title, const Sending &sending, int bytes, int second = 0) {
  line("%s", title);
  auto unit = transmitter(sending);
  if (nullptr == unit) return;
  uint32_t mask = 0, clock = 1u << ClockPin;
  for (int n = 0; 16 > n; ++n)
    if (n < sending.width || (sending.valid && 15 == n)) mask |= 1u << DataPins[n];
  int32_t period = 160000000 / sending.clock;
  int count = 0;
  sentCount = 0;
  uint32_t begun = esp_cpu_get_cycle_count();
  edges[count++] = {begun, REG_READ(GPIO_IN_REG) & (mask | clock), state()};
  transmit(unit, output, bytes, 0x5A5A);
  if (0 != second) transmit(unit, output + 100, second, 0xA5A5);
  uint32_t span = period * (4 + 8 * (bytes + second) / sending.width) + 160000;
  while (span > esp_cpu_get_cycle_count() - begun && 400 > count) {
    Edge now = {(uint32_t)esp_cpu_get_cycle_count(), REG_READ(GPIO_IN_REG) & (mask | clock), state()};
    if (now.levels != edges[count - 1].levels || now.state != edges[count - 1].state) edges[count++] = now;
  }
  registers("  registers");
  uint32_t idle = 0;
  for (int n = 0; 16 > n; ++n)
    if (mask >> DataPins[n] & 1) idle |= 0x5A5A & 1 << n & ~(sending.valid ? 0x8000 : 0);
  int first = 1;
  auto changed = [](int n) { return edges[n].levels ^ edges[n - 1].levels; };
  while (count - 1 > first && (0 == (changed(first) & mask) || 0 == (changed(first) & clock) || idle == (levels(edges[first].levels) & 0xFFFF))) ++first;
  String text = "  before " + String(levels(edges[0].levels) & 0xFFFF, HEX) + ", at rest " + String(levels(edges[first - 1].levels) & 0xFFFF, HEX) + ":";
  String states = "  states:";
  int shown = 0;
  for (int n = 1; count > n; ++n) {
    int32_t since = (int32_t)(edges[n].at - edges[first].at), tenths = (since * 10LL + (0 > since ? -period : period) / 2) / period;
    if (first <= n && 0 != changed(n) && 44 > shown++) {
      text += " " + String(tenths);
      if (changed(n) & clock) text += edges[n].levels & clock ? "/" : "\\";
      if (changed(n) & mask) text += "=" + String(levels(edges[n].levels) & 0xFFFF, HEX);
    }
    if (edges[n].state != edges[n - 1].state) states += " " + String(tenths) + "=" + String(edges[n].state, HEX);
  }
  line("%s", text.c_str());
  line("%s", states.c_str());
  remove(unit);
}

static void sendTime(uint32_t clock, parlio_clock_source_t source, int width, int bytes) {
  auto unit = transmitter({width, clock, PARLIO_BIT_PACK_ORDER_LSB, PARLIO_SHIFT_EDGE_NEG, false, false, source});
  if (nullptr == unit) return;
  uint32_t spent[2];
  for (uint32_t &one : spent) {
    uint32_t begun = esp_timer_get_time();
    transmit(unit, output, bytes, 0);
    check("wait", parlio_tx_unit_wait_all_done(unit, 200));
    one = sentAt - begun;
  }
  line("%lu Hz, %d wide, %d bytes: done after %lu us; CLK_TX %lx", clock, width, bytes, spent[1], REG_READ(PCR_PARL_CLK_TX_CONF_REG));
  // Four at once, one behind the other.
  uint32_t begun = esp_timer_get_time();
  for (int n = 0; 4 > n; ++n) transmit(unit, output, bytes, 0);
  check("wait", parlio_tx_unit_wait_all_done(unit, 500));
  line("  four in a row: %lu us", sentAt - begun);
  remove(unit);
}

static String hex(const uint8_t *data, int count) {
  String text;
  char pair[4];
  for (int n = 0; count > n; ++n) {
    sprintf(pair, "%02x", data[n]);
    text += pair;
  }
  return text;
}

static parlio_rx_unit_handle_t receiver;
static parlio_rx_delimiter_handle_t delimiter;

// A receiver of the transmitter's clock and data from the pads, with room for three frames.
static void listen(const Taking &taking) {
  parlio_rx_unit_config_t config = {};
  config.trans_queue_depth = 4;
  config.max_recv_size = 4096;
  config.data_width = taking.width;
  config.clk_src = PARLIO_CLK_SRC_EXTERNAL;
  config.ext_clk_freq_hz = config.exp_clk_freq_hz = 1000000;
  config.clk_in_gpio_num = ClockPin;
  config.clk_out_gpio_num = GPIO_NUM_NC;
  config.valid_gpio_num = Ending::Soft == taking.ending ? GPIO_NUM_NC : ValidPin;
  for (int n = 0; 16 > n; ++n) config.data_gpio_nums[n] = n < taking.width ? DataPins[n] : GPIO_NUM_NC;
  config.flags.free_clk = 1;
  config.flags.io_loop_back = 1;
  check("parlio_new_rx_unit", parlio_new_rx_unit(&config, &receiver));
  if (Ending::Soft == taking.ending) {
    parlio_rx_soft_delimiter_config_t soft = {};
    soft.sample_edge = taking.edge;
    soft.bit_pack_order = taking.order;
    soft.eof_data_len = taking.length;
    check("delimiter", parlio_new_rx_soft_delimiter(&soft, &delimiter));
  } else if (Ending::Level == taking.ending) {
    parlio_rx_level_delimiter_config_t level = {};
    level.valid_sig_line_id = 15;
    level.sample_edge = taking.edge;
    level.bit_pack_order = taking.order;
    level.eof_data_len = taking.length;
    level.flags.active_low_en = taking.inverted;
    check("delimiter", parlio_new_rx_level_delimiter(&level, &delimiter));
  } else {
    parlio_rx_pulse_delimiter_config_t pulse = {};
    pulse.valid_sig_line_id = 15;
    pulse.sample_edge = taking.edge;
    pulse.bit_pack_order = taking.order;
    pulse.eof_data_len = taking.length;
    pulse.flags.start_bit_included = taking.startIncluded;
    pulse.flags.end_bit_included = taking.endIncluded;
    pulse.flags.has_end_pulse = Ending::TwoPulses == taking.ending;
    pulse.flags.pulse_invert = taking.inverted;
    check("delimiter", parlio_new_rx_pulse_delimiter(&pulse, &delimiter));
  }
  parlio_rx_event_callbacks_t callbacks = {};
  callbacks.on_partial_receive = partial;
  callbacks.on_receive_done = received;
  callbacks.on_timeout = timedOut;
  check("callbacks", parlio_rx_unit_register_event_callbacks(receiver, &callbacks, nullptr));
  check("enable", parlio_rx_unit_enable(receiver, true));
  memset(input, 0xEE, 256);
  partials = timeouts = frames = 0;
  parlio_receive_config_t receive = {};
  receive.delimiter = delimiter;
  for (int n = 0; 3 > n; ++n) check("receive", parlio_rx_unit_receive(receiver, input + 64 * n, 64, &receive));
}

// What has come: each frame's size, and the bytes up to the first four that nothing was written over.
static void report() {
  String sizes, bytes;
  for (int n = 0; 8 > n && frames > n; ++n) sizes += " " + String(frameBytes[n]);
  for (int n = 0; 3 > n; ++n) {
    int count = 0;
    while (24 > count && 0 != memcmp(input + 64 * n + count, "\xEE\xEE\xEE\xEE", 4)) ++count;
    bytes += (0 == n ? "" : " / ") + hex(input + 64 * n, count);
  }
  line("  %lu frames:%s; %lu partial, %lu timeouts, INT_RAW %lx: %s", frames, sizes.c_str(), partials, timeouts, REG_READ(PARL_IO_INT_RAW_REG), bytes.c_str());
}

static void leave() {
  check("disable", parlio_rx_unit_disable(receiver));
  check("delete", parlio_del_rx_delimiter(delimiter));
  check("delete", parlio_del_rx_unit(receiver));
}

// The transmitter's frames, whose valid line is high from the first unit to the last.
static void there(const char *title, const Sending &sending, std::initializer_list<int> sizes, const Taking &taking) {
  line("%s", title);
  listen(taking);
  // The transmitter comes second: the driver takes a pin that it makes an input from its output signal.
  auto unit = transmitter(sending);
  registers("  registers");
  int from = 0;
  for (int size : sizes) {
    transmit(unit, output + from, size, 0);
    check("send", parlio_tx_unit_wait_all_done(unit, 100));
    delay(2);
    from += 64;
  }
  if (Ending::Soft == taking.ending) {
    // The clock runs on after what was sent, so the receiver samples the idle value.
    parlio_transmit_config_t idle = {};
    idle.idle_value = 0x5A5A;
    check("send", parlio_tx_unit_transmit(unit, output, 32 * 8, &idle));
    delay(1);
    check("start", parlio_rx_soft_delimiter_start_stop(receiver, delimiter, true));
    delay(2);
  }
  report();
  if (Ending::Soft == taking.ending) check("stop", parlio_rx_soft_delimiter_start_stop(receiver, delimiter, false));
  leave();
  remove(unit);
}

// Data that count the clocks from 1 on, beside a valid line of any pattern ("-" low, "#" high).
static void pattern(const char *title, const char *valid, const Taking &taking) {
  line("%s", title);
  listen(taking);
  auto unit = transmitter({16, 1000000, PARLIO_BIT_PACK_ORDER_LSB, PARLIO_SHIFT_EDGE_NEG, false, false, PARLIO_CLK_SRC_PLL_F240M});
  int clocks = 0;
  for (; 0 != valid[clocks]; ++clocks) {
    output[3000 + 2 * clocks] = clocks + 1;
    output[3001 + 2 * clocks] = '#' == valid[clocks] ? 0x80 : 0;
  }
  transmit(unit, output + 3000, 2 * clocks, taking.inverted ? 0x8000 : 0);
  check("send", parlio_tx_unit_wait_all_done(unit, 100));
  delay(2);
  line("  %s, CFG0 %lx", valid, REG_READ(PARL_IO_RX_CFG0_REG));
  report();
  leave();
  remove(unit);
}

// The receiver on its own clock, sampling pads that stand still: the time of so many bytes.
static void sampleTime(uint32_t clock, int width, int bytes) {
  parlio_rx_unit_config_t config = {};
  config.trans_queue_depth = 4;
  config.max_recv_size = 4096;
  config.data_width = width;
  config.clk_src = PARLIO_CLK_SRC_DEFAULT;
  config.exp_clk_freq_hz = clock;
  config.clk_in_gpio_num = config.clk_out_gpio_num = config.valid_gpio_num = GPIO_NUM_NC;
  for (int n = 0; 16 > n; ++n) config.data_gpio_nums[n] = n < width ? DataPins[n] : GPIO_NUM_NC;
  parlio_rx_unit_handle_t receiver = nullptr;
  check("parlio_new_rx_unit", parlio_new_rx_unit(&config, &receiver));
  if (nullptr == receiver) return;
  for (int n = 0; width > n; ++n) gpio_set_pull_mode(DataPins[n], 0x5A >> (n & 7) & 1 ? GPIO_PULLUP_ONLY : GPIO_PULLDOWN_ONLY);
  parlio_rx_delimiter_handle_t delimiter = nullptr;
  parlio_rx_soft_delimiter_config_t soft = {};
  soft.sample_edge = PARLIO_SAMPLE_EDGE_POS;
  soft.eof_data_len = bytes;
  check("delimiter", parlio_new_rx_soft_delimiter(&soft, &delimiter));
  parlio_rx_event_callbacks_t callbacks = {};
  callbacks.on_receive_done = received;
  check("callbacks", parlio_rx_unit_register_event_callbacks(receiver, &callbacks, nullptr));
  check("enable", parlio_rx_unit_enable(receiver, true));
  memset(input, 0xEE, 64);
  parlio_receive_config_t receive = {};
  receive.delimiter = delimiter;
  uint32_t spent[3];
  for (uint32_t &one : spent) {
    check("receive", parlio_rx_unit_receive(receiver, input, bytes, &receive));
    uint32_t begun = esp_timer_get_time();
    check("start", parlio_rx_soft_delimiter_start_stop(receiver, delimiter, true));
    check("wait", parlio_rx_unit_wait_all_done(receiver, 200));
    one = receivedAt - begun;
    check("stop", parlio_rx_soft_delimiter_start_stop(receiver, delimiter, false));
  }
  line("sampling at %lu Hz, %d wide, %d bytes: %lu, %lu, %lu us, %lu bytes: %s", clock, width, bytes, spent[0], spent[1], spent[2], receivedBytes, hex(input, 8).c_str());
  check("disable", parlio_rx_unit_disable(receiver));
  check("delete", parlio_del_rx_delimiter(delimiter));
  check("delete", parlio_del_rx_unit(receiver));
}

void setup() {
  Serial.begin(115200);
  delay(1500);
  printed.reserve(24000);
  output = (uint8_t *)heap_caps_calloc(1, 4096, MALLOC_CAP_DMA);
  input = (uint8_t *)heap_caps_calloc(1, 4096, MALLOC_CAP_DMA);
  for (int n = 0; 4096 > n; ++n) output[n] = n * 29 + 0x81;

  // An earlier program may have left these pads to the low-power peripherals.
  for (int n = 0; 8 > n; ++n) rtc_gpio_deinit(DataPins[n]);

  registers("at the start");
  REG_WRITE(PCR_PARL_IO_CONF_REG, 1);
  registers("with its clock");
  // Every bit but the starts and the resets.
  REG_WRITE(PARL_IO_RX_CFG0_REG, 0x7FFBFFFD);
  REG_WRITE(PARL_IO_RX_CFG1_REG, 0xFFFFFFFB);
  REG_WRITE(PARL_IO_TX_CFG0_REG, 0xBFF7FFFF);
  REG_WRITE(PARL_IO_TX_CFG1_REG, 0xFFFFFFFF);
  REG_WRITE(PARL_IO_INT_ENA_REG, 0);
  registers("ones written");
  REG_WRITE(PCR_PARL_IO_CONF_REG, 3);
  registers("in reset");
  REG_WRITE(PCR_PARL_IO_CONF_REG, 1);
  registers("after its reset");
  REG_WRITE(PCR_PARL_IO_CONF_REG, 0);

  const auto Lsb = PARLIO_BIT_PACK_ORDER_LSB, Msb = PARLIO_BIT_PACK_ORDER_MSB;
  const auto Rising = PARLIO_SHIFT_EDGE_POS, Falling = PARLIO_SHIFT_EDGE_NEG;
  const auto Pll = PARLIO_CLK_SRC_PLL_F240M, Crystal = PARLIO_CLK_SRC_XTAL;
  wave("8 wide", {8, 5000, Lsb, Falling, false, false, Pll}, 6);
  wave("8 wide, on the rising edge", {8, 5000, Lsb, Rising, false, false, Pll}, 6);
  wave("8 wide with a valid line", {8, 5000, Lsb, Falling, true, false, Pll}, 6);
  wave("8 wide, two in a row", {8, 5000, Lsb, Falling, true, false, Pll}, 6, 5);
  wave("8 wide, two in a row of whole words", {8, 5000, Lsb, Falling, true, false, Pll}, 8, 4);
  wave("4 wide", {4, 5000, Lsb, Falling, false, false, Crystal}, 4);
  wave("4 wide, high bits first", {4, 5000, Msb, Falling, false, false, Crystal}, 4);
  wave("2 wide", {2, 5000, Lsb, Falling, true, false, Crystal}, 3);
  wave("2 wide, high bits first", {2, 5000, Msb, Falling, true, false, Crystal}, 3);
  wave("1 wide", {1, 5000, Lsb, Falling, true, false, Crystal}, 2);
  wave("1 wide, high bits first", {1, 5000, Msb, Rising, true, false, Crystal}, 2);
  wave("16 wide", {16, 5000, Lsb, Falling, false, false, Crystal}, 12);

  for (int bytes : {4, 6, 100, 4000}) sendTime(1000000, Pll, 8, bytes);
  for (uint32_t clock : {10000000u, 20000000u, 40000000u}) sendTime(clock, Pll, 8, 4000);
  sendTime(20000000, Pll, 16, 4000);
  sendTime(40000000, Pll, 16, 4000);
  sendTime(10000000, Pll, 1, 400);
  sendTime(3000000, Crystal, 8, 1000);

  const auto Up = PARLIO_SAMPLE_EDGE_POS, Down = PARLIO_SAMPLE_EDGE_NEG;
  const Sending Wide = {8, 1000000, Lsb, Falling, true, false, Pll}, WideRising = {8, 1000000, Lsb, Rising, true, false, Pll};
  there("sent on the falling edge, taken on the falling", Wide, {12}, {8, Ending::Level, 8, Lsb, Down});
  there("sent on the rising edge, taken on the rising", WideRising, {12}, {8, Ending::Level, 8, Lsb, Up});
  there("a length of 4, three frames", Wide, {4, 4, 4}, {8, Ending::Level, 4, Lsb, Down});
  there("a length of 6, frames of 4, 9, and 5", Wide, {4, 9, 5}, {8, Ending::Level, 6, Lsb, Down});
  there("by software", {8, 1000000, Lsb, Falling, false, false, Pll}, {4}, {8, Ending::Soft, 40, Lsb, Down});
  for (int width : {4, 2, 1})
    for (auto order : {Lsb, Msb}) {
      String title = String(width) + (Lsb == order ? " wide" : " wide, high bits first");
      there(title.c_str(), {width, 1000000, Lsb, Falling, true, false, Pll}, {8, 8}, {width, Ending::Level, 8, order, Down});
    }
  there("4 wide by the valid level alone", {4, 1000000, Lsb, Falling, true, false, Pll}, {8, 8}, {4, Ending::Level, 0, Lsb, Down});

  pattern("a level alone", "--#####---###-----", {8, Ending::Level, 0, Lsb, Down});
  pattern("a level alone, later the same", "--####################----------###-----", {8, Ending::Level, 0, Lsb, Down});
  pattern("a level and a length of 4", "--######---###-----#-----", {8, Ending::Level, 4, Lsb, Down});
  pattern("a low level and a length of 4", "##------###---#####-#####", {8, Ending::Level, 4, Lsb, Down, false, false, true});
  pattern("a pulse and a length of 4, included", "--#-------#---------#-------", {8, Ending::Pulse, 4, Lsb, Down, true});
  pattern("a pulse and a length of 4, not included", "--#-------#---------#-------", {8, Ending::Pulse, 4, Lsb, Down});
  pattern("a pulse and a length of 4, inverted", "##-#######-#########-#######", {8, Ending::Pulse, 4, Lsb, Down, true, false, true});
  pattern("a pulse and a length of 8, pulses in between", "--#--##-------#-#---------", {8, Ending::Pulse, 8, Lsb, Down, true});
  pattern("two pulses, both included", "--#---#----#--#------#-----#---", {8, Ending::TwoPulses, 0, Lsb, Down, true, true});
  pattern("two pulses, the start included", "--#---#----#--#------#-----#---", {8, Ending::TwoPulses, 0, Lsb, Down, true, false});
  pattern("two pulses, the end included", "--#---#----#--#------#-----#---", {8, Ending::TwoPulses, 0, Lsb, Down, false, true});
  pattern("two pulses, neither included", "--#---#----#--#------#-----#---", {8, Ending::TwoPulses, 0, Lsb, Down, false, false});
  pattern("two pulses and a length of 3", "--#------#----#--#------#-----#---", {8, Ending::TwoPulses, 3, Lsb, Down, true, true});
  pattern("a long pulse and a length of 4", "--########-------", {8, Ending::Pulse, 4, Lsb, Down, true});

  sampleTime(1000000, 8, 100);
  sampleTime(1000000, 16, 100);
  sampleTime(10000000, 4, 1000);
  sampleTime(20000000, 8, 4000);
  sampleTime(40000000, 1, 100);
}

void loop() {
  delay(1500);
  Serial.println("ParallelIo");
  Serial.print(printed);
  Serial.println("end");
}
