// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The ESP32-C6's low-power UART (Serial2: receives on GPIO4, sends on GPIO5) and I2C (Wire1: SDA GPIO6, SCL GPIO7) with nothing wired: their
// registers, their signals as GPIO_IN sees them, their interrupts, and what wakes the low-power core.
#include <Arduino.h>
#include <Wire.h>
#include <driver/uart.h>
#include <soc/gpio_reg.h>
#include <esp_task_wdt.h>

static String printed;
static const uint32_t Uart = 0x600B1400, I2c = 0x600B1800, LpIo = 0x600B2000, LpPeri = 0x600B2800, Pmu = 0x600B0000, Counter = 0x50003F00;
#define REG(address) (*(volatile uint32_t *)(address))

static void line(const char *format, ...) {
  char text[200];
  va_list list;
  va_start(list, format);
  vsnprintf(text, sizeof text, format, list);
  va_end(list);
  printed += text;
  printed += '\n';
}

static void registers(const char *name, uint32_t base, uint32_t end) {
  String text = name;
  for (uint32_t offset = 0; end > offset; offset += 4) {
    if (Uart == base && 0 == offset) continue;  // its FIFO
    if (I2c == base && 0x1C == offset) continue;
    uint32_t value = REG(base + offset);
    if (0 != value) text += " " + String(offset, HEX) + "=" + String(value, HEX);
  }
  line("%s", text.c_str());
}

// The times between the edges of a pin, in CPU cycles.
static uint32_t edges[40];
static int IRAM_ATTR follow(int pin, int most, uint32_t limit) {
  uint32_t last = REG(GPIO_IN_REG) >> pin & 1, start = esp_cpu_get_cycle_count();
  int count = 0;
  while (most > count && limit > esp_cpu_get_cycle_count() - start) {
    uint32_t now = REG(GPIO_IN_REG) >> pin & 1;
    if (now == last) continue;
    edges[count++] = esp_cpu_get_cycle_count();
    last = now;
  }
  return count;
}

static void times(const char *name, int count) {
  String text = String(name) + ": " + count + " edges, in 0.1 us:";
  for (int n = 1; count > n; ++n) text += " " + String((edges[n] - edges[n - 1] + 8) / 16);
  line("%s", text.c_str());
}

static void uart() {
  REG(LpPeri + 0x04) = 1u << 26 | 1u << 28;
  REG(LpPeri + 0x04) = 0;
  registers("LP UART after its reset:", Uart, 0xA0);
  registers("LP I2C after its reset:", I2c, 0x100);
  Serial2.begin(115200, SERIAL_8N1, 4, 5);
  registers("LP UART at 115200:", Uart, 0xA0);
  line("LP_CLKRST_LPPERI %lx, LP_AON_GPIO_MUX %lx, LP_IO pins 4 %lx, 5 %lx", REG(0x600B0428), REG(0x600B1028), REG(LpIo + 0x58), REG(LpIo + 0x5C));
  REG(LpIo + 0x5C) |= 1u << 9;  // the pad's input, so that GPIO_IN reads what GPIO5 sends
  static const uint32_t rates[] = {9600, 115200, 300000};
  for (uint32_t rate : rates) {
    uart_set_baudrate(LP_UART_NUM_0, rate);  // updateBaudRate aborts for the LP UART in Arduino-ESP32 3.3.12
    delay(3);
    line("%lu baud: CLKDIV %lx", rate, REG(Uart + 0x14));
    portDISABLE_INTERRUPTS();
    REG(Uart) = 'U';
    int count = follow(5, 10, 400000);
    portENABLE_INTERRUPTS();
    char name[40];
    snprintf(name, sizeof name, "'U' at %lu", rate);
    times(name, count);
  }
  uart_set_baudrate(LP_UART_NUM_0, 115200);
  delay(5);
  Serial2.end();
}

