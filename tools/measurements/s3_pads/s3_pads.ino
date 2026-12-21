// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The ESP32-S3's pads, on an Adafruit Feather ESP32-S3 TFT with nothing on its headers (Arduino-ESP32, USB CDC on
// boot, Hardware CDC: USBMode=hwcdc, so that a chip reset does not make the computer enumerate the board again):
// each IO_MUX GPIOn register at the start of setup(), so its pull-up (FUN_WPU, bit 8), pull-down (FUN_WPD,
// bit 7), input enable (FUN_IE, bit 9), drive strength (FUN_DRV, bits 10-11), and function (MCU_SEL, bits 12-14) as
// the boot ROM, the bootloader, and the core leave them; each header pin's level and IO_MUX register with
// INPUT_PULLUP, INPUT_PULLDOWN, and INPUT; and GPIO_IN, GPIO_ENABLE, and GPIO_FUNCn_OUT_SEL_CFG with LEDC at 1 kHz and
// 50% routed to GPIO5 and UART1's TX routed to GPIO6. The printout repeats every 5 s. Registers: ESP32-S3 TRM, IO MUX
// and GPIO Matrix (GPIO 0x60004000, IO_MUX 0x60009000).

static const uint32_t GpioBase = 0x60004000, IoMuxBase = 0x60009000;
static uint32_t Reg(uint32_t address) { return *(volatile uint32_t *)address; }
static uint32_t IoMux(int gpio) { return Reg(IoMuxBase + 4 + 4 * gpio); }
static int Level(int gpio) { return 1 & (Reg(GpioBase + (32 > gpio ? 0x3C : 0x40)) >> (gpio & 31)); }

static const int PadCount = 49;
static uint32_t atStart[PadCount];
static uint32_t inAtStart, in1AtStart, enableAtStart, enable1AtStart;
// The Feather ESP32-S3 TFT's header pins: A0-A5, SCK, MOSI, MISO, RX, TX, DB (TXD0), D13 (red LED), D12, D11, D10,
// D9, D6, D5, SCL, SDA, and BOOT (GPIO0).
static const int headerPins[] = {18, 17, 16, 15, 14, 8, 36, 35, 37, 2, 1, 43, 13, 12, 11, 10, 9, 6, 5, 41, 42, 0};

void setup() {
  for (int gpio = 0; PadCount > gpio; ++gpio) atStart[gpio] = IoMux(gpio);
  inAtStart = Reg(GpioBase + 0x3C);
  in1AtStart = Reg(GpioBase + 0x40);
  enableAtStart = Reg(GpioBase + 0x20);
  enable1AtStart = Reg(GpioBase + 0x2C);
  Serial.begin(115200);
}

static void Report() {
  Serial.println("== s3_pads");
  Serial.printf("start GPIO_IN=0x%08lX GPIO_IN1=0x%08lX ENABLE=0x%08lX ENABLE1=0x%08lX\n", (unsigned long)inAtStart,
                (unsigned long)in1AtStart, (unsigned long)enableAtStart, (unsigned long)enable1AtStart);
  for (int gpio = 0; PadCount > gpio; ++gpio) {
    if (22 <= gpio && 25 >= gpio) continue;
    uint32_t value = atStart[gpio];
    Serial.printf("start GPIO%d IO_MUX=0x%04lX WPU=%lu WPD=%lu IE=%lu DRV=%lu MCU_SEL=%lu\n", gpio, (unsigned long)value,
                  (unsigned long)((value >> 8) & 1), (unsigned long)((value >> 7) & 1), (unsigned long)((value >> 9) & 1),
                  (unsigned long)((value >> 10) & 3), (unsigned long)((value >> 12) & 7));
  }
  for (int pin : headerPins) {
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
  ledcAttach(5, 1000, 8);
  ledcWrite(5, 128);
  delay(5);
  int highs = 0;
  for (int sample = 0; 10000 > sample; ++sample) {
    if (Level(5)) ++highs;
    delayMicroseconds(1);
  }
  Serial.printf("ledc GPIO5 GPIO_IN high %d of 10000, ENABLE=0x%08lX OUT_SEL=0x%08lX IO_MUX=0x%04lX\n", highs,
                (unsigned long)Reg(GpioBase + 0x20), (unsigned long)Reg(GpioBase + 0x554 + 4 * 5),
                (unsigned long)IoMux(5));
  ledcDetach(5);
  Serial1.begin(9600, SERIAL_8N1, -1, 6);
  delay(5);
  Serial.printf("uart1 TX GPIO6 idle GPIO_IN=%d ENABLE=0x%08lX OUT_SEL=0x%08lX IO_MUX=0x%04lX\n", Level(6),
                (unsigned long)Reg(GpioBase + 0x20), (unsigned long)Reg(GpioBase + 0x554 + 4 * 6),
                (unsigned long)IoMux(6));
  int lows = 0;
  Serial1.write(0x00);  // a start bit and eight data bits low: about 0.94 ms at 9600 baud
  for (int sample = 0; 2000 > sample; ++sample) {
    if (!Level(6)) ++lows;
    delayMicroseconds(1);
  }
  Serial.printf("uart1 TX GPIO6 sending 0x00: GPIO_IN low %d of 2000 samples\n", lows);
  Serial1.end();
  Serial.println("== end");
}

void loop() {
  Report();
  delay(5000);
}
