// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// What an ESP32's CAN controller (TWAI) does on its lines and in its registers, bit by bit. No wires: the program is the
// bus. It reads the controller's TX pad and drives the pad of its RX, which follows TX except in the bits where a test's
// script says otherwise: '0' puts a dominant level on the bus, '1' a recessive one, and '.' leaves it to the controller.
// Each change of TX, the status, the interrupts, the error counters, and the message count is printed with its time in
// hundredths of a bit from the test's start of frame.

#include <Arduino.h>
#include "esp_private/periph_ctrl.h"
#include "esp_rom_gpio.h"
#include "hal/gpio_ll.h"
#include "hal/twai_ll.h"
#include "soc/gpio_sig_map.h"
#include "soc/soc.h"
#include "soc/gpio_reg.h"

#if CONFIG_IDF_TARGET_ESP32C6
#define CAN DR_REG_TWAI0_BASE
#define CAN_TX TWAI0_TX_IDX
#define CAN_RX TWAI0_RX_IDX
static const uint32_t ClockMhz = 40;
#elif CONFIG_IDF_TARGET_ESP32S3
#define CAN 0x6002B000
#define CAN_TX TWAI_TX_IDX
#define CAN_RX TWAI_RX_IDX
static const uint32_t ClockMhz = 80;
#else
#define CAN 0x6002B000
#define CAN_TX TWAI_TX_IDX
#define CAN_RX TWAI_RX_IDX
static const uint32_t ClockMhz = 80;
#endif
#define R(n) (*(volatile uint32_t *)(CAN + 4 * (n)))
enum { Mode, Command, Status, Interrupt, Enable, Timing0 = 6, Timing1, LostAt = 11, ErrorCode, WarningLimit, RxErrors, TxErrors, Buffer, Messages = 29, Divider = 31 };

static const int TxPin = 4, RxPin = 5;
static const uint32_t BitMicros = 40;  // a quantum is a tenth of it; the sample point is at 80 %

struct Event { uint32_t time; uint16_t status; uint8_t tx, rx, interrupts, lost, error, rec, tec, messages; };
static Event events[500];
static int eventCount;
static uint8_t script[1500];
static int scriptLength;

static void moduleReset() {
  int __DECLARE_RCC_ATOMIC_ENV __attribute__((unused)) = 0;
  twai_ll_enable_bus_clock(0, true);
  twai_ll_reset_register(0);
#if CONFIG_IDF_TARGET_ESP32C6
  twai_ll_set_clock_source(0, TWAI_CLK_SRC_XTAL);
  twai_ll_enable_clock(0, true);
#endif
}

// The bits of a frame from its start of frame through its CRC, with stuff bits; then the CRC delimiter, the ACK slot (left to the
// controller), the ACK delimiter, 7 bits of end of frame, and 3 of intermission.
static void put(char c) { if (scriptLength < (int)sizeof script) script[scriptLength++] = c; }
static void putText(const char *s) { while (*s) put(*s++); }

static int crcFlip = -1;
static void putFrame(uint32_t id, bool extended, bool remote, int dlc, const uint8_t *data, bool tail = true) {
  uint8_t bits[160]; int n = 0;
  auto add = [&](uint32_t value, int count) { while (count--) bits[n++] = value >> count & 1; };
  add(0, 1);
  if (extended) { add(id >> 18, 11); add(3, 2); add(id & 0x3FFFF, 18); add(remote, 1); add(0, 2); }
  else { add(id, 11); add(remote, 1); add(0, 2); }
  add(dlc, 4);
  if (!remote) for (int i = 0; i < dlc && i < 8; ++i) add(data[i], 8);
  uint32_t crc = 0;
  for (int i = 0; i < n; ++i) { bool next = bits[i] ^ (crc >> 14 & 1); crc = crc << 1 & 0x7FFF; if (next) crc ^= 0x4599; }
  if (0 <= crcFlip) crc ^= 1u << crcFlip;
  add(crc, 15);
  int run = 0, last = 2;
  for (int i = 0; i < n; ++i) {
    put('0' + bits[i]);
    if (bits[i] == last) ++run; else { last = bits[i]; run = 1; }
    if (5 == run) { last = !last; run = 1; put('0' + last); }
  }
  if (tail) putText("1.11111111111");
}

