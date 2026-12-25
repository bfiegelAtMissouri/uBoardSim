# The cycles an ESP32-S3's vector instructions take, and what the cores wait for each other

`VectorTimes/VectorTimes.ino` with `Rows.h`, which `gen.py` writes, on a Feather ESP32-S3 TFT at 240 MHz (2026-12-24,
`measured_feather_esp32s3_tft.txt`; built for Arduino's `adafruit_feather_esp32s3_tft` with USBMode=hwcdc). Each instruction line gives the
cycles of all the repeats; "n between" has that many NOPs between the two instructions. What it shows:

- A vector instruction takes 1 cycle.
- A loaded vector, a product (VMUL, CMUL, the FFT's), and a rectified vector (VRELU, VPRELU) can be used a cycle late, by a store too;
  every other result at once.
- ACCX and QACC after a multiply-accumulate or a load wait a cycle for an instruction that reads them (SRS, SRCMB, a store, RUR, and QACC's
  partial loads), but not for another multiply-accumulate.
- SRCMB, FFT.CMUL, and FFT.AMS wait a cycle directly behind VADDS, whatever its registers; behind ORQ or a store they do not. Which other
  instructions they wait behind was not tried.
- EE.STF waits 3 cycles for a sum, as SSI does; a value that EE.LDF loads can be used at once.

The lines after them are 64 accesses in a row by core 0 while core 1 does 64 in a row, over and over, at an address so far away: the mean of
32 runs, with the least and the most. The cores wait for each other only in one block of the memory (256 bytes away, not 4096) and at the same word of 16
bytes, or with a vector access, which takes all four: 64 accesses then took about 105 cycles in place of 64. Copies by the DMA cost a cycle in 64.