static void fifos() {
  // Without the driver, sent back inside the UART.
  Serial2.begin(115200, SERIAL_8N1, 4, 5);
  REG(Uart + 0x0C) = 0;
  REG(Uart + 0x20) |= 1u << 12;
  REG(Uart + 0x98) = 1;
  delayMicroseconds(100);
  REG(Uart + 0x10) = 0xFFFFFFFF;
  portDISABLE_INTERRUPTS();
  for (int n = 0; 24 > n; ++n) REG(Uart) = 'a' + n;
  uint32_t status = REG(Uart + 0x1C);
  portENABLE_INTERRUPTS();
  line("after 24 writes to the FIFO: STATUS %lx", status);
  delay(4);
  line("4 ms later: STATUS %lx, INT_RAW %lx", REG(Uart + 0x1C), REG(Uart + 0x04));
  String text;
  while (0 != (REG(Uart + 0x1C) & 0xF8) && 30 > text.length()) text += (char)REG(Uart);
  line("received '%s', STATUS %lx", text.c_str(), REG(Uart + 0x1C));
  REG(Uart + 0x10) = 0xFFFFFFFF;
  for (int n = 0; 24 > n; ++n) {
    REG(Uart) = 'A' + n;
    delayMicroseconds(120);
  }
  delay(1);
  line("24 characters one by one: STATUS %lx, INT_RAW %lx", REG(Uart + 0x1C), REG(Uart + 0x04));
  text = "";
  while (0 != (REG(Uart + 0x1C) & 0xF8) && 30 > text.length()) text += (char)REG(Uart);
  line("received '%s'", text.c_str());
  REG(Uart + 0x20) &= ~(1u << 12);
  REG(Uart + 0x98) = 1;
  REG(Uart + 0x10) = 0xFFFFFFFF;
  delay(1);
}

// Sends a character to GPIO4 with the pad's own pulls.
static void pull(char character, uint32_t bitTime) {
  uint32_t pad = REG(LpIo + 0x58) & ~(3u << 7), frame = (uint32_t)(uint8_t)character << 1 | 1u << 9;
  portDISABLE_INTERRUPTS();
  uint32_t start = micros();
  for (int bit = 0; 10 > bit; ++bit) {
    REG(LpIo + 0x58) = pad | (frame >> bit & 1 ? 1u << 8 : 1u << 7);
    while (bitTime * (bit + 1) > micros() - start) {}
  }
  portENABLE_INTERRUPTS();
}

static void receive() {
  Serial2.end();
  Serial2.begin(4800, SERIAL_8N1, 4, 5);
  delay(5);
  for (char character : {'O', 'k', '!'}) pull(character, 208);
  delay(20);
  String text;
  while (Serial2.available()) text += (char)Serial2.read();
  line("received by the driver through GPIO4's pulls: '%s'", text.c_str());
}

// A program for the low-power core: it counts its starts, writes what the words after the count hold to PMU_LP_INT_CLR and
// LPPERI_MEM_CTRL, and sleeps, to start at its reset vector again.
asm(".section .rodata\n .balign 4\n .global lowPowerProgram\nlowPowerProgram:\n"
    " .option push\n .option norvc\n"
    " li t0, 0x50003F00\n lw t1, 0(t0)\n addi t1, t1, 1\n sw t1, 0(t0)\n"
    " lw t1, 4(t0)\n li t2, 0x600B0178\n sw t1, 0(t2)\n"
    " lw t1, 8(t0)\n beqz t1, 2f\n li t2, 0x600B281C\n sw t1, 0(t2)\n2:\n"
    " li t0, 0x600B0180\n lw t1, 0(t0)\n li t2, 0x80000000\n or t1, t1, t2\n sw t1, 0(t0)\n1: j 1b\n"
    " .option pop\n .global lowPowerProgramEnd\nlowPowerProgramEnd:\n .previous\n");
extern "C" const uint32_t lowPowerProgram[], lowPowerProgramEnd[];

// The next part starts the UART from a reset, which the driver's own reset of the FIFOs is not enough for after they overflowed.
static void resetUart() {
  Serial2.end();
  REG(LpPeri + 0x04) |= 1u << 26;
  REG(LpPeri + 0x04) &= ~(1u << 26);
}