static void configure(uint32_t mode, int tec = 0, int rec = 0) {
  moduleReset();
  esp_rom_gpio_pad_select_gpio(TxPin);
  esp_rom_gpio_pad_select_gpio(RxPin);
  REG_WRITE(GPIO_OUT_W1TS_REG, 1u << RxPin);
  pinMode(RxPin, OUTPUT);
  digitalWrite(RxPin, HIGH);
  gpio_ll_input_enable(&GPIO, (gpio_num_t)RxPin);
  esp_rom_gpio_connect_in_signal(RxPin, CAN_RX, false);
  pinMode(TxPin, OUTPUT);
  esp_rom_gpio_connect_out_signal(TxPin, CAN_TX, false, false);
  gpio_ll_input_enable(&GPIO, (gpio_num_t)TxPin);
  R(Mode) = 1;
  R(Divider) = 0x80;
  R(Timing0) = ClockMhz * BitMicros / 10 / 2 - 1;  // SJW 1
  R(Timing1) = 6 | 1 << 4;
  for (int i = 0; i < 4; ++i) { R(Buffer + i) = 0; R(Buffer + 4 + i) = 0xFF; }
  R(TxErrors) = tec;
  R(RxErrors) = rec;
  R(Enable) = 0xFF;
  (void)R(Interrupt); (void)R(LostAt); (void)R(ErrorCode);
  R(Mode) = mode;
}

static void load(uint32_t id, bool extended, bool remote, int dlc, const uint8_t *data) {
  int n = Buffer;
  R(n++) = extended << 7 | remote << 6 | dlc;
  if (extended) for (int i = 0; i < 4; ++i) R(n++) = id << 3 >> (24 - 8 * i) & 0xFF;
  else { R(n++) = id >> 3; R(n++) = id << 5 & 0xFF; }
  for (int i = 0; i < 8 && !remote; ++i) R(n++) = data[i];
}

// Runs the script for `bits` bits. With `fromTx`, it begins at the controller's own start of frame; otherwise at once. `later`: a command
// written at bit `laterAt`.
static uint32_t cyclesPerBit;
static void run(int bits, bool fromTx, uint32_t command, int laterAt = -1, uint32_t later = 0, bool laterIsMode = false) {
  eventCount = 0;
  Event last = {}; last.tx = 1; last.rx = 1; last.status = 0xFFFF;
  portDISABLE_INTERRUPTS();
  uint32_t begun = ESP.getCycleCount(), start = begun;
  bool started = !fromTx;
  int rx = 1;
  if (command) R(Command) = command;
  while (true) {
    uint32_t cycles = ESP.getCycleCount();
    int tx = REG_READ(GPIO_IN_REG) >> TxPin & 1;
    if (!started && !tx) { started = true; start = cycles; }
    uint32_t since = cycles - start;
    int bit = since / cyclesPerBit;
    if (started ? bit >= bits : since > 40 * cyclesPerBit) break;
    char c = started && bit < scriptLength ? script[bit] : '.';
    int level = '.' == c ? tx : c - '0';
    if (level != rx) {
      rx = level;
      REG_WRITE(rx ? GPIO_OUT_W1TS_REG : GPIO_OUT_W1TC_REG, 1u << RxPin);
    }
    if (0 <= laterAt && started && bit >= laterAt) { laterAt = -1; if (laterIsMode) R(Mode) = later; else R(Command) = later; }
    Event now = {};
    now.status = R(Status); now.tx = tx; now.rx = rx; now.interrupts = R(Interrupt); now.rec = R(RxErrors); now.tec = R(TxErrors); now.messages = R(Messages);
    if (now.status != last.status || now.tx != last.tx || (now.interrupts != last.interrupts && now.interrupts) || now.rec != last.rec || now.tec != last.tec || now.messages != last.messages) {
      now.time = started ? (uint64_t)since * 100 / cyclesPerBit : 0;
      if (now.interrupts & 0x40) now.lost = R(LostAt);
      if (now.interrupts & 0x80) now.error = R(ErrorCode);
      if (eventCount < 500) events[eventCount++] = now;
      last = now;
    }
  }
  portENABLE_INTERRUPTS();
  REG_WRITE(GPIO_OUT_W1TS_REG, 1u << RxPin);
}

static void show(const char *name) {
  Serial.printf("[%s]\n", name);
  for (int i = 0; i < eventCount; ++i) {
    Event &e = events[i];
    Serial.printf("%6lu t%d r%d st%03x ir%02x rec%u tec%u m%u", (unsigned long)e.time, e.tx, e.rx, e.status, e.interrupts, e.rec, e.tec, e.messages);
    if (e.interrupts & 0x40) Serial.printf(" lost%u", e.lost);
    if (e.interrupts & 0x80) Serial.printf(" ecc%02x", e.error);
    Serial.println();
    if (31 == i % 32) delay(5);
  }
  Serial.printf(" end mode%02lx\n", (unsigned long)R(Mode));
  delay(20);
}

