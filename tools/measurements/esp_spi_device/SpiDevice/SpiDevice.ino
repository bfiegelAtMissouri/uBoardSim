// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// SPI2 of an ESP32-C3, C6, or S3 as a device (a slave), with nothing wired: the program plays the controller on the pins through the
// GPIO matrix. Each line of levels has a data line's level after chip select falls and after each clock edge: 0, 1, or z
// where the pin follows its pull, so that nothing drives it.

#include "driver/gpio.h"
#include "driver/spi_slave.h"
#include "driver/spi_slave_hd.h"
#include "esp_heap_caps.h"
#include "esp_rom_gpio.h"
#include "hal/spi_ll.h"
#include "soc/gpio_reg.h"
#include "soc/gpio_sig_map.h"
#include "soc/spi_reg.h"

#if CONFIG_IDF_TARGET_ESP32C6
static const int clockPin = 18, selectPin = 20, dataPins[4] = {19, 21, 22, 23};
#elif CONFIG_IDF_TARGET_ESP32S3
static const int clockPin = 5, selectPin = 9, dataPins[4] = {6, 10, 11, 12};
#else
static const int clockPin = 4, selectPin = 6, dataPins[4] = {5, 7, 3, 10};
#endif

static const int dataSignals[4] = {FSPID_OUT_IDX, FSPIQ_OUT_IDX, FSPIWP_OUT_IDX, FSPIHD_OUT_IDX};
static spi_dev_t *const spi = &GPSPI2;

static bool idleHigh, trailing;   // the clock's polarity and phase

// Gives a data line to the program (it drives it) or to the controller.
static void takeLine(int line, bool program)
{
  esp_rom_gpio_connect_out_signal(dataPins[line], program ? SIG_GPIO_OUT_IDX : dataSignals[line], false, false);
  if (program) gpio_set_direction((gpio_num_t)dataPins[line], GPIO_MODE_INPUT_OUTPUT);
}

static void put(int pin, int level)
{
  gpio_set_level((gpio_num_t)pin, level);
  delayMicroseconds(1);
}

static char levelOf(int line)
{
  gpio_num_t pin = (gpio_num_t)dataPins[line];
  gpio_set_pull_mode(pin, GPIO_PULLUP_ONLY);
  delayMicroseconds(3);
  int up = gpio_get_level(pin);
  gpio_set_pull_mode(pin, GPIO_PULLDOWN_ONLY);
  delayMicroseconds(3);
  int down = gpio_get_level(pin);
  return up == down ? '0' + up : 'z';
}

static void setMode(int mode)
{
  spi_ll_slave_set_mode(spi, mode, false);
  idleHigh = 0 != (mode & 2);
  trailing = 0 != (mode & 1);
  put(clockPin, idleHigh);
}

static uint32_t raw(void) { return REG_READ(SPI_DMA_INT_RAW_REG(2)); }

static void clearInterrupts(void) { REG_WRITE(SPI_DMA_INT_CLR_REG(2), 0x1FFFFF); }

static void state(const char *when)
{
  Serial.printf("  %s: usr %d raw %06lx slave1 %08lx\n", when, (int)spi->cmd.usr, (unsigned long)raw(), (unsigned long)REG_READ(SPI_SLAVE1_REG(2)));
}

static void words(int count)
{
  Serial.print("  words");
  for (int n = 0; count > n; ++n) Serial.printf(" %08lx", (unsigned long)REG_READ(SPI_W0_REG(2) + 4 * n));
  Serial.println();
}

// The device's settings as ESP-IDF's driver makes them before each transaction.
static void prepare(bool arm = true)
{
  spi_ll_slave_reset(spi);
  spi_ll_cpu_tx_fifo_reset(spi);
  spi_ll_cpu_rx_fifo_reset(spi);
  for (int n = 0; 16 > n; ++n) REG_WRITE(SPI_W0_REG(2) + 4 * n, 0x01010101u * (n + 1) ^ 0x80C4A2F1u);
  spi_ll_enable_mosi(spi, 1);
  spi_ll_enable_miso(spi, 1);
  clearInterrupts();
  if (arm) spi_ll_user_start(spi);
}

