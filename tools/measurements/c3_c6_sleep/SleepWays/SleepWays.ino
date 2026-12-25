// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// How an ESP32-C3, ESP32-C6, or ESP32-S3 sleeps and wakes, with nothing wired: light sleeps ended by the timer, by a pin, and by a
// UART; sleeps refused because their wakeup is there already; deep sleeps by the timer and by a pin; and a restart. LEDC, on the
// RC_FAST clock that goes on in sleep, moves the pin. The results wait in RTC memory for the last start, which prints them over and over.
#include <Arduino.h>
#include <driver/gpio.h>
#include <driver/ledc.h>
#include <driver/uart.h>
#include <esp_private/esp_clk.h>
#include <esp_sleep.h>
#include <rom/gpio.h>
#include <rom/rtc.h>
#include <soc/gpio_sig_map.h>

#if CONFIG_IDF_TARGET_ESP32S3
static const gpio_num_t Wave = GPIO_NUM_5, Pulled = GPIO_NUM_6, Kept = GPIO_NUM_9;
#else
static const gpio_num_t Wave = GPIO_NUM_4, Pulled = GPIO_NUM_3, Kept = GPIO_NUM_5;
#endif
static const uint32_t MARK = 0x5AFE4321;
static const int STARTS = 4, SLEEPS = 30;

struct Start { uint32_t rom, reason, cause, noinit, slowMemory, outputs, enables, atSetup, sinceLeaving; };
struct Sleep { char name[24]; uint32_t byRtc, byTimer, result, cause; uint32_t level; };
RTC_NOINIT_ATTR uint32_t mark, starts, sleeps, calibration, refusal, refusalTook;
RTC_NOINIT_ATTR uint64_t leftAt;
RTC_NOINIT_ATTR Start seen[STARTS];
RTC_NOINIT_ATTR Sleep slept[SLEEPS];
RTC_DATA_ATTR uint32_t inSlowMemory = 7;
__NOINIT_ATTR uint32_t inSram;

static void light(const char *name) {
  if (SLEEPS <= sleeps) return;
  Sleep &s = slept[sleeps++];
  strlcpy(s.name, name, sizeof s.name);
  uint64_t clock = esp_clk_rtc_time();
  int64_t timer = esp_timer_get_time();
  s.result = esp_light_sleep_start();
  s.byTimer = esp_timer_get_time() - timer;
  s.level = gpio_get_level(Wave);
  s.byRtc = esp_clk_rtc_time() - clock;
  s.cause = esp_sleep_get_wakeup_cause();
}

static void waveTo(int level) {
  uint32_t from = millis();
  while (level == gpio_get_level(Wave) && 500 > millis() - from) {}
  while (level != gpio_get_level(Wave) && 500 > millis() - from) {}
}

static void timed(uint32_t ms) {
  char name[24];
  snprintf(name, sizeof name, "timer %lu ms", (unsigned long)ms);
  esp_sleep_enable_timer_wakeup(1000ull * ms);
  light(name);
  esp_sleep_disable_wakeup_source(ESP_SLEEP_WAKEUP_ALL);
}

