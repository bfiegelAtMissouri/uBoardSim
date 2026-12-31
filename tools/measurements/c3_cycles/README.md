# The cycles an ESP32-C3's instructions take

`InstructionTimes/InstructionTimes.ino`, which `gen.py` writes, times repeated instructions from internal memory with the
cycle counter, and cache misses in the flash. `LineArrival/LineArrival.ino` times when each word of a cache line reaches the
core. `RtcTimes/RtcTimes.ino` times code and data in the RTC fast memory (`measured_rtc_xiao_esp32c3.txt`, in DIO mode). The first two ran on a XIAO ESP32C3 at 160 MHz with the flash in QIO and in DIO mode (`measured_xiao_esp32c3.txt`). What they show:

- An instruction takes 1 cycle, a jump 2, and a taken branch 3, and 1 more when it goes to a 32-bit instruction that is not
  4-byte aligned. An instruction that uses or stores the result of a load in the next cycle waits 1 cycle.
- MULH and its like take 5 cycles; a division takes 35 less the bits of its divisor, whatever the dividend.
- A fence and an access to mstatus take 4 cycles, entering a trap 4, and leaving it 5.
- A read of a peripheral takes 6 cycles, of RTC_CNTL 50, and of the blocks from 0x600C0000 2; a write takes 8, 42, and 3.
- The cache is of 16 KB, in sets of 8 lines of 32 bytes, for code and data; the line that came first goes first.
- A miss reads the line from its first word. Word n is there 80 + 16 n cycles later in QIO mode and 104 + 32 n in DIO mode: the
  flash's clocks for the command, address, dummy bits, and data, and 24 cycles. The next miss begins once the line is complete.
- One instruction goes past a load whose value has not come, unless it uses the value.
- Loads, stores, and some 32-bit instructions from internal memory wait a fraction of a cycle at times, as the core fetches
  from the same memory.
- The RTC fast memory gives a 32-bit word every 2 cycles, so code there runs at half the speed when its instructions have 32 bits and at
  full speed when they have 16. A jump or a taken branch takes 4 cycles, and 6 to a 32-bit instruction that is not 4-byte aligned.
- From code in SRAM, a load there takes 1 cycle more than one from SRAM, whether or not its value is used, and a store 2 more. With the code in
  the RTC memory too, they take their turns: a 32-bit load is 4 cycles and a store 5.