static char seen[1300];
static int seenCount;

static void look(int line) { if ((int)sizeof seen - 1 > seenCount) seen[seenCount++] = levelOf(line); }

// Clocks bits in on MOSI, the most significant first, and notes MISO after each edge.
static void clockBits(uint32_t value, int bits, bool watch = true)
{
  for (int n = bits - 1; 0 <= n; --n) {
    int bit = value >> n & 1;
    if (!trailing) put(dataPins[0], bit);
    put(clockPin, !idleHigh);
    if (trailing) put(dataPins[0], bit);
    if (watch) look(1);
    put(clockPin, idleHigh);
    if (watch) look(1);
  }
}

static void beginSeen(void)
{
  seenCount = 0;
  look(1);
  seen[seenCount++] = ' ';
}

static void showSeen(void)
{
  seen[seenCount] = 0;
  Serial.printf("  MISO %s\n", seen);
}

static void select(int level) { put(selectPin, level); }

static void exchange(const char *name, uint32_t value, int bits, int count = 1, bool arm = true)
{
  Serial.println(name);
  prepare(arm);
  if (!arm) state("not armed");
  beginSeen();
  select(0);
  look(1);
  seen[seenCount++] = ' ';
  for (int n = 0; count > n; ++n) clockBits(value + n, bits, 24 >= bits * count);
  if (0 == bits * count || 8 < bits) state("before the end");
  select(1);
  seen[seenCount++] = ' ';
  look(1);
  showSeen();
  state("after");
}

static void fullDuplex(void)
{
  char name[60];
  for (int mode = 0; 4 > mode; ++mode) {
    setMode(mode);
    snprintf(name, sizeof name, "mode %d, 16 bits 9A6D", mode);
    exchange(name, 0x9A6D, 16);
    words(2);
  }
  setMode(0);
  static const int lengths[] = {0, 1, 2, 3, 5, 8, 9, 12, 17, 24};
  for (int bits : lengths) {
    snprintf(name, sizeof name, "%d bits of B5C396", bits);
    exchange(name, 0xB5C396 >> (24 - bits), bits);
    words(2);
  }
  exchange("66 bytes from 41", 0x41, 8, 66);
  words(16);
  spi_ll_set_rx_lsbfirst(spi, true);
  spi_ll_set_tx_lsbfirst(spi, true);
  exchange("least bit first, 16 bits 9A6D", 0x9A6D, 16);
  words(2);
  exchange("least bit first, 12 bits 9A6", 0x9A6, 12);
  words(2);
  spi_ll_set_rx_lsbfirst(spi, false);
  spi_ll_set_tx_lsbfirst(spi, false);
  spi->user.usr_mosi_highpart = 1;
  exchange("USR_MOSI_HIGHPART, 16 bits 9A6D", 0x9A6D, 16);
  words(10);
  spi->user.usr_mosi_highpart = 0;
  spi->user.usr_miso_highpart = 1;
  exchange("USR_MISO_HIGHPART, 16 bits 9A6D", 0x9A6D, 16);
  words(10);
  spi->user.usr_miso_highpart = 0;
  spi->ctrl.q_pol = 1;
  exchange("Q_POL, 8 bits 9A", 0x9A, 8);
  spi->ctrl.q_pol = 0;
  spi->misc.cs0_dis = 1;
  exchange("CS0_DIS, 8 bits 9A", 0x9A, 8);
  words(1);
  spi->misc.cs0_dis = 0;
  exchange("not armed, 8 bits 9A", 0x9A, 8, 1, false);
  words(1);

  Serial.println("a second transaction without arming again");
  exchange("  first, 8 bits 9A", 0x9A, 8);
  clearInterrupts();
  REG_WRITE(SPI_W0_REG(2), 0x000000C5);
  beginSeen();
  select(0);
  look(1);
  clockBits(0x3C, 8);
  select(1);
  showSeen();
  state("after");
  words(1);

  Serial.println("armed after 4 of 12 bits");
  prepare(false);
  beginSeen();
  select(0);
  look(1);
  clockBits(0x9, 4);
  spi_ll_user_start(spi);
  look(1);
  clockBits(0xA6, 8);
  select(1);
  showSeen();
  state("after");
  words(1);

  Serial.println("words written after 4 of 16 bits");
  prepare();
  beginSeen();
  select(0);
  look(1);
  clockBits(0x9, 4);
  REG_WRITE(SPI_W0_REG(2), 0x00003C5A);
  clockBits(0xA6D, 12);
  words(1);
  select(1);
  showSeen();
  state("after");
  words(1);

  Serial.println("clocks while not selected");
  prepare();
  beginSeen();
  clockBits(0xA5, 8);
  select(0);
  look(1);
  clockBits(0x9A, 8);
  select(1);
  showSeen();
  state("after");
  words(1);

  Serial.println("without USR_MISO and USR_MOSI, 8 bits 9A");
  prepare(false);
  spi->user.usr_miso = 0;
  spi->user.usr_mosi = 0;
  spi_ll_user_start(spi);
  beginSeen();
  select(0);
  look(1);
  clockBits(0x9A, 8);
  select(1);
  showSeen();
  state("after");
  words(1);
}