static void lightSleeps() {
  for (uint32_t ms : {1, 1, 10, 10, 100, 100, 500}) timed(ms);
  // A square wave of 5 Hz, which goes on in light sleep.
  ledc_timer_config_t timer = {};
  timer.speed_mode = LEDC_LOW_SPEED_MODE;
  timer.duty_resolution = LEDC_TIMER_14_BIT;
  timer.timer_num = LEDC_TIMER_0;
  timer.freq_hz = 5;
  timer.clk_cfg = LEDC_USE_RC_FAST_CLK;
  ledc_channel_config_t channel = {};
  channel.gpio_num = Wave;
  channel.speed_mode = LEDC_LOW_SPEED_MODE;
  channel.channel = LEDC_CHANNEL_0;
  channel.timer_sel = LEDC_TIMER_0;
  channel.duty = 1 << 13;
  channel.sleep_mode = LEDC_SLEEP_MODE_KEEP_ALIVE;
  ledc_timer_config(&timer);
  ledc_channel_config(&channel);
  gpio_input_enable(Wave);
  gpio_sleep_sel_dis(Wave);
  delay(300);
  // The wave goes on during a sleep of a quarter period, and its other half is there after it.
  waveTo(1);
  timed(50);
  waveTo(1);
  timed(150);
  // A pin at a level, from low and then with the level there already.
  gpio_wakeup_enable(Wave, GPIO_INTR_HIGH_LEVEL);
  esp_sleep_enable_gpio_wakeup();
  waveTo(0);
  light("pin goes high");
  waveTo(1);
  delay(20);
  light("pin is high");
  gpio_wakeup_enable(Wave, GPIO_INTR_LOW_LEVEL);
  waveTo(1);
  light("pin goes low");
  // Whichever is first.
  esp_sleep_enable_timer_wakeup(20000);
  waveTo(1);
  light("pin low or 20 ms");
  esp_sleep_disable_wakeup_source(ESP_SLEEP_WAKEUP_ALL);
  gpio_wakeup_disable(Wave);
  // UART1 hears the wave, now of 100 Hz: its edges wake the chip, by the UART's clock, the threshold, the edges heard awake just
  // before, and those of a sleep that the timer ended first.
  timer.freq_hz = 100;
  timer.duty_resolution = LEDC_TIMER_10_BIT;
  ledc_timer_config(&timer);
  channel.duty = 1 << 9;
  ledc_channel_config(&channel);
  gpio_input_enable(Wave);
  gpio_sleep_sel_dis(Wave);
  delay(300);
  struct Case { uart_sclk_t clock; const char *of; int threshold, awake, limit; };
  static const Case cases[] = {
    {UART_SCLK_XTAL, "XTAL", 3, 0, 1000}, {UART_SCLK_XTAL, "XTAL", 3, 0, 1000}, {UART_SCLK_XTAL, "XTAL", 5, 0, 1000}, {UART_SCLK_XTAL, "XTAL", 10, 0, 1000},
    {UART_SCLK_XTAL, "XTAL", 10, 4, 1000}, {UART_SCLK_XTAL, "XTAL", 5, 0, 25}, {UART_SCLK_XTAL, "XTAL", 5, 0, 1000}, {UART_SCLK_RTC, "RC_FAST", 3, 0, 1000},
    {UART_SCLK_RTC, "RC_FAST", 10, 0, 1000}, {UART_SCLK_DEFAULT, "default", 3, 0, 1000}, {UART_SCLK_DEFAULT, "default", 10, 0, 1000},
  };
  uart_driver_install(UART_NUM_1, 256, 0, 0, NULL, 0);
  for (const Case &way : cases) {
    char name[24];
    snprintf(name, sizeof name, "UART %s %d %d %d", way.of, way.threshold, way.awake, way.limit);
    uart_config_t line = {};
    line.baud_rate = 9600;
    line.data_bits = UART_DATA_8_BITS;
    line.stop_bits = UART_STOP_BITS_1;
    line.source_clk = way.clock;
    uart_param_config(UART_NUM_1, &line);
    esp_rom_gpio_connect_in_signal(Wave, U1RXD_IN_IDX, false);
    uart_set_wakeup_threshold(UART_NUM_1, way.threshold);
    esp_sleep_enable_uart_wakeup(UART_NUM_1);
    esp_sleep_enable_timer_wakeup(1000ull * way.limit);
    for (int edge = 0; way.awake >= edge; ++edge) waveTo(0);
    light(name);
    esp_sleep_disable_wakeup_source(ESP_SLEEP_WAKEUP_ALL);
  }
  esp_rom_gpio_connect_in_signal(GPIO_MATRIX_CONST_ONE_INPUT, U1RXD_IN_IDX, false);
  uart_driver_delete(UART_NUM_1);
  ledc_stop(LEDC_LOW_SPEED_MODE, LEDC_CHANNEL_0, 0);
}

