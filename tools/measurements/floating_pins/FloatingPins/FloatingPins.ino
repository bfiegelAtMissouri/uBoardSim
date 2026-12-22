// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// How long an ESP32-S3's unconnected pins keep their level after what gave it is taken away: the pull-up, the pull-down, or
// the pin's own output, high and low. For each pin, the microseconds until it read the other level, or "-" for none in 300 ms.
#include <driver/gpio.h>
#include <esp_timer.h>

static const int Pins[] = {5, 6, 9, 10, 11, 12, 13};

static int32_t IRAM_ATTR UntilOther(gpio_num_t pin, int level) {
  int64_t start = esp_timer_get_time();
  while (300000 > esp_timer_get_time() - start)
    if (level != gpio_get_level(pin)) return esp_timer_get_time() - start;
  return -1;
}

static void Print(int32_t time) {
  if (0 > time) Serial.print(" -");
  else Serial.printf(" %ld", (long)time);
}

void setup() { Serial.begin(115200); }

void loop() {
  delay(1500);
  Serial.println("FloatingPins");
  for (int number : Pins) {
    gpio_num_t pin = (gpio_num_t)number;
    gpio_reset_pin(pin);
    Serial.printf("GPIO%d:", number);
    for (int level : {1, 0}) {
      gpio_set_direction(pin, GPIO_MODE_INPUT);
      gpio_set_pull_mode(pin, level ? GPIO_PULLUP_ONLY : GPIO_PULLDOWN_ONLY);
      delay(2);
      gpio_set_pull_mode(pin, GPIO_FLOATING);
      Print(UntilOther(pin, level));
      gpio_set_level(pin, level);
      gpio_set_direction(pin, GPIO_MODE_INPUT_OUTPUT);
      delay(2);
      gpio_set_direction(pin, GPIO_MODE_INPUT);
      Print(UntilOther(pin, level));
    }
    Serial.println();
  }
  Serial.println("end");
}