// Clocks bytes of a pattern in and shows the bytes that MISO has at the leading edges.
static void bytesOut(int count, bool printAll)
{
  Serial.print("  MISO bytes");
  for (int n = 0; count > n; ++n) {
    int value = 0;
    for (int bit = 7; 0 <= bit; --bit) {
      put(dataPins[0], (0x41 + n) >> bit & 1);
      put(clockPin, 1);
      value = value << 1 | gpio_get_level((gpio_num_t)dataPins[1]);
      put(clockPin, 0);
    }
    if (printAll || count - 6 <= n) Serial.printf(" %02x", value);
  }
  Serial.println();
}

static void fill(uint32_t seed) { for (int n = 0; 16 > n; ++n) REG_WRITE(SPI_W0_REG(2) + 4 * n, 0x01010101u * (n + 1) ^ seed); }

// Which of the bytes to be sent the device fetches before the transaction.
static void fetches(void)
{
  setMode(0);
  static const char *const names[] = {"the buffer, then BUF_AFIFO_RST", "BUF_AFIFO_RST, then the buffer", "the buffer alone", "the buffer after 1 byte", "SOFT_RESET, then the buffer", "the buffer, then SOFT_RESET"};
  for (int way = 0; 6 > way; ++way) {
    fill(0x80C4A2F1);
    spi_ll_slave_reset(spi);
    spi_ll_cpu_tx_fifo_reset(spi);
    Serial.println(names[way]);
    if (1 == way) spi_ll_cpu_tx_fifo_reset(spi);
    if (4 == way) spi_ll_slave_reset(spi);
    if (3 != way) fill(0x3C5A7E18);
    if (0 == way) spi_ll_cpu_tx_fifo_reset(spi);
    if (5 == way) spi_ll_slave_reset(spi);
    select(0);
    if (3 == way) {
      bytesOut(1, true);
      fill(0x3C5A7E18);
    }
    bytesOut(24, true);
    select(1);
  }
  Serial.println("70 bytes");
  fill(0x80C4A2F1);
  spi_ll_cpu_tx_fifo_reset(spi);
  select(0);
  bytesOut(70, false);
  select(1);
  words(16);
}