static void enablePinWakeup(int level) {
#if CONFIG_IDF_TARGET_ESP32C3
  esp_deep_sleep_enable_gpio_wakeup(1ull << Pulled, level ? ESP_GPIO_WAKEUP_GPIO_HIGH : ESP_GPIO_WAKEUP_GPIO_LOW);
#else
  esp_sleep_enable_ext1_wakeup(1ull << Pulled, level ? ESP_EXT1_WAKEUP_ANY_HIGH : ESP_EXT1_WAKEUP_ANY_LOW);
#endif
}

void setup() {
  uint64_t clock = esp_clk_rtc_time();
  uint32_t atSetup = esp_timer_get_time();
  if (MARK != mark || STARTS <= starts) {
    mark = MARK;
    starts = sleeps = 0;
    leftAt = clock;
  }
  Start &now = seen[starts++];
  now.rom = rtc_get_reset_reason(0);
  now.reason = esp_reset_reason();
  now.cause = esp_sleep_get_wakeup_cause();
  now.noinit = inSram;
  now.slowMemory = inSlowMemory;
  now.outputs = REG_READ(GPIO_OUT_REG);
  now.enables = REG_READ(GPIO_ENABLE_REG);
  now.atSetup = atSetup;
  now.sinceLeaving = clock - leftAt;
  inSram = 0xC0DE0000 + starts;
  inSlowMemory = 40 + starts;
  pinMode(Kept, OUTPUT);
  digitalWrite(Kept, HIGH);
  if (1 == starts) {
    calibration = esp_clk_slowclk_cal_get();
    delay(300);
    lightSleeps();
    esp_sleep_enable_timer_wakeup(1000000);
    leftAt = esp_clk_rtc_time();
    esp_deep_sleep_start();
  }
  if (2 == starts) {
    // A pin whose level is there already: the sleep is refused, or ends at once.
    gpio_reset_pin(Pulled);
    gpio_set_direction(Pulled, GPIO_MODE_INPUT);
    gpio_set_pull_mode(Pulled, GPIO_PULLUP_ONLY);
    enablePinWakeup(1);
    esp_sleep_enable_timer_wakeup(3000000);
    leftAt = esp_clk_rtc_time();
    refusal = esp_deep_sleep_try_to_start();
    refusalTook = esp_clk_rtc_time() - leftAt;
    esp_sleep_disable_wakeup_source(ESP_SLEEP_WAKEUP_ALL);
    leftAt = esp_clk_rtc_time();
    // Then a sleep that the pin's level does not end, until the timer does.
    enablePinWakeup(0);
    esp_sleep_enable_timer_wakeup(200000);
    leftAt = esp_clk_rtc_time();
    esp_deep_sleep_start();
  }
  if (3 == starts) {
    leftAt = esp_clk_rtc_time();
    esp_restart();
  }
  Serial.begin(115200);
}

void loop() {
  delay(2000);
  Serial.println("SleepWays");
  Serial.printf("slow clock %.0f Hz\n", 1e6 * (1 << 19) / calibration);
  for (uint32_t n = 0; sleeps > n; ++n) {
    const Sleep &s = slept[n];
    Serial.printf("%s: %lu us by the RTC, %lu us by esp_timer; returned %lx, cause %lu, wave %lu\n", s.name, s.byRtc, s.byTimer, s.result, s.cause, s.level);
  }
  Serial.printf("deep sleep with its pin's level there: returned %lx after %lu us\n", refusal, refusalTook);
  for (int n = 0; STARTS > n; ++n) {
    const Start &s = seen[n];
    Serial.printf("start %d: reset cause %lu, esp_reset_reason %lu, wakeup cause %lu, SRAM %08lx, RTC memory %lu\n", n + 1, s.rom, s.reason, s.cause, s.noinit, s.slowMemory);
    Serial.printf("  GPIO_OUT %08lx, GPIO_ENABLE %08lx, setup() at %lu us, %lu us after the start before\n", s.outputs, s.enables, s.atSetup, s.sinceLeaving);
  }
  Serial.println("end");
}
