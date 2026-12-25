// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The dedicated GPIO of an ESP32-C3 or ESP32-C6 (the CPU's CSRs 0x803 to 0x805) and the pins' glitch filters, with nothing wired: a pin
// reads its own output.
#include <Arduino.h>
#include <driver/gpio.h>
#include <driver/gpio_filter.h>
#include <esp_rom_gpio.h>
#include <soc/gpio_reg.h>
#include <soc/gpio_sig_map.h>
#include <soc/io_mux_reg.h>

static const gpio_num_t Pin = GPIO_NUM_4;
static const uint32_t Bit = 1u << 4;
static String printed;

#define WRITE_CSR(number, value) ({ uint32_t written = (value); asm volatile("csrw " #number ", %0" :: "r"(written)); })
#define READ_CSR(number) ({ uint32_t read; asm volatile("csrr %0, " #number : "=r"(read)); read; })

static void line(const char *format, ...) {
  char text[160];
  va_list list;
  va_start(list, format);
  vsnprintf(text, sizeof text, format, list);
  va_end(list);
  printed += text;
  printed += '\n';
}

static void registers() {
  uint32_t reset[3] = {READ_CSR(0x803), READ_CSR(0x804), READ_CSR(0x805)};
  line("CSRs at the start: enable %lx, in %lx, out %lx", reset[0], reset[1], reset[2]);
  WRITE_CSR(0x803, 0xFFFFFFFF);
  WRITE_CSR(0x805, 0xFFFFFFFF);
  line("all ones written: enable %lx, out %lx", READ_CSR(0x803), READ_CSR(0x805));
  WRITE_CSR(0x803, 0);
  WRITE_CSR(0x805, 0);
}

// What the pin reads with its pull-up and with its pull-down: 11 driven high, 00 driven low, 10 not driven.
static void driven(const char *name) {
  gpio_set_pull_mode(Pin, GPIO_PULLUP_ONLY);
  delayMicroseconds(20);
  int up = gpio_get_level(Pin), upByCpu = READ_CSR(0x804) & 1;
  gpio_set_pull_mode(Pin, GPIO_PULLDOWN_ONLY);
  delayMicroseconds(20);
  int down = gpio_get_level(Pin), downByCpu = READ_CSR(0x804) & 1;
  line("%s: pin %d%d, CSR %d%d", name, up, down, upByCpu, downByCpu);
}

static void drive() {
  // GPIO4 starts as JTAG's TMS (function 0).
  esp_rom_gpio_connect_out_signal(Pin, SIG_GPIO_OUT_IDX, false, false);
  REG_WRITE(GPIO_ENABLE_W1TS_REG, Bit);
  REG_WRITE(GPIO_OUT_W1TS_REG, Bit);
  driven("GPIO_OUT 1 with the IO MUX's function 0");
  PIN_FUNC_SELECT(IO_MUX_GPIO0_REG + 4 * Pin, PIN_FUNC_GPIO);
  driven("GPIO_OUT 1 with the IO MUX's function 1");
  esp_rom_gpio_connect_in_signal(Pin, CPU_GPIO_IN0_IDX, false);
  for (int byGpio = 0; 2 > byGpio; ++byGpio) {
    for (int enabled = 0; 2 > enabled; ++enabled) {
      for (int csrs = 0; 4 > csrs; ++csrs) {
        // OEN_SEL (bit 9) set: GPIO_ENABLE enables the output.
        esp_rom_gpio_connect_out_signal(Pin, CPU_GPIO_OUT0_IDX, false, false);
        const uint32_t select = 1u << 9;
        uint32_t reg = GPIO_FUNC0_OUT_SEL_CFG_REG + 4 * Pin;
        REG_WRITE(reg, (REG_READ(reg) & ~select) | (byGpio ? select : 0));
        REG_WRITE(enabled ? GPIO_ENABLE_W1TS_REG : GPIO_ENABLE_W1TC_REG, Bit);
        WRITE_CSR(0x803, csrs & 1);
        WRITE_CSR(0x805, csrs >> 1);
        char name[64];
        snprintf(name, sizeof name, "OEN_SEL %d, GPIO_ENABLE %d, CSR enable %d, out %d", byGpio, enabled, csrs & 1, csrs >> 1);
        driven(name);
      }
    }
  }
}

