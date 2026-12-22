// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// The SPI bus and the RMT on a board's header pins, driven by letters on Serial, for the Adafruit Feather ESP32-S3 TFT (CS on
// D5, NeoPixel on D6) and the Seeed XIAO ESP32C3 (CS on D2, NeoPixel on D3), built with the Arduino-ESP32 core.
//   v  the version register of an MFRC522 reader on SCK, MOSI, MISO, and CS: 92
//   l  "loop" sent and read back with MOSI wired to MISO, in each SPI mode and with the least significant bit first
//   t  how long transfers take, with nothing needed on the bus
//   n  three colors to a chain of NeoPixels, and how long it took
//   i  an infrared code's marks and spaces on the NeoPixel's pin, with a 38 kHz carrier
#include <SPI.h>

#if CONFIG_IDF_TARGET_ESP32C3
static const int SelectPin = D2, PixelPin = D3;
#else
static const int SelectPin = 5, PixelPin = 6;
#endif

static uint8_t ReadRegister(uint8_t address) {
  SPI.beginTransaction(SPISettings(4000000, MSBFIRST, SPI_MODE0));
  digitalWrite(SelectPin, LOW);
  SPI.transfer(0x80 | address << 1);
  uint8_t value = SPI.transfer(0);
  digitalWrite(SelectPin, HIGH);
  SPI.endTransaction();
  return value;
}

static void Loop() {
  for (uint8_t mode : {SPI_MODE0, SPI_MODE1, SPI_MODE2, SPI_MODE3}) {
    for (uint8_t order : {MSBFIRST, LSBFIRST}) {
      char text[] = "loop";
      SPI.beginTransaction(SPISettings(1000000, order, mode));
      SPI.transfer(text, 4);
      SPI.endTransaction();
      Serial.printf("mode %d %s: %s\n", mode, MSBFIRST == order ? "msb" : "lsb", text);
    }
  }
}

static void Times() {
  static uint8_t data[256];
  for (uint32_t clock : {100000, 1000000, 8000000, 20000000, 40000000}) {
    SPI.beginTransaction(SPISettings(clock, MSBFIRST, SPI_MODE0));
    uint32_t start = micros();
    SPI.transfer(0x55);
    uint32_t one = micros() - start;
    start = micros();
    SPI.writeBytes(data, sizeof data);
    uint32_t many = micros() - start;
    SPI.endTransaction();
    Serial.printf("clock %lu: a byte in %lu us, 256 in %lu us\n", (unsigned long)clock, (unsigned long)one, (unsigned long)many);
  }
}

static void Pixels() {
  static rmt_data_t symbols[72];
  const uint8_t colors[] = {0x10, 0x20, 0x30, 0x01, 0x02, 0x03, 0xFF, 0x00, 0x80};  // green, red, blue
  for (int bit = 0; 72 > bit; ++bit) {
    bool one = colors[bit / 8] >> (7 - bit % 8) & 1;
    symbols[bit] = {(uint16_t)(one ? 8 : 4), 1, (uint16_t)(one ? 4 : 8), 0};
  }
  rmtInit(PixelPin, RMT_TX_MODE, RMT_MEM_NUM_BLOCKS_1, 10000000);
  uint32_t start = micros();
  bool ok = rmtWrite(PixelPin, symbols, 72, RMT_WAIT_FOR_EVER);
  Serial.printf("pixels %s in %lu us\n", ok ? "sent" : "failed", (unsigned long)(micros() - start));
}

static void Infrared() {
  rmt_data_t symbols[] = {{9000, 1, 4500, 0}, {560, 1, 560, 0}, {560, 1, 1690, 0}, {560, 1, 1000, 0}};
  rmtDeinit(PixelPin);
  rmtInit(PixelPin, RMT_TX_MODE, RMT_MEM_NUM_BLOCKS_1, 1000000);
  // carrier_level true would put the carrier on the low level: the core passes it on as polarity_active_low.
  rmtSetCarrier(PixelPin, true, false, 38000, 0.33);
  uint32_t start = micros();
  rmtWrite(PixelPin, symbols, 4, RMT_WAIT_FOR_EVER);
  Serial.printf("infrared sent in %lu us\n", (unsigned long)(micros() - start));
  rmtDeinit(PixelPin);
}

void setup() {
  Serial.begin(115200);
  pinMode(SelectPin, OUTPUT);
  digitalWrite(SelectPin, HIGH);
  SPI.begin();
}

void loop() {
  switch (Serial.read()) {
    case 'v': Serial.printf("version %02x\n", ReadRegister(0x37)); break;
    case 'l': Loop(); break;
    case 't': Times(); break;
    case 'n': Pixels(); break;
    case 'i': Infrared(); break;
  }
  delay(1);
}
