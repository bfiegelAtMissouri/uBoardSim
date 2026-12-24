// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
//
// Formats a card in the SD/MMC host's slot, writes a file of 20,000 bytes, and reads it back, on 1 line and on 4.
#include "SD_MMC.h"

static uint8_t bytes[1000];

void setup()
{
    Serial.begin(115200);
    delay(1500);
    Serial.println("SdMmc");
    SD_MMC.setPins(17, 16, 14, 5, 6, 9);
    for (bool oneLine : { true, false })
    {
        if (!SD_MMC.begin("/sdcard", oneLine, oneLine)) { Serial.println("no card"); break; }
        Serial.printf("card type %d, %llu bytes\n", (int)SD_MMC.cardType(), SD_MMC.cardSize());
        File file = SD_MMC.open("/data.bin", FILE_WRITE);
        uint32_t from = micros();
        for (int n = 0; n < 20; ++n) { memset(bytes, n + oneLine, sizeof bytes); file.write(bytes, sizeof bytes); }
        file.close();
        uint32_t wrote = micros();
        file = SD_MMC.open("/data.bin");
        int wrong = 0, total = 0;
        for (int n = 0; n < 20; ++n)
        {
            total += file.read(bytes, sizeof bytes);
            for (uint8_t b : bytes) wrong += b != n + oneLine;
        }
        file.close();
        Serial.printf("%d lines: %d bytes, %d wrong\n", oneLine ? 1 : 4, total, wrong);
        Serial.printf("times: write %u us, read %u us\n", (unsigned)(wrote - from), (unsigned)(micros() - wrote));
        SD_MMC.end();
    }
    Serial.println("end");
}
void loop() { delay(1000); }
