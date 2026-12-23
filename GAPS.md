# Gaps

What uBoardSim does not yet simulate. The goal for every microcontroller is a simulation that matches its datasheet in
every detail, so any difference from the datasheet is a gap. Each entry has an ID. A commit that closes a gap removes
its entry; a commit that finds a new gap adds one. The README describes what is simulated; this file lists what is not.

The AVR chips, the breadboard parts, the RP2040, the RP2350, the ESP32-S3, the ESP32, and the ESP32-S2 have been
audited.

## How the AVR entries were found

1. **Register map.** `avr-gcc -mmcu=<chip> -E -dD` on `<avr/io.h>` lists every I/O register and named bit the toolchain
   knows for the chip.
2. **Simulator hooks.** Each chip model's I/O addresses with a read hook, a write hook, or neither.
3. **Datasheet chapters.** Each chapter checked against the source for behavior that is not a register: fuses, timing
   delays, programming interfaces, and instruction availability.

A register with no hook is a gap unless it is plain storage. These have no hook and are not gaps: GPIOR0 to GPIOR2,
EEDR and EEAR (read by the EEPROM at the strobe), USIBR (which takes a write), SPL, SPH, and SREG (the CPU's), TWBR, TWAR, and TWAMR (read by the TWI
when it needs them), PCICR (read when a pin changes), and SMCR (read at SLEEP).

The component entries come from every "not modeled" or "not simulated" statement in the README, the part catalog, and
the part sources, and from the planned part batches checked against the catalog.

| Chip family | Simulated parts | Datasheet |
| --- | --- | --- |
| ATmega328P family | ATmega328P, ATmega168PA, ATmega88PA, ATmega48PA | ATmega48A/PA/88A/PA/168A/PA/328/P (Microchip DS40002061A) |
| ATmega2560 | ATmega2560 | ATmega640/1280/1281/2560/2561 (Atmel 2549Q) |
| ATtiny x5 | ATtiny85, ATtiny45, ATtiny25 | ATtiny25/45/85 (Atmel 2586Q) |
| ATtiny x4 | ATtiny84, ATtiny44, ATtiny24 | ATtiny24A/44A/84A (Atmel 8183F) |
| ATtiny x313 | ATtiny4313, ATtiny2313A | ATtiny2313A/4313 (Atmel 8246B) |

## Validation hardware

DIP parts of the ATtiny85, ATtiny84A, ATtiny2313A, and ATmega328P, programmed with an STK500 (the ATtiny85) or an
MPLAB PICkit 5 (the others), and an Arduino Uno R3 and an Arduino Mega 2560, which run measurement sketches on the
ATmega328P and ATmega2560 with no programmer. No original ATmega48 is at hand; the simulator offers it as a chip of
its own (the ATmega48PA with the signature 0x1E 0x92 0x05 and without BODS and BODSE in MCUCR), unmeasured. No
measurement may program RSTDISBL or DWEN, so every part stays programmable over ISP.