// A half-duplex transaction: a command and an address byte, a dummy byte, and data bytes that the device sends or takes. The
// lines of the address and of the data are 1, 2, or 4.
static void command(const char *name, int code, bool reads, int bytes, int addressLines = 1, int dataLines = 1, int address = 5, int commandLines = 1)
{
  Serial.printf("%s, command %02x address %02x\n", name, code, address);
  spi_ll_slave_reset(spi);
  spi_ll_cpu_tx_fifo_reset(spi);
  spi_ll_cpu_rx_fifo_reset(spi);
  for (int n = 0; 16 > n; ++n) REG_WRITE(SPI_W0_REG(2) + 4 * n, 0x01010101u * (n + 1) ^ 0x80C4A2F1u);
  clearInterrupts();
  for (int line = 0; 4 > line; ++line) takeLine(line, true);
  takeLine(1, 1 == addressLines);
  if (1 == addressLines) takeLine(1, false);
  select(0);
  uint8_t head[3] = {(uint8_t)code, (uint8_t)address, 0};
  for (int n = 0; 3 > n; ++n) {
    int width = 0 == n ? commandLines : 1 == n ? addressLines : 0;
    if (4 == width || 2 == width) for (int line = 0; width > line; ++line) takeLine(line, true);
    // The dummy phase is always 8 clocks.
    int cycles = 0 == width ? 8 : 8 / width;
    for (int c = 0; cycles > c; ++c) {
      for (int line = 0; width > line; ++line) put(dataPins[line], head[n] >> (8 - width * (c + 1) + line) & 1);
      put(clockPin, 1);
      if (2 == n && 7 == c && reads) for (int line = 0; 4 > line; ++line) takeLine(line, false);
      put(clockPin, 0);
    }
  }
  if (reads) Serial.print("  data");
  for (int n = 0; bytes > n; ++n) {
    char levels[9] = {};
    int cycles = 8 / dataLines;
    for (int c = 0; cycles > c; ++c) {
      if (!reads) for (int line = 0; dataLines > line; ++line) put(dataPins[line], (0x9A + 0x31 * n) >> (8 - dataLines * (c + 1) + line) & 1);
      put(clockPin, 1);
      if (reads) for (int line = 0; dataLines > line; ++line) levels[c * dataLines + dataLines - 1 - line] = levelOf(1 == dataLines ? 1 : line);
      put(clockPin, 0);
    }
    if (reads) Serial.printf(" %s", levels);
  }
  if (reads) Serial.println();
  select(1);
  state("after");
  for (int line = 0; 4 > line; ++line) takeLine(line, true);
  if (!reads) words(4);
}

static void halfDuplex(void)
{
  spi_ll_slave_hd_init(spi);
  setMode(0);
  REG_WRITE(SPI_USER2_REG(2), 7u << 28);
  REG_WRITE(SPI_USER1_REG(2), 7u << 27 | 7);
  spi->user.usr_command = spi->user.usr_addr = spi->user.usr_dummy = 1;
  spi_ll_enable_miso(spi, 1);
  spi_ll_enable_mosi(spi, 1);
  REG_SET_BIT(SPI_SLAVE_REG(2), BIT(10) | BIT(11));   // SLAVE1 keeps the length of the buffer commands
  command("write buffer", 0x01, false, 3);
  command("write buffer", 0x01, false, 3, 1, 1, 0x3E);
  command("read buffer", 0x02, true, 3);
  command("read buffer", 0x02, true, 3, 1, 1, 0x3E);
  command("write buffer, two lines", 0x11, false, 3, 1, 2);
  command("read buffer, two lines", 0x12, true, 3, 1, 2);
  command("read buffer, address on two too", 0x52, true, 3, 2, 2);
  command("write buffer, four lines", 0x21, false, 3, 1, 4);
  command("read buffer, four lines", 0x22, true, 3, 1, 4);
  command("write buffer, address on four too", 0xA1, false, 3, 4, 4);
  command("read buffer, address on four too", 0xA2, true, 3, 4, 4);
  static const uint8_t codes[] = {0x05, 0x07, 0x08, 0x09, 0x0A, 0x00, 0x0B, 0x31, 0x72, 0x38, 0xF1};
  for (uint8_t code : codes) command("other", code, false, 0);
  command("to four lines throughout", 0x06, false, 0);
  Serial.printf("  user %08lx\n", (unsigned long)REG_READ(SPI_USER_REG(2)));
  command("read buffer, four lines throughout", 0xA2, true, 2, 4, 4, 5, 4);
  command("back to one line", 0xDD, false, 0, 4, 4, 5, 4);
  Serial.printf("  user %08lx\n", (unsigned long)REG_READ(SPI_USER_REG(2)));
  command("read buffer", 0x02, true, 1);
}

