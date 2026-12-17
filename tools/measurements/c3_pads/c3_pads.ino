// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The ESP32-C3's pads, on a XIAO ESP32C3 with nothing on its header (Arduino-ESP32, USB CDC on boot): each IO_MUX
// GPIOn register at the start of setup(), so its pull-up (FUN_WPU, bit 8) and pull-down (FUN_WPD, bit 7) as the core
// leaves them; each free header pin's level and IO_MUX register with INPUT_PULLUP, INPUT_PULLDOWN, and INPUT; and
// GPIO_IN, GPIO_ENABLE, and GPIO_FUNCn_OUT_SEL_CFG with LEDC at 1 kHz and 50% routed to GPIO4 and UART1's TX routed to
// GPIO5. The printout repeats every 5 s. Registers: ESP32-C3 TRM, IO MUX and GPIO Matrix (GPIO 0x60004000, IO_MUX
// 0x60009000).

static const uint32_t GpioBase = 0x60004000, IoMuxBase = 0x60009000;
static uint32_t Reg(uint32_t address) { return *(volatile uint32_t *)address; }
static uint32_t IoMux(int gpio) { return Reg(IoMuxBase + 4 + 4 * gpio); }
static uint32_t GpioIn() { return Reg(GpioBase + 0x3C); }

static uint32_t atStart[22];
static const int freePins[] = {2, 3, 4, 5, 6, 7, 8, 10};

void setup() {
  for (int gpio = 0; 22 > gpio; ++gpio) atStart[gpio] = IoMux(gpio);
  Serial.begin(115200);
}

static void Report() {
  Serial.println("== c3_pads");
  for (int gpio = 0; 22 > gpio; ++gpio) {
    Serial.printf("start GPIO%d IO_MUX=0x%04lX WPU=%lu WPD=%lu IE=%lu DRV=%lu MCU_SEL=%lu\n", gpio, (unsigned long)atStart[gpio],
                  (unsigned long)((atStart[gpio] >> 8) & 1), (unsigned long)((atStart[gpio] >> 7) & 1),
                  (unsigned long)((atStart[gpio] >> 9) & 1), (unsigned long)((atStart[gpio] >> 10) & 3),
                  (unsigned long)((atStart[gpio] >> 12) & 7));
  }
  for (int pin : freePins) {
    pinMode(pin, INPUT_PULLUP);
    delay(2);
    int up = digitalRead(pin);
    uint32_t upMux = IoMux(pin);
    pinMode(pin, INPUT_PULLDOWN);
    delay(2);
    int down = digitalRead(pin);
    uint32_t downMux = IoMux(pin);
    pinMode(pin, INPUT);
    delay(2);
    int none = digitalRead(pin);
    uint32_t noneMux = IoMux(pin);
    Serial.printf("pin GPIO%d pullup=%d (0x%04lX) pulldown=%d (0x%04lX) input=%d (0x%04lX)\n", pin, up,
                  (unsigned long)upMux, down, (unsigned long)downMux, none, (unsigned long)noneMux);
  }
  ledcAttach(4, 1000, 8);
  ledcWrite(4, 128);
  delay(5);
  int highs = 0;
  for (int sample = 0; 10000 > sample; ++sample) {
    if (GpioIn() & (1u << 4)) ++highs;
    delayMicroseconds(1);
  }
  Serial.printf("ledc GPIO4 GPIO_IN high %d of 10000, ENABLE=0x%08lX OUT_SEL=0x%08lX IO_MUX=0x%04lX\n", highs,
                (unsigned long)Reg(GpioBase + 0x20), (unsigned long)Reg(GpioBase + 0x554 + 4 * 4),
                (unsigned long)IoMux(4));
  ledcDetach(4);
  Serial1.begin(9600, SERIAL_8N1, -1, 5);
  delay(5);
  Serial.printf("uart1 TX GPIO5 idle GPIO_IN=%lu ENABLE=0x%08lX OUT_SEL=0x%08lX IO_MUX=0x%04lX\n",
                (unsigned long)((GpioIn() >> 5) & 1), (unsigned long)Reg(GpioBase + 0x20),
                (unsigned long)Reg(GpioBase + 0x554 + 4 * 5), (unsigned long)IoMux(5));
  int lows = 0;
  Serial1.write(0x00);  // a start bit and eight data bits low: about 0.94 ms at 9600 baud
  for (int sample = 0; 2000 > sample; ++sample) {
    if (!(GpioIn() & (1u << 5))) ++lows;
    delayMicroseconds(1);
  }
  Serial.printf("uart1 TX GPIO5 sending 0x00: GPIO_IN low %d of 2000 samples\n", lows);
  Serial1.end();
  Serial.println("== end");
}

void loop() {
  Report();
  delay(5000);
}