- **V2. Timer timing.** An Arduino Uno and an Arduino Mega measured it (`tools/measurements/v2_timers`), and the
  simulator follows: the prescaler starts from 0 one cycle after a PSRSYNC write, so a prescaled timer first counts
  N + 1 cycles after it (the datasheet's "1 to N+1"); TSM with PSRSYNC halts a timer at clk/1 too, and a released
  timer counts from the cycle after the release; a TCNT write blocks the CTC clear; a T0 edge counts in the third
  cycle; ICR1 holds the count 2 cycles after an ICP1 edge, a cycle earlier than a T1 edge counts; and ACO changes 6
  cycles after the comparison rises and 4 after it falls, with the bandgap against AIN1 switched between 0 and 5 V at
  16 MHz (an analog delay before the 2-cycle synchronizer, which the simulator gives in nanoseconds and ignores the
  input difference for). A follow-up (`tools/measurements/v2b_flags`) showed that clearing a timer flag in the cycle
  a match sets it leaves it clear, and that a timer released from TSM at clk/1 or clk/8 counts as the simulator now
  does. An ATtiny2313A at 8 MHz (`tools/measurements/t2313_audit`) read ACO changed 4 cycles after AIN1 fell below the
  bandgap and 3 after it rose, which the simulator's delays (the analog delay in nanoseconds, then the synchronizer)
  give at 8 MHz. Open: Timer2's prescaler and the ATtiny25/45/85's and 24/44/84's comparators, which take the same
  delays unmeasured.

- **V3. CLKO in sleep.** The datasheet does not say what CLKO outputs in the sleep modes. An ATmega328P on its internal
  oscillator (`tools/measurements/v3_clko`) put its clock out in idle and ADC noise reduction and stopped it in the other four
  modes, and the simulator does the same on every AVR. Not measured: standby and extended standby with a crystal, which
  these modes keep running.

- **V4. DWDR without a debugger.** With DWEN unprogrammed, DWDR reads 0xFF and ignores writes on the ATmega328P (an
  Arduino Uno, `tools/measurements/v2_timers`), on the ATtiny85 (`tools/measurements/t85_audit`), and on the
  ATtiny84A (`tools/measurements/g19_attiny`). The simulator does the same on those chips and on the rest of each ATtiny
  family (the ATtiny25 and 45, and the ATtiny24 and 44), which share a datasheet and core and differ only in memory.
  The ATmega48 to 168 are not measured and keep DWDR as plain storage.
- **V5. ATtiny2313A DWDR.** The ATtiny2313A/4313 datasheet describes DWDR but gives it no address, and its register
  summary lists 0x1F and 0x27 as reserved. Measured on an ATtiny2313A (`tools/measurements/g19_attiny2313a`): I/O
  0x27, DWDR's address on the ATtiny24/44/84, reads 0xFF and ignores writes, as DWDR does there, and the simulator
  makes it DWDR on the ATtiny2313A and 4313. I/O 0x1F, which no documented register explains, reads 0x01 after any
  reset (power-on or watchdog) and 0x00 after any write (`tools/measurements/t2313_audit`), and
  in the simulator.

## Every AVR chip

### CPU and instruction set

- **G19. Undefined opcodes and instructions a chip lacks.** The datasheets leave both undefined. An Arduino Uno R3
  and an Arduino Mega measured the ATmega328P's and ATmega2560's reserved opcodes and the instructions of other AVR
  cores (`tools/measurements/g19_opcodes`), with Timer1 cycle counts, and the simulator runs them as measured. An
  ATtiny84A on the PICkit 5 measured the same cases and the instructions the ATtiny parts lack
  (`tools/measurements/g19_attiny`): its reserved opcodes and the other cores' instructions run as on the ATmega328P;
  MUL, MULS, MULSU, FMUL, FMULS, and FMULSU run as NOP (one cycle); JMP and CALL run, in 3 and 4 cycles; ELPM Rd, Z
  and ELPM Rd, Z+ run as LPM Rd, Z and LPM Rd, Z+; SPM takes 4 cycles; and 0x95B8 does not reset the watchdog (a
  16 ms watchdog reset the chip during a loop of it, and not during a loop of WDR). The simulator runs the ATtiny24,
  44, and 84 as measured: they differ only in memory. An ATtiny2313A measured the same cases
  (`tools/measurements/g19_attiny2313a`) with the same results, and JMP and CALL to 0x0FFE, past its 1K words of
  flash, landed at 0x3FE, so its PC wraps; the simulator runs the ATtiny2313A and 4313 as measured. Still open: the
  ATmega48PA, 88PA, and 168PA and the ATtiny25/45/85, which run reserved opcodes as NOP and stop at instructions they
  lack; ELPM Rd, Z and ELPM Rd, Z+ on the ATmega328P, which stop; and whether 0x95B8 resets
  the ATmega parts' watchdog.

### Clocks

- **G4. Clock start-up delays.** The fuses choose the clock, its start-up times, and the XTAL pins on every AVR chip
  (the Arduino Mega has no fuse properties: its ATmega2560 runs with the Mega's fuses, a 16 MHz crystal). The
  datasheets give the reset delays at VCC = 5 V: 4.1 ms and 65 ms on the ATmega chips (4 ms and 64 ms for the
  ATmega2560's 128 kHz oscillator) and 4 ms and 64 ms on the ATtiny chips. The watchdog oscillator that times them
  changes with the supply voltage; the simulator uses the 5 V delays at every voltage. The ATtiny25/45/85's PLL clock
  table gives its power-down start-up as 14 CK, 1K or 16K CK, and 4 or 64 ms, and its additional delay from reset as
  4 ms; the simulator times the reset time-out as 14 CK and 4 ms, as for the other sources, and the ATtiny85 can
  measure it.
- **G6. OSCCAL.** Measured on an ATmega328P in the STK500 (tools/measurements/g6_osccal, measured_atmega328p.txt) at
  5.1 V and simulated to match: every even OSCCAL value's frequency, 4.13 MHz at 0 rising to 9.34 MHz at 126, then
  6.17 MHz at 128 rising to 13.42 MHz at 254 (bit 7 selects the upper of two overlapping ranges); the factory value
  0xB5 gives about 8.03 MHz. A reset loads the calibration byte into OSCCAL, and with the internal oscillator a write
  sets the clock from the curve, scaled so that the calibration byte gives 8 MHz; odd values lie halfway between their
  neighbors. An ATtiny2313A (`tools/measurements/t2313_audit`, calibration bytes 0x61 and 0x64) measured every OSCCAL
  value against its watchdog oscillator at 5.0 V, for the 8 MHz oscillator and the 4 MHz one, and the simulator
  follows on the ATtiny2313A and 4313: bit 7 reads 0; the 8 MHz oscillator runs 3.27 MHz at 0 to 13.54 MHz at 0x7F
  and the 4 MHz one 1.47 to 6.57 MHz, each a little slower at a multiple of 8 than at the value before; a reset loads
  the 8 MHz calibration byte whichever oscillator the fuses select, so the 4 MHz oscillator starts at 3.79 MHz until a
  program loads the second byte. The calibrated oscillator also times EEPROM writes: with OSCCAL 0x20 below the
  calibration byte a write took the same CPU cycles, and the simulator does the same on the chips with a measured
  curve. One watchdog period was 129920 cycles of the calibrated 8 MHz clock, 16.24 ms if that clock is exact; the
  simulator's watchdog takes 16 ms. Open: the odd values on the ATmega328P, other supply voltages and temperatures,
  and the gradual change of a real oscillator; the ATmega48PA, 88PA, 168PA, and 2560 load OSCCAL without a curve, and
  the ATtiny25/45/85's and 24/44/84's OSCCAL is plain storage that a reset clears.
- **G9. RESET as a weak port pin.** RSTDISBL makes RESET a port pin on every chip that has it (PC6, PB5, PB3, and
  PA2). The ATtiny25/45/85 datasheet calls that pin a weak I/O pin; the simulator drives it as strongly as the other
  pins.
- **G11. Lock bits by SPM on the ATtiny chips.** Measured on the ATtiny85 (`tools/measurements/t85_audit` and
  `g11_lockbits`) and simulated to match: SPM with RFLB and SPMEN writes the lock bits from R0 (0xFE gave lock mode
  2, as a programmer then read it); the CPU runs on, and SPMEN and RFLB stay set until the write ends, about 4.27 ms
  at 8 MHz (the simulator uses the 4.5 ms of a page write). An LPM with RFLB then read the lock bits as 0xFC, LB2
  programmed with LB1, which the simulator repeats; only R0 = 0xFE was measured. The ATtiny25 and 45 do the same, as
  members of the ATtiny85's family. An ATtiny2313A measured the same (`tools/measurements/t2313_audit`, SPMEN clear
  34176 cycles after the SPM), with SELFPRGEN unprogrammed, and the simulator runs the ATtiny2313A and 4313 so. The
  ATtiny24/44/84 are not measured, and their RFLB only reads.

### I/O ports

- **G20. PINx through the input synchronizer.** An IN or SBIS reads a pin's change from the second cycle after it, so
  an IN right after an OUT that changes a pin reads the old level, as the datasheets' "nop" example says and an
  ATtiny85 measured for its own output pins (`tools/measurements/t85_audit`); the simulator does this on every AVR
  chip. Not measured: the delay for a level applied from outside, which the datasheets give as between a half and
  one and a half cycles plus the latch; the simulator uses the same two cycles. Peripherals that read the pins see a
  change at once.

### Programming and debugging

- **G12. Serial programming's lock bits.** Measured on an ATmega328P with the STK500
  (tools/measurements/g6_osccal, measured_atmega328p_lockbits.txt): in mode 2 (0xFE) the programmer reads the flash
  and EEPROM and cannot write the EEPROM; in mode 3 (0xFC) the flash and EEPROM read back all 0xFF and the EEPROM cannot
  be written; a chip erase clears the lock bits. An ATtiny2313A on the PICkit 5 (`tools/measurements/t2313_audit`)
  did the same. The simulator does the same on every chip (mode 3 is LB2 programmed). The ATmega328P family's and the ATmega2560's datasheets give no tWD_FUSE; the simulator uses tWD_FLASH
  (4.5 ms).
- **G13. DWDR.** With DWEN programmed, RESET is the debugWIRE line, pulled up, which neither resets the chip nor works
  as a port pin. DWDR (I/O 0x31 on the ATmega328P family, 0x22 on the ATtiny25/45/85, 0x27 on the ATtiny24/44/84)
  reads 0xFF and ignores writes on the ATmega328P and the ATtiny25/45/85 and 24/44/84, as measured on the ATmega328P,
  ATtiny85, and ATtiny84A, and is plain storage on the other parts; see V4 and V5
  for what remains open. The debugWIRE
  wire protocol is out of scope: a debugger connects to the simulator's GDB server instead.
- **G14. OCDR on the ATmega2560.** A write to OCDR sets IDRD, and a read returns OCDR's 7 low bits with IDRD as bit 7,
  as the datasheet describes and as an Arduino Mega 2560 reads it (`tools/measurements/v6_ocdr`, on a board with the
  Mega's standard high fuse, 0xD8, which leaves OCDEN and JTAGEN unprogrammed); with no debugger to clear it, IDRD
  stays set until a reset. The JTAG protocol (boundary scan, programming, and on-chip debugging) is out of scope: a
  debugger connects to the simulator's GDB server instead.

- **G21. SELFPRGEN.** On the parts without a boot loader section (the ATtiny chips and the ATmega48PA), extended fuse
  bit 0 enables self-programming. Measured on an ATtiny2313A (`tools/measurements/t2313_audit`): unprogrammed, SPM
  erased and wrote no page and the CPU ran on; programmed, a page erase and a page write each halted the CPU for 34168
  and 34176 cycles at 8 MHz (4.27 ms). SPM with RFLB still wrote the lock bits (G11). The simulator does the same on
  every such part, and times the ATtiny2313A's and 4313's page operations at 4.271 ms; the others use the datasheet's
  4.5 ms.
- **G22. EEPROM write times.** Measured on an ATtiny2313A at 8 MHz (`tools/measurements/t2313_audit`): an erase or a
  write alone took 14176 cycles and both 27248 (1.772 and 3.406 ms), and the simulator uses these on the ATtiny2313A
  and 4313. The other chips use the datasheets' typical times.
- **G23. The data space past its end.** Measured on an ATtiny2313A (`tools/measurements/t2313_audit`): 0xE0 to 0xFF
  repeat SRAM from 0x60, and 0x100 and up repeat the first 256 bytes, registers and I/O included, for reads and
  writes. On an ATtiny84A (`tools/measurements/t84_audit`) SRAM repeats from 0x260 and the whole space every 0x400, for
  reads. The simulator does the same on the ATtiny2313A and, each at the next power of 2 past its end, the
  ATtiny24/44/84. Not measured on the other chips, where the simulator reads 0 past the end and writes nothing.
- **G24. Register bits.** An ATmega328P (`tools/measurements/m328_audit`), an ATtiny2313A (`tools/measurements/t2313_audit`),
  an ATtiny84A (`tools/measurements/t84_audit`, for the ATtiny24/44/84), an ATtiny85 (`tools/measurements/t85_audit`, for the
  ATtiny25/45/85), and an ATmega2560 (`tools/measurements/m2560_audit`) showed which bits of each register store a write. The
  ATmega48PA, 88PA, and 168PA are taken as the ATmega328P. The measured ATtiny85 is of a revision without BODS and BODSE; the
  simulated one has them, as the datasheet gives the later revisions. The ATmega2560's reserved address 0x52 reads 0x80, and 0
  here. RXB8 with an empty receive buffer was measured only before any character came. At the start of a program an
  ATmega328P's reserved addresses read the byte the bus last carried, where the simulator reads 0.

## Debugging

Students write their programs in Arduino IDE 2 or VS Code. A debugger in either connects to a chip through a GDB server,
which a simulator can provide in place of a hardware debugger.

- **D2. Arduino IDE 2 and VS Code.** A menu command writes the editors' files for a board in a design (README,
  "Disassembler and debugger"), and the editors' debug adapters work with them. Left: the editors' windows were not
  tried; the command serves boards in a design, not the Pico, Feather, XIAO, and DLC32 windows; and an AVR board needs an
  avr-gdb that Arduino does not supply, and is not debugged by the Arduino IDE.
- **D4. CircuitPython debugging.** VS Code steps through a Feather's `code.py` in a design (README, "Disassembler and
  debugger"). Missing: the callers of the function that is stopped, stepping into the student's other modules and
  Adafruit's libraries, changing a variable, expressions in Watch, variables from a block that has ended, conditional
  breakpoints, and the Feather's own window.
- **D6. Espressif chips while halted.** A halt stops the cores and their cycle counters (CCOUNT, and the ESP32-C3's
  mpccr), and the peripherals run on; whether CCOUNT counts while an Xtensa core is halted for debugging, and whether
  mpccr counts while the ESP32-C3's core is halted, are not established. Espressif's OpenOCD also enables the
  ESP32-S2's, ESP32-S3's, and ESP32-C3's super watchdog auto-feed at a halt; the simulator has no super watchdog. A
  step can enter an interrupt handler. GDB's `load` does not program the flash. The ESP32-C3's debug mode CSRs (dcsr,
  dpc, dscratch) are not in its target description, since the core does not have them.

## ATmega328P family and ATmega2560

- **M2. Read-while-write.** Measured on an ATmega328P in the STK500 (tools/measurements/m2_rww): while RWWSB is set,
  LPM from any address of the RWW section (the page being erased and another page) reads 0xFF, during the page erase
  and after it until RWWSRE; LPM from the boot section reads normally. The page erase took 4274 cycles at 1 MHz
  (4.27 ms). The simulator does the same on every chip with a boot loader section. Instruction fetches and interrupt
  vectors in the RWW section while RWWSB is set are not measured; the simulator reads the flash as it is.
- **M4. Timer2 asynchronous wake-up timing.** The cycle-exact start of a wake-up from power-save on the timer clock.
- **M5. ADC clock phase.** An Arduino Uno and Mega measured it (`tools/measurements/m5_adc`): the ADC prescaler starts
  when ADEN is set, a conversion the program starts waits for the next ADC clock edge, so its end moves in steps of
  one ADC clock, and the simulator does the same at prescalers 2, 8, and 128. Open: a conversion started two cycles
  after ADEN at prescaler 128 sets ADIF up to 5 cycles later in the simulator than on the chips; a conversion started
  by the same write that sets ADEN, which takes no wait (not measured); and a differential conversion the program
  starts, which takes 13 ADC clocks where the datasheet gives 14 while CKADC2 is high (the ATmega2560).

G14 covers the ATmega2560's JTAG.

## ATtiny25/45/85

- **T85-11. USI output latch (all three ATtiny families).** On the ATtiny85 in three-wire mode with an external
  positive-edge clock, DO follows bit 7 of USIDR while USCK is low and holds while it is high, and changes in the
  same cycle as the USCK pin (`tools/measurements/t85_audit`); the simulator does the same. In two-wire mode, not
  measured, it changes SDA a cycle after SCL falls, so a receiver sees SCL fall first; on the chip SDA follows within
  the cycle. Not measured: the latch's level after a reset with an external clock and USCK at
  the level that closes it. The simulator starts it at 1, the value AVR310's start condition needs.
- **T85-4. Timer/Counter1 flag and read-back synchronization.** Measured on the ATtiny85 at CK (8 MHz,
  `tools/measurements/t85_audit`) and simulated to match: a TCNT1 write reaches the counter four cycles later, a TCCR1
  write that starts the timer gives its first count five cycles later, and OCF1A and OCF1B are set at the timer clock
  after the counter reaches OCR1A and OCR1B (TOV1 as it passes 0xFF to 0). Not measured: asynchronous (PCK) mode, a
  start with a prescaler (the simulator's prescaler does not advance during the start delay), and whether the
  compare outputs and the PWM outputs change with the flags (the simulator changes the compare outputs with the
  flags and leaves the PWM outputs at the match).
- **T85-9. debugWIRE.** See G13.

## ATtiny24/44/84

- **T84-6. debugWIRE.** See G13.

## ATtiny2313A/4313

- **T313-8. Pin numbering.** The Arduino pin numbers must be checked against ATTinyCore's x313 variant.

## RP2040

The RP2040 entries were found as the AVR entries were, with pico-sdk's RP2040 register headers
(`src/rp2040/hardware_regs/include/hardware/regs`) as the register map: each register's offset, reset value, and access
type against the hooks of `Rp2040Chip`, `Rp2040Bus`, and `UBoardSim.Rp2040.Peripherals`, then each block's behavior
against the headers' field descriptions and pico-sdk's drivers. A hardware fact that neither states, and that is not yet
checked against the RP2040 Datasheet or a board, is marked unverified. The Cortex-M0+ core's instructions and cycle
counts are not part of this audit.

The RP2040 boards at hand, a Raspberry Pi Pico, a SparkFun Thing Plus RP2040, a Seeed XIAO RP2040, an Itty Bitty 2040,
an Arduino Nano RP2040 Connect, and an Adafruit KB2040, run Arduino sketches (the arduino-pico core) that print to the
Serial Monitor, and no measurement below needs wiring. Every entry changes what some program can see. Measurable on
these boards: RP-2, RP-3 (SYSRESETREQ's reach), RP-4 (the ring oscillator's frequency), RP-5, RP-6 (GITREF_RP2040), RP-8
(the divider's latency), RP-11, RP-13 (SCL timing), RP-15, and RP-17 (the input synchronizers); the others follow from
the datasheet. RP-2, RP-5, RP-11, RP-15, and RP-17 have been measured on a Pico (tools/measurements/rp_audit),
and RP-1, RP-3, RP-4, RP-6, RP-8, RP-9, and RP-13 by a second program (tools/measurements/rp_audit2).

- **RP-1. XIP cache.** Measured on a Raspberry Pi Pico (tools/measurements/rp_audit2): with the counters cleared, two
  passes of byte reads 8 bytes apart over a 4096-byte table in flash left CTR_HIT 3575 and CTR_ACC 4102 (the counters
  also count the loop's instruction fetches), and STAT read 0x3 (FIFO_EMPTY and FLUSH_READY). The simulator keeps the
  cache's tags as the datasheet describes the cache: 16 KB, two-way set associative, 8-byte lines, with the alias at
  0x10000000 looking up and allocating, 0x11000000 looking up only, 0x12000000 allocating only, and 0x13000000 bypassing
  the cache; with CTRL.EN clear nothing is looked up or allocated. tools/measurements/rp_xip split that loop: data reads
  alone from code in SRAM gave exactly one miss a line (CTR_HIT 512 of 1024); a miss fills a way chosen at random, even
  when the other way is empty (after a flush, A, then B of the same set, then A hit in about half the trials), which
  the simulator gives with a 16-bit LFSR (the hardware's source is unknown); and the core fetches the word after a
  taken branch that ends a word (a loop of two words cost 3 accesses an iteration, and rp_audit2's loop of three words,
  whose branch starts its third, cost 3). CTR_ACC counts each data access and each instruction word fetched that way,
  and CTR_HIT the hits. The simulator now reads CTR_ACC 4102 and CTR_HIT 3580 for rp_audit2's loop (the Pico 4102 and
  3575 to 3577 from run to run), and 3007 accesses for rp_xip's fetch loop (the Pico 3006 to 3008), but the Pico misses
  4 or 5 more times in cold code with the same accesses (rp_xip's cold fetch loop: 9 misses, the simulator 5); why is
  unknown. A core's access that reads the flash
  (a miss, or an access that does not look up the cache) stalls the core 73 cycles of clk_sys, whatever the SSI's
  settings. The 73 cycles are the about 4900 cycles the hardware took for RP-13's 100 kHz write beyond the warm 400 kHz
  fit, divided by that write's 67 cold misses; in the simulator the stalls add only 3541 cycles to that write, since the
  misses inside its polling wait overlap the transfer (RP-13). They reproduce rp_audit's cold first run of RP-17 (256
  counts in the simulator, 261 on the Pico); how a miss's time depends on the SSI's settings and whether the core's
  prefetch hides part of it are unverified. The DMA's XIP accesses are counted but take no extra time. Data always comes
  from the flash array, so a change to the flash shows at once, even in a line the cache holds (the boot ROM flushes the
  cache after it programs the flash). CTRL.POWER_DOWN and ERR_BADWRITE and the STREAM registers are storage: a streaming
  read never fetches, and DREQ_XIP_STREAM (37) never asserts. XIP_AUX, the DMA's fast access to the XIP FIFOs, is
  storage. The XIP SRAM at 0x15000000 is the cache's own memory on the chip; the simulator keeps it as separate storage
  that is always accessible, so flash lines never appear in it, writing it does not change cached reads, and
  CTRL.POWER_DOWN does not make its accesses fail (the header: a bus error). Writes to the XIP window are ignored; with
  CTRL.ERR_BADWRITE set, its reset value, a write to an alias other than 0x10000000 should fault, and a write to that
  alias deallocates a matching cache line.
- **RP-2. Flash timing and the SSI.** On a Raspberry Pi Pico, pico-sdk's `flash_range_erase` of one 4 KB sector took
  31779 us and `flash_range_program` of one 256-byte page 594 us (tools/measurements/rp_audit). The flash (a W25Q16JV)
  holds status BUSY for a fixed time per operation: 31.658 ms for a sector erase and 401 us for a page program, fitted
  so that those two calls take the measured times in the simulator, whose boot ROM routines around them and the XIP
  cache misses after them (RP-1) take 121 us and 193 us. How the hardware's time divides between the ROM routines and
  the flash is unverified, since the SSI's timing is not modeled. The block erases, the chip erase, and a status
  register write take Winbond's typical times (120 ms, 150 ms, 5 s, and 10 ms); a page program takes the same time
  whatever its length; and the erase time of one sector of one chip stands for every chip. While BUSY the flash ignores
  every command but the status reads, as Winbond's datasheet says, but XIP reads still return the array, and a page
  program's bytes appear as they are shifted in rather than when CS rises. The SSI's BAUDR, RX_SAMPLE_DLY, and frame
  timing are ignored, SR never reads BUSY, TXFLR reads 0, its interrupts (IMR, ISR, RISR, and the clear registers) and
  DMA (DMACR, DREQ_XIP_SSITX and DREQ_XIP_SSIRX, 38 and 39) are not modeled, and CTRLR0 starts at 0x00070000 where the
  header gives 0. XIP reads ignore the SSI's configuration, so a program that breaks boot2's setup still runs from the
  flash.
- **RP-3. Resets, the power-on state machine, and the watchdog.** SYSRESETREQ was measured on a Raspberry Pi Pico
  (tools/measurements/rp_audit2 and rp_reset): after core 0 wrote it, core 1 went on counting in SRAM, and a pre-init
  function that ran before pico-sdk's runtime read back the marks written before the reset in every block (CLOCKS,
  IO_BANK0, PADS_BANK0, BUSCTRL, UART1, SPI1, I2C1, the ADC, PWM, the RTC, SYSCFG, DMA, PIO1, SIO's interpolator,
  spinlock 31, and GPIO_OE), in SRAM, in the watchdog's scratch registers and REASON, and in CHIP_RESET (HAD_POR);
  RESETS held no block in reset. Core 0's NVIC enables and priorities were cleared. The timer had restarted its count
  and DBGPAUSE read its reset value 7, because the boot ROM resets the timer through RESETS after a SYSRESETREQ.
  SIO's GPIO_OUT read 0 where 0x80 was written, which the simulator also gives (the boot ROM clears it). The simulator
  restarts only the core that writes SYSRESETREQ, and the rest of the chip keeps its state; core 1's SYSRESETREQ is
  unmeasured and restarts core 1 alone. A block put in reset through RESETS: PWM, the ADC, SPI, I2C, DMA, PIO, USB,
  the RTC, and the timer return to their reset state; the UARTs, IO_BANK0, PADS_BANK0, IO_QSPI, PADS_QSPI, the PLLs,
  SYSCFG, and BUSCTRL keep their registers (unverified), and a block held in reset still answers its registers.
  RESET_DONE follows RESET at once. PSM's FRCE_OFF PROC1 bit holds core 1 in reset (DONE drops the bit meanwhile), and
  releasing it starts core 1 from the boot ROM; the other FRCE_OFF bits, FRCE_ON, and WDSEL are storage. A watchdog
  reset restarts the whole chip, where the headers have it reset the blocks that RESETS.WDSEL and PSM.WDSEL select.
  WATCHDOG TICK's COUNT field reads 0, and CTRL.PAUSE_JTAG is ignored.
- **RP-4. Oscillators, PLLs, and clock generators.** The ring oscillator was measured on a Raspberry Pi Pico
  (tools/measurements/rp_audit2): CTRL read 0x00FAB000, FREQA and FREQB 0, DIV 0xAB0 (divide by 16), and PHASE 0x8, and
  FC0 measured ROSC_CLKSRC at 5337 kHz, so the ring ran at about 85.4 MHz. FREQ_RANGE 0x000 is none of the header's
  values: the boot ROM's USB code writes CTRL with ENABLE alone before the watchdog reboot that follows a UF2 copy, and
  that reboot leaves the ROSC alone. The simulator loads programs without that path, so CTRL reads its reset value
  0x00FABAA0; DIV resets to 0xAB0 (the header: div=16) and PHASE to 0x8. The simulator's ring runs at 85.392 MHz with
  all 8 stages at drive strength 0, fitted so that ROSC_CLKSRC reads 5337 kHz. FREQ_RANGE MEDIUM, HIGH, and TOOHIGH use
  6, 4, and 2 stages, and any other value is taken as LOW (8 stages); the ring's frequency is taken as inversely
  proportional to the sum of its stages' delays, each delay divided by 1 plus the number of its drive-strength bits set
  (with FREQA's or FREQB's PASSWD 0x9696; otherwise all are 0); and DIV divides as the header says. The frequency at any
  other setting, the drive strengths' effect, and the spread across chips, voltage, and temperature are unverified (the
  datasheet: typically 6 MHz at startup, 1.8 to 12 MHz across them). RANDOMBIT alternates 0 and 1; COUNT and DORMANT are
  storage; and STATUS lacks DIV_RUNNING. The crystal oscillator is stable as soon as it is enabled (STARTUP's delay is
  ignored). It is off at power-up, and a write to its CTRL enables it unless ENABLE is DISABLE (0xD1E), as the header
  says of an invalid setting (pico-sdk's `xosc_init` writes ENABLE 0 before it sets 0xFAB, which matters after
  SYSRESETREQ, RP-3, when clk_ref already runs from the crystal). Its DORMANT and COUNT registers are storage, so the
  dormant word does not stop the chip and a count never counts down. The PLLs lock at once, and FBDIV's and the VCO's
  ranges are not checked. The GPOUT0 to GPOUT3 generators are storage (function 8 on GPIO 21, 23, 24, and 25 drives
  nothing), the GPIN inputs read as stopped, the glitchless muxes switch at once, CLK_SYS_RESUS and the CLOCKS interrupt
  (IRQ 17) are not modeled, ENABLED0 and ENABLED1 read all ones whatever ENABLE, KILL, SLEEP_EN, and WAKE_EN say, and a
  CLK_USB_DIV or CLK_ADC_DIV INT of 0 divides by 1 (the header describes 0 as the largest divisor). The frequency
  counter finishes at once, sets only DONE in FC0_STATUS (never PASS, RUNNING, WAITING, FAIL, SLOW, FAST, or DIED), and
  reports the exact frequency, ignoring FC0_REF_KHZ, MIN_KHZ, MAX_KHZ, INTERVAL, and DELAY.
- **RP-5. SysTick's reference clock.** Measured on a Raspberry Pi Pico (tools/measurements/rp_audit): SYST_CALIB reads
  0x0000270F (TENMS 9999, NOREF and SKEW clear), and with CLKSOURCE 0 SysTick counted 1001 in 1000 us of the timer,
  the watchdog's 1 us tick plus the loop's exit. The simulator matches both: SysTick's reference is the watchdog tick,
  which stops while a debugger halts the cores.
- **RP-6. SYSCFG, SYSINFO, and VREG_AND_CHIP_RESET.** SYSCFG is storage: PROC0_NMI_MASK and PROC1_NMI_MASK do not make
  the selected interrupts their core's NMI, PROC_IN_SYNC_BYPASS acts only on GPIO_IN (RP-9) and PROC_IN_SYNC_BYPASS_HI
  changes nothing,
  PROC_CONFIG's HALTED bits do not follow a debugger's halt, DBGFORCE has no effect, and MEMPOWERDOWN leaves every
  memory accessible. SYSINFO's CHIP_ID reads 0x20002927 (revision 2, a B2); the Pico measured by
  tools/measurements/rp_audit2 read 0x10002927 (revision 1), and the revision varies between boards. GITREF_RP2040 reads
  0xE0C912E8, as that Pico read; whether a B2 reads the same is unverified. VREG's VSEL and the brown-out detector (BOD)
  have no effect, and VREG.ROK reads 0 (not in regulation) on a running chip.
- **RP-7. Bus fabric and BUSCTRL.** Every access takes the core's zero-wait-state cycle count (one cycle for a single
  load or store to SIO, on the single-cycle I/O port, as the datasheet's instruction timing says), except a core's XIP
  access that reads the flash (RP-1): the cores and DMA never contend for an SRAM bank or a peripheral, APB registers
  take no extra cycles (how many the bridge adds is unverified), and an XIP hit adds none. BUSCTRL is storage:
  BUS_PRIORITY changes nothing, BUS_PRIORITY_ACK reads 0 where the header has it go to 1 once the arbiters take the new
  priorities, PERFCTR0 to PERFCTR3 never count, and PERFSEL0 to PERFSEL3 read 0 where their reset value is 0x1F.
- **RP-8. SIO.** The divider was measured on a Raspberry Pi Pico (tools/measurements/rp_audit2) with code in SRAM and
  interrupts off: STR to DIV_UDIVIDEND, STR to DIV_UDIVISOR, n NOPs, LDR DIV_CSR, and LDR DIV_QUOTIENT, for 1000000 / 7.
  CSR read 2 (DIRTY) for n up to 7 and 3 (READY and DIRTY) from n = 8. QUOTIENT read the quotient, 0x22E09, from n = 7;
  before that, with j = n + 1, it read the low 32 bits of (dividend << (4j + 1)) | (quotient >> (32 - 4j)), a 64-bit
  shift register that settles 4 quotient bits a cycle. Each SIO access takes 1 cycle on the single-cycle I/O port
  (RP-7), so the CSR read starts n + 1 cycles after the divisor write starts and the QUOTIENT read n + 2. The simulator
  times each core's divider by that core's cycle count: a read k cycles after the write has k - 1 of the 8 steps done,
  so READY reads 1 from 9 cycles after the write, and before that QUOTIENT reads the shift register's low half; this
  gives all ten measured values. REMAINDER reads the register's high half then, the partial remainder of the settled
  bits shifted once with the next dividend bit (unmeasured). Each operand write starts a new calculation, and writing
  QUOTIENT or REMAINDER ends one with the value written. Signed calculations are taken to show the same register for the
  magnitudes (unverified). The interpolators are storage: ACCUM, BASE, and CTRL hold what is written, and the lane
  results (PEEK, POP, and FULL), BASE_1AND0, and the ACCUMn_ADD aliases compute nothing. GPIO_HI_OUT and GPIO_HI_OE do
  not drive the QSPI pins. Reading an empty FIFO returns 0 (the hardware's value is unverified). GPIO_IN's synchronizer
  is in RP-9.
- **RP-9. GPIO, pads, and IO_QSPI.** SIO's GPIO_IN and the PIO blocks (RP-17) read each GPIO input through a 2-cycle
  synchronizer, which SYSCFG PROC_IN_SYNC_BYPASS bypasses for GPIO_IN. Measured on a Raspberry Pi Pico, with GPIO 6 an
  SIO output, code in SRAM, and interrupts off: a store to GPIO_OUT_SET, then n NOPs, then a load of GPIO_IN, reads bit
  6 as 0 0 1 1 1 1 for n = 0 to 5, and 1 1 1 1 1 1 with PROC_IN_SYNC_BYPASS bit 6 set; the simulator reads the same.
  It gets there by taking one cycle for a load or store of SIO (the core's single-cycle IOPORT), sampling GPIO_IN in
  the load's cycle, and dating a store's change to the cycle after it; a store to another register takes 2 cycles and
  takes effect after them, and how many cycles the bus adds on the chip is unverified (RP-7). The synchronizers see an
  input change on the cycle the GPIOs record for it: exact for SIO and PIO outputs and a core's register writes, at
  the end of the peripheral's step for an SPI or UART output that no handler watches and for a level driven from
  outside, and never for a PWM output, which reaches GPIO_IN and the PIO without the delay. The other peripherals read
  inputs without a synchronizer, GPIO_HI_IN (the QSPI pins) reads without one, and PROC_IN_SYNC_BYPASS_HI changes
  nothing. IRQOVER in GPIOn_CTRL is ignored; STATUS lacks OUTFROMPERI, OEFROMPERI, IRQFROMPAD, and IRQTOPROC; DORMANT_WAKE_INTE, INTF, and INTS read 0 and ignore writes. A pad
  with both pulls enabled reads high, where pico-sdk's `gpio.h` describes a bus keeper that holds the pin's last level;
  a pin with no pull, no driver, and no outside level reads low. Drive strength, slew rate, the Schmitt trigger, and
  VOLTAGE_SELECT have no effect. IO_QSPI's STATUS and interrupt registers read 0 (IO_IRQ_QSPI, 14, is never raised),
  only SS's OUTOVER acts, and PADS_QSPI is storage. The clock inputs and outputs (function 8) and USB's VBUS and
  overcurrent pins (function 9) drive and read nothing; the UART's pins are in RP-11.
- **RP-10. RTC.** Modeled (`Rtc`) and measured on a Raspberry Pi Pico (tools/measurements/rp_rtc): RTC_ENABLE and
  MATCH_ENA take effect 2 cycles of clk_rtc after the write (the Pico: 1.2 to 1.9), LOAD 2 cycles after (the Pico showed
  the loaded time in RTC_0 after 2.5), the first second follows one cycle after the clock becomes active and the rest
  each CLKDIV_M1 + 1 cycles, leap years follow the year's divisibility by 4 (2100 included) unless FORCE_NOTLEAPYEAR is
  set, and the alarm's INTR stays raised from its match until MATCH_ENA is cleared, raising RTC_IRQ (25). The
  simulator's runs of the measurement match the Pico's printout but for the cycle counts within those ranges.
  pico-examples' hello_rtc and rtc_alarm run, the alarm 4 s after it is set for 5 RTC seconds ahead. Open: the reset
  values of RTC_0 and RTC_1 (the Pico read RTC_0 0x01090000 right after RESETS reset the block, the simulator 0),
  whether a read of RTC_0 latches RTC_1 (the measurement's day did not change between its reads), and whether INTF
  reaches INTR.
- **RP-11. UART.** A Raspberry Pi Pico measured the transmitter (`tools/measurements/rp_audit`), with UART1 at 115200
  baud from a clk_peri of 125 MHz (IBRD 67 and FBRD 52, so one baud16 tick is 67.8125 cycles) and only GPIO4 on the UART
  function: one byte written with the transmitter idle keeps UARTFR.BUSY set for 11053 cycles, which is 163 ticks (10
  bits of 16 ticks, plus 3); 32 bytes then written back to back leave UARTFR at 0x10F (TXFF clear: one byte in the shift
  register and 31 in the 32-deep FIFO), and 2 more at 0x12F (TXFF set). The simulator times characters the same way: 16
  ticks for each start, data, parity, and stop bit of LCR_H, back-to-back characters with no gap between them, and 3
  more ticks when the transmitter starts from idle. It puts those 3 ticks before the start bit and moves the byte from
  the FIFO to the shift register at the write; how the hardware splits them between the start and the end of the
  character is unmeasured. The simulator gives 11145 cycles for the measurement, 92 more than the Pico, because a cold
  XIP line on the timed path stalls the simulated core (RP-1); the 3 ticks were fitted before those stalls were modeled.
  TXFF, TXFE, BUSY, TXRIS (at the UARTIFLS level), and the transmit DREQ (room in the FIFO) follow the FIFO, which is
  one deep with LCR_H.FEN clear; the TX pin carries the bits, and the console receives each character as its stop bit
  ends. An input with no pin on its function reads 0 on the chip. The modem inputs (nUARTCTS, nUARTDSR, nUARTDCD,
  nUARTRI) are active low, so UARTFR shows CTS, DSR, DCD, and RI set, and an RX input held at 0 is a break: the PL011
  loads one 0 character with BE and FE set and loads no more until RX returns to 1, so RXFE reads 0. The simulator does
  the same, with the break character loaded one character time after the receiver is enabled with RX at 0. No pin
  carries DSR, DCD, or RI, so they always read set. CTS reads its pin (the OR of the pins that select it), RTS drives
  its pin from UARTCR.RTS, and CTSEN holds the next character while CTS is deasserted; RTSEN is not modeled. While a pin
  selects RX, its level is not read: the line idles high and characters arrive from the simulator's receive path, so a
  break on a connected RX pin is not modeled, and those characters arrive whatever CR.UARTEN and CR.RXE say. The receive
  FIFO stays 32 deep with FEN clear, and RXRIS and RTRIS both rise with each received character, where the hardware
  raises RXRIS at the UARTIFLS level and RTRIS after the line is idle with data waiting. Only the break character
  carries error bits (UARTDR's BE and FE, and UARTRSR's); a character arriving at a full receive FIFO is dropped without
  OE. LCR_H.BRK holds TX low at once, where the PL011 waits for the character being sent to end. Loopback (CR.LBE), the
  modem status interrupts, IrDA (CR.SIREN and UARTILPR), and DMACR.DMAONERR are not modeled.
- **RP-12. SPI.** RTRIS rises as soon as the controller is idle with data waiting, rather than after the PL022's
  timeout, and SSPICR's RTIC does not clear it. With SPH clear the hardware raises CSn between frames, and the gap this
  adds between back-to-back frames is not modeled (its length is unverified). In device mode the controller reads no
  pins and drives no TX pin: it reaches a controller only on the same `ISpiDevice` bus. The TI and Microwire formats'
  signal timing and CR1.SOD are not modeled.
- **RP-13. I2C.** Measured on a Raspberry Pi Pico (tools/measurements/rp_audit2): pico-sdk's `i2c_write_timeout_us` of
  one byte to the absent address 0x7F, with only the pads' pull-ups (50 to 80 kOhm) on SDA and SCL, returned -1 after
  19430 cycles at 100 kHz (FS HCNT 500, LCNT 750, SPKLEN 46) and 4464 cycles at 400 kHz (HCNT 126, LCNT 187, SPKLEN 11),
  timed with SysTick, the software included. The simulator times a START as HCNT cycles of clk_sys, each SCL period as
  LCNT + 1 cycles low, the rise, and HCNT + SPKLEN + 7 cycles high (the DW_apb_i2c's formulas, unverified against the
  datasheet), and a STOP as one more period and a rise. An address that no target acknowledges aborts the transfer after
  its 9 periods (TX_ABRT), and the STOP follows. The rise, 500 ns, is fitted to the 400 kHz write, for which the
  simulator gives 4438 cycles (the controller's progress is seen once each 64-cycle round), and every bus is taken to
  have only the pads' pull-ups. At 100 kHz the simulator gives 18150 cycles: the first write runs on a cold XIP cache
  (67 misses, RP-1), and the remaining 1280 cycles are unexplained; APB wait states (RP-7) are one candidate. The SDA
  and SCL pins are not driven (the README's I2C entry); 10-bit addressing, general calls, IC_SLV_DATA_NACK_ONLY,
  MASTER_ON_HOLD, spike suppression, and SDA_HOLD and SDA_SETUP timing are not modeled. After an abort the transmit FIFO
  accepts commands again at once, where the hardware holds it flushed until IC_CLR_TX_ABRT is read. IC_TAR and the SCL
  counts take writes while the controller is enabled; the headers allow them only while IC_ENABLE[0] is 0.
- **RP-14. ADC.** CS.READY reads 1 as soon as EN is set, with no start-up time. Conversions are exact: noise, offset,
  and nonlinearity are not modeled, and ERR and ERR_STICKY never set. A DIV with a fraction starts conversions at the
  next whole cycle instead of averaging 1 + INT + FRAC/256. An input with no voltage set reads 3.3 V or 0 V from its
  pin's digital level, so a floating input reads 0.
- **RP-15. PWM.** Measured on a Raspberry Pi Pico (tools/measurements/rp_audit), 1000 wraps of a slice with TOP 99 at
  divider 1 took 99998 cycles free-running and 199902 phase-correct: 100 and 200 cycles a wrap, TOP + 1 and 2 (TOP + 1),
  with the phase-correct run, the first, starting its count about 98 cycles late on the cold XIP cache. The simulator
  gives 100029 and 199855 (its polling sees each wrap within a 64-cycle round, and its phase-correct run also starts
  late on the cold XIP cache, RP-1). A phase-correct counter counts 0 to TOP and back to 0, holding TOP and 0 for two
  counts each; which values the hardware's counter holds is unverified. The B input is sampled once each 64 cycles, so
  edges closer together are missed (the hardware samples each cycle; its maximum input rate is unverified), and it is
  read only from GPIO 2n + 1, not also GPIO 2n + 17. PH_ADV and PH_RET take effect at once.
- **RP-16. DMA.** Clearing CTRL.EN does not pause a busy channel. DREQ_XIP_STREAM, DREQ_XIP_SSITX, and DREQ_XIP_SSIRX
  never assert (RP-1, RP-2). CHn_DBG_CTDREQ, FIFO_LEVELS, and CHAN_ABORT read 0. Transfers take one cycle each and never
  wait for the cores or for each other (RP-7).
- **RP-17. PIO.** Each input passes through the 2-cycle synchronizer of RP-9, bypassed per pin by INPUT_SYNC_BYPASS.
  Measured on a Raspberry Pi Pico: a state machine runs `mov x, ~null`, then loops on `jmp pin` and `jmp x--` (2 cycles
  a count) with GPIO 6, an SIO output, as its JMP pin; with interrupts off, the core stores to CTRL to enable it, runs
  20 NOPs, and stores GPIO 6's bit to GPIO_OUT_SET. The count is 11 synchronized and 10 with INPUT_SYNC_BYPASS bit 6
  set (the first run after reset is slower, 261, while the code comes from flash through a cold XIP cache, which the
  simulator does not model, RP-1). The simulator counts 11 and 10. While a state machine is enabled, the peripherals run
  ahead to each core write the PIO can see (to a PIO block, SIO's GPIO outputs, IO_BANK0, or PADS_BANK0) and to each
  write to a PIO block; other accesses, a core's reads of PIO registers among them, see the PIO as of the start of the
  core's turn of 64 cycles or the last such write, and core 1's writes, whose turn follows core 0's over the same
  cycles, take effect no earlier than core 0's last. EXECCTRL.OUT_STICKY is not modeled. DBG_PADOUT and DBG_PADOE can
  read bits 30 and 31, which the header says are 0 on the RP2040.
- **RP-18. USB.** Host mode, data toggle checking, the bus's electrical states (connect detection, suspend, and resume),
  and the bus's bit timing are not modeled; the computer on the cable polls every 20 µs while it has work and every 250
  µs otherwise. It drives only CDC ACM and HID interfaces, so the boot ROM's mass storage and PICOBOOT interfaces
  (BOOTSEL mode) take no transfers.

## RP2350

The RP2350 entries were found as the RP2040's were, with pico-sdk's RP2350 register headers
(`src/rp2350/hardware_regs/include/hardware/regs`) as the register map: each register against the hooks of `Rp2350Chip`,
`Rp2350Bus`, `UBoardSim.Rp2350.Peripherals`, the coprocessors, and `CortexM33`, and the blocks shared with the RP2040 in
`UBoardSim.Rp2040.Peripherals`; then each block's behavior against the headers' field descriptions, pico-sdk's drivers,
and the chapters of the RP2350 Datasheet (RP-008373-DS-4) that were read: 8.2 to 8.5 (the oscillators and tick
generators), 10.6 (ACCESSCTRL), 10.9 (the glitch detector), and appendices C and D (hardware revisions and errata). A
hardware fact that none of these states is marked unverified. The Cortex-M33's instructions are not part of this audit;
their cycle counts follow the measurements in RP2350-5. The TICKS block, the timers' DBGPAUSE and SOURCE,
the boot RAM's WRITE_ONCE registers, SYSINFO's CHIP_ID (0x30004927, revision 3, which appendix C gives for both the A3
and A4 steppings), and the GPIO coprocessor's instructions as pico-sdk's `gpio_coproc.h` issues them match these sources
and have no entry. Where a shared model's gap is the RP2040's, the entry refers to it.

The owner's Raspberry Pi Pico 2 W runs pico-sdk programs or Arduino sketches (the arduino-pico core) that print to USB
serial, and no measurement below needs wiring; a program built for the Pico 2 runs on it except for the LED and the
radio (RP2350-22). The chip's stepping is unverified: appendix C tells A3 from A4 by the boot ROM's byte at 0x13 (3 or
4), and which errata apply depends on it. Every entry changes what some program can see. Measurable on the Pico 2 W:
RP2350-2 (the factory OTP rows), RP2350-5, RP2350-7 (the ring oscillator), RP2350-8 (SYSRESETREQ), RP2350-11, RP2350-12
(WDATA_RDY's 57 cycles), RP2350-14, RP2350-19, and RP2350-21 (GITREF_RP2350); RP2350-2, RP2350-5, RP2350-7, RP2350-8,
RP2350-9, RP2350-11, RP2350-12, RP2350-13, RP2350-14, RP2350-15, and RP2350-19 have been measured
(tools/measurements/rp2350_audit, rp2350_audit2, rp2350_audit3, and rp2350_timing).

- **RP2350-1. Hazard3 cores and RISC-V boot.** The RISC-V cores are not modeled. `Rp2350Chip` holds only the
  Cortex-M33s, `LoadUf2` skips blocks of the rp2350-riscv family (0xE48BFF5A, pico-sdk's `boot/uf2.h`), and OTP's
  ARCHSEL is latched into ARCHSEL_STATUS at a reset but the Arm cores start whatever it says, so a RISC-V program never
  runs. `UBoardSim.RiscV` has the base instructions and cycle counts of Hazard3 (`RiscVCoreConfiguration.Hazard3`) but
  none of its custom extensions: Xh3irq (the MEIEA, MEIPA, MEIFA, MEIPRA, MEINEXT, and MEICONTEXT CSRs of `rvcsr.h`,
  through which the RP2350's interrupts reach a RISC-V core), Xh3pmpm (PMPCFGM0), Xh3power (MSLEEP), and Xh3bextm; nor
  the RISC-V debug module (`riscv_dm.h`) or the RISC-V APB-AP at 0x4014A000. SIO's RISCV_SOFTIRQ holds a plain 2-bit
  value, where the header gives set bits (0 and 1) and clear bits (8 and 9), and drives no interrupt. Errata E6, E7,
  E29, and E31 (Hazard3's PMPCFG fields, U-mode and mstatus.MIE, CSR writes under breakpoints, and cm.popret's mepc) are
  therefore not modeled.
- **RP2350-2. Boot path inputs and UF2 loading.** The boot ROM runs unchanged, so IMAGE_DEF, partition table, and
  signature handling are the ROM's own; what it reads from the chip differs. OTP holds a Pico 2 W's factory rows
  (CHIPID0 to CHIPID3, RANDID0 to RANDID7, ROSC_CALIB, LPOSC_CALIB, NUM_GPIOS, INFO_CRC0, and INFO_CRC1, read raw with
  their error correction bits, tools/measurements/rp2350_audit3), so every simulated chip has that board's unique ID,
  452ED68DA86C4FB4, and its other rows are blank (RP2350-3). `LoadUf2` writes each block of the rp2350-arm-s, absolute,
  and data families at its own address; it skips the rp2350-arm-ns family (0xE48BFF5B) and does not place blocks in a
  partition as the ROM's UF2 download would (how the ROM places them is unverified here). BOOTSEL mode's mass storage
  and PICOBOOT interfaces take no transfers (as RP-18), UART boot is never chosen (the QSPI data lines read low), and
  there is no RUN pin, so CHIP_RESET's HAD_RUN_LOW and DOUBLE_TAP never set.
- **RP2350-3. OTP.** Reads are immediate and ECC decoding always completes; the OTP's read timing and power-up (USR) are
  not modeled, and OTP_IRQ (38) is never raised. SW_LOCK0 to SW_LOCK63 are storage: they start at 0 where the header
  says they are initialized from the OTP lock pages at a reset, a write can lower them where the header has writes only
  advance the lock state, and neither they nor the lock pages stop reads through the OTP_DATA windows. Programming
  through SBPI takes effect at once and the PMC never reads busy; the programming voltages and timings are kept without
  effect. CRT_KEY_W0 to W3, KEY_VALID, DEBUGEN, DEBUGEN_LOCK, BOOTDIS, and BIST are storage: a programmed debug key or
  DEBUGEN changes nothing, since there is no debug port to lock. Errata E16 and E17 (USB_OTP_VDD disruption and guarded
  reads next to a non-ECC row) are not modeled.
- **RP2350-4. Security extension and ACCESSCTRL.** The cores run in the Secure state only: there is no Non-secure state,
  so SG, BXNS, BLXNS, the Non-secure stack pointers, CONTROL, VTOR, and the other banked registers, SecureFault, and the
  Non-secure PPB alias at 0xE0020000 (which reads 0) are not modeled, and a program that switches to the Non-secure
  state cannot run. The IDAU and the SAU attribute addresses only for TT; the MPU, the SAU, and ACCESSCTRL check no
  access. ACCESSCTRL ignores a write without the 0xACCE password, where section 10.6 says it returns a bus fault; LOCK,
  FORCE_CORE_NS, and the per-block registers change nothing, so a denied access (a bus error from the bus fabric,
  section 10.6) never faults. The Non-secure SIO at 0xD0020000 is the Secure SIO: section 10.6.2.3 says a GPIO whose
  GPIO_NSMASK bit is clear reads as 0 there, and the simulator shows every GPIO there. SIO's PERI_NONSEC reads 0 and
  ignores writes. The DMA's SECCFG and MPU registers hold what is written (README), and IO_IRQ_BANK0_NS (22),
  IO_IRQ_QSPI_NS (24), SIO_IRQ_FIFO_NS (27), and SIO_IRQ_BELL_NS (28) are never raised.
- **RP2350-5. Cortex-M33 core.** Measured on a Pico 2 W (tools/measurements/rp2350_audit): CPUID reads 0x411FD210, FPCCR
  0xC0000004, and MVFR0 to MVFR2 0x10110021, 0x11000011, and 0x00000040, as the simulator reads them, where `m33.h`
  gives an FPCCR reset of 0x20000472 and MVFRs of 0x60540601, 0x85000089, and 0x00000060; SYST_CALIB reads 0x00002710
  (TENMS 10000, NOREF and SKEW clear), as the simulator reads it. Instruction timing follows 89 loops measured from SRAM
  at 150 MHz (tools/measurements/rp2350_timing: 10,000 iterations each, timed with SysTick on the processor clock,
  interrupts off). The loops' cycles an iteration fit these costs: 1 for ALU instructions, 32-bit MUL, MLA, and UMULL,
  single loads and stores to SRAM (word, byte, halfword, SP-relative, literal, and LDR.W), SIO, and SRAM8, and VADD,
  VMUL, VLDR, and VMOV; 2 for a taken branch (B, B.W, `B<c>`, CBZ, BL, BX, BLX, MOV PC), LDRD, STRD, and 16-bit MULS; 1
  a register for LDM, STM, PUSH, and POP; 4 for LDR PC and POP {PC}; 2 for an APB read (TIMER0) and 3 for an APB write
  (WATCHDOG); and for UDIV and SDIV 5 (100 / 7 and -100 / 7), 2 (7 / 100), 11 (0xFFFFFFFF / 1 and / 3), and 7
  (0xFFFFFFFF / 0x10000). A load's result read by the next instruction cost 1 more, also with a NOP between (the NOP
  issued with the load) but not with two; as an address (LDR r2, [r2] twice) also 1 more; as a store's data, nothing; a
  UDIV result read next, 1 more; a VLDR result read by VADD, nothing. VDIV and VSQRT loops took 14 cycles an iteration
  and 19 when VMOV read the result. Two NOPs took 1 cycle, three 2; a NOP after LDR, a not-taken `B<c>`, or a not-taken
  CBZ took none, as did an IT after CMP and a not-taken `B<c>` after a NOP or after the SUBS that set its flags; a taken
  BNE after MOV (SUBS, MOV, BNE: 3) or a B after a NOP took 1; two ADDS, MOV and ADDS, and ADDS and ADD.W took 2,
  dependent or not, and CMP and a taken BNE took 3. The simulator's rules (the class comment of `CortexM33`) give every
  loop the chip's cycles an iteration. Its totals differ in the cycles outside the loop, by under one cycle an
  iteration: the chip's total is 1 more in loops 15, 17, 19 to 37, 39 to 49, 52 to 55, 74 to 77, 83, and 84, and 2 more
  in 38 (STR to [r1, #12]: 40001), 72 (the APB read: 50001), and 73 (the APB write: 60001); these are not modeled.
  Beyond the measurements, and unverified: which instructions can be the first of a dual-issued pair (any 16-bit
  instruction that takes 1 cycle; measured for NOP, LDR, MOV, CMP, SUBS, and not-taken `B<c>` and CBZ), and that only
  NOP, IT, B, and `B<c>` can be the second (CBZ, CBNZ, and other hints were not tried); a 32-bit `B<c>` not taken (1
  cycle) and taken (2); MUL in an IT block (1); LDREX, STREX, LDA, and STL (1, as LDR and STR); TBB and TBH (4, as LDR
  PC); VLDM and VSTM (1 a register); VMOV of two registers (2); MSR, MRS, and the barriers (3); the 1-cycle wait applied
  to every load (LDRD, LDM, POP, exclusives) and to SDIV and UDIV results read as an address; an instruction other than
  VDIV and VSQRT that writes a register a VDIV or VSQRT has yet to write waiting for it; division with equal significant
  bits and a zero quotient (4 cycles) and by zero (2); other division operands than those above; a stall's effect on
  dual issue (an instruction that waits is never paired); and the AHB peripherals at 0x50000000 (DMA, USB, PIO) taking
  no wait states. Not modeled: code in flash (XIP fetches take the same cycles as SRAM), contention between the cores or
  with DMA for an SRAM bank, the FPSCR flags and exception stacking waiting for a VDIV or VSQRT, and the cycles of
  exception entry and return (12 each, estimates). DWT_CTRL.CYCCNTENA with DEMCR.TRCENA set makes CYCCNT count the
  core's cycles, as on the chip (60000 for 10,000 iterations of a 6-cycle loop); DWT_CTRL's read-only fields read 0 (the
  chip's are unverified), the other DWT registers, ITM, and FPB read 0 and ignore writes, DEMCR holds what is written,
  and EPPB at 0xE0080000 (NMI_MASK0, NMI_MASK1, and SLEEPCTRL) is not modeled, so no interrupt becomes an NMI and
  SLEEPCTRL's LIGHT_SLEEP and WIC sleep do nothing. MSPLIM and PSPLIM are not checked (no stack overflow UsageFault),
  floating-point context is stacked at once rather than lazily (FPCCR.LSPEN is ignored and LSPACT never sets).
- **RP2350-6. Coprocessors.** MCR, MRC, MCRR, MRRC, and CDP to the GPIO coprocessor, the DCP, and the RCP take the
  core's estimated cycles; the coprocessors' own timing is not modeled. The DCP's refined quotients and roots are
  replaced by the correctly rounded result, so ddiv_fast and sqrt_fast can differ from the hardware in the last bit, and
  the bit layouts of RCMP, RXVD, and REFD are the model's own (README). The RCP's canary values come from the model's
  own hash of the salt and tag (the datasheet does not give the function), its random delays are not modeled (erratum
  E26 concerns them), and a failed check raises a fault where the model's source says the hardware stops the core.
- **RP2350-7. Oscillators, PLLs, and clock generators.** As RP-4 for the GPOUT generators, the GPIN inputs, the
  glitchless muxes, CLK_SYS_RESUS, the PLLs' locking and ranges, and the oscillators' DORMANT and COUNT registers, with
  these differences. The frequency counter finishes at once and reports the exact frequency, as RP-4 says. The ring
  oscillator runs at a nominal 96 MHz before its divider whatever FREQA, FREQB, CTRL.FREQ_RANGE, RANDOM, and PHASE say,
  and DIV starts at 0xAA08 (section 8.3.7's default divisor of 8; the header's description says 32), so clk_ref at boot
  is 12 MHz; section 8.3.1 gives a nominal 11 MHz at boot, between 4.6 and 19.6 MHz. On a Pico 2 W a pico-sdk program
  read CTRL 0x00FABAA0, FREQA and FREQB 0, and DIV 0xAA08, and the frequency counter gave 11,720 kHz for ROSC_CLKSRC, so
  93.8 MHz before the divider (tools/measurements/rp2350_audit2). In the simulator the same program reads FREQA 0x88
  (the header's reset value) and DIV 0xAA02, so ROSC_CLKSRC runs at 48 MHz: the boot ROM's clock step
  (`___step2_enable_clock_gates`) sets DIV to 2 and CLK_REF_DIV to 4 when CTRL holds its reset value, and on the chip
  something restores DIV to 8 before the program starts; what restores it, and what writes FREQA, is unfound. RANDOMBIT
  alternates 0 and 1, where it reads the oscillator's output, and RANDOM's LFSR is not modeled. The crystal oscillator
  is stable at once (section 8.2.4: STARTUP's default delay is 1 ms). The low-power oscillator is taken as 32.768 kHz
  (unverified). ENABLED0 and ENABLED1 read 0 whatever runs. CLOCKS_IRQ (30), PLL_SYS_IRQ (42), and PLL_USB_IRQ (43) are
  never raised, and the PLLs' LOCK_N sticky bit and interrupt registers are storage.
- **RP2350-8. Resets, the power-on state machine, the watchdog, and reset reasons.** As RP-3 for RESETS (which also
  restores the TRNG and SHA-256 blocks), PSM (DONE reads 0x01FFFFFF, so `multicore_reset_core1` leaves core 1 running),
  and the watchdog's whole-chip reset. A watchdog reset sets CHIP_RESET.HAD_WATCHDOG_RESET_PSM whatever PSM.WDSEL and
  POWMAN.WDSEL select, and POWMAN.WDSEL is storage. Measured on a Pico 2 W (tools/measurements/rp2350_audit): a program
  started by the boot ROM's watchdog reboot read CHIP_RESET 0x00010000 (HAD_POR) and WATCHDOG.REASON 0x1, and after its
  own SYSRESETREQ it read CHIP_RESET still 0x00010000, REASON 0, and the watchdog scratch registers it had written. The
  simulator does the same: SYSRESETREQ restarts the cores and peripherals from the boot ROM, leaves the power manager's
  registers alone, and clears REASON. What else SYSRESETREQ resets on the chip is unverified. HAD_BOR, HAD_DP_RESET_REQ,
  HAD_RESCUE, HAD_GLITCH_DETECT, HAD_SWCORE_PD, and the other watchdog reasons never set.
- **RP2350-9. Power manager.** STATE requests take effect at once and power nothing down: the switched-core power-down,
  its wake-ups (PWRUP0 to PWRUP3, the timer alarm's PWRUP_ON_ALARM), CURRENT_PWRUP_REQ, LAST_SWCORE_PWRUP, POW_DELAY,
  SEQ_CFG, DBG_PWRCFG, and BOOTDIS are storage. VREG (VSEL and its other fields), VREG_CTRL, VREG_LP_ENTRY and
  VREG_LP_EXIT, BOD and its low-power registers, and LPOSC have no effect, and VREG_STS keeps its reset value. The
  always-on timer is modeled (`Powman`): it counts milliseconds from the crystal or the low-power oscillator at the rate
  the FREQ_KHZ registers give, with RUN, CLEAR, the USE and USING bits, the alarm, and POWMAN_IRQ_TIMER (45), and it
  runs on through a chip reset as a Pico 2 W's did; that board ran pico-sdk's aon_timer functions to the same register
  values the simulator gives (tools/measurements/rp2350_audit3). The low-power oscillator runs at 30481 Hz, within the
  30448 to 30520 Hz the board's timer showed over three runs; its drift with temperature and from chip to chip is not
  modeled. The USING bits follow at once, unmeasured. The GPIO time references (USE_GPIO_1KHZ, USE_GPIO_1HZ,
  EXT_TIME_REF) give no ticks, and POWMAN_IRQ_POW (44) is never raised. A write without the 0x5AFE password sets
  BADPASSWD and is ignored, as the header describes and the board shows.
- **RP2350-10. Glitch detector.** Storage. Section 10.9 has a detector that fires set its TRIG_STATUS bit and, while the
  block is armed, reset the switched-core domain for about 120 µs and set CHIP_RESET.HAD_GLITCH_DETECT; the simulator
  has no supply glitches, so TRIG_STATUS stays 0, and TRIG_FORCE sets nothing and resets nothing. ARM, DISARM,
  SENSITIVITY, and LOCK hold what is written: their values (ARM's 0x5BAD, DISARM's 0xDCAF, SENSITIVITY's inverted
  copies) select nothing, and LOCK locks nothing.
- **RP2350-11. TRNG.** Measured on a Pico 2 W (tools/measurements/rp2350_audit2): RNG_VERSION reads 0x0F, as the
  simulator reads it (the header gives a reset of 0 with fields that describe the configuration); with the reset
  configuration (SAMPLE_CNT1 0xFFFF, the checks and decorrelators on), TRNG_VALID set 371.37 ms after RND_SOURCE_ENABLE
  at 150 MHz; with pico-sdk's configuration (SAMPLE_CNT1 0 and TRNG_DEBUG_CONTROL all ones), TRNG_BUSY cleared 233
  cycles after it. The simulator takes 41 cycles plus 192 sample periods (850 with the von Neumann decorrelator on) of
  SAMPLE_CNT1 cycles each (at least 1). The decorrelator keeps one bit of each unequal pair, so its rate depends on the
  bits it receives (768 periods on average for unbiased bits); the simulator takes the one measured run as constant. The
  bits come from a pseudorandom generator with a fixed seed, so every run reads the same sequence (pico-sdk's
  `get_rand_32` included), and TRNG_CONFIG's source selection has no effect. The health tests (AUTOCORR_ERR, CRNGT_ERR,
  and VN_ERR), AUTOCORR_STATISTIC, RST_BITS_COUNTER, the BIST counters, and RNG_DEBUG_EN_INPUT are not modeled, and
  TRNG_IRQ (39) is never raised.
- **RP2350-12. SHA-256.** Modeled (`Sha256`): words, halfwords, and bytes assemble into message words, WDATA_RDY is low
  for 57 cycles after each block's 16th word (timed to the round of 64 cycles), SUM_VLD goes low while a block is
  written, ERR_WDATA_NOT_RDY sets on a write while not ready, and DREQ_SHA256 (54) is asserted while ready.
  pico_sha256's digests of FIPS 180-2's three examples, by words, by bytes from an unaligned buffer, and by DMA, match a
  Pico 2 W's (tools/measurements/rp2350_audit3). Its times do not: one million bytes took 25.9 ms by the cores and 33.0
  ms by DMA on the board, 20.1 ms and 10.1 ms here, from RP2350-16's missing bus cycles. CSR.DMA_SIZE is storage: the
  DREQ does not count transfers per block, and a write of the wrong size is taken as data.
- **RP2350-13. HSTX.** Modeled in part (`Hstx`): HSTX_FIFO's 8 words, STAT's LEVEL, FULL, EMPTY, and WOF (as a Pico 2 W
  reads them, tools/measurements/rp2350_audit3), DREQ_HSTX (52) while not full, and the shift register taking a word
  every N_SHIFTS cycles of clk_hstx while CSR.EN is set; the board emptied 8 words of 32 shifts in 294 to 419 cycles of
  a 150 MHz clk_hstx (256 cycles of shifting plus the start and polling), measured from a program running from flash.
  The command expander's commands (CSR.EXPAND_EN, EXPAND_SHIFT, EXPAND_TMDS) are not interpreted: words leave at the
  same rate with it. No pin is driven (HSTX is function 0 on GPIO 12 to 19), and the generated clock (CLKDIV, CLKPHASE)
  and coupled mode drive nothing.
- **RP2350-14. QMI and the flash.** The 4 MB flash takes RP-2's W25Q16JV model and commands. Measured on a Pico 2 W
  (tools/measurements/rp2350_audit): the JEDEC ID reads 0xEF4016, as the simulator reads it (its IDs follow the flash's
  size; the device ID, 0x15, is unverified), and pico-sdk's `flash_range_erase` of one 4 KB sector took 1535 us and
  `flash_range_program` of one page 650 us, so the flash holds BUSY 1.256 ms for a sector erase and 326 us for a page
  program, fitted to those times less the simulator's 279 us and 324 us in the boot ROM; the other operations take
  RP-2's times. In direct mode, DIRECT_TX entries wait in a 4-entry transmit FIFO until EN is set with ASSERT_CS0N or
  AUTO_CS0N, since the boot ROM's flash routines write a command with EN clear and set EN and ASSERT_CS0N together after
  it (inferred from the ROM's code, unverified on the chip); then each goes to the flash at once, a 16-bit entry's
  least-significant byte first, as the header says. IWIDTH (dual and quad) and OE are ignored, BUSY never sets, and the
  receive FIFO reports full at 4 entries (its depth is unverified). M0_TIMING, M0_RFMT, M0_RCMD, M0_WFMT, M0_WCMD, and
  the M1 registers are storage: XIP reads go straight to the flash through ATRANS0 to ATRANS3 whatever they say, and
  nothing answers chip select 1 (no PSRAM, as on the Pico 2 W). SFDP (5Ah) and the quad commands are ignored.
  DREQ_XIP_QMITX and DREQ_XIP_QMIRX (50 and 51) never assert.
- **RP2350-15. XIP cache.** The cache is not modeled: XIP_CTRL's CTRL (EN_SECURE, EN_NONSECURE, WRITABLE_M0 and M1,
  SPLIT_WAYS, MAINT_NONSEC, and the untranslated-window bits), CTR_HIT, and CTR_ACC are storage, so the counters never
  count. Maintenance writes at 0x18000000 are ignored and reads there return 0, so pinning, cleaning, and invalidating
  change nothing (erratum E11 included). The 16 KB at 0x13FFC000 are separate SRAM that is always accessible; the header
  says there is no cache-as-SRAM window and that cache lines are used as SRAM by pinning them, so a program that uses
  the region without pinning lines works here, and what it reaches on the hardware is unverified. The untranslated
  window at 0x1C000000 reads the flash whatever XIP_CTRL.NO_UNTRANSLATED_SEC says. The streaming read is modeled
  (`XipStream`): STREAM_ADDR, STREAM_CTR, the 2-entry FIFO through STREAM_FIFO and XIP_AUX's STREAM, STAT, and
  DREQ_XIP_STREAM (49), with the words a Pico 2 W streamed and the register values it read
  (tools/measurements/rp2350_audit3); the words enter the FIFO at once, where the board takes flash idle cycles, and are
  read without the QMI's address translation. XIP_AUX's QMI_DIRECT_TX and QMI_DIRECT_RX reach the QMI's direct-mode
  FIFOs.
- **RP2350-16. Bus fabric and BUSCTRL.** As RP-7: no wait states, contention, or APB bridge cycles, and BUSCTRL is
  storage (BUS_PRIORITY_ACK reads 0, the performance counters never count; erratum E27 is moot). An 8 or 16-bit write to
  a peripheral is replicated to every lane of the word, except to SHA-256's WDATA, which assembles them (RP2350-12);
  whether other blocks assemble narrow writes is unverified. CORESIGHT_PERIPH (0x40140000 to 0x4014FFFF), DFT
  (0x40150000), and CORESIGHT_TRACE (0x50700000) are unmapped and fault, DREQ_CORESIGHT (53) never asserts, and
  PROC0_IRQ_CTI and PROC1_IRQ_CTI (40 and 41) are never raised. Section 10.6 says the ROM's IDAU map is mirrored every
  32 KB up to 0x0FFFFFFF; the simulator faults above 0x8000, and whether the ROM's contents are mirrored there is
  unverified.
- **RP2350-17. SIO.** The interpolators are storage, as RP-8 (erratum E1, OVERF with right rotation, is moot), and so is
  the TMDS encoder: TMDS_CTRL and TMDS_WDATA hold what is written and the PEEK and POP registers compute nothing.
  GPIO_HI_OUT and GPIO_HI_OE keep only GPIO 32 to 47, so their QSPI and USB bits (24 to 31) read back 0 and drive
  nothing. Reading an empty FIFO returns 0 (unverified, as RP-8), and the FIFO depth of 4 is unverified. Erratum E2
  (SPINLOCK writes mirrored at +0x80) is not modeled.
- **RP2350-18. GPIO, pads, and IO_QSPI.** The PIO blocks read inputs through the synchronizer as RP-17, but the
  peripherals do not run ahead to a core's writes, so a write made during a core's turn of 64 cycles is dated to the
  turn's start; SIO's GPIO_IN and GPIO_HI_IN read inputs without the synchronizer, and the cores' loads and stores of
  SIO take the same cycles as other accesses. As RP-9 for IRQOVER, drive strength, slew rate, the
  Schmitt trigger, VOLTAGE_SELECT, both pulls reading high, IO_QSPI and PADS_QSPI as storage (IO_IRQ_QSPI, 23, is never
  raised), and the clock and USB functions (the UARTs' pins as RP-11). IRQSUMMARY's NONSECURE and DORMANT_WAKE registers
  read 0, and DORMANT_WAKE_INTE, INTF, and INTS hold what is written and never wake. Function 0 (JTAG on GPIO 0 to 3,
  HSTX on GPIO 12 to 19) and function 9 (QMI chip select 1, the trace port, and the clock inputs and outputs) drive and
  read nothing. Erratum E9 (input leakage with the pad's input enabled) affects only the A2 stepping and is not modeled;
  E3 (A2) is moot while ACCESSCTRL is not enforced.
- **RP2350-19. Timers.** Measured on a Pico 2 W (tools/measurements/rp2350_audit): with TIMER1's LOCKED set, writes to
  ALARM0 and INTE took effect (ALARM0 0x11111111, ARMED 0x1, INTE 0x1) and writes to TIMELW and TIMEHW did not change
  the time, as the simulator does: LOCKED blocks only TIMEHW, and so the time written through TIMELW. Which other
  registers the header's "disables write access to the timer" covers is unverified.
- **RP2350-20. Peripherals shared with the RP2040.** The UARTs as RP-11, SPI as RP-12, I2C as RP-13, the ADC as RP-14,
  PWM as RP-15, DMA as RP-16 with DREQs 50, 51, and 53 never asserting (RP2350-14 and RP2350-16; 49, 52, and 54 are
  RP2350-15's, RP2350-13's, and RP2350-12's), PIO as RP-17 (with
  RP2350-18's timing; INPUT_SYNC_BYPASS bit n bypasses the block's pin n, GPIO n + GPIOBASE, where the datasheet says
  each bit corresponds to one GPIO, unverified with GPIOBASE 16), and USB as
  RP-18. The DMA errata E5 and E8 (CHAIN_TO with ABORT and with zero-length transfers) and USB's E12 are not checked
  against the models.
- **RP2350-21. SYSCFG, SYSINFO, and TBMAN.** SYSCFG is storage as RP-6: PROC_CONFIG, PROC_IN_SYNC_BYPASS and
  PROC_IN_SYNC_BYPASS_HI, DBGFORCE, MEMPOWERDOWN, and AUXCTRL change nothing. SYSINFO's GITREF_RP2350 (0x40000014) reads
  0, and the hardware's value is unverified; any board can read it. TBMAN's PLATFORM holds its header reset value.
- **RP2350-22. The Pico 2 W.** The simulator has the Pico 2, not the Pico 2 W: the Pico 2 W's CYW43439 radio is not
  modeled, and the Pico 2 W's LED, which the radio chip drives (CYW43_WL_GPIO_LED_PIN in pico-sdk's `pico2_w.h`), does
  not exist. What a program built for the Pico 2 W does when the radio does not answer is unverified.

## ESP32-S3

The ESP32-S3 entries were found as the AVR entries were, with ESP-IDF's ESP32-S3 register headers
(`components/soc/esp32s3/register/soc`, the `*_reg.h` and `*_struct.h` files) as the register map: each register's
address and reset value against what a new `Esp32S3Peripherals` reads at reset, and each block's hooks in `Esp32S3Bus`,
`Esp32S3Peripherals`, and `UBoardSim.Esp32.Peripherals`; then each modeled block's behavior against the ESP32-S3
Technical Reference Manual (version 1.8; sections, tables, and registers below are its) and the headers' field
descriptions. The core was checked against ESP-IDF's configuration of it (`components/xtensa/esp32s3`, `core-isa.h` and
`tie.h`, LX7.0.12): the windowed registers, zero-overhead loops, MAC16, the 32-bit multiply and divide, booleans, the
single precision FPU, exception architecture 2, and the 32 interrupts' levels and types match `XtensaCpu`. A hardware
fact that neither the manual nor the headers state is marked unverified. Version registers (DATE) that read another
value than the header's are not listed one by one: several modeled blocks return other values, and register memory
returns 0.

The board at hand, an Adafruit Feather ESP32-S3 TFT, runs Arduino sketches that print to its USB Serial/JTAG console,
and no measurement below needs wiring. Every entry changes what some program can see. S3-3, S3-6, S3-7, S3-9, and
S3-11 let a program run in the simulator that fails or behaves differently on the chip. Measurable on the Feather: S3-1,
S3-2, S3-3, S3-4, S3-6, S3-7, S3-10, S3-11, S3-12, S3-13, S3-15, S3-16, and S3-21, each with a proposed
measurement; the others follow from the manual and the headers.

- **S3-1. Core timing.** Each core executes one instruction per CPU cycle, and CCOUNT counts instructions. The manual's
  pipeline (section 1.7: five stages, I, R, E, M, and W) stalls on data hazards through interlocks (1.7.1) and on
  contention for the multiplier (1.7.2), and a taken branch or jump leaves it idle for 2 cycles (1.7.3); none of this is
  modeled, nor are cycles that loads, multiplies, divides, and floating point operations may take beyond one (the manual
  gives no table for the base instructions; unverified). Memory adds no cycles: peripheral registers, flash and PSRAM
  (S3-9), and the internal SRAM that the two cores and the GDMA share all answer at once. An interrupt is taken at the
  next instruction boundary (the hardware's entry latency is unverified). The two cores run in turns of 64 instructions
  each rather than together, and the peripherals see time at the start of each turn. To measure: read
  `ESP.getCycleCount()` around 1,000 iterations of an `addi`/`bnez` loop in inline assembly; section 1.7.3 gives at
  least 4 cycles an iteration, and the simulator counts 2.
- **S3-2. Processor Instruction Extensions (PIE).** All 217 EE instructions of chapter 1 (manual version 1.8, section
  1.8) and the compiler's LD.QR, ST.QR, and MV.QR are modeled on the ESP32-S3's cores, with the state of section 1.5:
  the eight QR registers, ACCX, QACC_H and QACC_L, SAR_BYTE, FFT_BIT_WIDTH, and UA_STATE (user registers 0 to 11 and 13
  to 18, the low word first in each), and GPIO_OUT (12). The encodings come from Espressif's toolchain, not the manual
  (`tools/gen_xtensa_pie.py`: the overlay's encode functions and objdump, checked over every 24-bit word of op0 0 and
  4 and a million random 32-bit words). Using that state with CPENABLE bit 3 clear takes Coprocessor3Disabled (cause
  35), and EE.LDF and EE.STF, which move FR registers, take Coprocessor0Disabled with bit 0 clear, by the state lists
  of `tie.h` (the fast GPIO instructions use no coprocessor). Each instruction takes one cycle, an estimate: Table
  1.7-2 gives the pipeline stages at which each operand is read and written, from which interlocks follow (S3-1), but
  no instruction takes more than one issue cycle by itself. Where the manual leaves something open, the simulator
  does as follows (unverified): the multiplications of EE.CMUL, EE.FFT.CMUL, and EE.FFT.AMS keep their sums and
  products at full precision and keep the low 16 bits after the shift; EE.FFT.CMUL.S16.LD.XP's sel8 6 and 7 and
  EE.FFT.CMUL.S16.ST.XP's sel8 0 to 5 follow the pattern of the values the manual gives, and ST.XP's upd4 3 stores as
  upd4 0; the halfwords of qz that EE.CMUL and EE.FFT.CMUL do not compute keep their values; the 1-bit immediates of
  EE.SRS.ACCX and EE.SRCMB change nothing; EE.MOV.S16.QACC extends each halfword's own sign (the manual's lines for
  segments 6 and 7 name the sign bits of segments 4 and 5); EE.VSL.32 and EE.VSR.32 shift by SAR's 6 bits; a .ST.INCP
  form stores qv's value from before the instruction; LD.QR and ST.QR (not in the manual) access as plus the offset
  without changing as; WUR keeps 8 bits of ACCX_1 and GPIO_OUT and 4 of SAR_BYTE and FFT_BIT_WIDTH. GPIO_OUT is not
  connected to the GPIO matrix (pro_alonegpio_out0 to 7, core1_gpio_out0 to 7), GPIO_IN reads `XtensaCpu.GpioIn`,
  which nothing drives, and SYSTEM_CPU_PERI_CLK_EN's and CPU_PERI_RST_EN's DEDICATED_GPIO bits are storage, so ESP-IDF's
  dedicated GPIO driver runs but moves no pin. ESP-DSP's ESP32-S3 kernels (dsps_fft2r_sc16 and _fc32, dsps_fird_s16,
  dspi_dotprod_s16, dsps_dp_s8, dsps_dotprod_f32, dsps_add_s16, and dsps_mul_s16) give the results of its ANSI C
  versions (`tests/XtensaPrograms/esp_dsp`), dsps_fft2r_sc16 within 16 (the largest difference is 9; ESP-DSP's own
  test allows 16 between its optimized and ANSI C FFTs); ESP-NN and TFLite have not been run. To measure: print
  dsps_fft2r_sc16_aes3's output for the program's 256-point input on the Feather and compare it with the simulator's,
  value for value.
- **S3-3. Debug module, breakpoints, and watchpoints.** `core-isa.h` gives the core 2 instruction breakpoints, 2 data
  breakpoints, the OCD option, TRAX, and a debug module reached through ERI. IBREAKENABLE, IBREAKA0 and 1, DBREAKA0 and
  1, and DBREAKC0 and 1 hold what WSR writes, but no fetch, load, or store is compared with them, so a program's own
  breakpoints and watchpoints never take the debug exception, and ICOUNT and ICOUNTLEVEL do not single-step. RER reads 0
  and WER is ignored, so the debug module, TRAX, and the performance monitor (whose profiling interrupt, 11, never
  rises) are absent. ESP-IDF's watchpoint at the end of a task's stack (CONFIG_FREERTOS_WATCHPOINT_END_OF_STACK) and
  `esp_cpu_set_watchpoint` therefore do nothing. A debugger on the GDB server sets its breakpoints and watchpoints there
  instead (D6). To measure: set a store watchpoint with `esp_cpu_set_watchpoint(0, &value, 4, ESP_CPU_WATCHPOINT_STORE)`
  and write `value`; the chip takes the debug exception and ESP-IDF's panic handler reports it, and the simulator runs
  on.
- **S3-4. Region protection, permission control, and bus errors.** The core has the region protection option
  (`core-isa.h`: XCHAL_HAVE_MIMIC_CACHEATTR): WITLB and WDTLB set an access mode for each 512 MB region, and RITLB1 and
  RDTLB1 read it back, but no access is checked against the modes. An access to an address with no memory or register
  takes InstructionFetchError (cause 2) for a fetch and LoadProhibited or StoreProhibited (28 or 29) for data, whatever
  the region's mode; ESP-IDF sets the regions it does not use to no access, for which the architecture's cause on a
  fetch is InstFetchProhibited (20) (unverified on the S3). A byte or 16-bit access to a peripheral register takes
  LoadProhibited or StoreProhibited, except in the radio's FE, FE2, NRX, and BB blocks; the manual does not say what the
  chip does (unverified). The permission control registers (SENSITIVE at 0x600C1000, Table 4.3-3's PMS registers) are
  storage, so their limits on IRAM, DRAM, the peripherals, the cache, and DMA never block an access, the PMS interrupt
  sources (84 to 93) never rise, and 20 of the registers read other values at reset than the header gives (0 for each
  EDMA_PMS register, where the header gives 0xF, for example). The World Controller (0x600D0000 to 0x600D0FFF, Table
  4.3-3) is outside the simulator's peripheral range, so every access to it takes LoadProhibited or StoreProhibited. To
  measure: call a null function pointer and print the cause in ESP-IDF's panic message; the simulator prints
  InstructionFetchError.
- **S3-5. Floating point unit.** FSR's exception flags are never set. Division and square root are modeled by the
  results of their instruction sequences (`XtensaCpu.Float.cs`): DIV0.S, SQRT0.S, NEXP01.S, ADDEXP.S, MADDN.S, and
  DIVN.S do nothing, so the registers those sequences use along the way do not hold the chip's values, while the
  quotient or root is the correctly rounded result. Whether the FPU flushes subnormal operands and results to zero is
  unverified; the simulator keeps them.
- **S3-6. Clocks.** The CPU and APB clocks follow SYSTEM_SYSCLK_CONF and SYSTEM_CPU_PER_CONF (Tables 7.2-2 and 7.2-4),
  and a sketch that selects 240, 160, 80, 40, 20, and 10 MHz (`tests/Sketches/CpuSpeeds`) counts the cycles each
  gives, as a real Feather does (`tools/measurements/cpu_speeds`). Left: a peripheral that takes another clock than APB (the crystal, or the PLL's
  160 MHz) slows with APB when the CPU leaves the PLL, except a UART or I2C controller; an APB clock that does not divide
  240 MHz (the RC oscillator's) is rounded; the system timer's 16 MHz and the RTC slow clock's 150 kHz are fixed.
  RC_SLOW_CLK is 136 kHz by default (section 7.2.3), and RTC_CNTL's choice of slow clock (the 32 kHz crystal or
  RC_FAST_CLK / 256) is not read. The timer groups' RTC calibration (TIMG_RTCCALICFG) finishes at once and reports the
  slow clock's count whatever RTC_CALI_CLK_SEL selects. SYSTEM_PERIP_CLK_EN0 and 1 read 0xFFFFFFFF at reset (the header:
  0xF9C1E06F and 0x600), and a peripheral whose clock is gated keeps running and answering.
- **S3-7. Resets, SYSTEM, and the boot mode.** Section 7.1.3's CPU reset resets only its core. Here a software CPU reset
  (RTC_CNTL_SW_PROCPU_RST) and the CPU reset stage of a timer group watchdog or of the RTC watchdog reset both cores and
  every peripheral and run the ROM again, as a core reset does, whatever RTC_CNTL_WDT_PROCPU_RESET_EN and
  APPCPU_RESET_EN say; RTC_CNTL_SW_APPCPU_RST does nothing. The stall that ESP-IDF's `esp_cpu_stall` writes
  (RTC_CNTL_OPTIONS0's SW_STALL_APPCPU_C0 and PROCPU_C0 with RTC_CNTL_SW_CPU_STALL's C1 fields, `cpu_utility_ll.h`) is
  not modeled, so the other core runs on through a panic or a restart; only SYSTEM_CORE_1_CONTROL_0's RUNSTALL stalls
  core 1. SYSTEM_PERIP_RST_EN0 and 1 act only for UHCI0 (bit 8) and USB-OTG (bit 23 of PERIP_RST_EN0); another
  peripheral held in reset keeps its registers and runs on. SYSTEM_CORE_1_CONTROL_0 reads 0 at reset where the header
  gives 0x4 (CONTROL_CORE_1_RESETING), and CPU_PERI_RST_EN, CPU_PER_CONF, MEM_PD_MASK, PERIP_RST_EN1, the BT_LPCK_DIV
  registers, RSA_PD_CTRL, EDMA_CTRL, CACHE_CONTROL, RTC_FASTMEM_CONFIG, CLOCK_GATE, and the PVT monitor registers read 0
  where the header's reset values are not. The RTC fast memory CRC (SYSTEM_RTC_FASTMEM_CONFIG and RTC_FASTMEM_CRC)
  computes nothing, and RTC_MEM_CRC_FINISH never sets. The strapping register (GPIO_STRAP) holds 0x0F, a flash boot,
  whatever BOOT (GPIO0) does at a reset, and the USB Serial/JTAG controller's RTS and DTR controls (Table 33.3-2)
  neither reset the chip nor set the download flag, so the ROM's download mode cannot be entered. To measure: with
  LEDC's clock enabled, write LEDC_LSCH0_HPOINT_REG, set and clear SYSTEM_LEDC_RST in SYSTEM_PERIP_RST_EN0, and print
  the register: 0, the header's reset value, on the chip, and the value written in the simulator.
- **S3-8. Interrupt matrix.** The sources the simulator raises are UHCI0, GPIO (16), SPI2, SPI3, LCD_CAM, I2S0, I2S1,
  the three UARTs, the SD/MMC host, MCPWM0, MCPWM1, LEDC, TWAI, USB-OTG, RTC_CORE, RMT, PCNT, I2C0, I2C1, the timer
  groups' timers and watchdogs, the system timer's three targets, the ten GDMA channel halves, RSA, AES, SHA, the four
  FROM_CPU interrupts, and USB Serial/JTAG. The other sources in ESP-IDF's `interrupts.h` never rise: the radios',
  I2C_MASTER, and SDIO's (0 to 13), UHCI1 (15), GPIO_NMI and the second GPIO pair (17 to 19), SPI1 (20), EFUSE (36),
  SPI2_DMA and SPI3_DMA (44 and 45), WDT (47), TIMER1 and TIMER2 (48 and 49), CACHE_IA (56), SPI_MEM_REJECT_CACHE and
  the cache preload and sync sources (60 to 64), APB_ADC (65), ASSIST_DEBUG (83), the permission and cache access
  sources (84 to 95), PERI_BACKUP (97), and DMA_EXTMEM_REJECT (98). Each map register reads 6 at reset where the header
  gives 16 (both are internal CPU interrupts, so neither routes a source; the manual's registers show no value), and
  INTERRUPT_CORE0_CLOCK_GATE and CORE1's read 0 where Registers 9.89 and 9.179 give 1.
- **S3-9. Cache and MMU.** Flash and PSRAM reads through the MMU go straight to the memory arrays, and the cache's state
  is never consulted: code and data in flash stay readable while the program has disabled or frozen the cache, where the
  chip rejects the access and raises CACHE_IA (which is why ESP-IDF keeps code that runs then in IRAM), and data written
  to the flash through SPI1 is visible through the MMU at once, without the invalidation the chip needs. Writes to PSRAM
  need no writeback for the same reason. EXTMEM's operations (invalidate, clean, writeback, preload, autoload, lock, and
  sync) report done at once and act on nothing; the reject registers (CORE0_DBUS_REJECT_VADDR and its three companions,
  0xFFFFFFFF at reset in the header) read 0; and the tag memories (ITAG at 0x600C6000, DTAG at 0x600C8000; `soc.h`) are
  storage. An access through an invalid MMU entry takes InstructionFetchError, LoadProhibited, or StoreProhibited; what
  the chip raises is unverified. The parts of SRAM0 and SRAM2 that section 4.3.2 lets serve as the ICache (16 or 32 KB)
  and the DCache (32 or 64 KB) stay ordinary RAM whatever EXTMEM's cache sizes, and 21 EXTMEM registers read other
  values at reset than the header gives (DCACHE_CTRL1 0, where the header gives 0x3, for example).
- **S3-10. SPI memory controllers, flash, and PSRAM.** The flash programs and erases at once, and its status register
  never shows WIP (bit 0); program and erase do not check the write-enable latch; the flash answers the JEDEC ID 0x20
  0x40 with its size on every board; and erase suspend (SPI_MEM_FLASH_SUS_CTRL) and the controllers' timing
  (SPI_MEM_CLOCK, dummy cycles, and the DDR modes) are ignored. The PSRAM answers the AP Memory quad commands and the
  octal commands ESP-IDF's octal driver sends (mode register read and write, sync read and write) with no timing (MSPI
  timing tuning passes whatever delays it tries); the octal mode registers other than MR2's density (MR0's latency and
  drive strength, MR8's burst length) are storage, and a 2 MB array keeps MR2's reset density of 8 MB, which only an
  octal driver would read. Flash encryption is not modeled (the external memory encryption block at 0x600CC000,
  `soc.h`, and SYSTEM_EXTERNAL_DEVICE_ENCRYPT_DECRYPT_CONTROL are storage): an encrypted image is read as stored. 19
  SPI0 registers read other values at reset than the header gives: CTRL, CTRL1, CTRL2, CLOCK, USER, USER1, USER2,
  MISC, CACHE_SCTRL, SRAM_CLK, and others read 0 (CTRL 0x2CA000, CLOCK 0x30103, and USER1 0x5C000007 in the header),
  TX_CRC reads 0 (0xFFFFFFFF), and RD_STATUS reads 0x200 (0). To measure: time `ESP.flashEraseSector()` on a sector no
  partition uses with `micros()`; a 4 KB sector erase takes milliseconds on serial flash (the in-package flash's
  figure is unverified), and the simulator returns in microseconds.
- **S3-11. RTC_CNTL: sleep, power, and the low-power watchdogs.** In deep sleep the internal SRAM keeps its contents
  (the README's Reset entry), where ESP-IDF's sleep modes guide has the CPUs, most of the RAM, and the digital
  peripherals powered off, so that only the RTC memories keep data. GPIO outputs keep driving through light and deep
  sleep, and pad hold (RTC_CNTL_DIG_PAD_HOLD, RTC_IO's hold bits, and each pad's sleep configuration) is not modeled.
  UART wakeup and the radios' wakeups are not modeled. The power control registers (RTC_CNTL_PWC and DIG_PWC apart from
  PD_EN and DG_WRAP_PD_EN, DIG_ISO, ANA_CONF, and the regulator), the brown-out detector (RTC_CNTL_BROWN_OUT), the super
  watchdog (section 13.3: a timeout slightly under one second; SWD_CONF and SWD_WPROTECT are storage), and the XTAL32K
  watchdog (chapter 14) are storage. The RTC watchdog ignores WDT_PAUSE_IN_SLP (set at reset) and keeps counting in
  sleep. The flash boot protection of section 13.2.2.4, which enables the RWDT and timer group 0's MWDT at a flash boot,
  is not modeled. 42 RTC_CNTL registers read other values at reset than the header gives, among them WDTCONFIG0 (0,
  where the header gives 0x13214 with WDT_FLASHBOOT_MOD_EN set), WDTCONFIG1 to 4, CLK_CONF, OPTIONS0, and SWD_WPROTECT
  (0, where the header gives 0x8F1D312A). To measure: store a value in a `__NOINIT_ATTR` variable, sleep 1 s with
  `esp_deep_sleep()`, and print the variable after the wake; the simulator prints the value stored.
- **S3-12. Timer groups and the system timer.** TIMG_Tn_USE_XTAL (bit 9 of TnCONFIG), which section 12.2.1 has select
  XTAL_CLK, is ignored: the timers always count the APB clock. The MWDT's flash boot mode is not modeled (S3-11), and
  its CPU reset stage resets the chip (S3-7). TIMG_RTCCALICFG reads RTC_CALI_RDY (bit 15) set at all times, and 0x8000
  at reset where the header gives 0x13000; RTCCALICFG2, the calibration timeout, reads 0 where the header gives
  0xFFFFFF98, and its timeout never fires. The system timer's VALUE_VALID (bit 29 of UNITn_OP) is set at all times, and
  SYSTIMER_CONF's stall enables do not stop a unit while a core is halted (D6). To measure: run an ESP-IDF `gptimer`
  with GPTIMER_CLK_SRC_XTAL at 1 MHz resolution for 1 s of `delay()` and print its count: 1,000,000 on the chip, and
  2,000,000 in the simulator, which divides the 80 MHz APB clock by the 40 the driver sets for the crystal.
- **S3-13. GPIO, IO_MUX, and RTC IO.** Of the output signals GPIO_FUNCn_OUT_SEL routes to a pin, GPIO_OUT (or the RTC IO
  output), the LEDC channels, the UARTs' TXD, and I2C0's and I2C1's SCL and SDA drive it, and U0TXD also reaches GPIO43
  through its IO MUX function 0 (U0RXD is read from GPIO44 the same way). GPIO_IN and a peripheral's input signal read
  these levels, and while something listens to the pin their edges reach it, each at its own time: the pin's interrupt,
  PCNT, the RMT receivers, and MCPWM capture (`Gpio.Edges.cs`). A UART's RXD and I2C's SDA are read when the
  peripherals' time moves (every 64 to 512 CPU cycles, 2.1 us at most), so a UART above about 1 Mbaud can miss a start bit. GPIO_OUT's own edges reach the listeners at the time of the round in which the program made them.
  SPI's, MCPWM's, the RMT's transmitters', and I2S's outputs drive their pins too, but for I2S's MCLK and PDM lines. The sigma-delta
  modulator's never change a pin's level; the board takes them from the peripheral model instead. On a Feather ESP32-S3 TFT,
  GPIO_IN read LEDC's wave on its pin and UART1's TX bits (tools/measurements/s3_pads). The pads start as that board's
  did at the start of an Arduino sketch (IO_MUX_GPIOn, `Esp32S3Peripherals.IoMuxAtStart`), and a pin with no pull, no
  driver, and no outside level reads low, as its header pins did. IO_MUX is storage apart from FUN_WPU, FUN_WPD, FUN_DRV
  (the breadboard's output resistance), and MCU_SEL on GPIO43 and 44: FUN_IE (input enable), the other pins' MCU_SEL,
  the sleep fields, and FILTER_EN do nothing. Only GPIO_PINn's interrupt enable bit 13 (ESP-IDF's GPIO_LL_INTR_ENA)
  acts; the NMI enable (bit 14) raises nothing, and GPIO_PCPU_NMI_INT and GPIO_CPUSDIO_INT read 0. GPIO_FUNCn_IN_SEL_CFG
  reads 0x3C (constant low) at reset where the header gives 0 (which the chip holds is unverified). A Feather
  ESP32-S3 TFT and a XIAO ESP32C3 counted and timed their own waves as the simulator does (tests/Sketches/SignalLoop,
  tools/measurements/signal_loop): 100 edges at 1 kHz; at 100 kHz for 100 ms 9995 by PCNT and 10004 interrupts (10000 and
  10001 in the simulator); at 1 MHz for 10 ms 9989 (9999); 80 of UART1's; and the same periods and high times by the RMT, but for
  a high time of 3 ticks of 100 ns on the Feather at 1 MHz, where the simulator and the XIAO have 2 (a quarter of the period is 2.5).
- **S3-14. UART.** The UARTs send and receive bit by bit at their baud rate, through the GPIO matrix or UART0's IO MUX
  pins, with parity, frame, and break errors from the line. A Feather ESP32-S3 TFT and the simulator gave the same
  pins, registers, and data for UART1 at 9600 and 115200 baud reading its own TX back (tools/measurements/feather_bus);
  ten bytes and a flush took 35 us longer on the board at both rates, time the program spends outside the UART. Bytes a
  board's window sends (`SendSerial`) still arrive at once. The receive and transmit FIFOs hold 128 bytes whatever
  UART_MEM_CONF's RX_SIZE and TX_SIZE (section 26.2: 1024 bytes of RAM shared by the three UARTs' FIFOs). TX_IDLE_NUM's
  gap between frames, sending a break, baud rate detection from the line (only a host's bytes count), hardware and
  software flow control, RS485, IrDA, AT command detection, the receive filter (RX_FILT), and wakeup from light sleep
  are not modeled. 23 registers read other values at reset than the header gives: CLKDIV, CONF0, CONF1, CLK_CONF,
  MEM_CONF, ID, DATE, and 11 others read 0 (CLKDIV 0x2B6, CONF0 0x1000001C, and CLK_CONF 0x03701000 in the header), and
  LOWPULSE, HIGHPULSE, POSPULSE, and NEGPULSE read 0 where the header gives 0xFFF.
- **S3-15. USB Serial/JTAG.** The start-of-frame interrupt (SOF_INT) rises every 1/4000 s of CPU time, where a
  full-speed USB host sends one start of frame each 1 ms frame (the manual gives no period), and
  USB_SERIAL_JTAG_FRAM_NUM (Register 33.12) reads 0. A packet the program flushes reaches the host at once, as if a
  terminal always read it, so the IN endpoint is always free and section 33.4.2's buffer that a host never empties does
  not arise. The JTAG endpoints and the JTAG command processor (sections 33.3.4 to 33.3.8) are not modeled (a debugger
  uses the GDB server), nor are the RTS and DTR controls (S3-7). INT_RAW reads 0 at reset where the header gives 0x8
  (SERIAL_IN_EMPTY), CONF0 0 where it gives 0x4200 (USB_PAD_ENABLE and DP_PULLUP), and IN_EP0_ST to IN_EP3_ST, JFIFO_ST,
  MEM_CONF, and DATE 0 where the header's values are not. To measure: print FRAM_NUM twice, 100 ms apart, on the USB
  Serial/JTAG console; the index advances by 100 with 1 ms frames, and the simulator's stays 0.
- **S3-16. SPI2 and SPI3.** A transaction ends as soon as USR is set (or its DMA data arrives): TRANS_DONE rises with no
  bus time, whatever SPI_CLOCK's divider and the data length. The pins are neither driven nor read: the data reaches a
  device only through the board's SPI bus (`ISpiDevice`), and the CS setup, hold, and idle times are not modeled. The
  model reads none of the dual, quad, and octal data mode bits or the segmented transfer configuration
  (SPI_DMA_SEG_TRANS_EN), and a slave works only in full duplex. CTRL, CLOCK, USER, USER1, USER2, MISC, DMA_CONF, and
  SLAVE read 0 at reset where the header's values are not (CLOCK 0x80003043, for example), and DATE reads 0x21010100
  (0x02101190). To measure: time `SPI.transferBytes()` of 1,000 bytes at 1 MHz with `micros()`; the bus needs 8 ms, and
  the simulator takes only the CPU's time.
- **S3-17. I2C, I2S, TWAI, LCD_CAM, and the SD/MMC host.** SPI2 and SPI3 take their time and put single-line
  transfers on their pins; a dual or quad phase takes its time and is not on the pins, a slave exchanges whole transactions
  with no lines, and segmented transfers, CLKCNT_H's duty cycle, and the chip selects' delays (CS_HOLD_DELAY) are not modeled.
  The ESP32-C6's SPI2 still completes at once. I2C0 and I2C1 work only as masters: slave mode, 10-bit
  addressing, a device stretching SCL (it is not read back), arbitration, the bus clear, the SCL and SDA filters
  (FILTER_CFG), and the SCL timeouts (TO, SCL_ST_TIME_OUT, and SCL_MAIN_ST_TIME_OUT) are not modeled. SCL and SDA are
  driven and SDA read bit by bit through the GPIO matrix, but a device the board model attaches (`AddI2cDevice`: the
  fuel gauge and the window's sensors) sees every transaction whatever pins the program routes. Reads of the fuel gauge
  at 100 and 400 kHz had the same timing registers and data on a Feather ESP32-S3 TFT, and took 12 to 24 us longer there
  (tools/measurements/feather_bus), time the program spends outside the controller; 14 I2C registers read other values
  at reset than the header gives (CTR 0, where the header gives 0x20B, and FIFO_CONF 0, where it gives 0x408B, for
  example). The I2S controllers' bit clock, word select, and data are on the pins
  in the standard and TDM modes, as a Feather's were (tools/measurements/motor_and_sound), but MCLK and the PDM modes' lines are
  not, and a slave moves no frames unless it shares its own transmitter's clocks (SIG_LOOPBACK); 15 of
  their registers read other values at reset than the header gives (RX_CONF and TX_CONF 0, where the header gives 0x9600
  and 0xB200, for example). TWAI never loses arbitration and does not count stuff bits. LCD_CAM's YUV and RGB
  converters, delay modes, and line interrupt are not modeled, and LCD_MISC reads 0 where the header gives 0x22. The
  SD/MMC host transfers at once, and its clock dividers, bus width, and FIFO mode are not modeled; STATUS, CDETECT,
  VERID, and HCON read the model's values where the header gives 0 (which the chip reads is unverified).
- **S3-18. LEDC, RMT, MCPWM, PCNT, and the sigma-delta modulator.** The sigma-delta modulator's outputs are not pin levels
  (S3-13): it and LEDC report a frequency and a duty cycle. The RMT's transmitters drive their pins with their
  symbols and the carrier (CARRIER_EFF_EN, which leaves the carrier on between frames, is not read), and report a finished
  frame as WS2812 bits to a board's own NeoPixel. The RMT's transmit channels count the APB clock over their
  DIV_CNT and ignore RMT_SYS_CONF's group clock (SCLK_SEL and SCLK_DIV_NUM), which the receive channels read; a DIV_CNT
  of 0 divides by 1 for transmit and by 256 for receive (the chip's meaning of 0 is unverified). The RMT's DMA
  connection (`soc_caps.h`: SOC_RMT_SUPPORT_DMA) and its receive filter are not modeled, and 33 RMT registers read other
  values at reset than the header gives (CH0CONF0 to CH3CONF0 0, where the header gives 0x710200, and SYS_CONF 0, where
  it gives 0x05000010, for example). MCPWM drives its pins
  edge by edge, with its shadow registers, dead time, synchronization, and software forces, as a Feather's did
  (tools/measurements/motor_and_sound); the order of events at one count and the dead time's output swaps (S6 and S7) come from
  the header's descriptions alone. Its carrier and fault handling are not modeled. PCNT's glitch filter
  is not modeled, and UNITn_CONF0 reads 0 where the header gives 0x3C10 (a filter threshold of 16). LEDC's CHn_CONF1 and
  TIMERn_CONF read 0 where the header gives 0x40000000 and 0x800000, and the sigma-delta registers 0 where it gives
  0xFF00.
- **S3-19. ADC, touch sensor, and temperature sensor.** Conversions take no time and are exact, as the README says. The
  digital controller's filters and threshold monitors are not modeled, and its interrupt (APB_ADC) never rises (S3-8);
  10 APB_SARADC registers read other values at reset than the header gives (CTRL 0, where the header gives 0x407F8240,
  for example). SENS_SAR_ATTEN1 and ATTEN2 read 0 (0 dB on every channel) where the header gives 0xFFFFFFFF, and
  SENS_SAR_READER1_CTRL, READER2_CTRL, the amplifier controls, and TSENS_CTRL2 read 0 where the header's values are not.
  The touch sensor's benchmark is the untouched reading, 20,000; its filter (RTC_CNTL_TOUCH_FILTER_CTRL), the approach
  and waterproof modes, the timeout, and the measurement time are not modeled, and the pads' readings are 20,000 at
  reset where the header's status registers read 0. The temperature sensor reads the set temperature at once.
- **S3-20. GDMA and the cryptographic accelerators.** Transfers take no time, and channels never wait for each other or
  for the cores: the priorities, the weights (IN_WEIGHT and OUT_WEIGHT read 0 where the header gives 0xF00), the
  external memory block size, and the FIFO status are not modeled (INFIFO_STATUS and OUTFIFO_STATUS read 0x1F, where the
  header gives 0x0F00003A and 0x0780002A). PERI_SEL reads 0 (SPI2) at reset where the header gives 0x3F (no peripheral),
  and IN_CONF1, OUT_CONF0, IN_POP, IN_LINK, OUT_LINK, PD_CONF, and the SRAM_SIZE registers read 0 where the header's
  values are not. AES, SHA, RSA, HMAC, and the digital signature finish at once.
- **S3-21. Random number generator.** RNG_DATA_REG (0x6003507C) returns a xorshift sequence that starts from the same
  state at every reset, so `esp_random()` returns the same numbers after each one. Sections 25.3 and 25.4 give true
  random numbers from thermal noise and clock mismatch while the SAR ADC, the high-speed ADC, or RC_FAST_CLK runs, and
  pseudo-random numbers otherwise. The read rates that section 25.3 recommends (500 kHz with the SAR ADC, 5 MHz with the
  high-speed ADC) do not apply. To measure: print the first three `esp_random()` values in `setup()` after two presses
  of RESET; the simulator prints the same three both times.
- **S3-22. eFuse.** The write-disable and read-disable bits and the Reed-Solomon check values are not enforced, a
  program command burns at once, and the timing registers are not read. The factory values are the model's, not a
  module's: the MAC address 7C:DF:A1:00:00:01 unless the board gives one, and fixed chip revision, block revision, and
  calibration fields. EFUSE_CLK, DAC_CONF, RD_TIM_CONF, WR_TIM_CONF1, WR_TIM_CONF2, and DATE read 0 at reset where the
  header's values are not, CONF reads 0x8C and STATUS 1 where the header gives 0, and the EFUSE interrupt source never
  rises (S3-8).
- **S3-23. ULP coprocessors and the RTC I2C controller.** The ULP-FSM's instruction times follow ESP-IDF's guide, its
  ADC, temperature sensor, and I2C instructions take fixed times, and the ULP-RISC-V's times are fitted to two
  measurements (the README). The RTC fast clock is a fixed 17.5 MHz, whatever RTC_CNTL's RC_FAST_CLK tuning.
  RTC_CNTL_ULP_CP_CTRL, COCPU_CTRL, and ULP_CP_TIMER_1 read 0 at reset where the header gives 0x100200, 0x8A0810, and
  0xC800. The RTC I2C controller's SCL timing registers and its command registers CMD0 to CMD13 read 0 at reset where
  the header's values are not (CMD0 0x903, for example); 21 of its registers in all.
- **S3-24. Blocks with no model.** The Wi-Fi radio answers only what ESP-IDF's driver waits for at start-up (the
  README's Wi-Fi entry), and Bluetooth is modeled at the controller's functions (S3-26), not its radio. These blocks are register memory: the SDIO slave (HINF at 0x6000B000,
  SLC at 0x60018000, and SLCHOST at 0x60015000), APB_CTRL (SYSCON, 0x60026000: the flash and SRAM access attributes,
  CLK_OUT_EN, SPI_MEM_ECC_CTRL, and the retention controls; 31 registers read 0 at reset where the header's values are
  not), PERI_BACKUP (0x6002A000, which saves peripheral registers in light sleep), and Assist Debug (0x600CE000: the
  stack pointer and memory region monitors and PC logging). USB_WRAP (0x60039000) acts only through OTG_CONF's PHY_SEL,
  and OTG_CONF reads 0 at reset where the header gives 0x1C0000. The USB-OTG controller has no host mode. Table 4.3-3 lists the RTC slow memory at 0x60021000 to
  0x60022FFF as well as at 0x50000000; here 0x60021000 to 0x60022FFF is register memory, separate from the memory at
  0x50000000, that takes only 32-bit accesses.
- **S3-25. Arduino Nano ESP32.** `ArduinoNanoEsp32` takes its pin map from the arduino-esp32 core's variant (3.3.12:
  pins_arduino.h and io_pin_remap.cpp), its headers from Arduino's ABX00083 datasheet (JP1 and JP2) and full pinout (B0
  on GPIO46, B1 on GPIO0), its memory from the datasheet and u-blox's NORA-W10 data sheet (16 MB of quad SPI flash; the
  NORA-W106-10B's ESP32-S3R8 with 8 MB of octal PSRAM), and its RGB LED's polarity from variant.cpp (which turns the
  colors off by driving the pins high) and Arduino's support article on boards with swapped green and blue pins (LOW
  turns a color on). Not checked or not modeled:
  - Not run: an Arduino IDE build for the board (esp32:esp32:nano_nora: USB-OTG with TinyUSB, CDC on boot, QIO
    bootloader with OPI PSRAM). ESP-IDF's hello_world and esp32sim's pocket-tank (built for another ESP32-S3R8 board)
    ran on it instead. Untried with such a build: the TinyUSB composite device (CDC-ACM with the core's DFU runtime
    interface, dfu_callbacks.cpp) enumerating on `UsbComputer`, and the sketch's Serial on it; variant.cpp's start-up,
    which before setup() reads the running partition, checks the double-tap marker (double_tap.c, not among the variant
    files read), and fades the RGB LED by analogWrite for about 0.9 s.
  - DFU and the double tap: nothing on the computer's side speaks DFU, so a DFU upload (the IDE's default for the board)
    has no counterpart; a program is loaded from its files. If two presses of Reset within the start-up fade are
    detected, the sketch switches to the factory (recovery) partition, which Arduino ships on the board but a sketch
    build does not contain, so the bootloader would find no program there; whether the marker survives Reset here is
    untried.
  - B1 grounded at reset does not select the download boot mode (the strapping register keeps the SPI boot value, as
    S3-7 says), and the strapping roles of GPIO0, GPIO45, and GPIO46, which the RGB LED's cathodes share, are not
    modeled.
  - The header's orientation: the datasheet lists JP1 and JP2 without saying which end pin 1 is at; the board view puts
    D13 and D12 (pin 1) at the USB connector's end, as the order of the full pinout's labels suggests, and JP1 on the
    left; neither is checked against the board.
  - LED_BUILTIN lighting while GPIO48 drives high is Arduino's convention (Blink), not checked against the schematic;
    the boards Arduino's support article describes, whose RGB LED has green and blue swapped, are not modeled.
- **S3-26. Bluetooth LE.** `BleController` stands in for Espressif's controller. Phones reach a board through the
  computer's own Bluetooth (`BluetoothGateway`), which on Windows has not been run. What it asks of Windows has
  (`tools/windows_bluetooth_check`, on a Windows 11 PC): every service tried was allowed but Generic Access, Generic Attribute, and
  Device Information; a phone read, wrote, and was notified; it saw the computer's name; and advertising was reported Aborted
  without an error before it started. Left there: one board at a time; the
  computer's limits on names, advertising data, and services (README); pairing with a passkey or a bond, and what needs
  encryption reaching a phone that has not paired; a phone's own connection parameters and MTU; and a board with a random address
  that changes when it starts again. An ESP32 board on
  USB can be the first board's radio (`RadioBoard`), without those limits; the other boards do not hear that one, the radio's
  program has to be loaded with the Arduino IDE, and it was not tried on Windows. From the app's window, a simulated Feather and a
  simulated XIAO were tried with a real XIAO ESP32C3 as the radio, and the Feather with a Mac's Bluetooth, an ESP32-C6 taking the
  phone's place: connecting, notifications, writes, long reads, pairing, and coming back with the bond in the next run. Left in the controller: the windows for one board (Feather, Nano ESP32, XIAO) have no Bluetooth; the resolving list is kept but
  private addresses are not resolved, so a bonded peer that changes its address is not recognized; periodic advertising, the
  coded PHY's range, the test commands, LE Read Channel Map's real map, and Espressif's vendor commands are refused or fixed;
  the memory and time that `esp_bt_controller_init` and `_enable` take are not (a program sees more free heap than on the
  board); every board hears every other at -50 dBm and no packet is lost; and Bluetooth and Wi-Fi do not share the
  radio's time. The packets of
  one connection event reach a program together, once a system tick at most; a real controller hands over each as it comes, about 0.5 ms
  apart.
  Unmeasured: the clock accuracy a peripheral is told, and when a peripheral's own data goes in the first event.
- **S3-29. What boards keep between runs.** The boards of a design keep their EEPROM or flash from one run to the next
  (`CircuitSimulation.Memories`), but not once the design or the app is closed. Left: files a CircuitPython program writes to its
  drive, which starts each run as the program's folder has it; a microSD card's; and a phone that remembers a board whose memory was
  erased must forget it first, as with a real board (an ESP32-C6 waits 30 s and gives up, with a real XIAO as with a simulated one).
- **S3-27. Instruction and cache times.** The cores follow a Feather ESP32-S3 TFT's cycles (`tools/measurements/s3_cycles`).
  Approximate: which line a full cache set gives up (the oldest here); a miss's time, which is that of a flash and a PSRAM
  with four data lines at 80 MHz whatever the program sets, and has no wait for the other core's miss; loads of data through
  the instruction bus; division between the quotient sizes measured. Not modeled: the wait when both cores use one bank of
  the SRAM or DMA does, the vector instructions' waits (1 cycle each), and the caches' preload and lock. The ESP32's and
  ESP32-S2's cores run an instruction a cycle; they were not measured.
- **S3-28. Floating pins.** A pin that nothing drives any more reads high for 45 ms if it was high, then low. On a real
  Feather six pins held 7 to 114 ms (`tools/measurements/floating_pins`), by the pin and what is wired to it.

## ESP32

The ESP32 entries were found as the ESP32-S3's were, with ESP-IDF's ESP32 register headers
(`components/soc/esp32/register/soc`, the `*_reg.h` files, and `include/soc`) as the register map: each register's
address and reset value against what a new `Esp32Peripherals` reads at reset, and each block's hooks in `Esp32Bus`,
`Esp32Peripherals`, and `UBoardSim.Esp32.Classic`; then each modeled block's behavior against the ESP32 Technical
Reference Manual (version 5.9; sections and tables below are its) and the headers' field descriptions, and the drivers
of ESP-IDF 6.0 where an entry says what a program does. The cores were checked against ESP-IDF's configuration of them
(`components/xtensa/esp32`, `core-isa.h` and `tie.h`, LX6.0.3): the windowed registers, zero-overhead loops, MAC16, the
32-bit multiply and divide, booleans, the single precision FPU, S32C1I, exception architecture 2, the region protection
option, and the 32 interrupts' levels and types are those of the ESP32-S3's configuration, which `XtensaCpu` follows,
and the double precision accelerator's three user registers (F64R_LO, F64R_HI, and F64S, 234 to 236 in `tie.h`) are
reached with `XtensaCpu.Lx6`. A hardware fact that neither the manual nor the headers state is marked unverified.
Version registers (DATE) that read another value than the header's are not listed one by one; APB_CTRL_DATE's bit 31,
which ESP-IDF reads as part of the chip revision, is set as on a revision 3 chip. The header gives no reset value for
the GPIO matrix's FUNCn_OUT_SEL fields, and the simulator's 0x100 (the GPIO output register) is no entry. The ESP32
Series SoC Errata were not checked against the models.

The board at hand, an ESP32 DevKit-style board (an ESP32-WROOM module with a CH340 or CP2102 USB serial bridge on
UART0), runs Arduino sketches that print to UART0, and no measurement below needs wiring. The simulator has no board
of this kind (ESP32-20), so a sketch built for it runs on the `Esp32` chip alone. Every entry changes what some
program can see. ESP32-15 makes PCNT, MCPWM, TWAI, and the other peripherals without a model fail, ESP32-1's touch
sensor never finishes a measurement, ESP32-2's GPIO, touch, ULP, and UART wakeups never wake a sleeping chip, and
ESP32-4, ESP32-6, ESP32-10, and ESP32-14 let a program run in the simulator that fails or behaves differently on the
chip. Measurable on the DevKit: ESP32-1, ESP32-2, ESP32-3, ESP32-4, ESP32-7, ESP32-10, ESP32-11, ESP32-12, ESP32-14,
ESP32-16, and ESP32-17, each with a proposed measurement; the others follow from the manual and the headers.

- **ESP32-1. Touch sensor, DACs, Hall sensor, and the ADC's timing.** The RTC controller's one-shot ADC conversion is
  modeled (`ClassicAdc`): the code for a pin's voltage is the one ESP-IDF's line-fitting calibration, with this chip's
  eFuse Vref of 1100 mV and its 12 dB lookup table, turns back into the nearest voltage, so `analogRead()` and
  `analogReadMilliVolts()` return. The conversion finishes at once, where the chip takes some microseconds; noise and
  chip-to-chip spread are not modeled. The touch sensor (`ClassicRtc`) measures the enabled pads together for
  SENS_SAR_TOUCH_CTRL1's XPD_WAIT and TOUCH_MEAS_DELAY cycles of an 8 MHz clock, started by software or by the timer
  every TOUCH_SLEEP_CYCLES, counting each pad's charge and discharge cycles at a rate the board gives: 140 kHz untouched
  and 20 kHz touched, which give 71 and 10 in Arduino's default window of 0x1000 cycles, where boards are reported to
  read about 60 to 80 and 5 to 15. The rate does not depend on the slope, DREFH, DREFL, DRANGE, or tie settings, nor
  does it vary from pad to pad or with noise; the pads below (or above) their thresholds become active and raise the
  touch interrupt by TOUCH_OUT_1EN's group rule. Whether the chip measures the pads together or in turn is unverified.
  The DACs drive no pin, the Hall sensor reads nothing, and the digital controller (APB_CTRL's SARADC registers and
  I2S0's ADC and DAC mode, section 22.5.3) is storage. To measure: print `micros()` before and after `analogRead(36)`
  with nothing on the pin, where the simulator prints the same value twice; and print `touchRead(T0)` with and without a
  finger, and the `micros()` it takes, on the DevKit.
- **ESP32-2. Sleep.** Light and deep sleep with the timer, EXT0, and EXT1 wakeups are modeled (`ClassicRtc`): the CPUs
  and the APB clock stop, the chip wakes after TIMER1's XTL_BUF_WAIT and CK8M_WAIT and 7 more slow clock cycles (as
  ESP-IDF's `esp_light_sleep_start` accounts for the hardware), and a deep sleep restarts the chip with reset cause 5
  (DEEPSLEEP_RESET) and the RTC domain kept. A GPIO at the level of its level interrupt with PIN_WAKEUP_ENABLE wakes a
  light sleep (not a deep sleep, as ESP-IDF's RTC_GPIO_TRIG_EN notes), and a touch measurement that raises the touch
  interrupt during a sleep wakes either, the wake delay counting from the measurement's end. The ULP and UART wakeups
  (section 9.3.10) and sleep rejection (9.3.11) are not modeled, so a program that sleeps on one of them sleeps on. In
  deep sleep the internal SRAM keeps its contents, where the chip powers it down (section 9.3.9), and pad hold (6.7) is
  not modeled. RTC_MEM_CONF's CRC of the RTC fast memory, which ESP-IDF's deep sleep entry and the ROM's wake stub check
  both read, is a CRC-32 here; the chip's algorithm is unverified. ESP-IDF's classic_peripherals program measures
  199,629 us of esp_timer time across a 200,000 us light sleep here. To measure: the same program on the DevKit, which
  prints that time and the ROM's `rst:0x5 (DEEPSLEEP_RESET)` after its deep sleep.
- **ESP32-3. Clocks.** The CPU clock follows RTC_CNTL_CLK_CONF's SOC_CLK_SEL and DPORT_CPU_PER_CONF's CPUPERIOD_SEL, but
  SOC_CLK_SEL 2 (RC_FAST_CLK) and 3 (the audio PLL) are taken as the crystal (Table 7.2-1 lists the four sources), and
  the crystal is 40 MHz whatever the module (a 26 MHz crystal is not modeled). The RTC slow clock is a fixed 150 kHz
  whatever RTC_CNTL_ANA_CLK_RTC_SEL selects (section 9.3.7: RC_SLOW_CLK, XTL32K_CLK, or RC_FAST_DIV_CLK), while the
  timer groups' calibration (TIMG_RTCCALICFG) reports the frequency of the clock its RTC_CALI_CLK_SEL names, so with the
  32 kHz crystal selected the calibration and the RTC timer disagree. REF_TICK (section 7.2.4.2; APB_CTRL's
  XTAL_TICK_CONF, PLL_TICK_CONF, and CK8M_TICK_CONF) is not modeled: the peripherals that can count it (the UARTs,
  ESP32-11; the LACT timer, ESP32-9; the RMT) count the APB clock, except LEDC, which takes a fixed 1 MHz. The audio PLL
  (7.2.7) is not modeled, and DPORT_PERIP_CLK_EN gates nothing. SYSCON (0x3FF66000) is storage, and 16 of its registers
  read 0 where the header's reset values are not (SYSCLK_CONF 0x2000, XTAL_TICK_CONF 0x27, and PLL_TICK_CONF 0x4F, for
  example). To measure: print `esp_clk_slowclk_cal_get()`, the slow clock period ESP-IDF measured at boot in
  microseconds times 2^19 (`esp_private/esp_clk.h`); the simulator prints about 3495250 (150 kHz, less the truncation of
  the calibration count), and the chip's RC oscillator gives another value (its spread is unverified).
- **ESP32-4. Resets, DPORT, and the boot mode.** Section 7.1.1's CPU reset resets only the registers of one or both
  cores. Here a software CPU reset (RTC_CNTL_SW_PROCPU_RST, cause 12) and the CPU reset stages of a timer group watchdog
  (11 and 17) and of the RTC watchdog (13) reset both cores and every peripheral and run the ROM again, as a core reset
  does; RTC_CNTL_SW_APPCPU_RST does nothing. ESP-IDF's `esp_cpu_stall` (RTC_CNTL_OPTIONS0's SW_STALL_APPCPU_C0 and
  SW_STALL_PROCPU_C0 with RTC_CNTL_SW_CPU_STALL's C1 fields) is not modeled, so the other core runs on through a panic;
  only DPORT_APPCPU_CTRL_C stalls the APP CPU. DPORT_PERIP_RST_EN does nothing (`Dport`'s PeripheralReset has no
  handler), so a peripheral held in reset keeps its registers and runs on. The flash boot protection of section 11.3.4,
  which enables timer group 0's watchdog and the RTC watchdog at a flash boot, is not modeled (RTC_CNTL_WDTCONFIG0's
  WDT_FLASHBOOT_MOD_EN is set at reset and selects nothing). RTC_CNTL_RESET_STATE holds the reset cause in both CPUs'
  fields, and its PROCPU_STAT_VECTOR_SEL and APPCPU_STAT_VECTOR_SEL (bits 12 and 13, set at reset in the header) read 0.
  GPIO_STRAP holds 0x13, a flash boot, whatever GPIO0 does at a reset, and nothing drives EN or GPIO0 from a USB
  bridge's DTR and RTS, so the ROM's download mode cannot be entered. To measure: with LEDC's clock enabled
  (DPORT_PERIP_CLK_EN bit 11), write LEDC_HSCH0_HPOINT (0x3FF59004), set and clear DPORT_LEDC_RST (bit 11 of
  DPORT_PERIP_RST_EN, 0x3FF000C4), and print the register: 0 on the chip, and the value written in the simulator.
- **ESP32-5. Interrupt matrix.** The sources the simulator raises are WIFI_MAC (0), the timer groups' level sources (14
  to 21), GPIO and GPIO_NMI (22 and 23), FROM_CPU 0 to 3 (24 to 27), SPI2 and SPI3 (30 and 31), I2S0 (32), UART0 to
  UART2 (34 to 36), RTC_CORE (46), RMT (47), I2C_EXT0 and I2C_EXT1 (49 and 50), and the timers' and LACT timers' edge
  sources (58, 59, 61, 62, 63, and 65). The other sources in ESP-IDF's `interrupts.h` never rise: 1 to 13 (the radios,
  SLC, and UHCI), SPI0 and SPI1 (28 and 29), I2S1 (33), SDIO_HOST (37), ETH_MAC (38), PWM0 to PWM3 (39 to 42), LEDC (43:
  `Esp32Peripherals` names the source but routes nothing to it), EFUSE (44), TWAI (45), PCNT (48), RSA (51), the SPI DMA
  sources (52 to 54), WDT, TIMER1, and TIMER2 (55 to 57), the watchdogs' edge sources (60 and 64), and MMU_IA, MPU_IA,
  and CACHE_IA (66 to 68). Section 8.3.4's NMI mask, which the PID controller asserts, is not modeled. A timer's
  interrupt follows its raw status and its CONFIG's LEVEL_INT_EN and EDGE_INT_EN whatever INT_ENA_TIMERS says, and the
  watchdog's follows INT_ENA whatever WDTCONFIG0's WDT_LEVEL_INT_EN says; which bits gate them on the chip is unverified
  (ESP-IDF's `timer_ll.h` and `mwdt_ll.h` set both). DPORT_PRO_DCACHE_DBUG0 and APP_DCACHE_DBUG0 read 0x80, where the
  header gives 0.
- **ESP32-6. Cache, MMU, and the memory map.** As S3-9: flash reads through the MMU go straight to the flash, so code
  and data in flash stay readable while DPORT_PRO_CACHE_CTRL's CACHE_ENABLE is clear, data written through SPI1 is
  visible at once, and the cache controls' flushes finish at once. Both CPUs read flash through the PRO CPU's MMU table;
  the APP CPU's (0x3FF12000) is storage. ESP-IDF's `soc.h` makes SRAM1's instruction-bus window (0x400A0000 to
  0x400BFFFF) the data bus's 0x3FFE0000 to 0x3FFFFFFF in inverted word order (SOC_DIRAM_INVERTED;
  `esp_ptr_diram_dram_to_iram`); here the two windows are separate memories, so code written through the data bus and
  run through the instruction bus (memory from `heap_caps_malloc` with MALLOC_CAP_EXEC, for example) runs whatever the
  instruction window held. External RAM (0x3F800000 to 0x3FBFFFFF, SOC_EXTRAM_DATA_LOW to HIGH) is not mapped, so a
  program built for a WROVER module with PSRAM finds none and an access there takes LoadProhibited or StoreProhibited.
  SRAM0's cache region (0x40070000 to 0x4007FFFF) is RAM whatever the cache uses, and the 0x504 bytes below SRAM2 (from
  0x3FFADAFC), which the rev 3 ROM's ELF file fills, are memory here (unverified on the chip). An access through an
  invalid MMU entry takes InstructionFetchError, LoadProhibited, or StoreProhibited; what the chip raises is unverified.
- **ESP32-7. SPI0, SPI1, and the flash.** As S3-10: SPI0 and SPI1 are the ESP32-S3's SPI memory engine with the classic
  offsets translated, so the flash programs and erases at once with WIP never set, does not check the write enable
  latch, and answers the JEDEC ID the engine gives for its size; the controllers' clock, dummy cycles, and dual and quad
  modes are ignored. Flash encryption (SPI_ENCRYPT at 0x3FF5B000, chapter 17) is storage, so an encrypted image is read
  as stored. 31 SPI0 and SPI1 registers read other values at reset than the header gives (CTRL 0, where the header gives
  0x20A400; CLOCK 0, where it gives 0x80003043; RD_STATUS 0x200, where it gives 0). To measure: as S3-10, time
  `ESP.flashEraseSector()` on a sector no partition uses with `micros()`.
- **ESP32-8. RTC_CNTL and the RTC watchdog.** The RTC watchdog's stages, actions, and write protection are modeled,
  and WDT_PAUSE_IN_SLP stops it while the chip sleeps. The RTC_CORE interrupt rises only for the watchdog's interrupt
  stage and the sleep wakeup: the brown-out detector (section 9.3.5; RTC_CNTL_BROWN_OUT is storage) and the touch, SAR,
  and ULP interrupts never set. The regulators (9.3.2 to 9.3.4), the power gating (9.3.8) apart from DG_WRAP_PD_EN's
  choice of deep sleep, and the RTC_CNTL_STORE registers are storage (the store registers keep their values across
  resets other than power-on, as the RTC domain does). TIME_UPDATE reads TIME_VALID (bit 30) set at all times.
- **ESP32-9. Timer groups.** The two timers, the LACT timer, the watchdog, and the slow clock calibration are modeled;
  the prescaler takes 0 as 65536 and 1 as 2 (section 10.2.1). The LACT timer counts the APB clock whatever
  LACT_USE_REFTICK (bit 9 of LACTCONFIG, set at reset) and LACT_RTC_ONLY say. RTCCALICFG reads RTC_CALI_RDY (bit 15) set
  at all times, and 0x8000 at reset where the header gives 0x13000; the calibration finishes at once. The watchdog's
  flash boot mode and CPU reset stage are ESP32-4's, and its interrupt gating ESP32-5's.
- **ESP32-10. GPIO, IO_MUX, and RTC IO.** A pad routed through GPIO_FUNCn_OUT_SEL_CFG carries the levels
  `Esp32Peripherals` connects to the output signals: the UARTs' TXD idle high, since a byte leaves at once (ESP32-11);
  I2C's SCL and SDA released, since a transaction's bits are not drawn; an RMT channel's symbol levels while it sends
  and its idle level otherwise; and a LEDC channel's PWM wave, with each period starting at a whole multiple of the
  period from the peripherals' start rather than at the timer's start, and without HPOINT. The other output signals
  (SPI2's and SPI3's clocks and data, I2S0, the PWM and pulse counter blocks) are driven low, and GPIO_IN reads them
  low; `MksDlc32` takes I2S0's frames and LEDC's frequency and duty from the models. `ClassicGpio.PadChanged` reports a
  level that changes at a register write, not the RMT's or LEDC's waves as they run. No peripheral reads its input
  signal through GPIO_FUNCn_IN_SEL_CFG either: the UARTs receive what the board sends them. An edge interrupt is latched
  only when a part outside the chip changes a pad; a level the chip drives itself, through GPIO_OUT or a peripheral,
  never sets GPIO_STATUS (level interrupts follow it). GPIO_PINn's PAD_DRIVER (bit 2) makes a pad open drain, released
  instead of driven high. IO_MUX is storage apart from each pad's MCU_SEL, FUN_IE, FUN_WPU, and FUN_WPD: the drive
  strength, the sleep fields, and MCU_OE do nothing, and every IO_MUX register reads 0 at reset, where the manual's
  IO_MUX Pin List (section 6.10) gives each pad a reset configuration (not compared pad by pad). RTC IO (section 6.5)
  and the sigma-delta modulator (GPIO_SD at 0x3FF44F00) are storage. Input-only pads (34 to 39) and other pads with no
  driver and no pull read high. To measure: `pinMode(4, INPUT_OUTPUT)`, `attachInterrupt(4, isr, CHANGE)` with an ISR
  that counts, toggle the pin 1,000 times with `digitalWrite`, and print the count; the chip counts the edges, and the
  simulator 0.
- **ESP32-11. UART.** As S3-14 for the transmitter (a byte leaves at once, TXFIFO_EMPTY and TX_DONE stay raised, and
  INT_RAW reads 0x4002 at reset where the header gives 0), RXFIFO_TOUT (raised as soon as the receive FIFO holds a
  byte), the 128-byte receive FIFO whatever MEM_CONF (section 19.2: a 1024 x 8-bit RAM shared by the three UARTs), and
  the errors, flow control, RS485, IrDA, AT command detection, and baud rate detection that are not modeled. Received
  bytes arrive one character time apart, ten bit times of CLKDIV APB clock cycles each, whatever UART_TICK_REF_ALWAYS_ON
  says: section 19.3.2 lets a UART count REF_TICK instead, and a UART so set (ESP-IDF's UART_SCLK_REF_TICK) receives 80
  times faster here than its programmed rate. STATUS reports only RXFIFO_CNT. To measure: as S3-14, time
  `Serial.write()` of 64 bytes and `Serial.flush()` at 9600 baud with `micros()`; the line needs about 67 ms, and the
  simulator returns at once.
- **ESP32-12. SPI2 and SPI3.** As S3-16: a transaction ends as soon as SPI_CMD's USR is set, the pins are neither driven
  nor read (each controller reaches one device, `ClassicSpi.Device`), and the CS setup, hold, and idle times are not
  modeled. Phases must be whole bytes, and data goes most significant bit first whatever SPI_CTRL's WR_BIT_ORDER and
  RD_BIT_ORDER say; the dual and quad modes, the clock polarity and phase (section 20.4.1), slave mode, and
  DPORT_SPI_DMA_CHAN_SEL (each controller has its own DMA engine here) are not modeled, and the SPI DMA interrupt
  sources never rise (ESP32-5). 15 registers of each controller (DATE included) read 0 at reset where the header's
  values are not, among them CTRL (0x20A400), CLOCK (0x80003043), USER (0x80000040), USER1 (0x5C000007), PIN (0x6),
  SLAVE (0x200, TRANS_INTEN), and DMA_CONF (0x200). To measure: as S3-16, time `SPI.transferBytes()` of 1,000 bytes at 1
  MHz with `micros()`; the bus needs 8 ms, and the simulator takes only the CPU's time.
- **ESP32-13. I2S.** I2S0 is modeled as a standard transmitter (README). Its receiver, slave mode, PDM (section 22.4.7),
  the camera and LCD modes and the ADC and DAC mode (22.5), and the audio PLL clock (I2S_CLKM_CONF's CLKA_ENA) are not;
  I2S_STATE reads 0 where the header gives 7 (the transmitter and receiver idle), and INT_RAW reads 0x20 at reset where
  it gives 0. The order of the 16-bit halves and I2S_TX_MSB_RIGHT follow ESP-IDF's drivers and FluidNC and are
  unverified on the chip (`tests/Sketches/Dlc32I2s` is the sketch to check them on a DLC32). I2S1 (0x3FF6D000) is
  storage, and 19 of its registers read 0 at reset where the header's values are not.
- **ESP32-14. LEDC.** Channels are modeled by their frequency and duty (`ClassicLedc`), not as pin levels (ESP32-10).
  Fades (DUTY_INC, DUTY_NUM, DUTY_CYCLE, and DUTY_SCALE in CONF1) are not modeled: a fade's duty stays where it started.
  LEDC_INT_RAW never sets, and the LEDC interrupt source never rises (ESP32-5), so ESP-IDF's fade end callback never
  runs. HPOINT, a timer's RST and PAUSE, and LEDC_CONF's APB_CLK_SEL (the low-speed channels' slow clock) are ignored: a
  timer held in reset reports its frequency, and the low-speed timers' TICK_SEL clock is taken as the 80 MHz APB clock.
  To measure: `ledcAttach(2, 5000, 8)`, `ledcFade(2, 0, 255, 500)`, wait 600 ms, and print `ledcRead(2)`: 255 on the
  chip, 0 in the simulator.
- **ESP32-15. Blocks with no model.** These are storage: PCNT, MCPWM0 and MCPWM1, TWAI, the SD/MMC host, the Ethernet
  MAC, UHCI0 and UHCI1, the SDIO slave (HINF, SLC beyond the link registers the ROM reads, and SLCHOST), the PID
  controller (chapter 13, 0x3FF1F000), the FRC timers (0x3FF47000), the RTC I2C controller, and the ULP coprocessor (the
  ESP32-S3's `Ulp` model is not attached), whose programs never run. Their interrupts never rise (ESP32-5), and their
  registers read 0 at reset where the header's values are not: 10 PCNT, 22 MCPWM, 26 UHCI, and 36 SDIO registers.
  I2C0 and I2C1 are the ESP32-S3's `I2c` in the classic layout (`I2c.ForEsp32`: the S2's 16 command registers and
  older opcodes, SCL periods in APB cycles), and the RMT the S2's transmitter with eight channels (`OlderRmt.ForEsp32`);
  ESP-IDF's classic_peripherals program reads a BME280's chip ID and sends 30 WS2812 pixels through them. Both have
  S2-16's and S2-17's limits: I2C is a master only, without clock stretching, timeout, or arbitration, and the RMT
  does not receive, has no carrier or idle level, and takes REF_TICK as 1 MHz and the APB clock as 80 MHz whatever the
  CPU clock. The devices on the I2C bus and the RMT's frames are the models', not the pads' (ESP32-10).
- **ESP32-16. AES and RSA.** Both are modeled (`ClassicAes`, `ClassicRsa`) and finish at once, where the chip takes
  some cycles; ESP-IDF's mbedTLS port gives FIPS-197's AES blocks and the right modular exponentiation, product, and
  remainder through them in the classic_peripherals program. AES_ENDIAN's byte and word orders other than its reset
  value are not modeled. RSA's results for an even modulus, MULT_MODE 4 to 7, and an Rb other than R squared mod M
  follow the arithmetic as `ClassicRsa` describes it; the chip's are unverified. To measure: time
  `mbedtls_aes_crypt_ecb` on one block and `mbedtls_mpi_exp_mod` on 2048-bit numbers with `esp_cpu_get_cycle_count()`;
  the simulator gives a few hundred cycles for the AES block.
- **ESP32-17. Random number generator.** WDEV_RND (0x3FF75144, and 0x60035144 on the AHB bus) returns a xorshift
  sequence from the same state at every reset, so `esp_random()` returns the same numbers after each one; section 18.3
  describes each value read as a true random number from thermal noise and asynchronous clock mismatch. To measure: as
  S3-21, print the first three `esp_random()` values in `setup()` after two presses of EN; the simulator prints the same
  three both times.
- **ESP32-18. eFuse.** As S3-22: the write-disable and read-disable bits and the 3/4 coding scheme (section 5.3.1.3) are
  not enforced, a program command burns at once, and the timing registers are not read. The factory values are the
  model's: the MAC address 24:0A:C4:00:00:01 unless the board gives one, chip revision 3, and the ESP32-D0WD-V3 package;
  the ADC calibration fields are not programmed. EFUSE_CLK, EFUSE_CONF, and EFUSE_DAC_CONF read 0 at reset, where the
  header gives 0x4052, 0x10000, and 0x28, and the EFUSE interrupt source never rises.
- **ESP32-19. Wi-Fi and Bluetooth.** The radio is not simulated: the Wi-Fi MAC, the front end, SLC, and the analog I2C
  master answer what ESP-IDF waits for at start-up, and a program has a network only through the Wi-Fi bridge, which
  needs the program's symbol table (README). Without it the driver starts and sends and receives nothing. Bluetooth (BT
  at 0x3FF51000 and the baseband) is storage, and its interrupt sources (2 to 9) never rise; what ESP-IDF's Bluetooth
  controller does then is unverified.
- **ESP32-20. The DevKit board.** The simulator's only classic ESP32 board is the MKS DLC32 (`MksDlc32`). A DevKit's USB
  serial bridge, its EN and BOOT buttons (EN resets through `Esp32.Reset`; BOOT, GPIO0, is ESP32-4's), and its LED
  (GPIO2 on many DevKits; the one at hand is unverified) are not modeled as a board, and the app opens no window for
  one.

## ESP32-S2

The ESP32-S2 entries were found as the ESP32-S3's were, with ESP-IDF's ESP32-S2 register headers
(`components/soc/esp32s2/register/soc`, the `*_reg.h` files, and `include/soc`) as the register map: each register's
address and reset value against what a new `Esp32S2Peripherals` reads at reset, and each block's hooks in `Esp32S2Bus`,
`Esp32S2Peripherals`, `Peripherals/Esp32S2Blocks.cs`, and the ESP32-S3 models the S2 reaches through
`OffsetMappedDevice`; the S2's header of each shared block was compared field by field with the S3's. Then each modeled
block's behavior was checked against the ESP32-S2 Technical Reference Manual (version 1.3; chapters below are its) and
the headers' field descriptions. The core was checked against ESP-IDF's configuration of it
(`components/xtensa/esp32s2`, `core-isa.h` and `tie.h`, LX7.0.8): the windowed registers, the 32-bit multiply and
divide, exception architecture 2, the region protection option, the debug option's breakpoints, and the 32 interrupts'
levels and types match `XtensaCpu`; S2-1 gives what does not. A hardware fact that neither the manual nor the headers
state is marked unverified. Version registers (DATE) that read another value than the header's are not listed one by
one. Where a shared model's gap is the ESP32-S3's, the entry refers to it.

No ESP32-S2 board is at hand, and the simulator has none (README), so no entry below has been measured, and the
measurements wait for a board. Every entry changes what some program can see. S2-3 stops or silences ESP-IDF, Arduino,
and CircuitPython programs (PCNT, TWAI, and the ADCs' digital controller), S2-1's dedicated GPIO instructions are not
modeled, and S2-8 and S2-12 give readings that differ from the chip's. Measurable with a board: S2-4, S2-5, S2-6, S2-7,
S2-8, S2-12, and S2-14, as their ESP32-S3 counterparts are.

- **S2-1. Core.** `Esp32S2` runs `XtensaCpu` in the ESP32-S3's configuration (LX7.0.12). The S2's `core-isa.h` has no
  zero-overhead loops, MAC16, booleans, floating point, or S32C1I (XCHAL_HAVE_LOOPS, XCHAL_HAVE_MAC16,
  XCHAL_HAVE_BOOLEANS, XCHAL_HAVE_FP, and XCHAL_HAVE_S32C1I are 0), and these and the special and user registers only
  they have (LBEG, LEND, LCOUNT, ACCLO, ACCHI, M0 to M3, BR, SCOMPARE1, FCR, and FSR) take IllegalInstruction here, as
  on the chip (`XtensaMissingOptions`); CPENABLE's coprocessor 0 is stored. CONFIGID0 and CONFIGID1 read the S3's values
  (the S2's are unverified). The S2's dedicated GPIO instructions (`tie.h`; ESP-IDF's `dedic_gpio_cpu_ll.h` issues
  `get_gpio_in`, `rur.gpio_out`, `wur.gpio_out`, and `wr_mask_gpio_out`) are not modeled; whether their encodings take
  IllegalInstruction or decode as ESP32-S3 instructions is unverified. The dedicated GPIO registers (0x3F4CF000) are
  storage. Otherwise as S3-1 for timing (one core), S3-3 for the debug option, and S3-4 for region protection, the
  permission control registers (SENSITIVE at 0x3F4C1000, chapter 14; 16 of its registers read 0 at reset where the
  header's values are not), and bus errors.
- **S2-2. USB-OTG.** The ESP32-S3's `UsbOtg` model is attached (interrupt source 48, SYSTEM_PERIP_RST_EN0's USB_RST,
  and USB_WRAP_OTG_CONF's PHY_SEL), and `Esp32S2.PlugIn` connects a host: CircuitPython for the LOLIN S2 Mini
  enumerates and answers at its REPL over USB CDC. The S2's DWC2 configuration (GHWCFG1 to GHWCFG4, the FIFO depth,
  and the endpoint counts) is taken as the S3's; the S2's is unverified. USB_WRAP's other fields (the pad pulls and
  their overrides, the exchange of D+ and D-, VREF) are storage, and the controller's DMA reaches internal SRAM only.
- **S2-3. Blocks with no model.** These are storage: PCNT, TWAI, UHCI0, the sigma-delta modulator, the APB SAR ADC
  controller and its DMA (APB_SARADC at 0x3F440000), the DACs, the copy DMA (CP_DMA at 0x3F4C3000), the crypto DMA
  (0x6003F000), HMAC, the digital signature, XTS_AES (chapter 21), Assist Debug, the LACT timers (S2-6), the SDIO slave,
  and the Wi-Fi MAC apart from the random number register (S2-14). Their interrupt sources never rise (S2-10). Their
  registers read 0 at reset where the header's values are not: 6 PCNT, 13 UHCI, 9 sigma-delta, 18 APB_SARADC, and 28
  SYSCON registers.
- **S2-4. GPIO, IO_MUX, and RTC IO.** The shared `Gpio` model shows GPIO_OUT on a pad whatever its
  FUNCn_OUT_SEL_CFG routes (the S3's LEDC and UART signals are not wired on the S2), peripherals' outputs are not pin
  levels, IO_MUX is storage apart from the pulls, a free pin reads high, and
  FUNCn_IN_SEL_CFG reads 0x3C at reset where the header gives 0. The S2 has 47 pads, GPIO0 to GPIO46 (`soc_caps.h`
  SOC_GPIO_PIN_COUNT), and the model the S3's 49: GPIO_IN1 reads its bits 15 and 16 (GPIO47 and GPIO48) high, and
  GPIO_FUNC49_OUT_SEL_CFG to FUNC53 read 0 where the header gives 0x100. GPIO_CLOCK_GATE reads 0 where it gives 1.
  GPIO_STRAP holds 0x08, a flash boot, whatever GPIO0 does at a reset, so the ROM's download mode cannot be entered.
- **S2-5. UART.** As S3-14, through the offset map that moves IDLE_CONF to NEGPULSE and DATE and ID. The S2's own layout
  differs in these fields, which the model reads in the S3's places: CLKDIV's divider is bits 0 to 19 (the model reads
  12 bits for a character's time, so a divider of 4096 or more, below about 19,500 baud, is cut short); CONF0's
  TICK_REF_ALWAYS_ON (bit 27, set at reset; ESP-IDF's `clk_tree_defs.h` lists REF_TICK among a UART's clocks) is not
  read, so the UART always counts the APB clock; and STATUS reads the S3's line state bits (0xE000C000 with the receive
  count). The receive threshold is read from the S2's 9-bit field. 21 registers of each UART read other values at reset
  than the header gives, among them CLKDIV (0, where the header gives 0x2B6), CONF0 (0, 0x1800001C), CONF1 (0, 0xC060),
  MEM_CONF (0, 0xA0012), and INT_RAW (0x4002, 0).
- **S2-6. Timer groups.** As S3-12, with the S2's interrupt registers at their own offsets. The LACT timers (0x70 to
  0x94 of each group, chapter 11) are storage: LACTCONFIG reads 0 where the header gives 0x60002300, and their sources
  (18 and 22, and the edge sources 65 and 69) never rise. The timers count 54 bits (the S3's), where the S2's header
  gives 64 (TIMG_T0_HI is 32 bits). CONFIG's LEVEL_INT_EN and EDGE_INT_EN and WDTCONFIG0's WDT_LEVEL_INT_EN and
  WDT_EDGE_INT_EN, which the S2 has and the S3 does not, are not read: an interrupt follows INT_ENA_TIMERS, and the edge
  sources (62 to 69) never rise. RTCCALICFG reads 0x8000 at reset where the header gives 0x13000, and RTCCALICFG2 reads
  0 where it gives 0xFFFFFF98.
- **S2-7. System timer.** `Esp32S2Systimer` counts one 64-bit counter by TIMER_PLL_STEP each APB clock while the CPU
  runs from the PLL and by TIMER_XTAL_STEP otherwise, which matches ESP-IDF's use of it; how the chip chooses the step
  (chapter 10) is unverified. SYSTIMER_UPDATE's TIMER_VALUE_VALID (bit 30) is set at all times, SYSTIMER_CONF is stored
  and not read (its clock enable stops nothing), and the counter does not stall while the core is halted (D6).
- **S2-8. Clocks.** The CPU clock follows SYSTEM_SYSCLK_CONF's SOC_CLK_SEL and SYSTEM_CPU_PER_CONF (README); SOC_CLK_SEL
  3 (the audio PLL) is taken as the crystal, and SOC_CLK_SEL 2 as 8 MHz, where ESP-IDF's `clk_tree_defs.h` gives
  RC_FAST_CLK as about 8.5 MHz. The RTC slow clock is a fixed 150 kHz (the classic ESP32's RC_SLOW_CLK), where the S2's
  is about 90 kHz (`clk_tree_defs.h`: SOC_CLK_RC_SLOW_FREQ_APPROX), and the choice of slow clock (RTC_CNTL_CLK_CONF's
  ANA_CLK_RTC_SEL) is not read; the timer groups' calibration reports 150 kHz, so ESP-IDF's time conversions agree with
  the model, while a period a program gives in slow clock cycles (the ULP timer's, for example) takes 0.6 times as long
  as on the chip. REF_TICK is not modeled (S2-5), and SYSTEM_PERIP_CLK_EN0 and 1 gate nothing.
- **S2-9. Resets and SYSTEM.** As S3-7 for the software CPU reset and the watchdogs' CPU reset stages, which reset the
  chip, and for the stall. SYSTEM_PERIP_RST_EN0 and 1 are storage: a peripheral held in reset keeps its registers. The
  flash boot protection (chapter 12) is not modeled. 39 RTC_CNTL registers read other values at reset than the header
  gives, among them OPTIONS0 (0, where the header gives 0x1C00A000), WDTCONFIG0 (0, 0x13214), WDTCONFIG1 to 4, CLK_CONF
  (0, 0x01583218), and SWD_WPROTECT (0, 0x8F1D312A); RTC_CNTL_WDTWPROTECT reads the key, as on the S3.
- **S2-10. Interrupt matrix.** The sources the simulator raises are the timer groups' timers and watchdogs (15 to 17 and
  19 to 21), GPIO (23), FROM_CPU 0 to 3 (28 to 31), UART0 and UART1 (37 and 38), RTC_CORE (49), RSA, SHA, and AES (54 to
  56), and the system timer's three targets (71 to 73). The other sources in ESP-IDF's `interrupts.h` never rise, among
  them the Wi-Fi sources, GPIO_NMI and the second GPIO pair (24 to 26), DEDICATED_GPIO (27), the SPI, I2S, UHCI, LEDC,
  EFUSE, TWAI, USB (48), RMT, PCNT, and I2C sources, the LACT and edge sources (S2-6), CACHE_IA (70), the permission
  control sources (75 to 82), SPI_MEM_REJECT_CACHE (83), the cache preload and sync sources (87 to 94), the copy DMA,
  and APB_ADC. INTERRUPT_CLOCK_GATE reads 0 where the header gives 1.
- **S2-11. Cache, MMU, PSRAM, and the SPI memory controllers.** As S3-9 and S3-10: the MMU reads the flash and PSRAM
  straight, EXTMEM's operations finish at once (PRO_DCACHE_CTRL and PRO_ICACHE_CTRL read their done bits set, and
  PRO_CACHE_STATE reads idle, 0x1001, where the header gives 0), the parts of internal SRAM the caches can use stay RAM,
  and the flash takes no time. The 2 MB of PSRAM are there on every chip, including variants without it. 38 SPI0 and
  SPI1 registers read other values at reset than the header gives (SPI_MEM_CTRL 0, where the header gives 0x2CA000, for
  example).
- **S2-12. RTC_CNTL, sleep, ULP, ADC, touch, and temperature sensor.** The S3's `RtcControl` through the offset map: as
  S3-11 for sleep (the internal SRAM keeps its contents in deep sleep), S3-23 for the ULP-FSM and ULP-RISC-V, and S3-19
  for the sensors. The RTC ADC controllers give 13-bit codes, those ESP-IDF's line-fitting calibration turns back into
  the pin's voltage, from an eFuse at calibration version 2 with every calibration field 0; a chip's own fields, and so
  its codes, differ by up to a few percent, which a board would measure. The ADC2 arbiter (APB_SARADC's APB_ADC_ARB_CTRL) is
  storage. The ADC digital controller is storage (S2-3). The DAC controls (SENS_SAR_DAC_CTRL1 and 2) are storage. The
  S2's RTC_CNTL_DIG_PWC has DG_DCDC fields (bits 21 to 23) where the S3's has CPU_TOP and Bluetooth fields, which the
  model does not read. The offset map sends 0x134, which the S2's header leaves empty, to the S3's
  RTC_CNTL_INT_ENA_W1TS. 29 SENS, 24 RTC IO, and 21 RTC I2C registers read other values at reset than the header gives.
- **S2-13. Cryptographic accelerators.** AES, SHA, and RSA are the S3's models with the S2's layout (the headers match)
  and finish at once (S3-20). The S2 moves AES's and SHA's DMA data through its crypto DMA (0x6003F000), which is
  storage, and nothing runs the AES model's DMA blocks, so an AES operation in DMA mode never finishes.
- **S2-14. Random number generator and eFuse.** As S3-21: WDEV_RND (0x60035110) returns the xorshift sequence from the
  same state at every reset. As S3-22 for eFuse, with the MAC address 7C:DF:A1:00:00:02 unless the program's board gives
  one; EFUSE_CLK, DAC_CONF, RD_TIM_CONF, and WR_TIM_CONF0 to 2 read 0 at reset where the header's values are not, and
  CONF reads 0x8C and STATUS 1 where the header gives 0.
- **S2-15. Wi-Fi.** The Wi-Fi bridge serves the ESP32-S3 and the classic ESP32 only (README), and the S2's Wi-Fi MAC is
  storage, so a program's Wi-Fi driver gets no answer from the MAC; what `esp_wifi_start` does then is unverified.
- **S2-16. RMT.** `OlderRmt.ForEsp32S2` transmits: CircuitPython for the ESP32-S2-DevKitC-1 lights its status NeoPixel
  through it. Reception (RX_EN and RX_END), the receive filter, the carrier, the idle level, TX_SIM's synchronized
  start, and MEM_OWNER's errors are not modeled, and the REF_TICK clock is taken as 1 MHz and the APB clock, for
  REF_ALWAYS_ON, as 80 MHz whatever the CPU clock. A program that receives with the RMT (an infrared remote's codes,
  for example) waits for RX_END, which never comes.
- **S2-17. I2C and SPI.** I2C0 and I2C1 are the ESP32-S3's `I2c` model in the S2's layout (16 command registers, the
  older opcodes, SCL periods in APB or REF_TICK cycles), and SPI2 and SPI3 the classic ESP32's `ClassicSpi` in the S2's
  layout, with their own DMA descriptors; ESP-IDF's s2_peripherals program reads a BME280's chip ID and exchanges 4 and
  200 bytes through them. As those models, I2C is a master only, without the clock stretching, timeout, and arbitration
  interrupts, and SPI is a master whose transfers take no time, in byte-multiple phases sent most significant bit first;
  its DMA interrupt sources (57 and 58), SPI_DMA_CONF's segmented transfers, the slave mode, and the dummy phase are not
  modeled. The S2 runs the APB clock at 80 MHz for I2C timing whatever the CPU clock.
- **S2-18. LEDC and I2S0.** LEDC is the ESP32-S3's `Ledc` with the S2's REF_TICK (a timer's TICK_SEL), and I2S0 the
  classic ESP32's `ClassicI2s`, whose registers the S2 shares; ESP-IDF's s2_peripherals program drives 5 kHz and 100 Hz
  PWM and sends Philips frames by DMA through them. As those models, LEDC gives each pin's frequency and duty rather
  than edges, and I2S0 transmits only, without PDM, the camera and LCD modes, or the audio PLL; CONF's TX_BIG_ENDIAN,
  TX_LSB_FIRST_DMA, and TX_DMA_EQUAL are not modeled.

## Designs with more than one microcontroller

The microcontroller furthest behind in time runs next, until it passes the next one by at most one instruction.

- **MC3. One instruction of skew.** A microcontroller that has run ahead reads another's pin change up to one of its
  own instructions late (at most 5 cycles, for CALL). Exact would mean undoing that instruction, or running all of them
  one cycle at a time.

## The circuit simulation

- **N1. Circuits the solver cannot settle.** Op-amps, transistors, and diodes are piecewise models; the solver moves
  each to the region its voltages call for and solves again, up to 30 times. Parts that switch each other back and
  forth instantly (an op-amp whose output turns on a transistor that pulls down its own + input) never agree; the
  solver keeps its last try, which can be far off (that example leaves -4090 V on the + input), and Messages names
  the nets. Real parts settle such a loop by their delays or oscillate; the models have no delays (C19, C27).
- **N2. Board families are wired in by hand.** `CircuitSimulation` adds Arduino and bare AVR chips (through
  `BoardKinds`), Picos, and ESP32 boards each by its own method (`AddBoard`, `AddPico`, `AddEsp`), so another family
  means another method and more references in `UBoardSim.Circuit`. A small interface that a family implements would
  keep that in one place; it is worth doing when the next family comes to the breadboard, not before.
- **N3. `CircuitSimulation` does everything.** Its nine partial files build the netlist and the boards, connect pins
  to the electrical network, interleave the microcontrollers, and run the timed parts, SPI and I2C, and the analog
  steps. Separating the scheduler from the network management is possible, but the two are tied by their timing;
  revisit with N2.

## uCSim, the assembly programming app

- **U1. uCSim has two of its processors.** uCSim is a second app in this repository, for assembly programming without a
  board (see the README's "uCSim"): an editor with a listing, step and step back, register, memory, stack, and watch
  panels, run-time checks, instruction help with an explanation of each step, and an exercise checker. It began with the
  68HC11 (`UBoardSim.Hc11` and `UBoardSim.Mc68hc11`, brought from HC11Sim with its app, checker, and tests). It is to
  let the student choose the processor: the 68HC11, the AVR (ATmega328P), the RISC-V core of the ESP32-C3 (RV32IMC), and
  the Cortex-M0+ of the RP2040, sharing uBoardSim's CPU cores so a fix to a core reaches both apps. The app, the
  exercise checker, and `ucsim --processor` are written against one processor interface (`IProcessor` in
  `UBoardSim.Ucsim/Processors`: assemble, list, step, step back, run, registers described by name, width, role, and
  named flag bits, one or more memory spaces, the stack, saved states, the instruction reference and step explanations,
  and the debug target), with the 68HC11 behind an adapter (`Hc11Processor`) and its debug target (`IHc11DebugTarget`,
  which the simulator implements over `CoreExecutionControl`). The toolbar's processor selector lists the 68HC11 and the
  ATmega328P (`AvrProcessor`, over uBoardSim's chip), and the other two as planned; the window follows the chosen
  processor. What is missing, in order: the 68HC11's serial port (SCI), whose registers only hold what is written; then for the ESP32-C3's RV32IMC and the RP2040's Cortex-M0+ each its adapter and help
  text, a RISC-V assembler, and an ARM Thumb assembler and disassembler (each checked against the GNU tools, as the
  AVR's are).
  Decided for every processor: the window keeps one layout, and the processor changes what fills it. Pins and registers
  carry the chip's names only (PB5, not an Uno's D13); a board's names belong to uBoardSim. The assemblers take the GNU
  assembler's syntax, and the help lists what differs from the maker's own (Microchip's AVR assembler, for one). The
  registers and the ports are open at first, and every other peripheral starts folded. The I/O register panel is one
  panel that draws the registers and named bits a processor lists, grouped by peripheral (`IProcessor.Peripherals`), and the
  68HC11's port LEDs, keypad, and display. The interrupt buttons and the
  pin view come from the processor's lists too.
  The ATmega328P's Step Back runs the program again, at most 20 million instructions, since the peripherals' state and
  their scheduled events cannot be saved. SRAM starts as 0 in uBoardSim, where a chip's holds anything at power-on, so a
  program that does not clear its .bss may work there and not on the chip; uCSim stops such a program at the read.
- **U2. SPI parts and a master in mode 2.** The SPI parts are on their wires, bit by bit, and take MOSI as SCK rises. An
  AVR in SPI mode 2 changes MOSI at that same edge, so a real part's hold time is barely met or
  not met, and whether it works is not measured; here it does. Mode 1 fails, as every bit is one late. The Feathers' and the DLC32's SPI
  still hands whole bytes to the parts on those boards, until it is on their pins (B1, S3-16, ESP32-12).
- **U3. uCSim has no Android app.** HC11Sim also built an Android app (APK); uCSim has the desktop and browser
  versions only, and an Android app is not planned for now.
- **U4. Two probes' Motorola-spec results are the simulator's own.** The Wookie golden tests run every program in both
  behaviors, and `tools/measurements/wookie/goldens/gen_spec.py` works out the Motorola documents' results for the
  instruction programs and the interrupt-latency probes from Wookie's results and the manual's rules, without the
  simulator. `P_rti_pseudo` and `P_prio` time interrupts against a polling loop that its timing model does not cover,
  so their `.spec` files hold the simulator's values (checked only in size: one RTI period plus 11 E cycles, and 8 E
  cycles). The default behavior has not been compared with real 68HC11 silicon; there is none at hand.
- **U5. STOP ends the program by default.** On a 68HC11, reset sets S and STOP does nothing while S is set. The labs
  end programs with STOP, so uCSim's default (Settings' **STOP ends the program**) halts at any STOP and leaves S clear
  at reset, as Wookie does; with the setting off it follows the chip. The exercise checker always uses the default.

## Boards outside the breadboard

The parts list's boards are the Arduino boards and the Raspberry Pi Pico and Pico 2. The XIAO ESP32C3, the Feather
ESP32-S3 TFT and Reverse TFT, the Nano ESP32, and the MKS DLC32 open from the Boards menu in windows of their own,
each with its own program loader and run loop, and their pins reach no net. The XIAO ESP32C3 and both Feathers are
also parts on the breadboard; a lab built on the Nano ESP32 or the DLC32 cannot be simulated with its circuit.

- **B1. The ESP32 boards on the breadboard.** The XIAO ESP32C3 (`CircuitSimulation.Esp.cs`) and the Feather ESP32-S3
  TFT and Reverse TFT (`CircuitSimulation.Feather.cs`) are on the breadboard. The Nano ESP32 and the MKS DLC32 are
  not: each needs a part definition with its pins and an adapter as the Feathers' (`EspInCircuit`), and the DLC32's
  classic ESP32 is to be checked for what the C3 and S3 needed first (pads starting as the silicon's, and matrix output
  signals driving the pins). The Fio is simulated but not in the parts list either.
  On the Feathers:
  - SPI2, SPI3, and the RMT's transmitters drive the pins edge by edge, and SPI reads MISO from its pin (S3-17, S3-18). A
    chip select, clock, or data line wired on the breadboard makes every transfer on that bus go bit by bit, the board's
    own display's too, which is slower to simulate.
  - The UARTs and I2C drive and read the pins (S3-14, S3-17), as tests/Sketches/FeatherBus checks on both boards with
    wired loopbacks and a BME280. Only the unwired case was measured on a Feather (tools/measurements/feather_bus).
  - The STEMMA QT socket is powered from 3V whatever TFT_I2C_POWER is; on the board that pin switches the socket's supply and the
    pull-ups (which are simulated).
  - Saving a CircuitPython program while the design runs reloads it; saving another file of its folder (settings.toml, or one in
    lib) does not, as it would on a real CIRCUITPY drive.
  - Wi-Fi joins at the driver's edge (S3-24). Three ESP32 boards and the simulator gave the same events and reasons at
    about the same times (tools/measurements/wifi_boards). Not simulated: ESP-NOW, promiscuous mode, a signal that
    weakens, and frames on the air (a beacon is not sent). A program asks its access point's driver, not
    the bridge, which stations it has (`esp_wifi_ap_get_sta_list`, Arduino's `softAPgetStationNum`), so it reads none.
  - A phone on this computer's network reaches a board's TCP servers when the user allows it, but not its UDP ports, and
    it does not find the board by name (mDNS, as in http://feather.local).
  - The TFT's pads at setup() start were measured; the Reverse TFT's are taken to be the same (same chip and module).
  - A wired Feather runs about 4 times slower than one with nothing wired (B2).
  On the XIAO:
  - Wi-Fi and Bluetooth LE work in a design as the Feathers' do, with the same gaps (S3-24, S3-26); the XIAO's own window has
    neither. The controller's answers and times are those measured on a Feather.
  - Of the output signals the GPIO matrix routes to a pin, GPIO_OUT, the LEDC channels, UART0's and UART1's TX, I2C0's SDA
    and SCL, SPI2's, and the RMT's transmitters' drive it; I2S's and the sigma-delta modulator's leave it undriven.
  - The UARTs send and receive bit by bit at their baud rate, through the matrix or UART0's IO MUX pins; not modeled:
    TX_IDLE_NUM's gap between frames, the RX glitch filter, hardware flow control, and sending a break. On the ESP32-S2,
    the ESP32-C6, and the classic ESP32 a UART still sends its bytes at once and reaches no pin.
  - I2C0 drives SCL and SDA bit by bit from its timing registers and reads the acknowledge and the bits read from SDA;
    not modeled: clock stretching (SCL is not read back), arbitration, and the bus clear. A loopback and a BME280 on
    the breadboard answer as on a XIAO (tests/Sketches/XiaoBus), but only the unwired case was measured
    (tools/measurements/xiao_bus); the wired line is not checked on a XIAO.
  - FUN_IE (IO_MUX bit 9) is storage: a pin with it clear still reads its level in GPIO_IN. GPIO0, 1, 11, 18, and
    19 start with it clear on the XIAO; what GPIO_IN reads on them is not measured.
  - The BOOT and RESET buttons are not on the drawing (Run > Press Reset presses RESET), and the board is always
    powered from USB.
  - analogReadMilliVolts reads 1123 mV for 1.00 V on A0: the ADC is linear (see the ESP32-C3's ADC under E1) and its
    eFuse calibration is not modeled, so the calibrated reading is not the pin's voltage. Not checked on the XIAO.
- **B2. Speed.** In a Release build a sketch that polls in a loop without sleeping runs about 3 times slower than
  real time on the Pico and about 10 times slower on the Pico 2 (the chips' own speed: the breadboard adds 10 to 15%).
  A sketch that waits in delay() sleeps its cores, which the simulator skips ahead. The XIAO ESP32C3 ran its
  blinking sketch at 9% of real time in the app's Debug build; its idle rounds last at most 3.2 µs, so a sketch in
  delay() is not skipped ahead as the Pico's is.
  On an Apple M1 with nothing else running, a Feather in a design runs CircuitPython that computes without waiting at 43% of
  real time, and the example program with six I2C boards at real time on average: 30 s of it take 30 s, its seconds between
  50% (reading the sensors and redrawing the display) and 280%. Not measured on a Windows computer.
- **B3. The RP2350's pads use the RP2040's values.** The input thresholds, pull resistors, and output resistance of
  the Pico 2's header pins are the RP2040 datasheet's, not checked against the RP2350 datasheet or a Pico 2.
- **B4. The Pico boards' power and buttons.** The boards are always powered from USB: VBUS, VSYS, and 3V3 are fixed,
  so a supply wired to VSYS is reported as a short, and 3V3_EN held low does not turn off 3V3. BOOTSEL cannot be
  pressed on the breadboard (the Pico window has it). The Pico W and Pico 2 W are not offered.

## Parts planned but not built

- **P1. 2.9 in e-paper display.**
- **P3. Lab cabinet chips.** Of the 33 chips in the lab cabinet's pinout reference (74LS00, 02, 04, 08, 10, 20, 30,
  32, 47, 74, 75, 85, 86, 90, 112, 122, 123, 125, 138, 139, 151, 173, 175, 221, 245, and 273; CD4015, CD4017, CD4029,
  CD4051, CD4511, and CD4538; and the NE555), the catalog lacks only the CD4538 dual precision monostable.
- **P4. Newer AVR chips.** The tinyAVR 0/1/2-series, the megaAVR 0-series (the ATmega4809 of the Arduino Nano Every),
  and the AVR DA/DB/DD families are not simulated. They are programmed and debugged through UPDI, have Configurable
  Custom Logic (CCL) and an event system, and use a different register model (`PORTA.DIR`, `TCA0.SINGLE.CTRLA`), so
  each family is new peripheral work on the existing CPU core. Whether to add one is to be decided; the ATmega4809 is
  the first to evaluate. Validating one would need a UPDI programmer, which the validation hardware does not have.
- **P5. DC motor.** Built, narrowed to what it leaves out: the `dc-motor` part (README, "DC motor") is the Mabuchi
  RF-300FA-12350 "solar motor" that the Lab 8 H-bridge drives, and the `lab8-h-bridge` example builds that H-bridge.
  Its figures are the datasheet's, at the nominal 3 V: no load, 3500 r/min at 0.022 A; stall, 2.51 mN·m at 0.39 A
  (operating range 1.5 to 6.0 V). The model keeps the no-load speed and current and the stall current exactly; its
  stall torque comes out 2.8 mN·m, 13 % above the datasheet's, because the datasheet's torque and speed constants do
  not agree. Not modeled: brush and commutation ripple (the current is smooth; a real motor's ripples three times a
  revolution with its three poles); the cogging that makes a real motor stop at certain angles; temperature (the
  winding's resistance rising as it warms, and any thermal limit); any load torque from the outside world, beyond the
  rotor's own friction and a tape flag's share of the inertia; brush contact drop and arcing; and the spread between
  one motor and the next. The inductance (1.5 mH), inertia (2.0e-7 kg·m²), static friction (equal to the no-load
  friction), and the even split of the no-load friction between Coulomb and viscous are estimates, not datasheet
  figures; the direction (clockwise seen from the shaft end with current from + to −) is the model's convention, not
  checked against the datasheet's drawing. The lab's 0.2 A current limit on the bench supply is not modeled either:
  the DC power supply part holds its voltage at any current, so the H-bridge example draws about 0.6 A for a few
  milliseconds as the motor starts.

## Microcontrollers planned but not built

Espressif chips were chosen for their Arduino-family boards, their use in small controller products, and Espressif's
lifecycle status. The ESP8266 is left out: Espressif marks it not recommended for new designs, and its Xtensa L106 core
lacks the register windows of the simulator's Xtensa core. The ESP32-C5, ESP32-P4, and ESP32-H2 wait until boards with
them reach the classes.

- **E1. ESP32-C3.** For boards such as the Seeed Studio XIAO ESP32C3; small controller products such as Shelly's Gen3
  relays and Sonoff's MINIR4M use the chip. The core is written and tested (`UBoardSim.RiscV`; see the README's "The
  RISC-V core"), and the chip runs on it (`Esp32C3`; see the README's "The ESP32-C3 chip"): its memory map with SRAM0
  and SRAM1, the ROM, the RTC FAST memory, and the flash through one 128-entry MMU table; ROM loading; the interrupt
  matrix and the CPU's interrupt controller; the performance counter, GPIO, and trigger CSRs; the CPU clock selection;
  and, as the ESP32-S3's models, UART0 and UART1, USB Serial/JTAG, the system timer, the timer groups and watchdogs,
  RTC_CNTL, GPIO and IO_MUX's pulls, eFuse, SPI0 and SPI1, and SHA; the GPIO matrix with the C3's field widths; and,
  as the S3's models in the C3's layouts, LEDC, I2C0, SPI2, the GDMA (moving SPI2's data), and the RMT, with the ADC
  controller's one-time sampling. ESP-IDF's hello_world boots from the mask ROM on UART0 and USB Serial/JTAG and
  restarts, and an ESP-IDF v6.0 program drives GPIO, LEDC, I2C, SPI2 with and without DMA, the RMT, and the ADC on the
  XIAO's pins; `XiaoEsp32C3` is the board, which the app opens in a window with its USB Serial/JTAG console and a GDB
  server (`RiscVGdbStub`). Not built:
  - Peripherals: I2S, TWAI, the temperature sensor, AES, RSA, HMAC, the digital signature, UHCI, the Wi-Fi and
    Bluetooth radios (a program has both through `BoardRadio`, at the driver's functions), Assist Debug, Permission Control, the sigma-delta modulator, and the dedicated GPIO signals of
    the GPIO matrix (the GPIO CSRs hold their values but reach no pin). They are register memory. The GDMA serves only
    SPI2; the ADC's digital controller (pattern tables, timer, DMA, filters, and thresholds) is storage.
  - The peripherals' pins: a pin shows GPIO_OUT whatever signal the matrix routes to it, so an LEDC wave is reported
    by `Ledc.Output` and RMT and SPI traffic reach the board's parts whichever pins carry them; IO_MUX's function
    selection and OEN_SEL are not read. A read of GPIO_IN sees an LEDC channel's level on the pins the matrix routes
    it to, as the XIAO read its own LEDC output back, but that level does not raise GPIO interrupts.
  - Download boot mode (the strapping register keeps 0x08, the XIAO's value in SPI boot, whatever BOOT does at a
    reset); the triggers (tselect to
    tcontrol hold values but never fire), the debug mode CSRs, and PMP checks; and the performance counter's events other
    than CYCLE.
  - Measured on the XIAO ESP32C3 (`tools/measurements/c3_audit`, checked by the C3 audit test): 0x800 to 0x802 read
    the same values as mpcer, mpcmr, and mpccr; the peripheral bus ignores 8 and 16-bit writes outside the UART
    FIFOs; the eFuse controller answers at 0x60008800 and 0x6001A000 reads 0; GPIO_STRAP; LEDC's duty read back on its
    pin; and a 100 ms light sleep on the RTC timer wakes with cause 4 (the timer). One difference remains: the light
    sleep lasts 99612 us of esp_timer in the simulator and 100086 us on the XIAO.
  - Unchecked against the C3: sleep's other wakeup sources and the RTC_CNTL bits the S3's model reads at the C3's
    offsets beyond the wakeup and reject causes; the ADC's
    codes, which rise linearly to the top of ESP-IDF's documented range for each attenuation (the transfer curve and
    eFuse calibration are not modeled); the LEDC, I2C, and RMT models' timing, which takes the APB clock as 80 MHz (true
    on the PLL only); and the RMT's group clock divider, which the transmit channels do not use.
  - Not run: an Arduino-ESP32 program on the XIAO ESP32C3 (analogWrite, Wire, SPI, and analogRead use the ESP-IDF
    drivers the peripheral program runs, but its USB CDC console uses the USB Serial/JTAG controller's interrupts, which
    ESP-IDF's hello_world does not), in the app's window or elsewhere, and Espressif's riscv32-esp-elf-gdb against
    `RiscVGdbStub` with a program's ELF file (see D2 and D6). A program built from an ELF file for the C3 declares chip
    revision v1.99 as its highest, which is not checked against ESP-IDF.
  - The ESP32-C3's instructions, cache, and peripheral bus take a XIAO's cycles (`tools/measurements/c3_cycles`, `Esp32C3Timing`).
    Not modeled: the fraction of a cycle that loads and stores wait while the core fetches from the same memory (lw 1.25, sw 1.125
    to 1.25); the cache's preload, lock, and invalidation of part of it (all of it goes); and what is in the 24 cycles of a miss
    beyond the flash's clocks when the CPU runs at 80 MHz (unmeasured, taken as 24). The ESP32-S3's ULP-RISC-V
    coprocessor (`Peripherals/Ulp.cs`) has its own RV32IMC interpreter and does not use this core.
- **E2. ESP32-C6.** For the Arduino Nesso N1 and the Seeed Studio XIAO ESP32C6; Shelly's Gen4 relays use the chip. The
  chip runs on E1's core (`Esp32C6`; see the README's "The ESP32-C6 chip"), with the HP core's settings taken from the
  ESP32-C6 Technical Reference Manual (version 1.2): its memory map with HP SRAM, LP SRAM, the ROM, and the flash
  through 256 MMU entries of a selectable page size; ROM loading; the interrupt matrix, the interrupt controller at
  0x20001000, the CLINT, and INTPRI's software interrupts; the CSRs of section 1.5 (mie and mip, mideleg, the user trap
  CSRs, the performance counter, the GPIO, trigger, debug, PMP, and PMA CSRs); the PCR's clock selection; LP_CLKRST's
  reset cause, LP_AON's software resets, the RTC timer, the RTC watchdog, and the PMU's signals between the cores; the
  cache controller and the analog I2C master; and, as the ESP32-S3's models, UART0 and UART1, USB Serial/JTAG, the
  system timer, the timer groups and watchdogs, GPIO and IO_MUX's pulls, eFuse, SPI0 and SPI1, and SHA; the GPIO matrix
  with the C6's field widths; and, as the S3's models in the C6's layouts, LEDC (with its gamma RAM fades), I2C0, SPI2,
  the GDMA (moving SPI2's data), and the RMT, with the ADC controller's one-time sampling. ESP-IDF's hello_world boots
  from the mask ROM on UART0 and USB Serial/JTAG and restarts, and the peripheral program of E1 drives the same
  peripherals on the DevKitC-1, its RMT frame lighting the RGB LED on GPIO8. The LP core (`Esp32C6LpCore`) runs from LP
  SRAM when the HP core wakes it through the PMU, and ESP-IDF's LP core build_system example computes its sum on it.
  `XiaoEsp32C6` and `Esp32C6DevKitC1` are the boards, and `RiscVGdbStub` serves the HP core to GDB. Not built:
  - Peripherals: I2S, TWAI, PCNT, MCPWM, PARL_IO, SOC_ETM (and LEDC's ETM events and tasks), the temperature sensor,
    AES, RSA, ECC, HMAC, the digital signature, the LP UART, LP I2C, and LP IO, the Wi-Fi, Bluetooth, and 802.15.4
    radios, Assist Debug, the TEE and APM permission blocks, the sigma-delta modulator, and the super watchdog. They
    are register memory. The GDMA serves only SPI2; the ADC's digital controller is storage; the pins are as E1
    describes for the C3.
  - Unchecked against the C6: the ADC's codes (as on the C3); the RMT's group clock in PCR_RMT_SCLK_CONF, which is not
    read (the receive channels count as if it were 80 MHz); and that LEDC, I2C0, and the RMT run from an 80 MHz
    clock whatever the APB clock (I2C0's and LEDC's selections in the PCR are read).
  - The LP core's interrupts other than the PMU's, its wakeup sources other than the HP core (the LP timer, LP UART,
    LP IO, and ETM), its debug module, and the stall and clock gating of its sleep flow; sleep and the PMU's power
    states for the chip; delegation of interrupts to user mode (mideleg holds its value, and the user trap CSRs never
    take a trap); download boot mode (the strapping register keeps 0x6C whatever BOOT does at a reset); the triggers,
    debug mode, and PMP and PMA checks; the performance counter's events other than CYCLE; and cache and flash timing.
  - Unchecked against the C6: whether INTPRI's controller registers (section 1.6.2 names them) are the same registers
    as those at 0x20001000, which the ROM and ESP-IDF use and which the manual does not list; the CLINT timer's clock
    (the CPU clock here); the SPI memory controllers' addresses (0x60002000 and 0x60003000, from ESP-IDF, where Table
    5.3-2 lists XTS_AES and a reserved block); the strapping value 0x6C apart from its GPIO8 and GPIO9 bits; the timer
    groups and watchdogs counting TG0_TIMER_CLK_SEL's clock whatever their own selections; whether the HP core
    performs misaligned loads and stores; the LP core's mvendorid, marchid, and mimpid (0 here); how the hardware
    takes 8 and 16-bit peripheral accesses; and the eFuse values (chip revision v0.1, block revision v0.3), which are
    not read from a module.
  - Not run: an Arduino-ESP32 program, an app window for either board, the Arduino Nesso N1, and Espressif's
    riscv32-esp-elf-gdb against `RiscVGdbStub`; the LP core is not a GDB thread. The instruction timing of both cores
    is estimated, since the manual does not give it.

## Limits within existing parts

C1, C7 (reads), C9, C10, C12 (INT), C16, C33 (how long GO stays set), C34 (the standard-particle values), and C35
(the interrupt pin) change what a program sees; the others change only analog accuracy or appearance.

| ID | Part | Not modeled |
| --- | --- | --- |
| C1 | 74HC, 74LS, and CD4000 logic | Propagation delays. A gate decoding a ripple counter's outputs sees them change in the order the simulator passes the changes on, not the order the delays set: the Lab 7 MOD-7 counter (QA AND QB, and QC, to the 74LS90's clear pair) cleared at 4 when the 74LS90 came before the gates in the project file, because the counter's own QA-to-input-B link moved QC before the AND gate saw QA fall. The example lists the gates first. |
| C2 | CD4015B, CD4511B | Propagation delays; CD4511B output current |
| C3 | CD4029B | The count sequence from the preset states 10 to 15 |
| C4 | CD4053B | The VEE pin |
| C5 | LED, seven-segment display | Forward voltage, current, and brightness |
| C6 | Matrix keypad | Contact resistance and bounce |
| C7 | HD44780 LCD (1602, 2004, I2C backpack) | Reads (RW high), contrast (V0), and instruction execution time |
| C8 | SSD1306, SH1107 OLED | Scrolling and display offset |
| C9 | ILI9341 TFT | Reads |
| C10 | MFRC522 RFID | MIFARE authentication (Crypto1) and the card's memory |
| C11 | DS1307 | The SQW square-wave output |
| C12 | MPU6050 | XDA, XCL (auxiliary I2C bus), and INT |
| C13 | LSM6DSOX | Filtering, the FIFO, and the embedded functions |
| C14 | BME280 | IIR filter, and oversampling noise |
| C15 | Gas sensor (MQ-2) | Heater warm-up |
| C16 | TM1637 | Reading the keys |
| C17 | A4988 | The current limit |
| C18 | Static RAM | Access times |
| C19 | Op amps | Offset, bandwidth, and slew rate (inputs draw no current) |
| C20 | LM317, LM337 | Minimum load current, current limit, and thermal shutdown |
| C21 | LM386 | BYPASS and bandwidth |
| C22 | MC1488, MC1489 | Short-circuit current limit; MC1489 response-control pins |
| C23 | MAX232 | Charge pumps (VS+ and VS- are not driven) |
| C24 | 74LS122, 74LS123, 74LS221, CD4538B | Pulse width change for small capacitors |
| C25 | CD4046B | The source follower (SFOUT) and the zener |
| C26 | LM336Z-2.5 | The ADJ pin |
| C27 | Bipolar transistors | Breakdown, leakage, the Early effect, and hFE change with current |
| C28 | MOSFETs | The saturation region and the body diode |
| C29 | Arduino Uno breadboard footprint | The 0.16 in offset between D7 and D8 |
| C30 | DLC32 machine axes | Acceleration limits and switch bounce |
| C31 | DLC32 | The touch screen |
| C32 | NE555, NE556 | The HIGH output's fall with load current: it is VCC less 1.5 V behind 10 Ω, which gives 3.45 V while an LED and 330 Ω hang on the output at VCC = 5 V, and 2.5 V at 100 mA (the datasheet gives only VOH at 100 mA: 2.75 V minimum, 3.3 V typical). That is below a CD4000 input's guaranteed VIH of 3.5 V (70 % of VDD), the margin the Lab 2 instructor sheet names on the bench (NE555 HIGH about 3.3 to 4 V); CMOS inputs switch from 0.45 to 0.55 of the supply in the simulator, a typical chip's switching point, so the Lab 2 and Lab 6 examples count and shift as the bench boards do. The datasheet's curve of HIGH-level output drop against current is unverified. |
| C33 | DRV2605L haptic driver | The exact ROM waveforms: each effect is its strength from the datasheet's effects list (SLOS854 12.1.2) held, or ramped, for an approximate duration that is not verified against the chip (the datasheet gives none except effects 15 and 16, 750 ms and 1000 ms): clicks 50 ms, sharp clicks and ticks 30 ms, soft bumps 100 ms, multiple clicks 50 ms to 150 ms apart, buzzes and hums 200 ms to 500 ms, ramps 250 ms, 500 ms, or 1000 ms, effect 118 5 s; the differences between libraries A to F and the LRA library (rated and overdrive voltage, rise and brake times, Table 1); overdrive, braking, and the time offset registers (0x0D to 0x10); closed-loop back-EMF control, LRA resonance tracking and LRA_PERIOD, and the motor's own spin-up and spin-down; auto-calibration results (it passes after an approximate 150 ms to 1000 ms by AUTO_CAL_TIME and leaves A_CAL_COMP and A_CAL_BEMF unchanged) and diagnostics (pass after about 100 ms); audio-to-vibe; RATED_VOLTAGE and OD_CLAMP scaling (full scale is VIN); negative signed RTP values (braking, shown as no drive); the PWM input's filtering (OUT+ follows IN at once); VBAT; over-temperature and over-current flags; the OTP memory |
| C34 | PMSA003I air quality sensor | The sensor's correction between standard-particle (CF=1) and environment concentrations (both read the values set), its once-a-second frame update, a new start after its supply is switched off and on during a run, why a real one's messages fail (3.6 % of the reads of the one measured with five other boards on its cables, whatever they did, and 1.4 % alone, with no dependence on the bus speed or its update; the sensor takes up to 100 mA at 5 V, which its board's charge pump makes from VIN, so about twice that at 3.3 V: a supply of its own was not tried; tools/measurements/feather_i2c_boards; they are simulated only when chosen), the counts' relation to the concentrations (each is set on its own), the version and error byte (0), the SET and RESET pins, the fan, and how its readings settle after power-up |
| C35 | LTR-390UV light and UV sensor | Noise; the window factor; the light sensor's spectral response (lux and UV index are set directly); the interrupt pin and thresholds (stored only); the measurement timing beyond the datasheet's conversion times and rates; the software reset's missing acknowledge comes from Adafruit's Arduino driver's note, not the datasheet |

## Order of work

1. The first Feather labs: CircuitPython with Adafruit's I2C boards (File > Examples has a design). Left: what the lab handouts
   show when they are written.
2. Register simulation: what is left of G24.
3. The peripherals the labs' ESP32 boards lack: what is left of S3-6's clocks.
4. B2 for those labs: the Feather's speed with the six boards, measured on a Windows computer as students have.
5. Bluetooth LE for the Feathers and the XIAO (S3-26): run the Windows version on a Windows computer (tools/windows_bluetooth_check first), and
   try a real phone with it, with the Mac's, and with a radio board. There is no simulated phone; an ESP32 board takes a
   phone's place in the tests.
6. D6; then what D4 leaves.
7. The other ESP32 boards, U1's ESP32-C3 RISC-V
   core and Cortex-M0+, and U3 when it is wanted. B2, the speed against real time, comes last: parts and chips have to
   keep time with one another, not with the clock on the wall.
8. Component limits that change what a program sees (C1, C7 reads, C9, C10, C12 INT, C16), then P3, then the rest.
9. M4 on the validation hardware; MC3 if exact multi-microcontroller timing becomes worth its cost.
10. The RP2040: RP-13's unexplained 100 kHz time (1280 cycles) and RP-1's 4 or 5 extra cold misses, against the
   Pico; then the other RP entries.
11. The RP2350: RP2350-15's cache and RP2350-13's command expander; then RP2350-7's ring oscillator divisor and
   RP2350-5's unverified timing, measured on the Pico 2 W; then RP2350-4 and RP2350-1, the Non-secure state and the
   RISC-V cores; then the other RP2350 entries.
12. The ESP32-S3: S3-9, which stops or misleads ESP-IDF and Arduino programs, then S3-11 and S3-7; then S3-6, S3-1,
    S3-15, S3-14, S3-16, S3-13, S3-12, S3-10, S3-3, S3-4, S3-21, and S3-2's open points measured on the Feather ESP32-S3
    TFT; then the other S3 entries.
13. The ESP32: ESP32-3, ESP32-11, ESP32-14, ESP32-4, ESP32-10's edge interrupts, ESP32-12, ESP32-7, and ESP32-17
    measured on the DevKit; then the other ESP32 entries.
14. The ESP32-S2: S2-8, S2-5, S2-6, and S2-7 once a board is at hand; then the other S2 entries.
15. E1's remaining peripherals and the C3 and C6 against the XIAO ESP32C3 and the ESP32-C6-DevKitC-1, then the rest of
    E2.
16. P4: the decision on the newer AVR chips, and the work if they are added.
17. P1: the e-paper display.
18. N1 if a lab circuit meets it (models with delays); N2 and N3 when another board family comes to the breadboard.