// ESP-IDF's driver with DMA: what it says it received for transactions shorter and longer than the ones it was given.
static void driver(spi_dma_chan_t dma)
{
  spi_bus_config_t bus = {};
  bus.mosi_io_num = dataPins[0];
  bus.miso_io_num = dataPins[1];
  bus.sclk_io_num = clockPin;
  bus.quadwp_io_num = bus.quadhd_io_num = -1;
  spi_slave_interface_config_t device = {};
  device.spics_io_num = selectPin;
  device.queue_size = 3;
  esp_err_t made = spi_slave_initialize(SPI2_HOST, &bus, &device, dma);
  Serial.printf("the driver %s DMA: %s\n", SPI_DMA_DISABLED == dma ? "without" : "with", esp_err_to_name(made));
  static const int pinsIn[] = {clockPin, selectPin, dataPins[0]};
  for (int pin : pinsIn) {
    gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(pin, SIG_GPIO_OUT_IDX, false, false);
  }
  idleHigh = trailing = false;
  select(1);
  put(clockPin, 0);
  uint8_t *out = (uint8_t *)heap_caps_malloc(128, MALLOC_CAP_DMA), *in = (uint8_t *)heap_caps_malloc(128, MALLOC_CAP_DMA);
  static const struct { int given, clocked; } cases[] = {{64, 64}, {64, 96}, {64, 24}, {64, 20}, {64, 160}, {512, 512}, {32, 0}};
  for (auto one : cases) {
    for (int n = 0; 128 > n; ++n) out[n] = 0xC3 + 29 * n, in[n] = 0xEE;
    spi_slave_transaction_t work = {};
    work.length = one.given;
    work.tx_buffer = out;
    work.rx_buffer = in;
    spi_slave_queue_trans(SPI2_HOST, &work, 10);
    delay(1);
    beginSeen();
    select(0);
    look(1);
    seen[seenCount++] = ' ';
    uint32_t bits = 0x9A6D35B1;
    for (int n = 0; one.clocked > n; ++n) {
      int bit = bits >> 31;
      bits = bits << 1 | (uint32_t)bit;
      if (31 == n % 32) bits += 0x01020304;
      clockBits(bit, 1, 160 >= one.clocked);
    }
    state("before the end");
    select(1);
    spi_slave_transaction_t *done = NULL;
    esp_err_t got = spi_slave_get_trans_result(SPI2_HOST, &done, 20);
    Serial.printf("  %d bits given, %d clocked: %s, trans_len %d\n", one.given, one.clocked, esp_err_to_name(got), NULL == done ? -1 : (int)done->trans_len);
    if (160 >= one.clocked) showSeen();
    Serial.print("  received");
    for (int n = 0; min(24, one.given / 8 + 4) > n; ++n) Serial.printf(" %02x", in[n]);
    Serial.println();
    state("after");
    if (NULL == done) {
      select(0);
      clockBits(0, 8, false);
      select(1);
      spi_slave_get_trans_result(SPI2_HOST, &done, 20);
    }
  }
  heap_caps_free(out);
  heap_caps_free(in);
  spi_slave_free(SPI2_HOST);
}