static const uint8_t Data[8] = {0xAB, 0xCD, 0x00, 0xFF, 0x55, 0x12, 0x34, 0x56};

// A frame the controller sends, on a bus that follows it but for `change`: pairs of a bit's number and its level.
static void sends(const char *name, uint32_t mode, uint32_t command, int bits, std::initializer_list<std::pair<int, char>> changes, int tec = 0, int rec = 0,
                  int laterAt = -1, uint32_t later = 0, bool laterIsMode = false) {
  scriptLength = 0;
  memset(script, '.', sizeof script);
  for (auto &c : changes) script[c.first] = c.second;
  scriptLength = sizeof script;
  configure(mode, tec, rec);
  delayMicroseconds(12 * BitMicros);
  load(0x123, false, false, 1, Data);
  run(bits, true, command, laterAt, later, laterIsMode);
  show(name);
}

static void hears(const char *name, uint32_t mode, int bits, int tec = 0, int rec = 0) {
  configure(mode, tec, rec);
  delayMicroseconds(20 * BitMicros);
  run(bits, false, 0);
  show(name);
}

static void registers(const char *name) {
  Serial.printf("%s:", name);
  for (int i = 0; i < 32; ++i) Serial.printf(" %lx", (unsigned long)R(i));
  Serial.println();
}

