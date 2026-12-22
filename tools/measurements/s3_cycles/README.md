# The cycles an ESP32-S3's instructions take

`InstructionTimes/InstructionTimes.ino`, which `gen.py` writes, times repeated instructions from internal memory with the
cycle counter, and cache misses in the flash and the PSRAM, on a Feather ESP32-S3 TFT at 240 MHz
(`measured_feather_esp32s3_tft.txt`). Each line gives the cycles of all the repeats. What it shows:

- An instruction takes 1 cycle. A taken branch, jump, call, or return takes 2 more, and 1 more when the instruction it goes
  to crosses a 4-byte word.
- An instruction that uses the result of a load, a multiplication, RFR, or FLOAT.S in the next cycle waits 1 cycle; of
  TRUNC.S, 2; and of a floating-point addition or multiplication, 3.
- A division takes 2 to 13 cycles, by its operands.
- MEMW after a store takes 4 cycles, ISYNC 6.5, S32C1I about 6, and RSIL 2.
- A read of a peripheral takes 9 to 15 cycles, and of RTC_CNTL or the RTC slow memory 82.
- A cache miss takes about 230 to 310 cycles for its 32 bytes.