// ESP-IDF's half-duplex driver: its DMA commands, 03 for the controller's data and 04 for the device's.
static void halfDuplexDriver(void)
{
  spi_bus_config_t bus = {};
  bus.mosi_io_num = dataPins[0];
  bus.miso_io_num = dataPins[1];
  bus.sclk_io_num = clockPin;
  bus.quadwp_io_num = bus.quadhd_io_num = -1;
  bus.max_transfer_sz = 128;
  spi_slave_hd_slot_config_t device = {};
  device.spics_io_num = selectPin;
  device.command_bits = device.address_bits = device.dummy_bits = 8;
  device.queue_size = 2;
  device.dma_chan = SPI_DMA_CH_AUTO;
  Serial.printf("the half-duplex driver: %s\n", esp_err_to_name(spi_slave_hd_init(SPI2_HOST, &bus, &device)));
  static const int pinsIn[] = {clockPin, selectPin, dataPins[0]};
  for (int pin : pinsIn) {
    gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(pin, SIG_GPIO_OUT_IDX, false, false);
  }
  select(1);
  put(clockPin, 0);
  uint8_t *out = (uint8_t *)heap_caps_malloc(128, MALLOC_CAP_DMA), *in = (uint8_t *)heap_caps_malloc(128, MALLOC_CAP_DMA);
  for (int n = 0; 128 > n; ++n) out[n] = 0xC3 + 29 * n, in[n] = 0xEE;
  spi_slave_hd_data_t give = {}, take = {};
  give.data = out;
  take.data = in;
  give.len = take.len = 16;
  spi_slave_hd_queue_trans(SPI2_HOST, SPI_SLAVE_CHAN_TX, &give, 10);
  spi_slave_hd_queue_trans(SPI2_HOST, SPI_SLAVE_CHAN_RX, &take, 10);
  delay(1);
  static const struct { int code, bytes; } steps[] = {{4, 6}, {4, 4}, {3, 5}, {3, 3}, {7, 0}, {4, 6}, {8, 0}};
  for (auto one : steps) {
    Serial.printf(" command %02x, %d bytes\n", one.code, one.bytes);
    uint32_t head = (uint32_t)one.code << 16 | 0x500;
    select(0);
    for (int bit = 23; 0 <= bit; --bit) {
      put(dataPins[0], head >> bit & 1);
      put(clockPin, 1);
      put(clockPin, 0);
    }
    if (0 != one.bytes) bytesOut(one.bytes, true);
    select(1);
    delay(1);
    state("after");
    for (int way = 0; 2 > way; ++way) {
      spi_slave_hd_data_t *done = NULL;
      esp_err_t got = spi_slave_hd_get_trans_res(SPI2_HOST, 0 == way ? SPI_SLAVE_CHAN_TX : SPI_SLAVE_CHAN_RX, &done, 0);
      if (ESP_OK == got) Serial.printf("  %s done, %d bytes\n", 0 == way ? "sending" : "receiving", (int)done->trans_len);
    }
  }
  Serial.print("  received");
  for (int n = 0; 20 > n; ++n) Serial.printf(" %02x", in[n]);
  Serial.println();
  spi_slave_hd_deinit(SPI2_HOST);
  heap_caps_free(out);
  heap_caps_free(in);
}

static void registers(void)
{
  spi_bus_config_t bus = {};
  bus.mosi_io_num = dataPins[0];
  bus.miso_io_num = dataPins[1];
  bus.sclk_io_num = clockPin;
  bus.quadwp_io_num = dataPins[2];
  bus.quadhd_io_num = dataPins[3];
  spi_slave_interface_config_t device = {};
  device.spics_io_num = selectPin;
  device.queue_size = 1;
  spi_slave_initialize(SPI2_HOST, &bus, &device, SPI_DMA_DISABLED);
  REG_WRITE(SPI_DMA_INT_ENA_REG(2), 0);
  static const int pinsIn[] = {clockPin, selectPin, dataPins[0]};
  for (int pin : pinsIn) {
    gpio_set_direction((gpio_num_t)pin, GPIO_MODE_INPUT_OUTPUT);
    esp_rom_gpio_connect_out_signal(pin, SIG_GPIO_OUT_IDX, false, false);
  }
  esp_rom_gpio_connect_in_signal(clockPin, FSPICLK_IN_IDX, false);
  esp_rom_gpio_connect_in_signal(selectPin, FSPICS0_IN_IDX, false);
  for (int line = 0; 4 > line; ++line) {
    gpio_input_enable((gpio_num_t)dataPins[line]);
    esp_rom_gpio_connect_in_signal(dataPins[line], dataSignals[line], false);   // the input and output numbers are the same
  }
  takeLine(1, false);
  select(1);
  Serial.print("registers");
  for (int n = 0; 0x3C > n; n += 4) Serial.printf(" %08lx", (unsigned long)REG_READ(SPI_CMD_REG(2) + n));
  Serial.printf(" slave %08lx\n", (unsigned long)REG_READ(SPI_SLAVE_REG(2)));
}

void setup() { Serial.begin(115200); }

void loop()
{
  delay(1500);
  Serial.println("SpiDevice");
  registers();
  fullDuplex();
  fetches();
  halfDuplex();
  spi_slave_free(SPI2_HOST);
  driver(SPI_DMA_DISABLED);
  driver(SPI_DMA_CH_AUTO);
  halfDuplexDriver();
  Serial.println("end");
}