static void sources(const char *name) {
  line("%s: LPPERI_INTERRUPT_SOURCE %lx, sources 0 to 31 %lx, LP_IO_STATUS %lx, PMU_LP_INT_ST %lx", name, REG(LpPeri + 0x20) & 0x3F, REG(0x60010134), REG(LpIo + 0x18),
    REG(Pmu + 0x170));
}

static const char *name(uint32_t starts) {
  static char text[2][24];
  static int next;
  char *own = text[next ^= 1];
  if (20 < starts) return "starts again and again";
  snprintf(own, sizeof text[0], "%lu starts", starts);
  return own;
}

static void stop() {
  REG(Pmu + 0x180) = 0;
  REG(Counter + 4) = 1u << 31;
  REG(Pmu + 0x178) = 0xFFFFFFFF;
  delay(2);
  uint32_t before = REG(Counter);
  delay(2);
  if (before != REG(Counter)) line("  it goes on");
  REG(Counter) = 0;
}

static void wake() {
  // The low-power core's clock, its reset at each sleep, and its wakeup by LP UART.
  for (int n = 0; lowPowerProgramEnd - lowPowerProgram > n; ++n) REG(0x50000080 + 4 * n) = lowPowerProgram[n];
  REG(Counter) = REG(Counter + 8) = 0;
  REG(LpPeri + 0x04) = 1u << 31;
  REG(LpPeri + 0x04) = 0;
  REG(LpPeri) |= 1u << 31;
  REG(Pmu + 0x17C) |= 1u << 30 | 1u << 29;
  delay(1);
  // Clears: whether the program clears the wakeup. Enabled: PMU_LP_CPU_WAKEUP_EN.
  static const uint32_t ways[][2] = {{1, 1}, {1, 0}, {0, 1}, {0, 0}};
  for (auto &way : ways) {
    REG(Counter + 4) = way[0] ? 1u << 31 : 0;
    REG(Pmu + 0x180) = way[1];
    delay(1);
    REG(Pmu + 0x184) = 1u << 31;
    delay(2);
    uint32_t starts = REG(Counter), raw = REG(Pmu + 0x16C);
    line("HP_TRIGGER_LP, WAKEUP_EN %lu, the program %s it: %s, PMU_LP_INT_RAW %lx", way[1], way[0] ? "clears" : "leaves", name(starts), raw);
    stop();
  }
  // By the LP UART's edges.
  REG(Uart + 0x0C) = 0;
  REG(Uart + 0x38) = REG(Uart + 0x38) & ~0x3FFu | 2;
  REG(Uart + 0x98) = 1;
  REG(Counter + 4) = 1u << 31;
  for (int clears = 1; 0 <= clears; --clears) {
    REG(LpPeri + 0x1C) = 1u << 31 | 1;
    REG(Counter + 8) = clears ? 1u << 31 | 1u << 29 | 1 : 0;
    REG(Pmu + 0x180) = 2;
    line("SLEEP_CONF2 %lx, LPPERI_MEM_CTRL %lx", REG(Uart + 0x38), REG(LpPeri + 0x1C));
    pull('U', 208);
    delay(5);
    line("'U' without UART_WAKEUP_EN: %s, LPPERI_MEM_CTRL %lx", name(REG(Counter)), REG(LpPeri + 0x1C));
    REG(LpPeri + 0x1C) = 1u << 31 | 1u << 29;
    delay(2);
    line("with it: %s, LPPERI_MEM_CTRL %lx", name(REG(Counter)), REG(LpPeri + 0x1C));
    uint32_t pad = REG(LpIo + 0x58) & ~(3u << 7);
    for (int edge = 1; 13 > edge && 0 == REG(Counter); ++edge) {
      REG(LpIo + 0x58) = pad | 1u << 7;
      delayMicroseconds(200);
      REG(LpIo + 0x58) = pad | 1u << 8;
      delayMicroseconds(200);
      if (0 != REG(Counter)) line("  rising edge %d wakes it", edge);
    }
    delay(2);
    line("the program %s the flag: %s, LPPERI_MEM_CTRL %lx", clears ? "clears" : "leaves", name(REG(Counter)), REG(LpPeri + 0x1C));
    REG(LpPeri + 0x1C) = 1u << 31 | 1;
    stop();
    line("cleared: LPPERI_MEM_CTRL %lx", REG(LpPeri + 0x1C));
  }
}

