// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// What an ESP32-S3 keeps and how long it takes in light sleep, deep sleep, and a restart, and what its USB Serial/JTAG
// controller and random number generator give. The results wait in RTC memory for the last start, which prints them over and over.
#include <Arduino.h>
#include <esp_private/esp_clk.h>
#include <esp_random.h>
#include <esp_sleep.h>
#include <rom/rtc.h>
#include <soc/usb_serial_jtag_reg.h>

static const uint32_t MARK = 0x5AFE1234;
static const int STARTS = 3, SLEEPS = 8;
static const uint32_t sleepMilliseconds[SLEEPS] = {1, 1, 10, 10, 100, 100, 500, 500};

RTC_NOINIT_ATTR uint32_t mark, starts;
RTC_NOINIT_ATTR uint64_t leftAt;
struct Start {
  uint32_t reasonRom0, reasonRom1, reason, cause, noinit, slowMemory, outputs, enables, random[3], atSetup, sinceLeaving;
};
RTC_NOINIT_ATTR Start seen[STARTS];
RTC_NOINIT_ATTR uint32_t slept[SLEEPS], sleptByTimer[SLEEPS], result[SLEEPS], wakeup[SLEEPS], sof, frames, calibration;
RTC_DATA_ATTR uint32_t inSlowMemory = 7;
__NOINIT_ATTR uint32_t inSram;

static void sleepFor(int n) {
  esp_sleep_enable_timer_wakeup(1000ull * sleepMilliseconds[n]);
  uint64_t clock = esp_clk_rtc_time();
  int64_t timer = esp_timer_get_time();
  result[n] = esp_light_sleep_start();
  sleptByTimer[n] = esp_timer_get_time() - timer;
  slept[n] = esp_clk_rtc_time() - clock;
  wakeup[n] = esp_sleep_get_wakeup_cause();
}

void setup() {
  uint64_t clock = esp_clk_rtc_time();
  uint32_t atSetup = esp_timer_get_time();
  if (MARK != mark || STARTS <= starts) {
    mark = MARK;
    starts = 0;
    leftAt = clock;
  }
  Start &now = seen[starts++];
  now.reasonRom0 = rtc_get_reset_reason(0);
  now.reasonRom1 = rtc_get_reset_reason(1);
  now.reason = esp_reset_reason();
  now.cause = esp_sleep_get_wakeup_cause();
  now.noinit = inSram;
  now.slowMemory = inSlowMemory;
  now.outputs = REG_READ(GPIO_OUT_REG);
  now.enables = REG_READ(GPIO_ENABLE_REG);
  for (uint32_t &value : now.random) value = esp_random();
  now.atSetup = atSetup;
  now.sinceLeaving = clock - leftAt;
  inSram = 0xC0DE0000 + starts;
  inSlowMemory = 40 + starts;
  pinMode(13, OUTPUT);
  digitalWrite(13, HIGH);
  if (1 == starts) {
    // The frames and the start-of-frame interrupts of 100 ms, with the computer on the cable.
    delay(1500);
    uint32_t first = REG_READ(USB_SERIAL_JTAG_FRAM_NUM_REG), until = micros() + 100000;
    sof = 0;
    REG_WRITE(USB_SERIAL_JTAG_INT_CLR_REG, USB_SERIAL_JTAG_SOF_INT_CLR);
    while (0 < (int32_t)(until - micros())) {
      if (REG_READ(USB_SERIAL_JTAG_INT_RAW_REG) & USB_SERIAL_JTAG_SOF_INT_RAW) {
        REG_WRITE(USB_SERIAL_JTAG_INT_CLR_REG, USB_SERIAL_JTAG_SOF_INT_CLR);
        ++sof;
      }
    }
    frames = REG_READ(USB_SERIAL_JTAG_FRAM_NUM_REG) - first & 0x7FF;
    calibration = esp_clk_slowclk_cal_get();
    for (int n = 0; SLEEPS > n; ++n) sleepFor(n);
    esp_sleep_enable_timer_wakeup(1000000);
    leftAt = esp_clk_rtc_time();
    esp_deep_sleep_start();
  }
  if (2 == starts) {
    leftAt = esp_clk_rtc_time();
    esp_restart();
  }
  Serial.begin(115200);
}

void loop() {
  delay(2000);
  Serial.println("SleepTimes");
  Serial.printf("SOF in 100 ms %lu, frames %lu\n", sof, frames);
  Serial.printf("slow clock %.0f Hz\n", 1e6 * (1 << 19) / calibration);
  for (int n = 0; SLEEPS > n; ++n)
    Serial.printf("light sleep of %lu us took %lu us by the RTC, %lu us by esp_timer; returned %lx, cause %lu\n",
                  1000 * sleepMilliseconds[n], slept[n], sleptByTimer[n], result[n], wakeup[n]);
  for (int n = 0; STARTS > n; ++n) {
    const Start &s = seen[n];
    Serial.printf("start %d: reset causes %lu %lu, esp_reset_reason %lu, wakeup cause %lu, SRAM %08lx, RTC memory %lu\n", n + 1,
                  s.reasonRom0, s.reasonRom1, s.reason, s.cause, s.noinit, s.slowMemory);
    Serial.printf("  GPIO_OUT %08lx, GPIO_ENABLE %08lx, setup() at %lu us, %lu us after the start before\n", s.outputs, s.enables, s.atSetup, s.sinceLeaving);
    Serial.printf("  random %08lx %08lx %08lx\n", s.random[0], s.random[1], s.random[2]);
  }
  Serial.println("end");
}