static void IRAM_ATTR times() {
  esp_rom_gpio_connect_out_signal(Pin, CPU_GPIO_OUT0_IDX, false, false);
  REG_WRITE(GPIO_ENABLE_W1TS_REG, Bit);
  WRITE_CSR(0x803, 1);
  WRITE_CSR(0x805, 0);
  gpio_set_pull_mode(Pin, GPIO_FLOATING);
  delayMicroseconds(20);
  uint32_t seen[12], start, end;
  portDISABLE_INTERRUPTS();
  for (int turn = 0; 2 > turn; ++turn) {
    WRITE_CSR(0x805, 0);
    delayMicroseconds(5);
    asm volatile(
      ".balign 16\n csrsi 0x805, 1\n"
      "csrr %0, 0x804\n csrr %1, 0x804\n csrr %2, 0x804\n csrr %3, 0x804\n csrr %4, 0x804\n csrr %5, 0x804\n"
      "csrr %6, 0x804\n csrr %7, 0x804\n csrr %8, 0x804\n csrr %9, 0x804\n csrr %10, 0x804\n csrr %11, 0x804\n"
      : "=r"(seen[0]), "=r"(seen[1]), "=r"(seen[2]), "=r"(seen[3]), "=r"(seen[4]), "=r"(seen[5]),
        "=r"(seen[6]), "=r"(seen[7]), "=r"(seen[8]), "=r"(seen[9]), "=r"(seen[10]), "=r"(seen[11]));
  }
  start = esp_cpu_get_cycle_count();
  asm volatile(".rept 32\n csrsi 0x805, 1\n csrci 0x805, 1\n .endr");
  end = esp_cpu_get_cycle_count();
  portENABLE_INTERRUPTS();
  int first = 0;
  while (12 > first && 0 == (seen[first] & 1)) ++first;
  line("the first read of the CSR after a write that has the new level: %d", first);
  line("64 writes: %lu cycles", end - start);
}

// Pulses of so many CPU cycles on the pin; which of them GPIO_STATUS keeps.
#define PULSE(nops) \
  static void IRAM_ATTR pulse##nops() { asm volatile(".balign 16\n csrsi 0x805, 1\n .rept " #nops "\n nop\n .endr\n csrci 0x805, 1"); }
PULSE(0) PULSE(1) PULSE(2) PULSE(3) PULSE(4) PULSE(5) PULSE(6) PULSE(7) PULSE(8) PULSE(9) PULSE(11) PULSE(13) PULSE(15) PULSE(19) PULSE(23) PULSE(31) PULSE(47) PULSE(63)
typedef void (*Pulse)();
static const Pulse pulses[] = {pulse0, pulse1, pulse2, pulse3, pulse4, pulse5, pulse6, pulse7, pulse8, pulse9, pulse11, pulse13, pulse15, pulse19, pulse23, pulse31, pulse47, pulse63};
static const int widths[] = {1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 12, 14, 16, 20, 24, 32, 48, 64};

static void widthsKept(const char *name) {
  gpio_set_intr_type(Pin, GPIO_INTR_POSEDGE);
  String text = name;
  text += ':';
  for (int n = 0; sizeof widths / sizeof widths[0] > n; ++n) {
    int kept = 0;
    for (int turn = 0; 50 > turn; ++turn) {
      delayMicroseconds(3 + (turn & 3));
      REG_WRITE(GPIO_STATUS_W1TC_REG, Bit);
      portDISABLE_INTERRUPTS();
      pulses[n]();
      portENABLE_INTERRUPTS();
      delayMicroseconds(3);
      if (REG_READ(GPIO_STATUS_REG) & Bit) ++kept;
    }
    text += " " + String(widths[n]) + "=" + String(kept);
  }
  line("%s", text.c_str());
}

static void filters() {
  widthsKept("no filter");
  gpio_glitch_filter_handle_t filter = NULL;
  gpio_pin_glitch_filter_config_t config = {};
  config.clk_src = GLITCH_FILTER_CLK_SRC_DEFAULT;
  config.gpio_num = Pin;
  line("pin filter: %d", gpio_new_pin_glitch_filter(&config, &filter));
  uint32_t before = REG_READ(IO_MUX_GPIO0_REG + 4 * Pin);
  gpio_glitch_filter_enable(filter);
  line("IO_MUX changed by %lx", before ^ REG_READ(IO_MUX_GPIO0_REG + 4 * Pin));
  widthsKept("pin filter");
  gpio_glitch_filter_disable(filter);
  gpio_del_glitch_filter(filter);
#if SOC_GPIO_FLEX_GLITCH_FILTER_NUM > 0
  static const uint32_t windows[][2] = {{25, 25}, {100, 50}, {100, 100}, {200, 200}, {300, 100}};
  for (auto &window : windows) {
    gpio_flex_glitch_filter_config_t flex = {};
    flex.clk_src = GLITCH_FILTER_CLK_SRC_DEFAULT;
    flex.gpio_num = Pin;
    flex.window_width_ns = window[0];
    flex.window_thres_ns = window[1];
    int made = gpio_new_flex_glitch_filter(&flex, &filter);
    gpio_glitch_filter_enable(filter);
    char name[64];
    snprintf(name, sizeof name, "window %lu ns, threshold %lu ns (%d, register %lx)", window[0], window[1], made, REG_READ(DR_REG_GPIO_EXT_BASE + 0x30));
    widthsKept(name);
    gpio_glitch_filter_disable(filter);
    gpio_del_glitch_filter(filter);
  }
#endif
}

void setup() {
  Serial.begin(115200);
  setCpuFrequencyMhz(160);
  gpio_input_enable(Pin);
  registers();
  drive();
  times();
  filters();
}

void loop() {
  delay(1500);
  Serial.println("FastGpio");
  Serial.print(printed);
  Serial.println("end");
}