static void uartInterrupts() {
  Serial2.end();
  Serial2.begin(115200, SERIAL_8N1, 4, 5);
  REG(Uart + 0x0C) = 0;
  REG(Uart + 0x10) = 0xFFFFFFFF;
  sources("LP UART without interrupts");
  portDISABLE_INTERRUPTS();
  REG(Uart + 0x0C) = 2;  // the transmitter's FIFO is empty
  delayMicroseconds(5);
  uint32_t source = REG(LpPeri + 0x20) & 0x3F, status = REG(0x60010134), masked = REG(Uart + 0x08);
  REG(Uart + 0x0C) = 0;
  portENABLE_INTERRUPTS();
  line("LP UART's TXFIFO_EMPTY: INT_ST %lx, LPPERI_INTERRUPT_SOURCE %lx, sources 0 to 31 %lx", masked, source, status);
}

static void i2c() {
  line("Wire1.begin: %d", Wire1.begin(6, 7, 100000));
  registers("LP I2C at 100 kHz:", I2c, 0x84);
  line("LP_IO pins 6 %lx, 7 %lx, LP_AON_GPIO_MUX %lx", REG(LpIo + 0x60), REG(LpIo + 0x64), REG(0x600B1028));
  for (uint32_t rate : {50000u, 100000u, 400000u}) {
    Wire1.setClock(rate);
    for (int turn = 0; 2 > turn; ++turn) {
      Wire1.beginTransmission(0x50);
      Wire1.write(turn);
      uint32_t start = micros();
      int error = Wire1.endTransmission();
      uint32_t took = micros() - start;
      if (1 == turn) line("%lu Hz, a write to nobody: error %d, %lu us", rate, error, took);
    }
    registers("  registers:", I2c, 0x84);
    // The same commands once more, without the driver: START, address, STOP.
    REG(I2c + 0x28) = 0;
    REG(I2c + 0x24) = 0xFFFFFFFF;
    REG(I2c + 0x18) |= 3u << 12;
    REG(I2c + 0x18) &= ~(3u << 12);
    REG(I2c + 0x1C) = 0x50 << 1;
    REG(I2c + 0x58) = 6u << 11;
    REG(I2c + 0x5C) = 1u << 11 | 1u << 8 | 1;
    REG(I2c + 0x60) = 2u << 11;
    REG(I2c + 0x04) |= 1u << 11;
    portDISABLE_INTERRUPTS();
    REG(I2c + 0x04) |= 1u << 5;
    int count = follow(7, 20, 160 * 400);
    portENABLE_INTERRUPTS();
    delay(1);
    times("  SCL", count);
    line("  INT_RAW %lx, SR %lx, commands %lx %lx %lx", REG(I2c + 0x20), REG(I2c + 0x08), REG(I2c + 0x58), REG(I2c + 0x5C), REG(I2c + 0x60));
  }
  sources("LP I2C without interrupts");
  portDISABLE_INTERRUPTS();
  REG(I2c + 0x28) = 1u << 10 | 1u << 7;
  delayMicroseconds(5);
  uint32_t source = REG(LpPeri + 0x20) & 0x3F, status = REG(0x60010134), masked = REG(I2c + 0x2C);
  REG(I2c + 0x28) = 0;
  REG(I2c + 0x24) = 0xFFFFFFFF;
  portENABLE_INTERRUPTS();
  line("LP I2C's interrupts: INT_ST %lx, LPPERI_INTERRUPT_SOURCE %lx, sources 0 to 31 %lx", masked, source, status);
  Wire1.end();
}

void setup() {
  Serial.begin(115200);
  setCpuFrequencyMhz(160);
  uart();
  receive();
  fifos();
  resetUart();
  Serial2.begin(4800, SERIAL_8N1, 4, 5);
  delay(5);
  wake();
  uartInterrupts();
  i2c();
}

void loop() {
  delay(1500);
  Serial.println("LowPowerBuses");
  Serial.print(printed);
  Serial.println("end");
}