static void measure() {
  cyclesPerBit = getCpuFrequencyMhz() * BitMicros;
  Serial.printf("CAN controller lines, %s, %lu MHz\n", CONFIG_IDF_TARGET, (unsigned long)getCpuFrequencyMhz());
  moduleReset();
  registers("after the module's reset");
  for (int i : {4, 6, 7, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 28, 31}) R(i) = 0xFFFFFFFF;
  registers("reset mode, ones written");
  for (int i : {4, 6, 7, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 28, 31}) R(i) = 0;
  registers("reset mode, zeros written");
  configure(0);
  registers("operating, at once");
  delayMicroseconds(20 * BitMicros);
  registers("operating, 20 bits later");
  for (int i : {4, 6, 7, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 28, 31}) R(i) = 0xFFFFFFFF;
  registers("operating, ones written");
  R(Mode) = 1;
  registers("reset mode again");
  R(Mode) = 0xFFFFFFFF;
  registers("mode, ones written");
  delay(20);

  // Frame 0x123 with the byte 0xAB: 0 00100100011 0 0 0 0001 10101011 + CRC.
  sends("self test, self reception", 4, 0x10, 90, {});
  sends("self test, transmission request", 4, 0x01, 90, {});
  sends("self test, both requests", 4, 0x11, 90, {});
  scriptLength = 0;
  putFrame(0x123, false, false, 1, Data, false);
  int slot = scriptLength + 1;  // the ACK slot's bit
  Serial.printf("ACK slot is bit %d\n", slot);
  sends("acknowledged", 0, 1, 90, {{slot, '0'}});
  sends("acknowledged, self reception", 0, 0x10, 90, {{slot, '0'}});
  sends("no acknowledgment", 0, 1, 260, {});
  sends("no acknowledgment, single shot", 0, 3, 120, {});
  sends("no acknowledgment, TEC 120", 0, 1, 300, {}, 120);
  sends("no acknowledgment, TEC 127", 0, 1, 300, {}, 127);
  sends("acknowledged, TEC 130", 0, 1, 100, {{slot, '0'}}, 130);
  sends("acknowledged, TEC 128 and another at once", 0, 1, 180, {{slot, '0'}}, 128, 0, 65, 1);
  sends("bit error, dominant in data", 0, 1, 160, {{20, '0'}, {21, '0'}, {22, '0'}});
  sends("bit error, recessive in data", 0, 1, 160, {{21, '1'}, {23, '1'}, {25, '1'}, {27, '1'}});
  sends("bit error, dominant in the CRC delimiter", 0, 1, 160, {{slot - 1, '0'}});
  sends("bit error, dominant in the ACK delimiter", 0, 1, 160, {{slot, '0'}, {slot + 1, '0'}});
  sends("dominant in the first bit of EOF", 0, 1, 160, {{slot, '0'}, {slot + 2, '0'}});
  sends("dominant in the last bit of EOF", 0, 1, 160, {{slot, '0'}, {slot + 8, '0'}});
  sends("dominant in intermission's first bit", 0, 1, 160, {{slot, '0'}, {slot + 9, '0'}});
  sends("start of frame not on the bus", 0, 1, 100, {{0, '1'}});
  sends("bus error 248", 0, 1, 400, {}, 248);
  sends("bus off and out of reset mode", 0, 1, 2000, {}, 248, 5, 100, 0, true);
  sends("aborted at bit 10, no acknowledgment", 0, 1, 160, {}, 0, 0, 10, 2);
  sends("aborted at bit 10, acknowledged", 0, 1, 160, {{slot, '0'}}, 0, 0, 10, 2);
  sends("reset mode at bit 10", 0, 1, 60, {}, 0, 0, 10, 1, true);
  sends("listen only", 2, 1, 60, {});

  // Arbitration lost to a frame with a lower identifier: 0x120, 0x103, a remote frame of 0x123's own data frame.
  for (uint32_t id : {0x023u, 0x120u, 0x122u}) {
    scriptLength = 0;
    putFrame(id, false, false, 2, Data);
    script[slot = scriptLength - 12] = '0';
    char name[60];
    configure(0); delayMicroseconds(20 * BitMicros); load(0x123, false, false, 1, Data);
    run(220, true, 1);
    snprintf(name, sizeof name, "lost to %03lx", (unsigned long)id); show(name);
    configure(0); delayMicroseconds(20 * BitMicros); load(0x123, false, false, 1, Data);
    run(120, true, 3);
    snprintf(name, sizeof name, "lost to %03lx, single shot", (unsigned long)id); show(name);
  }
  // A remote frame loses to the data frame, a remote extended frame at each of its later bits.
  scriptLength = 0; putFrame(0x123, false, false, 1, Data);
  configure(0); delayMicroseconds(20 * BitMicros); load(0x123, false, true, 1, Data);
  run(80, true, 3); show("remote lost to data");
  configure(0); delayMicroseconds(20 * BitMicros); load(0x123u << 18, true, false, 1, Data);
  run(80, true, 3); show("extended lost to standard");
  for (uint32_t id : {0x048D1234u, 0x048F1234u, 0x048D1235u}) {
    scriptLength = 0; putFrame(0x048D1234u, true, false, 1, Data);
    configure(0); delayMicroseconds(20 * BitMicros); load(id, true, 0x048D1234u == id, 1, Data);
    run(110, true, 3); show(0x048D1234u == id ? "extended remote lost to data" : 0x048F1234u == id ? "extended lost at ID 17" : "extended lost at ID 0");
  }
  // A dominant level where the controller sends a recessive stuff bit in arbitration is a stuff error.
  scriptLength = 0;
  memset(script, '.', 64); scriptLength = 64; script[5] = '0';
  configure(0); delayMicroseconds(20 * BitMicros); load(0x00F, false, false, 1, Data);
  run(100, true, 3); show("dominant in arbitration's stuff bit");

  // Frames heard.
  scriptLength = 0; putFrame(0x321, false, false, 2, Data);
  hears("a frame", 0, 100);
  hears("a frame, listen only", 2, 100);
  hears("a frame, REC 5", 0, 100, 0, 5);
  hears("a frame, REC 130", 0, 100, 0, 130);
  int end = scriptLength;
  for (int at : {end - 13, end - 12, end - 11, end - 10, end - 5, end - 4, end - 3, end - 2, end - 1}) {
    char was = script[at], name[60];
    script[at] = '0';
    snprintf(name, sizeof name, "a frame with bit %d from its end dominant", end - at);
    hears(name, 0, 130);
    script[at] = was;
  }
  scriptLength = 0; crcFlip = 3; putFrame(0x321, false, false, 2, Data); crcFlip = -1;
  hears("a frame with a wrong CRC", 0, 130);
  hears("a frame with a wrong CRC, listen only", 2, 130);
  scriptLength = 0; putText("0000000111111111111111111111");
  hears("seven dominant bits", 0, 60);
  hears("seven dominant bits, listen only", 2, 60);
  hears("seven dominant bits, REC 125", 0, 60, 0, 125);
  hears("seven dominant bits, REC 130", 0, 60, 0, 130);
  scriptLength = 0; for (int i = 0; i < 60; ++i) put('0');
  hears("sixty dominant bits", 0, 120);
  // Two frames 3 bits apart, and the second one from intermission's third bit on.
  scriptLength = 0; putFrame(0x321, false, false, 2, Data); putFrame(0x322, false, true, 0, Data);
  hears("two frames", 0, 160);
  scriptLength = 0; putFrame(0x321, false, false, 2, Data); --scriptLength; putFrame(0x322, false, true, 0, Data);
  hears("two frames, two bits of intermission", 0, 160);
  // A transmission asked for while a frame is on the bus.
  scriptLength = 0; putFrame(0x321, false, false, 2, Data);
  configure(0); delayMicroseconds(20 * BitMicros); load(0x123, false, false, 1, Data);
  run(150, false, 0, 10, 3); show("request while a frame is on the bus");

  // Requests and aborts while the bus is another node's, and before 11 recessive bits have shown it idle.
  configure(0); delayMicroseconds(20 * BitMicros); load(0x123, false, false, 1, Data);
  R(Command) = 1;
  run(150, false, 0, 20, 2); show("request before a frame, aborted in it");
  configure(0); delayMicroseconds(20 * BitMicros); load(0x123, false, false, 1, Data);
  run(150, false, 0, 10, 1); show("request in a frame");
  scriptLength = 0;
  configure(0); load(0x123, false, false, 1, Data);
  run(40, false, 1); show("request as the bus is not yet idle");
  configure(0); load(0x123, false, false, 1, Data);
  run(40, false, 1, 5, 2); show("request as the bus is not yet idle, aborted");
  configure(0); load(0x123, false, false, 1, Data);
  run(40, false, 3); show("single shot as the bus is not yet idle");
  Serial.printf("from the request to the start of frame, hundredths of a bit:");
  for (int i = 0; i < 8; ++i) {
    configure(0); delayMicroseconds(20 * BitMicros + 5 * i); load(0x123, false, false, 1, Data);
    portDISABLE_INTERRUPTS();
    uint32_t begun = ESP.getCycleCount();
    R(Command) = 3;
    while (REG_READ(GPIO_IN_REG) >> TxPin & 1 && ESP.getCycleCount() - begun < 20 * cyclesPerBit) {}
    uint32_t took = ESP.getCycleCount() - begun;
    portENABLE_INTERRUPTS();
    Serial.printf(" %lu", (unsigned long)(took * 100 / cyclesPerBit));
  }
  Serial.println();

  // Bus off: a start of frame that does not reach the bus, at TEC 250; reset mode left at bit 30.
  sends("TEC 255", 0, 1, 40, {{0, '1'}}, 248, 9);
  sends("bus off", 0, 1, 40, {{0, '1'}}, 250, 9);
  sends("bus off, reset mode left", 0, 1, 1460, {{0, '1'}}, 250, 9, 30, 0, true);
  sends("bus off, left at once", 0, 1, 1460, {{0, '1'}}, 250, 9, 2, 0, true);
  registers("after bus off");
  run(40, true, 1); show("a request after bus off");
  scriptLength = 0;
  configure(0, 255, 0);
  run(60, false, 0); show("TEC 255 written");
  configure(0, 20, 130);
  run(60, false, 0); show("TEC 20 and REC 130 written");
  scriptLength = 0; for (int i = 0; i < 30; ++i) put('1'); put('0'); for (int i = 0; i < 40; ++i) put('1');
  configure(0, 255, 0);
  run(80, false, 0); show("TEC 255 written, a dominant bit");

  // The receive buffer, RX taken from TX's pad.
  configure(4);
  esp_rom_gpio_connect_in_signal(TxPin, CAN_RX, false);
  delayMicroseconds(20 * BitMicros);
  for (int i = 0; i < 8; ++i) {
    load(0x100 + i, false, false, 8, Data);
    R(Command) = 0x10;
    delayMicroseconds(150 * BitMicros);
    Serial.printf("frame %d: messages %lu status %lx interrupts %lx\n", i, (unsigned long)R(Messages), (unsigned long)R(Status), (unsigned long)R(Interrupt));
  }
  for (int i = 0; i < 8; ++i) {
    Serial.printf("read %d: status %lx messages %lu buffer", i, (unsigned long)R(Status), (unsigned long)R(Messages));
    for (int j = 0; j < 13; ++j) Serial.printf(" %lx", (unsigned long)R(Buffer + j));
    Serial.println();
    R(Command) = 4;
  }
  Serial.printf("then: status %lx interrupts %lx\n", (unsigned long)R(Status), (unsigned long)R(Interrupt));
  R(Command) = 8;
  Serial.printf("overrun cleared: status %lx interrupts %lx\n", (unsigned long)R(Status), (unsigned long)R(Interrupt));
  load(0x155, false, false, 1, Data); R(Command) = 0x10; delayMicroseconds(150 * BitMicros);
  registers("one message");
  R(Mode) = 5;
  registers("reset mode with a message");
  R(Mode) = 4;
  registers("operating again");
  Serial.println("done");
}

void setup() {
  Serial.begin(115200);
  delay(1500);
}

void loop() {
  measure();
  delay(8000);
}
