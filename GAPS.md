# Gaps

What uBoardSim does not yet simulate. The goal for every microcontroller is a simulation that matches its datasheet in
every detail, so any difference from the datasheet is a gap. Each entry has an ID. A commit that closes a gap removes
its entry; a commit that finds a new gap adds one. docs/reference describes what is simulated; this file lists what is not.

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

The component entries come from every "not modeled" or "not simulated" statement in the reference, the part catalog, and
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
  simulated one has them, as the datasheet gives the later revisions. RXB8 with an empty receive buffer was measured only before any character came. At the start of a program an
  ATmega328P's reserved addresses read the byte the bus last carried, where the simulator reads 0.

## Debugging

Students write their programs in Arduino IDE 2 or VS Code. A debugger in either connects to a chip through a GDB server,
which a simulator can provide in place of a hardware debugger.

- **D2. Arduino IDE 2 and VS Code.** A menu command writes the editors' files for a board in a design (docs/reference,
  "Disassembler and debugger"), and the editors' debug adapters work with them. Left: the editors' windows were not
  tried; the command serves boards in a design, not the Pico, Feather, XIAO, and DLC32 windows; and an AVR board needs an
  avr-gdb that Arduino does not supply, and is not debugged by the Arduino IDE.
- **D4. CircuitPython debugging.** VS Code steps through a Feather's `code.py` and the modules beside it in a design
  (docs/reference, "Disassembler and debugger"). Missing: the callers of the function that is stopped (Python on the board
  has no way to ask for them), stepping into Adafruit's libraries and modules in folders, changing a function's own
  variables, variables from a block that has ended, and the Feather's own window. Conditions, expressions in Watch, and
  changed values were tried through a protocol client, not in VS Code itself.
- **D6. Espressif chips while halted.** A halt stops the cores; the system timer's units stop too when the program has
  set their stall bits, as ESP-IDF does, the other peripherals run on, and the RISC-V chips' mpccr goes on, as measured
  on an ESP32-C3 and an ESP32-C6 over their USB JTAG (`tools/measurements/halted_chips`). A Feather ESP32-S3's units run on at
  a debugger's halt though those bits are set, and its CCOUNT stands still; its units stop while the program stalls a core
  (`tools/measurements/s3_clock_gates`). The ESP32's and ESP32-S2's CCOUNT is taken to stop as the ESP32-S3's. Espressif's OpenOCD also enables the ESP32-S2's, ESP32-S3's,
  and ESP32-C3's super watchdog auto-feed at a halt; the simulator has no super watchdog. A step can enter an interrupt
  handler. GDB's `load` does not program the flash. The ESP32-C3's debug mode CSRs (dcsr, dpc, dscratch) are not in its
  target description, since the core does not have them.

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

## ATmega4809

The ATmega4809 and the Arduino Nano Every follow the data sheet (DS40002173C), the instruction set manual, and
Arduino's schematic (NANOEveryV3.0). No chip has been measured. Each entry says what the simulator does where the
documents leave a question open.

- **M4809-1. Core, memories, and resets.** Addresses with nothing behind them read 0, and reserved fuse bytes 0xFF.
  Reserved opcodes run as NOP, and instructions the core lacks stop it. SPM takes 4 cycles, and loads and stores of
  the NVM 1 more than SRAM's. SRAM and the general registers are 0 at power-on. A write error clears the page
  buffer. BOOTLOCK does not block instruction fetches. CRCSCAN has its result at once, and the CPU halts 3 cycles a
  word. The signature row holds a made-up serial number and calibration values without error, and REVID is 0. The
  chip loses its state below 1.2 V and starts again above 1.6 V.
- **M4809-2. Clocks and sleep.** CAL20M changes the frequency 0.75 % a step. A change of source takes the new source's
  start-up time and nothing more. An external clock that appears after its selection is not noticed. CLKOUT does not
  drive PA7. Waking takes 5 cycles more than an interrupt; the sleep chapter says 6.
- **M4809-3. Pins and events.** IN and the port interrupts follow a pin by 2 cycles, and the event synchronizer takes
  2 (the data sheet: 2 to 3). Of two peripherals on one pin, the first to take it keeps it. A signal routed to no pin
  reads high. TOUTDIS's time-out is not modeled.
- **M4809-4. Timers.** TCA's flags and outputs change on the tick after the match. TCB's periodic interrupt comes on
  the tick that leaves TOP, its single-shot pulse is CCMP ticks long and starts 2 cycles after the event, and its
  time-out mode waits for a first edge. In 8-bit PWM mode CCMP and CNT are read and written as 16-bit registers, as
  the errata are remembered to say. The RTC's registers take effect at the second edge of CLK_RTC, its correction is
  spread evenly, and the PIT interrupts at the rising edge of its prescaler bit. Watchdog writes and WDR take effect
  at the third edge of its 1.024 kHz clock, and its first period has no closed window.
- **M4809-5. Serial interfaces.** The USART ignores a TXDATA write while DREIF is 0, starts a frame a cycle after the
  write, rounds bit times to cycles, takes 12 bit times as a break, and keeps the main clock running in Standby while
  it waits for a start bit. The SPI ignores a byte written during a transfer. The TWI sends MADDR again at REPSTART,
  waits when MADDR is written with the bus state unknown, holds SCL before the ACK of its address as a client, and
  finds only the simple bus errors. Rise times and SDAHOLD are not modeled.
- **M4809-6. Analog.** The ADC is ideal, without noise or the source's settling. INITDLY applies after enabling and
  after a change to the internal reference. The references are ideal, and no higher than the supply. The brown-out
  levels are 1.8, 2.6, and 4.3 V, with the reserved ones between them, and ENWAKE acts as continuous. The comparator
  answers in 50 or 150 ns after a start-up of 1.3 µs.
- **M4809-7. CCL.** A clock faster than CLK_PER counts at most once a cycle. A table's registers are locked by its own
  ENABLE; the errata, as remembered, may need CCL's too.
- **M4809-8. The Nano Every board.** 5V is 5.0 V; on the board it comes from USB through a Schottky diode and is
  lower. The capacitors on RESET (100 nF, which delay the start after the button) and AREF (4.8 µF) are left out, VIN
  is not driven, and the yellow LED's drop is taken as 2.0 V. The USB chip (ATSAMD11) is not simulated: the Serial
  Monitor is on its lines at the Serial Monitor's baud rate. The boot loader is not included, and the DBGRUN bits do
  nothing, since a debugger stops all of the design's time.
- **M4809-9. The 40-pin DIP.** An AVDD that is not at VDD's voltage brings a message and changes nothing else: ports D and E still drive VDD. The fuses
  APPEND, BOOTEND, and LOCKBIT stay at the factory's values, and UPDI is not simulated. The chip draws no current.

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
  when the other way is empty (after a flush, A, then B of the same set, then A hit in about half the trials), which the
  simulator gives with a 16-bit LFSR (the hardware's source is unknown); and the core fetches the word after a taken
  branch that ends a word (a loop of two words cost 3 accesses an iteration, and rp_audit2's loop of three words, whose
  branch starts its third, cost 3). CTR_ACC counts each data access and each instruction word fetched that way, and
  CTR_HIT the hits. A miss reads only the 32-bit word asked for, and the line's other word misses by itself
  (tools/measurements/rp_bus), which explains the Pico's extra cold misses: the simulator reads CTR_HIT 3578 of 4102 for
  rp_audit2's loop and 2999 of 3007 for rp_xip's cold fetch loop (the Pico 3575 to 3577, and 2999 of 3008). A word takes
  52 cycles of clk_sys at BAUDR 2, 96 at 4, and 138 at 6, and 50, 92, and 132 around the cache and for a stream, by the
  SSI's divider and frame. The simulator is within 2 cycles for most of rp_bus's lines, within 13 for the rest at BAUDR
  6, and 30 off for 8 uncached words at BAUDR 4 (767 against 737). The DMA's reads take the same times. Data always
  comes from the flash array, so a change to the flash shows at once, even in a line the cache holds (the boot ROM
  flushes the cache after it programs the flash). By the data sheet: a flush takes 1024 cycles, which an access to the
  window waits for; a write to the window at 0x10000000 invalidates the line it hits, and a write to another alias
  faults with CTRL.ERR_BADWRITE set; the 16 KB at 0x15000000 answer only while the cache is off and are kept apart from
  the lines; and the streaming read fills its FIFO, asserts DREQ_XIP_STREAM (37), and is read through STREAM_FIFO and
  XIP_AUX.
- **RP-2. Flash timing and the SSI.** On a Raspberry Pi Pico, pico-sdk's `flash_range_erase` of one 4 KB sector took
  31779 us and `flash_range_program` of one 256-byte page 594 us (tools/measurements/rp_audit). The flash (a W25Q16JV)
  holds status BUSY for a fixed time per operation: 31.645 ms for a sector erase and 369 us for a page program, fitted
  so that those two calls take the measured times in the simulator, whose boot ROM routines around them and the XIP
  cache misses after them (RP-1) take 134 us and 225 us. How the hardware's time divides between the ROM routines and
  the flash is unverified. The block erases, the chip erase, and a status register write take Winbond's typical times
  (120 ms, 150 ms, 5 s, and 10 ms); a page program takes the same time whatever its length; and the erase time of one
  sector of one chip stands for every chip. While BUSY the flash ignores every command but the status reads, as
  Winbond's datasheet says, but XIP reads still return the array, and a page program's bytes appear as they are shifted
  in rather than when CS rises. The SSI's RX_SAMPLE_DLY is ignored, its own transfers take no time, SR never reads BUSY,
  TXFLR reads 0, its interrupts (IMR, ISR, RISR, and the clear registers) and DMA (DMACR, DREQ_XIP_SSITX and
  DREQ_XIP_SSIRX, 38 and 39) are not modeled, and CTRLR0 starts at 0x00070000 where the header gives 0. XIP reads take
  their time from BAUDR, CTRLR0, and SPI_CTRLR0, but not their data, so a program that breaks boot2's setup still runs
  from the flash.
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
- **RP-6. SYSCFG, SYSINFO, and VREG_AND_CHIP_RESET.** SYSCFG is storage: PROC0_NMI_MASK and PROC1_NMI_MASK make a
  selected interrupt line's rise their core's NMI (the data sheet; that the NMI is taken once for each rise is
  unverified), PROC_IN_SYNC_BYPASS acts only on GPIO_IN (RP-9) and PROC_IN_SYNC_BYPASS_HI changes nothing, PROC_CONFIG's
  HALTED bits do not follow a debugger's halt, DBGFORCE has no effect, and MEMPOWERDOWN leaves every memory accessible.
  SYSINFO's CHIP_ID reads 0x20002927 (revision 2, a B2); the Pico measured by tools/measurements/rp_audit2 read
  0x10002927 (revision 1), and the revision varies between boards. GITREF_RP2040 reads 0xE0C912E8, as that Pico read;
  whether a B2 reads the same is unverified. VREG's VSEL and the brown-out detector (BOD) have no effect, and VREG.ROK
  always reads 1.
- **RP-7. Bus fabric and BUSCTRL.** Measured on a Pico (tools/measurements/rp_bus, rp_dma_bus): a core's APB read takes
  4 cycles, a write 5, an atomic write to a UART, SPI, I2C, or SSI register 7, a read of the USB RAM 3, and an ADC
  register a crossing between clocks (736 cycles for 32 reads; the Pico 722 to 732). PERFCTR0 to PERFCTR3 count the
  accesses PERFSEL selects at each port. A core and the DMA wait for each other at each port of the crossbar, taking
  turns, by BUS_PRIORITY (which the APB ignores, and at the AHB peripherals counts for the cores only), while no channel
  is paced by a FIFO. The two cores compete for each port by the cycle of each access, instruction fetches included
  (`CoreContest`): the one the port did not serve last goes first unless BUS_PRIORITY says otherwise, the other waits, and
  PERFSEL's contested events count its access. Of 40 pairs of programs measured on a Pico at 8 offsets each
  (tools/measurements/rp_contention), 30 or more take its cycles exactly and the rest are within 4 cycles, where both cores fetch from
  one memory. Not modeled: an instruction fetch meeting the DMA, and contested events of the DMA's.
  With the DMA at high priority, a channel writing PIO0's CLKDIV made no transfers on the Pico, unexplained.
- **RP-8. SIO.** The divider was measured on a Raspberry Pi Pico (tools/measurements/rp_audit2) with code in SRAM and
  interrupts off: STR to DIV_UDIVIDEND, STR to DIV_UDIVISOR, n NOPs, LDR DIV_CSR, and LDR DIV_QUOTIENT, for 1000000 / 7.
  CSR read 2 (DIRTY) for n up to 7 and 3 (READY and DIRTY) from n = 8. QUOTIENT read the quotient, 0x22E09, from n = 7;
  before that, with j = n + 1, it read the low 32 bits of (dividend << (4j + 1)) | (quotient >> (32 - 4j)), a 64-bit
  shift register that settles 4 quotient bits a cycle. Each SIO access takes 1 cycle on the single-cycle I/O port
  (RP-7), so the CSR read starts n + 1 cycles after the divisor write starts and the QUOTIENT read n + 2. The simulator
  times each core's divider by that core's cycle count: a read k cycles after the write has k - 1 of the 8 steps done,
  so READY reads 1 from 9 cycles after the write, and before that QUOTIENT reads the shift register's low half; this
  gives all ten measured values. REMAINDER reads the partial remainder of the settled bits. Each operand write starts a
  new calculation, and writing QUOTIENT or REMAINDER ends one with the value written. A signed calculation shows the
  magnitudes' register, QUOTIENT negated for unlike signs and REMAINDER for a negative dividend
  (tools/measurements/rp_core). The interpolators (`Interpolator`) give the words a Pico 2 W gives for 2000 random
  settings of each, with its blend and clamp modes (tools/measurements/rp2350_sio); the RP2040 shifts where the RP2350
  rotates, by the data sheet. GPIO_HI_OUT and GPIO_HI_OE do not drive the QSPI pins. Reading an empty FIFO gives the old
  word in the place read next, and the FIFO holds 8 words, as measured. Exceptions take 15 cycles to enter, 9 to return,
  and 0 from a return to the next entry, as measured. SysTick's handler starts 15 cycles after the timer reaches 0 whatever
  instruction it interrupts (an LDM of 4 words too), because the entry overlaps the instruction's last cycles; here
  other interrupts wait for the instruction to end, and an LDM the entry cuts short is not run again after the return, as
  the core's manual says it is. A core that is awake takes a pin's interrupt 3 cycles after the end of the store that moves the
  pin, the entry overlapping the last of them, as measured; one that sleeps takes it at once (not measured). A Pico takes 2
  cycles more than the simulator for a DSB and an ISB that follow the store that makes an interrupt pending (unexplained).
  GPIO_IN's synchronizer is in RP-9.
- **RP-9. GPIO, pads, and IO_QSPI.** SIO's GPIO_IN and the PIO blocks (RP-17) read each GPIO input through a 2-cycle
  synchronizer, which SYSCFG PROC_IN_SYNC_BYPASS bypasses for GPIO_IN. Measured on a Raspberry Pi Pico, with GPIO 6 an
  SIO output, code in SRAM, and interrupts off: a store to GPIO_OUT_SET, then n NOPs, then a load of GPIO_IN, reads bit
  6 as 0 0 1 1 1 1 for n = 0 to 5, and 1 1 1 1 1 1 with PROC_IN_SYNC_BYPASS bit 6 set; the simulator reads the same. It
  gets there by taking one cycle for a load or store of SIO (the core's single-cycle IOPORT), sampling GPIO_IN in the
  load's cycle, and dating a store's change to the cycle after it; a store to another register takes effect after its
  cycles (RP-7). The synchronizers see an input change on the cycle the GPIOs record for it: exact for SIO and PIO
  outputs and a core's register writes, at the end of the peripheral's step for a UART output that no handler watches
  and for a level driven from outside, and never for a PWM output, which reaches GPIO_IN and the PIO without the delay.
  The other peripherals read inputs without a synchronizer, GPIO_HI_IN (the QSPI pins) reads without one, and
  PROC_IN_SYNC_BYPASS_HI changes nothing. The interrupts take the pad's input, while it is enabled, after IRQOVER;
  INOVER does not reach them, and a change of IRQOVER or of the pad's input enable makes an edge. A pad with both pulls
  enabled holds its last level. Both were measured on a Pico 2 W (tools/measurements/rp2350_shared) and taken to be the
  RP2040's too. DORMANT_WAKE_INTE, INTF, and INTS read 0 and ignore writes; a pin with no pull, no driver, and no
  outside level reads low. Drive strength, slew rate, the Schmitt trigger, and VOLTAGE_SELECT have no effect. IO_QSPI's
  STATUS and interrupt registers read 0 (IO_IRQ_QSPI, 14, is never raised), only SS's OUTOVER acts, and PADS_QSPI is
  storage. The clock inputs and outputs (function 8) and USB's VBUS and overcurrent pins (function 9) drive and read
  nothing; the UART's pins are in RP-11.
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
  ends. The receiver samples its pin at the ticks of baud16, so a character arrives from any part of the circuit, with the
  PL011's parity, framing, break, and overrun errors, its FIFO levels, and its timeout of 32 bit times. An input with no pin on
  its function reads 0 on the chip, so UARTFR shows CTS, DSR, DCD, and RI set (they are active low, and no pin carries the last
  three), and an RX input held at 0 is a break: one 0 character with BE and FE set, and no more until RX returns to 1. The
  console's characters go to UART0 as from a serial adapter at its RX pin, which it holds high where nothing in the circuit
  drives it. RTSEN and CTSEN, the break (after the character being sent), loopback, the modem interrupts, and DMAONERR follow the
  PL011's manual, unmeasured, as do when the timeout rises again after UARTICR clears it with data waiting (32 bit times later) and
  that the receiver looks at bits once, in their middle. Not modeled: the input's synchronizer, and IrDA (CR.SIREN and UARTILPR),
  which the data sheets say the chips do not support.
- **RP-12. SPI.** Measured on a Pico 2 W (tools/measurements/rp2350_shared), whose PL022 is the RP2040's too: CSn, SCK,
  and TX in the four Motorola modes and the TI and Microwire formats, half a bit at a time, which the simulator gives
  exactly, and RTRIS, 32 bit periods after the end of the last frame and again 32 after SSPICR clears it. On the chip
  RTRIS can still read 1 just after the read that empties the receive FIFO, and a frame starts some cycles after its
  write, by the prescaler's phase; neither is modeled. As a device (SSPCR1.MS) the
  block was measured on a Pico and a Pico 2 W, with IO_BANK0's input overrides in place of a controller
  (tools/measurements/rp_spi_device), and the simulator gives the same TX and SSPSR at every edge in the Motorola, TI, and Microwire
  formats (Spi.Device.cs). The chips differ in one thing: the RP2040 drives TX all the time, chosen or not and whatever SOD says, so
  two of them cannot share a MISO wire; the RP2350 drives it only while its frame needs it. With SPH 0 a device takes one frame for each fall
  of CSn on both. The receive timeout is 32 periods of CPSDVSR, SCR counting only with a CPSDVSR of 2. Not modeled: the few cycles from an
  edge to TX, so a device works at any SCK where the chip needs clk_peri to be 12 times SCK; and the half bit for which an RP2350 as the
  controller still drives TX after a frame in TI's format.
- **RP-13. I2C.** Measured on a Raspberry Pi Pico (tools/measurements/rp_audit2): pico-sdk's `i2c_write_timeout_us` of
  one byte to the absent address 0x7F, with only the pads' pull-ups (50 to 80 kOhm) on SDA and SCL, returned -1 after
  19430 cycles at 100 kHz (FS HCNT 500, LCNT 750, SPKLEN 46) and 4464 cycles at 400 kHz (HCNT 126, LCNT 187, SPKLEN 11),
  timed with SysTick, the software included. The controller's own timing was measured on a Pico 2 W
  (tools/measurements/rp2350_bus): SDA falls some cycles after the command, SCL follows HCNT + SPKLEN + 7 cycles later,
  each SCL period is LCNT + 1 cycles low, the rise, and HCNT + SPKLEN + 7 cycles high, and STOP_DET follows SDA's rise
  at the STOP by 2 SPKLEN + 10 cycles. At 125 MHz that is 14053 cycles at 100 kHz and 3860 at 400 kHz, which leaves 5377
  and 604 cycles of software in the Pico's times. The first write runs on a cold XIP cache, whose misses (RP-1) are most
  of the 5377. The simulator gives 19067 and 4612 cycles; the difference has not been traced on the Pico itself. While
  something in the circuit drives the pins, the block works them bit by bit (I2c.Lines.cs), as a controller with those times
  and as a target: 10-bit addresses, general calls, arbitration, clock stretching, SDA_HOLD, SDA_SETUP, IC_SLV_DATA_NACK_ONLY,
  the full FIFO's hold, and the user's abort follow the data sheets, unmeasured. On the wires a line rises at once, so
  SCL is faster there than with a real bus's capacitance (by the 250 ns of the pads' pull-ups at most, less with a module's own
  resistors); without wires the bus passes whole bytes and takes the pads' pull-ups' rise. Not modeled: spike suppression (the
  delay it adds is), the START byte, SMBus, and the SDA stuck-at recovery. IC_TAR and the SCL counts take writes while the controller is enabled; the headers allow
  them only while IC_ENABLE[0] is 0.
- **RP-14. ADC.** Free-running conversions were measured on a Pico 2 W (tools/measurements/rp2350_shared): they follow
  one another every 96 cycles with DIV 0, and otherwise start at the ticks of a timer whose mean period is 1 + INT +
  FRAC/256 cycles, a tick during a conversion or at its end being lost, so DIV 95 gives one each 192 cycles and DIV 50
  one each 102. CS.READY reads 1 as soon as EN is set. Conversions are exact: noise, offset, and nonlinearity are not
  modeled, and ERR and ERR_STICKY never set. An input with no voltage set reads 3.3 V or 0 V from its pin's digital
  level, so a floating input reads 0.
- **RP-15. PWM.** Measured on a Raspberry Pi Pico (tools/measurements/rp_audit), 1000 wraps of a slice with TOP 99 at
  divider 1 took 99998 cycles free-running and 199902 phase-correct: 100 and 200 cycles a wrap, TOP + 1 and 2 (TOP + 1),
  with the phase-correct run, the first, starting its count about 98 cycles late on the cold XIP cache. The simulator
  gives 100029 and 199855 (its polling sees each wrap within a 64-cycle round, and its phase-correct run also starts
  late on the cold XIP cache, RP-1). A phase-correct counter counts 0 to TOP and back to 0, holding TOP and 0 for two
  counts each; a Pico 2 W does the same (tools/measurements/rp2350_shared). As measured there, the B input counts every
  edge, from GPIO 2n + 17 as from GPIO 2n + 1 (the two are ORed, by the data sheet), a stopped slice's pins hold their
  levels whatever is written to CTR, CC, and TOP until it runs again, PH_ADV adds a count at once, and PH_RET reads 1
  until it has held one back. Edges that other PWM slices, the UARTs, or parts of the circuit make are seen once each 64
  cycles. That A_INV and B_INV act on a stopped slice's pins is unverified. With TOP 0, phase-correct, and CC B 0, the
  chip held B high after 2 cycles, unexplained and not modeled.
- **RP-16. DMA.** Measured on a Pico 2 W (tools/measurements/rp2350_shared) and taken to be the RP2040's too: a channel
  whose EN is cleared stays busy and stops, each channel counts its DREQ's pulses whether it runs or not
  (CHn_DBG_CTDREQ), a start clears the count, and a channel enabled again makes the transfers it counted at once. The
  count that a FIFO's DREQ leaves is not modeled (0, as measured on a full FIFO), nor are the counts the chip showed
  after more requests than transfers (56 and 57) and after an abort (63), which are unexplained. DREQ_XIP_SSITX and
  DREQ_XIP_SSIRX never assert (RP-2). FIFO_LEVELS and CHAN_ABORT read 0. Transfers take the times of a Pico and a Pico 2
  W (tools/measurements/rp_dma_bus): a read master and a write master side by side, 1 cycle a transfer between memories
  that never meet, 2 on one port, 3 for an APB read, 4 for a write, and 6 for an atomic one; the channels take turns in
  rounds, each high-priority one and then one other. Taken as 8: the transfers under way at once (at least 4). A channel
  paced by a FIFO at nearly one transfer a cycle can be about 25 % off, more in its first dozens of transfers (the
  DREQ's round trip is not modeled), and does not hold up the cores.
- **RP-17. PIO.** Each input passes through the 2-cycle synchronizer of RP-9, bypassed per pin by INPUT_SYNC_BYPASS.
  Measured on a Raspberry Pi Pico: a state machine runs `mov x, ~null`, then loops on `jmp pin` and `jmp x--` (2 cycles
  a count) with GPIO 6, an SIO output, as its JMP pin; with interrupts off, the core stores to CTRL to enable it, runs
  20 NOPs, and stores GPIO 6's bit to GPIO_OUT_SET. The count is 11 synchronized and 10 with INPUT_SYNC_BYPASS bit 6 set
  (the first run after reset is slower, 261, while the code comes from flash through a cold XIP cache, RP-1). The
  simulator counts 11, 10, and 261. While a state machine is enabled, the peripherals run ahead to each core write the
  PIO can see (to a PIO block, SIO's GPIO outputs, IO_BANK0, or PADS_BANK0) and to each write to a PIO block; other
  accesses, a core's reads of PIO registers among them, see the PIO as of the start of the cores' round of 64 cycles or
  the last such write. Both cores' writes come in the order of their cycles, to within an instruction. EXECCTRL.OUT_STICKY asserts a machine's last OUT or SET again in every cycle until SM_RESTART,
  under the writes of higher-numbered machines, as measured on a Pico 2 W (tools/measurements/rp2350_shared); that
  levels and directions are kept apart, and that it stops while the machine is disabled, are assumptions.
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
radio (RP2350-22). It is an A2 (the boot ROM's byte at 0x13 is 2, CHIP_ID 0x20004927), and the simulator runs the A4
boot ROM; appendix C tells which errata apply to each. Every entry changes what some program can see. Measurable on the
Pico 2 W: RP2350-2 (the factory OTP rows), RP2350-5, RP2350-7 (the ring oscillator), RP2350-8 (SYSRESETREQ), RP2350-11,
RP2350-12 (WDATA_RDY's 57 cycles), RP2350-14, RP2350-19, and RP2350-21 (GITREF_RP2350); RP2350-2, RP2350-5, RP2350-7,
RP2350-8, RP2350-9, RP2350-11, RP2350-12, RP2350-13, RP2350-14, RP2350-15, and RP2350-19 have been measured
(tools/measurements/rp2350_audit, rp2350_audit2, rp2350_audit3, rp2350_timing, rp2350_timing2, rp2350_bus, rp2350_sio,
rp2350_hstx, and rp2350_shared).

- **RP2350-1. Hazard3 cores and RISC-V boot.** The Hazard3 cores run RISC-V programs, which the boot ROM starts after
  changing the architecture itself. Errata E6, E7, E29, and E31 are modeled, E31 for a bus error on the last load of
  cm.popret, whose mepc is then the return address; for its other case, a breakpoint at the return address with a
  machine-mode trap, the datasheet does not give the wrong value, and mepc is right here. Not modeled: the RISC-V debug
  module (`riscv_dm.h`) and the RISC-V APB-AP at 0x4014A000 (the GDB server reaches the cores directly). Unverified: the
  time of instruction fetches from flash, which follows the Cortex-M33's measured rules; the low bits of PMPADDR, which
  follow Hazard3's source where the datasheet differs; and the debug module's ndmreset, taken as SYSRESETREQ's reset. Of
  pico-examples, slave_mem_i2c stops after its first round on these cores, as the toolchain's memcmp loads words from an
  odd address, which Hazard3 answers with an exception (section 3.8.4.1).
- **RP2350-2. Boot path inputs and UF2 loading.** The boot ROM runs unchanged, so IMAGE_DEF, partition table, and
  signature handling are the ROM's own; what it reads from the chip differs. OTP holds a Pico 2 W's factory rows
  (CHIPID0 to CHIPID3, RANDID0 to RANDID7, ROSC_CALIB, LPOSC_CALIB, NUM_GPIOS, INFO_CRC0, and INFO_CRC1, read raw with
  their error correction bits, tools/measurements/rp2350_audit3), so every simulated chip has that board's unique ID,
  452ED68DA86C4FB4, and its other rows are blank (RP2350-3). `LoadUf2` writes each block of the rp2350-arm-s, rp2350-riscv,
  absolute, and data families at its own address; it skips the rp2350-arm-ns family (0xE48BFF5B) and does not place blocks in a
  partition as the ROM's UF2 download would (how the ROM places them is unverified here). BOOTSEL mode's mass storage
  and PICOBOOT interfaces take no transfers (as RP-18), UART boot is never chosen (the QSPI data lines read low), and
  there is no RUN pin, so CHIP_RESET's HAD_RUN_LOW and DOUBLE_TAP never set.
- **RP2350-3. OTP.** Reads are immediate and ECC decoding always completes; the OTP's read timing and power-up (USR) are
  not modeled. The pages' locks, the access keys, SW_LOCK, BOOTDIS, and OTP_IRQ (38) follow sections 13.3 and 13.5, with
  erratum E28 applied to reads as well as writes; none of it is measured. Unverified: the factory's lock words (section
  13.5.5's), the all-ones value of a refused read (section 13.1; section 13.3.2 differs), the pages that the RMA flag
  closes (3 to 61), and the Non-secure state's refusal at every control register but SW_LOCK. Programming through SBPI
  takes effect at once, the PMC never reads busy, and SBPI_STATUS's FLAG reads 0; the programming voltages and timings
  are kept without effect. DEBUGEN and DEBUGEN_LOCK change nothing, since there is no debug port to lock, and BIST is
  storage. Errata E16 and E17 (USB_OTP_VDD disruption and guarded reads next to a non-ECC row) are not modeled.
- **RP2350-4. Security extension and ACCESSCTRL.** The Cortex-M33's Non-secure state, the checks of the SAU, the IDAU, and
  the MPU, ACCESSCTRL's filters, the Non-secure SIO, GPIO_NSMASK (the QSPI pins included), the DMA's SECCFG and MPU
  registers, the separation of the peripherals' DREQs and of the PIO blocks, and the OTP pages' locks (RP2350-3) follow
  the Armv8-M manual and the datasheet; none of it is measured. Unverified: the write rules of SECCFG_IRQ and
  SECCFG_MISC, taken as SECCFG_CH's; DREQs 49 to 51, taken to need XIP_AUX's permission; and IO_QSPI's function 0, taken
  to need XIP_QMI's. A debugger's accesses are not checked. DFT and the glitch detector, for which the datasheet names no
  permission register, are taken as Secure only, and function 9's signals as open to a Non-secure pin.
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
  loop the chip's cycles an iteration, and 86 of the 89 their totals too, with the reads of SysTick around them (the chip takes
  1 more in loops 15, 17, and 38, not modeled).
  tools/measurements/rp2350_timing2 measured 177 more loops and 968 divisions, which settled most of what those left
  open; the class comment has the rules. Every loop agrees but one that reads an ADC register, 25 cycles on the chip and
  27 in the simulator (170 of the 177 totals are the chip's, and 6 of the others are 1 cycle off), and every division. Code in flash takes the fetch waits of RP2350-15. Not modeled: contention
  between the cores (RP2350-16) and exception stacking waiting for a VDIV or VSQRT. Exceptions, measured from SRAM
  (tools/measurements/rp_core): 14 cycles to enter, 5 to return, 1 from a return to the next entry, 6 more from WFI, and
  3 more for SVC, with a floating-point context (stored lazily) too. A load from the System Control Space followed at once by an
  access outside it, BX, BLX, or MOV PC costs a cycle, and so does a store followed by an access to it, or by a DSB. A pin's edge
  raises its interrupt as in RP-8. With these every sequence takes the chip's cycles, but SysTick's handler starts 14 cycles
  after the wrap whatever runs, where the chip takes 15 in a row of LDMs and now and then in one of LDRs or STRs. WFE sleeps through an interrupt that PRIMASK holds back unless SCR.SEVONPEND
  is set, as the chip does. DWT_CTRL.CYCCNTENA with DEMCR.TRCENA set makes CYCCNT count the core's cycles, as on the
  chip (60000 for 10,000 iterations of a 6-cycle loop); DWT_CTRL's NUMCOMP reads 4, as measured, the other DWT
  registers, ITM, and FPB read 0 and ignore writes, and DEMCR holds what is written. EPPB's NMI masks raise NMI on a
  rising edge of a selected interrupt line; SLEEPCTRL's LIGHT_SLEEP and WIC sleep take no time. The stack limits, the
  checks of exception frames against the MPU and the SAU, derived exceptions, and lazy floating-point stacking follow
  the Armv8-M manual, unmeasured. Where it leaves the choice to the core, a frame that would pass the limit is not
  pushed at all and SP stops at the limit, LDR and LDM into SP and MSR to the stack pointers are not checked, S0 to S15
  keep their values where they become UNKNOWN, and a HardFault or NMI whose stacking fails runs rather than locking up.
  A lazy store takes no cycles, and a return with another exception pending is a whole return and entry. DEMCR.SDME is
  not modeled.
- **RP2350-6. Coprocessors.** MCR, MRC, MCRR, MRRC, and CDP to the GPIO coprocessor, the DCP, and the RCP take the
  core's estimated cycles; the coprocessors' own timing is not modeled. The DCP's refined quotients and roots are
  replaced by the correctly rounded result, so ddiv_fast and sqrt_fast can differ from the hardware in the last bit, and
  the bit layouts of RCMP, RXVD, and REFD are the model's own (docs/reference). The RCP's canary values come from the model's
  own hash of the salt and tag (the datasheet does not give the function), its random delays are not modeled (erratum
  E26 concerns them), and a failed check raises a UsageFault on its core, where section 3.6.3 has it assert NMI on both
  cores until a warm reset and stall any further redundancy instruction. Non-secure code gets the Secure results, where
  the hardware reads as zeros and ignores writes.
- **RP2350-7. Oscillators, PLLs, and clock generators.** As RP-4 for the GPOUT generators, the GPIN inputs, the
  glitchless muxes, CLK_SYS_RESUS, the PLLs' locking and ranges, and the oscillators' DORMANT and COUNT registers, with
  these differences. The frequency counter finishes at once and reports the exact frequency, as RP-4 says. The ring
  oscillator runs at a nominal 96 MHz before its divider whatever FREQA, FREQB, CTRL.FREQ_RANGE, RANDOM, and PHASE say,
  and DIV starts at 0xAA08 (section 8.3.7's default divisor of 8; the header's description says 32), so clk_ref at boot
  is 12 MHz; section 8.3.1 gives a nominal 11 MHz at boot, between 4.6 and 19.6 MHz. On a Pico 2 W of stepping A2 a
  pico-sdk program read CTRL 0x00FABAA0, FREQA and FREQB 0, and DIV 0xAA08, and the frequency counter gave 11,720 kHz
  for ROSC_CLKSRC, so 93.8 MHz before the divider (tools/measurements/rp2350_audit2); DIV 2, 4, 16, and 32 gave 46870,
  23445, 5859, and 2930 kHz (tools/measurements/rp2350_bus). In the simulator the same program reads FREQA 0x88 and DIV
  0xAA02, so ROSC_CLKSRC runs at 48 MHz. The steppings differ here (section 8.3.3 and appendix C.2): from A3 on FREQA
  resets to a random setting and the boot ROM, which the simulator runs in its A4 release, sets DIV to 2. No A3 or A4
  was measured. RANDOMBIT alternates 0 and 1, where it reads the oscillator's output, and RANDOM's LFSR is not modeled.
  The crystal oscillator is stable at once (section 8.2.4: STARTUP's default delay is 1 ms). The low-power oscillator is
  taken as 32.768 kHz (unverified). ENABLED0 and ENABLED1 read 0 whatever runs. CLOCKS_IRQ (30), PLL_SYS_IRQ (42), and
  PLL_USB_IRQ (43) are never raised, and the PLLs' LOCK_N sticky bit and interrupt registers are storage.
- **RP2350-8. Resets, the power-on state machine, the watchdog, and reset reasons.** As RP-3 for RESETS (which also
  restores the TRNG and SHA-256 blocks), PSM (FRCE_OFF's PROC1 bit holds core 1 in reset, and its release starts core 1
  from the boot ROM with the architecture ARCHSEL selects, its redundancy salt taken to survive; the other FRCE_OFF bits
  and WDSEL are storage), and the watchdog's whole-chip reset. A watchdog reset sets CHIP_RESET.HAD_WATCHDOG_RESET_PSM
  whatever PSM.WDSEL and POWMAN.WDSEL select, and POWMAN.WDSEL is storage. Measured on a Pico 2 W
  (tools/measurements/rp2350_audit): a program started by the boot ROM's watchdog reboot read CHIP_RESET 0x00010000
  (HAD_POR) and WATCHDOG.REASON 0x1, and after its own SYSRESETREQ it read CHIP_RESET still 0x00010000, REASON 0, and
  the watchdog scratch registers it had written. The simulator does the same: SYSRESETREQ restarts the cores and
  peripherals from the boot ROM, leaves the power manager's registers alone, and clears REASON. What else SYSRESETREQ
  resets on the chip is unverified. HAD_BOR, HAD_DP_RESET_REQ, HAD_RESCUE, HAD_SWCORE_PD, and the other watchdog reasons
  never set.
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
- **RP2350-10. Glitch detector.** The simulator has no supply glitches, so only TRIG_FORCE fires a detector: it sets
  TRIG_STATUS and, while ARM or the OTP's GLITCH_DETECTOR_ENABLE arms the block, resets the chip and sets
  CHIP_RESET.HAD_GLITCH_DETECT. The reset ends at once, where section 10.9 gives about 120 µs. That TRIG_STATUS alone of the
  block's registers outlives it, and that ARCHSEL does, is unverified. SENSITIVITY changes nothing.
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
  Pico 2 W's (tools/measurements/rp2350_audit3). By DMA a block of 16 words takes 124 cycles, as on the chip.
  CSR.DMA_SIZE sets how many transfers a block the DREQ asks for, so bytes with DMA_SIZE at words stop after 16, as on
  the chip. The board took 25.9 ms by the cores and 33.0 ms by DMA for one million bytes; the simulator's time for that
  has not been measured again.
- **RP2350-13. HSTX.** Modeled (`Hstx`, `HstxPins`) and measured on a Pico 2 W's pins (tools/measurements/rp2350_hstx):
  the FIFO, the shift register and the bit crossbar onto GPIO 12 to 19, the command expander with TMDS, the generated
  clock, and coupled mode. The program's 45 waveforms show the same bytes in the simulator; only the lengths of waits
  that the program's own time sets differ. Unmeasured: a command with words left when EN is cleared goes on, as an
  endless one does; the reserved opcodes other than 4, 5, and 14 pass their data on, as those do; and the time from the
  FIFO to the pins of a word that comes late.
- **RP2350-14. QMI and the flash.** The 4 MB flash takes RP-2's W25Q16JV model and commands. Measured on a Pico 2 W
  (tools/measurements/rp2350_audit): the JEDEC ID reads 0xEF4016, as the simulator reads it (its IDs follow the flash's
  size; the device ID, 0x15, is the chip's too), and pico-sdk's `flash_range_erase` of one 4 KB sector took 1535 us and
  `flash_range_program` of one page 650 us, so the flash holds BUSY 1.256 ms for a sector erase and 326 us for a page
  program, fitted to those times less the simulator's 279 us and 324 us in the boot ROM; the other operations take
  RP-2's times. In direct mode, DIRECT_TX entries wait in a 4-entry transmit FIFO until EN is set with ASSERT_CS0N or
  AUTO_CS0N, since the boot ROM's flash routines write a command with EN clear and set EN and ASSERT_CS0N together after
  it (inferred from the ROM's code, unverified on the chip); then each goes to the flash at once, a 16-bit entry's
  least-significant byte first, as the header says. IWIDTH (dual and quad) and OE are ignored, BUSY never sets, and the
  receive FIFO reports full at 4 entries (its depth is unverified). M0_TIMING, M0_RFMT, and M0_RCMD time each XIP read
  (RP2350-15), but the data comes from the flash through ATRANS0 to ATRANS3 whatever they say; the write registers are
  storage, and nothing answers chip select 1 (no PSRAM, as on the Pico 2 W). SFDP (5Ah) and the quad commands are
  ignored. DREQ_XIP_QMITX and DREQ_XIP_QMIRX (50 and 51) never assert.
- **RP2350-15. XIP cache.** Modeled (`Xip`) and measured on a Pico 2 W (tools/measurements/rp2350_bus): 16 KB, two ways,
  8-byte lines that hold their data, a miss filling a way at random, pinning, cleaning, and invalidating through
  0x18000000, the hit and access counters, and the untranslated window. A miss takes the QMI's transfer time by its
  registers, equal to the chip's at CLKDIV 3 and 4; at CLKDIV 5 the chip takes 1 cycle less, unexplained. A core fetches
  ahead of the instruction it runs: 64 adds in flash took 882, 1154, and 1426 cycles cold in three settings (the chip
  882, 1154, and 1409), and 64 warm, with 46 cache accesses (the chip 45). The words of a streaming read arrived up to 7
  cycles later on the chip (102, 124, 153, 175, and 204 cycles after the start; the simulator 95, 124, 146, 175, and
  197). A line cleaned or evicted from a writable window is lost, no writable memory being modeled behind the QMI. The
  stream's address is not translated (unverified). A DMA channel's reads of the flash are counted and take a core's
  time, equal to the chip's from a cold cache.
- **RP2350-16. Bus fabric and BUSCTRL.** Measured on a Pico 2 W (tools/measurements/rp2350_bus): an APB read takes 3
  cycles and a write 4, an atomic write to a UART, SPI, or I2C register 6, a read of the USB RAM 2, and the ADC, HSTX,
  POWMAN, and OTP registers the time of a crossing between clocks (POWMAN's and OTP's writes are taken to be like their
  reads). BUSCTRL's counters count the cores' accesses and stalls, not the DMA's. A core and the DMA wait for each other
  and the DMA's transfers take their time, as in RP-7 and RP-16, measured on the same program. The contested events
  count one core's access that waits for the other's. The cores compete as in RP-7, a Cortex-M33's fetches and data accesses as
  masters of their own, and the APB's port without priorities: the same 40 pairs of programs take a Pico 2 W's cycles within 2, or
  within 6 of 130 where one core loads from the bank the other runs from. 1 of those 2 is there with core 1 idle too. Not modeled: a
  core's own fetches meeting its loads (64 loads from a bank that also holds a quarter of the code take 75 cycles, not 67), the fewer
  accesses it makes when both run from flash, RISC-V cores measured in this way, and a pin's edge put off by such a wait.
  With core 0 at high priority, a channel writing PIO0's CLKDIV made no transfers, unexplained. An 8 or 16-bit write to
  a peripheral is replicated to every lane of the word, except to SHA-256's WDATA, which assembles them (RP2350-12); the
  WATCHDOG, PWM, DMA, PIO, UART, I2C, and SIO registers tried replicate them on the chip too. CORESIGHT_PERIPH
  (0x40140000 to 0x4014FFFF), DFT (0x40150000), and CORESIGHT_TRACE (0x50700000) are unmapped and fault, DREQ_CORESIGHT
  (53) never asserts, and PROC0_IRQ_CTI and PROC1_IRQ_CTI (40 and 41) are never raised. Section 10.6 says the ROM's IDAU
  map is mirrored every 32 KB up to 0x0FFFFFFF; reads fault at 0x8000 and 0x10000 on the chip, as here.
- **RP2350-17. SIO.** The interpolators and the TMDS encoder give the words a Pico 2 W gives for 2000 random settings of
  each interpolator and 2000 reads of the encoder (tools/measurements/rp2350_sio), erratum E1 (OVERF with right
  rotation) included. Reading an empty FIFO gives the old word in the place read next, and the FIFO holds 4 words, as
  measured (tools/measurements/rp_core). A write at a spinlock's +0x80 releases it (erratum E2).
- **RP2350-18. GPIO, pads, and IO_QSPI.** The PIO blocks, SIO's GPIO_IN, and the GPIO coprocessor read inputs through
  the 2-cycle synchronizer, which SYSCFG bypasses, as measured (tools/measurements/rp_core); a core's writes are dated
  to their cycles, and the peripherals run ahead to those the PIO can see, as RP-17. IRQOVER and the bus keeper as RP-9.
  As RP-9 for drive strength, slew rate, the Schmitt trigger, VOLTAGE_SELECT, and the clock and USB functions (the
  UARTs' pins as RP-11). The QSPI and USB pins are GPIOs in IO_QSPI, PADS_QSPI, and SIO's GPIO_HI registers, with their
  interrupts (IO_IRQ_QSPI and IO_IRQ_QSPI_NS); SCLK and CSn on the XIP function show an idle bus, not the transfers.
  IRQSUMMARY's NONSECURE and DORMANT_WAKE registers read 0, and DORMANT_WAKE_INTE, INTF, and INTS hold what is written
  and never wake. Function 0's JTAG on GPIO 0 to 3 (its HSTX on GPIO 12 to 19 is RP2350-13's) and function 9 (QMI chip
  select 1, the trace port, and the clock inputs and outputs) drive and read nothing. Erratum E9 (input leakage with the
  pad's input enabled) affects only the A2 stepping and is not modeled; the Pico 2 W has it (a pin that was high stays
  high against its pull-down while its input is enabled); E3 (the wrong GPIO_NSMASK bits for the pads of an RP2350A)
  affects only the A2 too, and is not modeled.
- **RP2350-19. Timers.** Measured on a Pico 2 W (tools/measurements/rp2350_audit): with TIMER1's LOCKED set, writes to
  ALARM0 and INTE took effect (ALARM0 0x11111111, ARMED 0x1, INTE 0x1) and writes to TIMELW and TIMEHW did not change
  the time, as the simulator does: LOCKED blocks only TIMEHW, and so the time written through TIMELW. DBGPAUSE, PAUSE,
  SOURCE, INTF, and INTE take writes with LOCKED set, and LOCKED stays set, as measured (tools/measurements/rp_core).
- **RP2350-20. Peripherals shared with the RP2040.** The UARTs as RP-11 (IBRD keeps 16 bits, as measured, and FBRD 6, by
  the headers), SPI as RP-12, I2C as RP-13, the ADC as RP-14, PWM as RP-15, DMA as RP-16 with DREQs 50, 51, and 53 never
  asserting (RP2350-14 and RP2350-16; 49, 52, and 54 are RP2350-15's, RP2350-13's, and RP2350-12's), PIO as RP-17 (with
  RP2350-18's timing; INPUT_SYNC_BYPASS bit n bypasses the block's pin n, GPIO n + GPIOBASE, where the datasheet says
  each bit corresponds to one GPIO, unverified with GPIOBASE 16), and USB as RP-18. A write to a PWM slice shows to a
  PIO block reading its pin up to 64 cycles early. Of the DMA errata, E8 is modeled, and E5's first half (an abort fires
  CHAIN_TO of the channel that wrote last); its second, a channel triggered again on the abort's last cycle, is not, as
  an abort takes no time. USB's E12 is not checked against the model. In every block INTF is taken to reach INTS only
  through INTE; the datasheet does not settle it.
- **RP2350-21. SYSCFG, SYSINFO, and TBMAN.** SYSCFG is storage as RP-6: PROC_CONFIG, DBGFORCE, MEMPOWERDOWN, and AUXCTRL
  change nothing. SYSINFO's GITREF_RP2350 (0x40000014) reads 0, as on an A2. TBMAN's PLATFORM holds its header reset
  value.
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
fact that neither the manual nor the headers state is marked unverified. A Feather ESP32-S3 TFT then printed the 1808
registers that the headers name in 28 blocks, the system's as an Arduino sketch finds them and the peripherals' after their
reset (`tools/measurements/s3_audit`), and the simulator reads the same in all but the 51 that `Esp32S3RegisterAuditTests`
lists with their reasons: times, counters, levels of open pins, touch readings, and internal states.

The board at hand, an Adafruit Feather ESP32-S3 TFT, runs Arduino sketches that print to its USB Serial/JTAG console,
and no measurement below needs wiring. Every entry changes what some program can see. S3-6, S3-7, S3-9, and
S3-11 let a program run in the simulator that fails or behaves differently on the chip. Measurable on the Feather: S3-1,
S3-6, S3-7, S3-10, and S3-11, each with a proposed
measurement; the others follow from the manual and the headers.

- **S3-1. Core timing.** The cores follow a Feather's measured cycles, with what is left in S3-27. An interrupt is taken at the
  next instruction boundary (the hardware's entry latency is unverified). The two cores run together
  (`XtensaCorePair`): their loads, stores, and register accesses happen in the order of their cycles, and an interrupt from one reaches
  the other up to 16 cycles late when that one only computes. The peripherals see each register access at its cycle, and a round ends at the cycle
  a device has something due, so its interrupt comes then. `tools/measurements/s3_two_cores` prints how fast the cores hand a word, a lock, and an interrupt to each other. On the Feather all of it is
  slower than here: a word goes there and back in 27 cycles (16 to 19 here), 2000 turns of a lock take 53121 (40053), an interrupt is answered
  in 325 (255), 256 loads take 519 alone and 552 to 562 while the other core loads or adds (517 always), and a loop of additions in IRAM
  takes 1.5 times as long while both cores run it (no longer here). The rule is partly known (CoreContest and JumpContest, in the same folder): alone, all
  45 loops take the same cycles here as on the Feather; data never makes one core wait for the other, whatever block it is in; and code does
  only when both cores run it from the same 32 KB block of internal memory, mostly in fetching again after a jump, 0 to 2 cycles a turn by how the
  two loops' fetches fall. Code from flash through the cache was not measured. Not modeled yet: a model with one 4-byte fetch a cycle for
  the two cores gives all the loops alone, and from 16 to 35 of the 40 side by side.
- **S3-2. Processor Instruction Extensions (PIE).** All 217 EE instructions of chapter 1 (manual version 1.8, section
  1.8) and the compiler's LD.QR, ST.QR, and MV.QR are modeled on the ESP32-S3's cores, with the state of section 1.5:
  the eight QR registers, ACCX, QACC_H and QACC_L, SAR_BYTE, FFT_BIT_WIDTH, and UA_STATE (user registers 0 to 11 and
  13 to 18, the low word first in each), and GPIO_OUT (12). The encodings come from Espressif's toolchain, not the
  manual (`tools/gen_xtensa_pie.py`: the overlay's encode functions and objdump, checked over every 24-bit word of op0
  0 and 4 and a million random 32-bit words). Using that state with CPENABLE bit 3 clear takes Coprocessor3Disabled
  (cause 35), and EE.LDF and EE.STF, which move FR registers, take Coprocessor0Disabled with bit 0 clear, by the state
  lists of `tie.h` (the fast GPIO instructions use no coprocessor). Each instruction takes one cycle, and waits for
  the results of the one before as a Feather's do (S3-27). Each instruction gives a Feather ESP32-S3
  TFT's results for 4526 cases (`tools/measurements/s3_pie`), also where the manual is silent or differs: a shift by
  the product's or accumulator's width or more gives 0, EE.VSL.32 by 32 or more the largest or smallest word, the
  1-bit immediates of EE.SRS.ACCX and EE.SRCMB round by half of the whole register, EE.BITREV's FFT_BIT_WIDTH of 0 to
  2 means 8 to 10 bits, upd4 3 stores zeros, and LD.QR and ST.QR reach any address. LD.QR and ST.QR on flash and PSRAM
  were not tried. GPIO_OUT and GPIO_IN, the dedicated GPIO, are on the GPIO matrix for each core as on the Feather
  (`tools/measurements/s3_pad_logic`): a pin's level reaches GPIO_IN 5 cycles after GPIO_OUT's change, SYSTEM's
  DEDICATED_GPIO clock and reset bits do not stop it, and GPIO_SIGn_IN_SEL does not disconnect an input. ESP-DSP's ESP32-S3
  kernels (dsps_fft2r_sc16 and _fc32, dsps_fird_s16, dspi_dotprod_s16, dsps_dp_s8, dsps_dotprod_f32, dsps_add_s16, and
  dsps_mul_s16) give the results of its ANSI C versions (`tests/XtensaPrograms/esp_dsp`), dsps_fft2r_sc16 within 16
  (the largest difference is 9; ESP-DSP's own test allows 16 between its optimized and ANSI C FFTs); ESP-NN and TFLite
  have not been run.
- **S3-3. Debug module, breakpoints, and watchpoints.** A program's own breakpoints and watchpoints (IBREAKA, DBREAKA, and
  their controls), and ESP-IDF's watchpoint at the end of each task's stack, take the debug exception at the instruction
  where a Feather's do (`tools/measurements/s3_faults`). ICOUNT and ICOUNTLEVEL do not single-step. RER reads 0 and WER is
  ignored, so the debug module, TRAX, and the performance monitor (whose profiling interrupt, 11, never rises) are absent. A
  DBREAKC mask that is not a power of two's watches the bytes of its lowest zero bits only up to its highest (unverified).
  A debugger on the GDB server sets its breakpoints and watchpoints there instead (D6).

- **S3-4. Region protection, permission control, and bus errors.** Refused accesses take the causes a Feather's do
  (`tools/measurements/s3_faults`): the regions that ESP-IDF closes, an address with nothing there (loads give 0, stores do
  nothing, and code there is ILL), the instruction bus, which takes only whole aligned words, and parts of peripheral
  registers. Mode 15 of WITLB and WDTLB is the only one that refuses an access; the others are taken as full access
  (unverified, and none of them is in use). An unaligned 32-bit store to registers does nothing (unverified). A fetch from
  the data bus is reported by the cache a few instructions later on the Feather. The ROM's data at 0x3FF00000 to 0x3FF18BFF
  reads 0, since Espressif's ELF file does not hold it. The permission control registers (SENSITIVE at 0x600C1000, Table
  4.3-3's PMS registers) are storage, so their limits on IRAM, DRAM, the peripherals, the cache, and DMA never block an
  access, the PMS interrupt sources (84 to 93) never rise, and 20 of the registers read other values at reset than the header
  gives (0 for each EDMA_PMS register, where the header gives 0xF, for example). The World Controller (0x600D0000 to
  0x600D0FFF, Table 4.3-3) reads 0, as on the Feather, and does nothing.

- **S3-5. Floating point unit.** Every instruction gives the results and FSR flags of a Feather ESP32-S3 TFT, the steps of
  the division and square root sequences too (`tools/measurements/s3_float`). Left: what FCR's enable bits (2 to 6) do was not
  tried, and here they do nothing. The classic ESP32's LX6 cores follow the same rules, unmeasured there.
- **S3-6. Clocks.** The CPU and APB clocks follow SYSTEM_SYSCLK_CONF and SYSTEM_CPU_PER_CONF (Tables 7.2-2 and 7.2-4),
  and a sketch that selects 240, 160, 80, 40, 20, and 10 MHz (`tests/Sketches/CpuSpeeds`) counts the cycles each gives,
  as a real Feather does (`tools/measurements/cpu_speeds`). Left: a peripheral that takes another clock than APB (the
  crystal, or the PLL's 160 MHz) slows with APB when the CPU leaves the PLL, except a UART, I2C controller, or LEDC; an APB
  clock that does not divide 240 MHz (the RC oscillator's) is rounded; the system timer's 16 MHz is fixed. The RTC slow
  clock follows RTC_CNTL's choice, with RC_SLOW_CLK at its nominal 136 kHz (section 7.2.3); a Feather's own start-up
  calibration found 141.9 kHz, and the oscillator's spread and drift are not modeled. No board has a 32 kHz crystal, so
  that clock never runs. The timer groups' RTC calibration takes the time of the cycles it counts. Without its clock
  (SYSTEM_PERIP_CLK_EN0 and 1) a peripheral's registers keep their values and take no writes, SHA's and those of an RSA
  without power for its memory read 0, and the timer groups' timers and watchdogs stand, as on a Feather, whose LEDC
  timers and system timer go on (`tools/measurements/s3_clock_gates`). What the other peripherals do with work under way
  when their clock stops is not measured; here they finish it. HMAC, the digital signature, and USB-OTG ignore their
  clock bits.
- **S3-7. Resets, SYSTEM, and the boot mode.** A CPU reset (RTC_CNTL_SW_PROCPU_RST, and the CPU reset
  stage of a timer group watchdog or of the RTC watchdog) leaves the peripherals and the memory as they are, as on a
  Feather (tools/measurements/s3_sleep), but it resets both cores, where section 7.1.3's resets only its own, whatever
  RTC_CNTL_WDT_PROCPU_RESET_EN and APPCPU_RESET_EN say; RTC_CNTL_SW_APPCPU_RST does nothing.
  SYSTEM_PERIP_RST_EN0 and 1 reset the UARTs, I2S0 and 1, SPI2 and
  3, I2C0 and 1, UHCI0, the RMT, PCNT, LEDC, the timer groups, MCPWM0 and 1, TWAI, USB-OTG, the SAR ADCs' digital controller,
  the GDMA, and LCD_CAM at the moment their bit is set, to the values a Feather's have; a peripheral held in reset still takes
  writes, and the system timer, AES, SHA, RSA, and the SD/MMC host keep their registers. The RTC fast memory's checksum
  is as measured on a XIAO ESP32C3 (tools/measurements/esp_rtc_crc), not on an S3. GPIO_STRAP samples GPIO0 and GPIO46 when the ROM first
  reads it after a power-on reset or an RTC watchdog's, and the ROM then waits for a download as the chip's does; GPIO3 and
  GPIO45 (the JTAG source and the flash's voltage) are not sampled. Nothing sends the ROM a program, and the USB
  Serial/JTAG controller's RTS and DTR controls (Table 33.3-2) neither reset the chip nor set the download flag.
- **S3-8. Interrupt matrix.** The sources the simulator raises are UHCI0, GPIO (16), SPI2, SPI3, LCD_CAM, I2S0, I2S1,
  the three UARTs, the SD/MMC host, MCPWM0, MCPWM1, LEDC, TWAI, USB-OTG, RTC_CORE, RMT, PCNT, I2C0, I2C1, the timer
  groups' timers and watchdogs, the system timer's three targets, the ten GDMA channel halves, the cache's three, RSA, AES, SHA, the four
  FROM_CPU interrupts, and USB Serial/JTAG. The other sources in ESP-IDF's `interrupts.h` never rise: the radios',
  I2C_MASTER, and SDIO's (0 to 13), UHCI1 (15), GPIO_NMI and the second GPIO pair (17 to 19), SPI1 (20),
  SPI2_DMA and SPI3_DMA (44 and 45), WDT (47), TIMER1 and TIMER2 (48 and 49), SPI_MEM_REJECT_CACHE and
  the cache preload and sync sources (60 to 64), ASSIST_DEBUG (83), the permission
  sources (84 to 93), PERI_BACKUP (97), and DMA_EXTMEM_REJECT (98). Each map register reads 6 until a
  program sets it, as a Feather's do, where the header gives 16 (both are internal CPU interrupts, so neither routes a source).
- **S3-9. Cache and MMU.** An access while a cache or the core's bus to it is off, an access through an invalid MMU entry,
  and a store to flash raise CACHE_COREn_ACS or CACHE_IA, which ESP-IDF reports as its three cache errors
  (`tests/Sketches/CacheErrors`, checked against the messages that ESP-IDF's own tests expect of a chip, not on a board). What the
  refused load gives is unverified (0 here), and so is what a refused fetch executes when the interrupt is off (an illegal
  instruction here); a store that SYSCON_FLASH_ACEn_ATTR allows fails at once, not when its line is written back. Left: a
  frozen cache answers as before; data written to the flash through SPI1 is visible through the MMU at once, without the
  invalidation the chip needs, and writes to PSRAM need no writeback, since the caches hold no bytes. EXTMEM's operations
  (invalidate, clean, writeback, preload, autoload, lock, and sync) report done at once and act only on the caches' timing; the
  sync, preload, and occupy faults and the access counters' interrupts never rise; IBUS_REJECT, which follows permissions,
  never rises; and the tag memories (ITAG at 0x600C6000, DTAG at 0x600C8000; `soc.h`) are storage. The parts of SRAM0 and
  SRAM2 that section 4.3.2 lets serve as the ICache (16 or 32 KB) and the DCache (32 or 64 KB) stay ordinary RAM whatever
  EXTMEM's cache sizes.
- **S3-10. SPI memory controllers, flash, and PSRAM.** The flash's erases and programs need the write-enable latch and take
  the times measured on a Feather ESP32-S3 TFT (`tools/measurements/flash_times`), with WIP set; SPI1's command bit stays set
  for the transaction's clocks (SPI_MEM_CLOCK, the dummy cycles, and the number of lines). Boards differ widely: 4 KB is
  erased in 16 ms on the Feather, in 15 on a XIAO ESP32C3, and in 26 on an ESP32-C6 board, or 1.8, 1.7, and 26 ms when it was
  blank. Each time is the same at every erase, where the chips' vary by some 15 %; a status register write takes no
  time; what a busy flash returns to the cache is its data; and a reset of the ESP32 ends an erase. The flash answers the
  Feather's JEDEC ID on every ESP32-S3 board; erase suspend (SPI_MEM_FLASH_SUS_CTRL) and the DDR modes are ignored. The PSRAM answers the AP Memory quad commands and the
  octal commands ESP-IDF's octal driver sends (mode register read and write, sync read and write) with no timing (MSPI
  timing tuning passes whatever delays it tries); the octal mode registers other than MR2's density (MR0's latency and
  drive strength, MR8's burst length) are storage, and a 2 MB array keeps MR2's reset density of 8 MB, which only an
  octal driver would read. Flash encryption is not modeled (the external memory encryption block at 0x600CC000,
  `soc.h`, and SYSTEM_EXTERNAL_DEVICE_ENCRYPT_DECRYPT_CONTROL are storage): an encrypted image is read as stored.
  SPI_MEM_INT_RAW stays 0, and RD_STATUS reads 0x200 (the flash's QE bit) where a Feather's reads 0.
- **S3-11. RTC_CNTL: sleep, power, and the low-power watchdogs.** Light sleep, deep sleep, and a restart take a
  Feather's times within 3 % (tools/measurements/s3_sleep; light sleeps of 100 and 500 ms end 174 to 191 us late, where
  a Feather's end 129 to 142 us late), but for a light sleep of 10 ms, which returned
  after 1.6 ms both times on the Feather, for a reason not found, and does so only the first time here. The internal SRAM loses its contents in deep
  sleep; which bits a chip's keeps for a while is its own, and here every bit is lost at once. GPIO outputs keep driving
  through light and deep sleep, and pad hold (RTC_CNTL_DIG_PAD_HOLD, RTC_IO's hold bits, and each pad's sleep configuration) is not modeled.
  A UART's edges wake a light sleep, and a sleep whose wakeup is there already is refused, as a XIAO ESP32C3 does
  (tools/measurements/c3_c6_sleep), unmeasured on the ESP32-S3; the radios' wakeups are not modeled. The power control registers (RTC_CNTL_PWC and DIG_PWC apart from
  PD_EN and DG_WRAP_PD_EN, DIG_ISO, ANA_CONF, and the regulator), the brown-out detector (RTC_CNTL_BROWN_OUT), the super
  watchdog (section 13.3: a timeout slightly under one second; SWD_CONF and SWD_WPROTECT are storage), and the XTAL32K
  watchdog (chapter 14) are storage. The flash boot protection of
  section 13.2.2.4, which enables the RWDT and timer group 0's MWDT at a flash boot, is not modeled.
- **S3-12. Timer groups and the system timer.** The MWDT's flash boot mode is not modeled (S3-11), and
  its CPU reset stage resets both cores (S3-7). The dividers, alarms, prescalers, watchdog stages, and system timer comparators
  act as a Feather's did (`tools/measurements/s3_timers`), and the ESP32-S2's, C3's, C6's, and ESP32's timer groups, and the
  C3's and C6's system timers, follow them unmeasured. A watchdog none of whose stages acts goes round them on the chip, so
  the one it is in when an action is set varies; here it is the one after the last that ended. What a stage 0 of 0 ticks
  does when the watchdog is turned on was not tried (it ends after a tick here).
- **S3-13. GPIO, IO_MUX, and RTC IO.** Of the output signals GPIO_FUNCn_OUT_SEL routes to a pin, GPIO_OUT (or the RTC IO
  output), the LEDC channels, the UARTs' TXD, and I2C0's and I2C1's SCL and SDA drive it, and U0TXD also reaches GPIO43
  through its IO MUX function 0 (U0RXD is read from GPIO44 the same way). GPIO_IN and a peripheral's input signal read
  these levels, and while something listens to the pin their edges reach it, each at its own time: the pin's interrupt,
  PCNT, the RMT receivers, and MCPWM capture (`Gpio.Edges.cs`). A UART's RXD and I2C's SDA are read when the
  peripherals' time moves (every 64 to 512 CPU cycles, 2.1 us at most), so a UART above about 1 Mbaud can miss a start bit. GPIO_OUT's own edges reach the listeners at the time of the round in which the program made them.
  SPI's, MCPWM's, the RMT's transmitters', I2S's (but for its MCLK and PDM lines), and the sigma-delta modulator's outputs
  drive their pins too. A signal whose peripheral is not modeled has the level and output enable that a Feather ESP32-S3 TFT
  has with nothing in use, and so do the pins' other IO MUX functions (`tools/measurements/s3_pad_logic`); SPI2's and SPI3's
  data and chip select lines differ until their first transaction, signals 1 and 3 move with the flash, and CLK_OUT1 to 3 give
  no clock. The output and enable inversions, FUN_IE (a pin whose input is off reads 0), both pulls at once (0), the pad holds
  of RTC_CNTL, level interrupts (GPIO_STATUS latches them), and GPIO_PINn's enables of the CPU, NMI, and CPUSDIO interrupts
  are the Feather's. The modulator has the chip's density of high bits (within 1 in 256), not its order of bits. GPIO_IN read
  LEDC's wave on its pin and UART1's TX bits (tools/measurements/s3_pads). The pads start as that board's
  did at the start of an Arduino sketch (IO_MUX_GPIOn, `Esp32S3Peripherals.IoMuxAtStart`), and a pin with no pull, no
  driver, and no outside level reads low, as its header pins did. The sleep fields and FILTER_EN do nothing.  A Feather
  ESP32-S3 TFT and a XIAO ESP32C3 counted and timed their own waves as the simulator does (tests/Sketches/SignalLoop,
  tools/measurements/signal_loop): 100 edges at 1 kHz; at 100 kHz for 100 ms 9995 by PCNT and 10004 interrupts (10000 and
  10001 in the simulator); at 1 MHz for 10 ms 9989 (9999); 80 of UART1's; and the same periods and high times by the RMT, but for
  a high time of 3 ticks of 100 ns on the Feather at 1 MHz, where the simulator and the XIAO have 2 (a quarter of the period is 2.5).
- **S3-14. UART.** The UARTs send and receive bit by bit at their baud rate, through the GPIO matrix or UART0's IO MUX
  pins, with parity, frame, and break errors from the line. A Feather ESP32-S3 TFT and the simulator gave the same
  pins, registers, and data for UART1 at 9600 and 115200 baud reading its own TX back (tools/measurements/feather_bus);
  ten bytes and a flush took 35 us longer on the board at both rates, time the program spends outside the UART. Bytes a
  board's window sends (`SendSerial`) still arrive at once. The FIFOs' sizes and overflow, a break,
  baud rate detection, hardware and software flow control, AT command detection, and the glitch filter follow a Feather
  ESP32-S3 TFT (`tools/measurements/s3_uart`); there, TX_IDLE_NUM made no gap between frames. The ESP32-C3's UARTs work the same
  way, unmeasured. Left: the board sent two XONs in the one
  measurement that set SW_FLOW_CON_EN and FORCE_XON in the same write (the simulator sends one, as the board did when
  SW_FLOW_CON_EN came first), and whether that is the reason was not tried; FIFOs larger than 128 bytes do not run into the next UART's part of the
  shared RAM; the receiver sees the line's edges to within one turn of the CPU, so at 1,000,000 baud a pulse can measure 16 of
  its 80 clock cycles short in LOWPULSE and its neighbors, and a pulse within 21 of those cycles of GLITCH_FILT can pass or
  not where a Feather's does the other. RS485 (DTR as the driver's enable, the delay
  bits, the wait for the receiver, and the clash) and IrDA are as a XIAO ESP32C3 and an ESP32-C6 showed
  (`tools/measurements/c3_c6_rs485`), taken to be the ESP32-S3's too. There, DTR also fell for 0.2 us between two frames on the
  XIAO with RS485TX_RX_EN and both delay bits, which the simulator leaves out; RS485_TX_DLY_NUM did nothing; and nothing raised
  RS485_PARITY_ERR or RS485_FRM_ERR: a disturbed line raised the plain PARITY_ERR and BRK_DET, as here.
  Until a program routes pins to UART2, its RXD and CTSN read high, where a Feather's read
  low, so that its receiver sees a break after a reset.
- **S3-15. USB Serial/JTAG.** Packets take the time that a Feather's did on a computer's port (`tools/measurements/s3_usb`: 9 us
  and 0.71 us a byte), a full buffer leaves by itself, bytes written while a packet is on its way are lost, and the endpoints'
  status registers read as the Feather's. The simulated computer always has the port open; with it closed (`PortOpen`, which
  only the tests use) the first packet stays and the endpoint is full, as on the Feather, whose Arduino core then drops what a
  sketch prints. The JTAG endpoints and the JTAG command processor (sections 33.3.4 to 33.3.8) are not modeled (a debugger
  uses the GDB server), nor are the RTS and DTR controls (S3-7). The host's bus reset never sets
  USB_BUS_RESET (INT_RAW bit 9), as it is on a Feather, and OUT_EP0_ST reads 0. The ESP32-C3's and C6's controllers use the
  same times, unmeasured.
- **S3-16. SPI2 and SPI3.** As masters they have a Feather ESP32-S3 TFT's lines (`tools/measurements/s3_spi`): the four clock
  modes, CLKCNT_H and CLKCNT_L's duty cycle, chip select's setup and hold and the clock cycle that a transaction lasts after it,
  CS_KEEP_ACTIVE, the bit orders, dual and quad phases, the lines' idle levels (D_POL and the like), and which lines
  are let go in each phase. Data one bit longer than whole bytes (8n + 1 bits) goes out with a last bit that is often wrong
  on the board, by no rule that was found; the simulator sends the right one. Not modeled: segmented transfers, DTR and octal
  phases, DIN_MODE's and DOUT_MODE's delays, and SPI3 differing from SPI2. The ESP32-C3's and C6's SPI2 use the same rules as
  masters, unmeasured there.
  As slaves (`GpSpi.Slave.cs`) they do edge by edge what SPI2 did on a Feather ESP32-S3 TFT, a XIAO ESP32C3, and an ESP32-C6
  (`tools/measurements/esp_spi_device`): full duplex in the four modes, armed or not, the 8 bytes fetched ahead, lengths that are not
  whole bytes, half duplex with its commands on one, two, and four lines, and DMA under ESP-IDF's spi_slave and spi_slave_hd drivers.
  Two boards in a design exchange 1 to 200 bytes in every mode up to 20 MHz (`tests/Sketches/SpiBoards`). Left out: after a transaction of
  a single bit the ESP32-C3 sends what the buffer held before that bit; and the ESP32-S3 raises DMA_INFIFO_FULL_ERR only at the end of a transaction
  with 4 bytes too many, the simulator with the second of them. Not measured: the time from a clock edge to MISO's change (none here, so a master
  too fast for a real slave still reads it), a slave's segmented configuration, and SPI_SLAVE's lengths without their enables. A slave of
  these chips answers another board's clock at once; a Pico's or a classic ESP32's answers in its board's turn, so a fast
  master on another board may read it late (not tried).
- **S3-17. I2C, I2S, TWAI, LCD_CAM, and the SD/MMC host.** SPI2 and SPI3 are in S3-16. As slaves I2C0 and I2C1 do what a Feather ESP32-S3 TFT's I2C0 did
  (`tools/measurements/s3_i2c_slave`): 7-bit and 10-bit addresses, the general call, the registers after each edge, the
  FIFOs' ends, and SCL held low for each cause. Left there: with FIFO_ADDR_CFG_EN the bytes go to and come from the
  memory as on the board, but FIFO_ST and the memory's own registers read other values there, by no rule that was found.
  With an RP2040 board as its master over a cable, the Feather running Arduino's Wire as a slave answered without a
  fault from 50 to 530 kHz (SCL low for 1.13 us), and from 540 kHz (1.11 us) took its own acknowledgment for a START,
  since its SDA_HOLD_TIME puts SDA's change after SCL has risen; the slave here has the same limit by the same rule, but
  without a rise time on SCL, and what the controller does after such a fault (it holds SDA, and a stale byte comes
  first in later reads until the chip is reset) was not compared. As masters they do what the same board showed
  (`tools/measurements/s3_i2c`): a stretched SCL, lines that stay low or high, the time-outs TO and SCL_ST_TIME_OUT, the
  bus clear (only a STOP), arbitration, and the FIFOs' ends. Left there: SCL_MAIN_ST_TIME_OUT rose in one stuck
  transaction and not in others, unexplained; a transaction right after a stuck one began with some of its flags,
  commands, and data though the program had reset the controller; and at the program's first `Wire.begin` the calls went
  on failing after a time-out until the next `begin`, where at its second they worked as soon as the line was free, as
  they always do here. The filters (FILTER_CFG) are a fixed delay of 10 cycles. SCL and SDA are driven and read bit by
  bit through the GPIO matrix, but a device the board model attaches (`AddI2cDevice`: the fuel gauge and the window's
  sensors) sees every transaction whatever pins the program routes. Reads of the fuel gauge at 100 and 400 kHz had the
  same timing registers and data on a Feather ESP32-S3 TFT, and took 12 to 24 us longer there
  (tools/measurements/feather_bus), time the program spends outside the controller. The I2S controllers' lines are on
  the pins in the standard and TDM modes, as a Feather's were (tools/measurements/motor_and_sound), and so are the
  master clock and I2S0's PDM lines (tools/measurements/s3_pdm). Of PDM, the order of the transmitter's ones is this
  model's own second-order modulator's (their density is the board's), TX_PDM_PRESCALE and the dither have no effect,
  the receiver's first samples after its start differ (its filter was found from the settled values and the tail of a
  step), the receiver's clock is taken to be high for 3 of 8 master clocks as the transmitter's was, and that share was
  measured at a bit clock divider of 8 only. When the data changes between the PDM clock's edges, and the raw modes (words sent and
  received without the converters), are as a Feather ESP32-S3 TFT, a XIAO ESP32C3, and an ESP32-C6 had them (`tools/measurements/c3_c6_pads_and_sound`);
  at 1 MHz, a raw receiver's second slot was a clock late on the latter two when it took the transmitter's own line, which it is not here. As slaves (`I2s.Device.cs`) the two halves
  follow the bit clock and word select on their pins, and send and take the bits that a XIAO ESP32C3 and an ESP32-C6 did, which were the same
  (`tools/measurements/esp_i2s_device`): the Philips, MSB, and PCM formats, 8 to 32 bits, a controller whose slots are longer or shorter than the
  program's, and clocks before the first frame. The ESP32-S3 is taken to act as they do. Not measured: a slave in the TDM mode with more than two
  slots, and at clocks near its limit; a slave does nothing in the PDM modes. TWAI sends and hears each bit on its TX and RX signals (`Twai` and `CanProtocol`, for the S3, the
  classic ESP32, the C3, and the C6), and does what a XIAO ESP32C3 and an ESP32-C6 did in 60 cases of good and
  disturbed frames (`tools/measurements/can_lines`); the S3 and the classic ESP32 are taken to act as the C3. Left
  there: CLKOUT and the C6's STANDBY signal, the wake-up of ESP-IDF's sleep, writes to the frame registers while a
  frame waits, the faults of the classic ESP32 that ESP-IDF works around (TWAI_ERRATA_FIX_*: bus-off recovery, a lost
  transmit interrupt, a corrupted receive buffer), and the BasicCAN mode that the classic CLOCK_DIVIDER's bit 7 leaves.
  LCD_CAM drives its LCD lines and takes its camera's a clock at a time, as a Feather did (`tools/measurements/s3_lcd_cam`):
  the phases and blanks of i80 mode, RGB frames, the bit and byte orders, the delay modes, the converters to the last
  bit, and the camera's frames, lines, VSYNC filter, and descriptors. Two of the camera's bits act on each other's
  signal on the chip and here: CAM_DE_INV inverts VSYNC, and CAM_VSYNC_INV inverts DE. A transaction of data alone,
  without a command, dummy, or setup cycle, has 00 in its first cycle. Left there: on the board only the first 16
  converted bytes of an i80 transaction came out, then 00, where here all come; with LCD_CK_OUT_EDGE and
  LCD_CK_IDLE_EDGE together the first clock pulse was missing and the clock rested low. Not measured: 16 data lines with
  a converter, LCD_BYTE_ORDER with 8 lines, HSYNC's part in the line interrupt with CAM_VH_DE_MODE_EN, and the start's
  delay at other clocks. LCD_UPDATE and CAM_UPDATE are not waited for: a setting acts when it is written. The SD/MMC host's commands,
  blocks, FIFO, and DMA take the clocks that a Feather's did (`tools/measurements/s3_sd_host`), at 200 kHz with the CPU
  playing the card. Left there: its lines are not on the pins, so a card must be put in the board's slot
  (`InsertSdCard`), and never answers wrongly; a card's access and programming times are usual figures, not measured;
  the card's clock never stops between commands in low-power mode; IDSTS's state is only roughly the chip's; and how
  the chip spaces the blocks of a longer write, times out a starved FIFO, and ends a transfer that CMD12 stops was not
  measured.
- **S3-18. LEDC, RMT, MCPWM, PCNT, and the sigma-delta modulator.** The sigma-delta modulator drives its pins (S3-13); it
  and LEDC also report a frequency and a duty cycle. The RMT's transmitters drive their pins with their
  symbols and the carrier (between frames too without CARRIER_EFF_EN), and report a finished
  frame as WS2812 bits to a board's own NeoPixel. The RMT's group clock with its fraction, a DIV_CNT of 0 (256), the receive
  filter, the carrier, and PCNT's glitch filter are as a Feather's (tools/measurements/s3_rmt_pcnt). A symbol shorter than the
  manual allows is not: there a pulse and a gap of 4 to 8 APB cycles each went out twice, and a pulse of 1 was received as an
  end. The RMT's DMA
  connection (`soc_caps.h`: SOC_RMT_SUPPORT_DMA) is not modeled. MCPWM drives its pins
  edge by edge, with its shadow registers, dead time, synchronization, and software forces, as a Feather's did
  (tools/measurements/motor_and_sound); the order of events at one count and the dead time's output swaps (S6 and S7) come from
  the header's descriptions alone. Its
  carrier and fault handler are as a Feather's (tools/measurements/s3_pwm_faults); whether a cycle-by-cycle action raises its
  interrupt again each time it is renewed under a lasting fault was not measured (here it does).
- **S3-19. ADC, touch sensor, and temperature sensor.** Conversions that a program starts take a Feather's time by
  SAR_CLK_DIV (`tools/measurements/s3_analog_times`: `analogRead()` 48 us there and 45 here), and are exact, as the
  reference says; the digital controller's keep its sample rate. `temperatureRead()` took 9 us there and takes 5 here. The
  digital controller's filters, monitors, and interrupt follow a XIAO ESP32C3's and an ESP32-C6's (E1), unmeasured on the S3.
  The touch sensor's scan times and filters are a Feather's (`tools/measurements/s3_touch`), scan by scan, and so is the
  reading of all ones before a pad's first measurement, by which CircuitPython 10.3.2's first `TouchIn` after power-on always
  reads True. One, two, and three `TouchIn`s at once, made one after another, read and time the same on both. Of the active
  threshold's hysteresis only a range was found (1.02 to 1.18 times the threshold with config3 at 2; 1.06 here). What a
  finger adds to a reading was not measured (5,000 here), the readings do not vary from scan to scan, and GPIO13's on
  the Feather is read, where the board's red LED kept the measurement from ending and stopped every scan it was in. The
  denoise channel, the approach and waterproof modes, and the timeout are not modeled. In a design, what a wire or a part on a
  touch pin adds to its reading is not modeled either. The temperature sensor reads the set temperature at once.
- **S3-20. GDMA and the cryptographic accelerators.** AES, SHA, and RSA take a Feather's times
  (`tools/measurements/s3_engine_times`), by the block or by DMA, within a turn of the cores (64 cycles) or 2 %, and so
  do copies from memory to memory (MEM_TRANS_EN), whose first 32 bytes took up to 90 cycles longer there. The result and
  the DMA's IN interrupts come at the end; the OUT channel's come at the start, where the board's came in between. The
  engines' clock is taken as twice APB, which is so while the CPU runs from the PLL. Other DMA transfers take no time of
  their own, and channels never wait for each other or for the cores: the priorities, the weights, the external memory
  block size, and the FIFO status are not modeled. RSA's memory is ready at once, where it took about 250 cycles the
  first time its power came on. HMAC and the digital signature finish at once.
- **S3-21. Random number generator.** RNG_DATA_REG (0x6003507C) returns a xorshift
  sequence that starts from another state at every run and reset. Sections 25.3 and 25.4 give true
  random numbers from thermal noise and clock mismatch while the SAR ADC, the high-speed ADC, or RC_FAST_CLK runs, and
  pseudo-random numbers otherwise. The read rates that section 25.3 recommends (500 kHz with the SAR ADC, 5 MHz with the
  high-speed ADC) do not apply.
- **S3-22. eFuse.** The write-disable and read-disable bits and the Reed-Solomon check values are not enforced, a
  program command burns at once, and the timing registers are not read. The factory values are the model's, not a
  module's: the MAC address 7C:DF:A1:00:00:01 unless the board gives one, a Feather's chip revision (0.2), flash,
  and PSRAM, and fixed calibration fields. The control registers start at the header's
  values, but for STATUS and READ_DONE, which are a XIAO ESP32C3's and an ESP32-C6's (their controllers start as read from the chips).
- **S3-23. ULP coprocessors and the RTC I2C controller.** The ULP-FSM's instruction times follow ESP-IDF's guide, its
  ADC, temperature sensor, and I2C instructions take fixed times, and the ULP-RISC-V's times are fitted to two
  measurements (the reference). The RTC fast clock is a fixed 17.5 MHz, whatever RTC_CNTL's RC_FAST_CLK tuning.
- **S3-24. Blocks with no model.** The Wi-Fi radio answers only what ESP-IDF's driver waits for at start-up (the
  reference's Wi-Fi entry), and Bluetooth is modeled at the controller's functions (S3-26), not its radio. These blocks are register memory: the SDIO slave (HINF at 0x6000B000,
  SLC at 0x60018000, and SLCHOST at 0x60015000), APB_CTRL (SYSCON, 0x60026000: the flash and SRAM access attributes,
  CLK_OUT_EN, SPI_MEM_ECC_CTRL, and the retention controls), PERI_BACKUP (0x6002A000, which saves peripheral registers in light sleep), and Assist Debug (0x600CE000: the
  stack pointer and memory region monitors and PC logging). USB_WRAP (0x60039000) acts only through OTG_CONF's PHY_SEL. The USB-OTG controller has no host mode. Table 4.3-3 lists the RTC slow memory at 0x60021000 to
  0x60022FFF as well as at 0x50000000; here 0x60021000 to 0x60022FFF is register memory, separate from the memory at
  0x50000000, that takes only 32-bit accesses.
- **S3-25. Arduino Nano ESP32.** `ArduinoNanoEsp32` takes its pin map from the arduino-esp32 core's variant (3.3.12:
  pins_arduino.h and io_pin_remap.cpp), its headers from Arduino's ABX00083 datasheet (JP1 and JP2) and full pinout (B0
  on GPIO46, B1 on GPIO0), its memory from the datasheet and u-blox's NORA-W10 data sheet (16 MB of quad SPI flash; the
  NORA-W106-10B's ESP32-S3R8 with 8 MB of octal PSRAM), and its RGB LED's polarity from variant.cpp (which turns the
  colors off by driving the pins high) and Arduino's support article on boards with swapped green and blue pins (LOW
  turns a color on). No board is at hand to compare it with. Not checked or not modeled:
  - Arduino builds for the board (esp32:esp32:nano_nora, core 3.3.12, default options) run on the breadboard: the QIO
    bootloader with OPI PSRAM, variant.cpp's fade of about 0.9 s before setup(), and Serial over TinyUSB. None has been
    run in the board's own window.
  - DFU and the double tap: nothing on the computer's side speaks DFU, so a DFU upload (the IDE's default for the board)
    has no counterpart; a program is loaded from its files. Two presses of RESET within the start-up fade are detected, as
    on the board, and the sketch switches to the factory (recovery) partition. Arduino ships a program there, but a sketch
    build does not contain it, so the bootloader finds none ("image at 0xf70000 has invalid magic byte") and the chip
    restarts over and over until the design is run again.
  - B1 low at a reset starts the ROM's download mode, but nothing sends it a program; GPIO45's strapping role is not modeled.
  - The boards Arduino's support article describes, whose RGB LED has green and blue swapped, are not modeled.
- **S3-26. Bluetooth LE.** `BleController` stands in for Espressif's controller. Phones reach a board through the
  computer's own Bluetooth (`BluetoothGateway`), which on a Windows 11 PC gave a phone a CircuitPython program's service: reads, notifications, a write, and
  advertising again after it left; pairing was not tried there. What it asks of Windows has
  (`tools/windows_bluetooth_check`, on a Windows 11 PC): every service tried was allowed but Generic Access, Generic Attribute, and
  Device Information; a phone read, wrote, and was notified; it saw the computer's name; and advertising was reported Aborted
  without an error before it started. Left there: one board at a time; the
  computer's limits on names, advertising data, and services (docs/reference/breadboard.md); pairing with a passkey or a bond, and what needs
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
  (`CircuitSimulation.Memories`), but not once the design or the app is closed. A CircuitPython program's drive starts
  each run as the program's folder has it, with the files that the last run wrote. Left: a phone that remembers a board whose memory was
  erased must forget it first, as with a real board (an ESP32-C6 waits 30 s and gives up, with a real XIAO as with a simulated one).
- **S3-27. Instruction and cache times.** The cores follow a Feather ESP32-S3 TFT's cycles (`tools/measurements/s3_cycles`).
  Approximate: which line a full cache set gives up (the oldest here); a miss's time, which is that of a flash and a PSRAM
  with four data lines at 80 MHz whatever the program sets, and has no wait for the other core's miss; loads of data through
  the instruction bus; division between the quotient sizes measured; a jump to the very next instruction, taken to last as long as
  any other. The vector instructions wait for each other as measured (`tools/measurements/s3_vector_times`); EE.VSUBS and the additions
  and subtractions that also load or store, directly before EE.SRCMB or a multiplying FFT instruction, are taken to act as EE.VADDS
  does. Not modeled: the caches' preload and lock, and the cores' waits for each other at the SRAM: they arise only when both
  use one block of it (256 bytes apart, not 4096) at the same word of 16 bytes, or with a vector access, and then 64 accesses in
  a row take about 105 cycles in place of 64; a copy by the DMA costs the cores a cycle in 64. The ESP32's and
  ESP32-S2's cores run an instruction a cycle; they were not measured.
- **S3-28. Floating pins.** A pin that nothing drives any more reads high for 45 ms if it was high, then low. On a real
  Feather six pins held 7 to 114 ms (`tools/measurements/floating_pins`), by the pin and what is wired to it. The C3's pins hold
  22 ms and the C6's 60 ms, where six pins of a XIAO held 7 to 240 ms and fourteen of a C6 board 5 to more than 300 ms.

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

The measurements below are for an ESP32-DevKitC-32E (an ESP32-WROOM-32E module with a USB serial bridge on UART0), which
is not at hand yet: it runs Arduino sketches that print to UART0, and none needs wiring. The simulator has no board of
this kind (ESP32-20), so a sketch built for it runs on the `Esp32` chip alone. Every entry changes what some program can
see. Programs that use ESP32-15's blocks without a model fail. No classic ESP32 has been measured. Measurable on the
DevKit: ESP32-1, ESP32-2, ESP32-3, ESP32-4, ESP32-7, ESP32-10, ESP32-11, ESP32-12, ESP32-14, ESP32-16, and ESP32-17,
each with a proposed measurement; the others follow from the manual and the headers.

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
  The DACs (`ClassicDac`) give GPIO25 and GPIO26 3.3 V times their code over 255 or their cosine generator's wave, which
  ADC2 converts on the same pin and `Esp32Peripherals.Dac.Volts` gives a board; no board or part uses it yet, a digital
  read of the pin does not see it, and the output's error near 0 V and 3.3 V, and the ADC turning a channel on are not
  modeled. That the wave starts at its top is unverified. The Hall sensor reads nothing. The digital controller
  (`ClassicSyscon`: APB_CTRL's SARADC registers) converts by its pattern tables for I2S0's receiver, as ESP-IDF's
  adc_continuous driver uses it, one result for each period of WS; the scan that SARADC_START starts,
  SARADC_MAX_MEAS_NUM, the conversion's time, and SARn_DIG_FORCE are not modeled. To measure: print `micros()` before
  and after `analogRead(36)` with nothing on the pin, where the simulator prints the same value twice; and print
  `touchRead(T0)` with and without a finger, and the `micros()` it takes, on the DevKit.
- **ESP32-2. Sleep.** Light and deep sleep with the timer, EXT0, and EXT1 wakeups are modeled (`ClassicRtc`): the CPUs
  and the APB clock stop, the chip wakes after TIMER1's XTL_BUF_WAIT and CK8M_WAIT and 7 more slow clock cycles (as
  ESP-IDF's `esp_light_sleep_start` accounts for the hardware), and a deep sleep restarts the chip with reset cause 5
  (DEEPSLEEP_RESET) and the RTC domain kept. A GPIO at the level of its level interrupt with PIN_WAKEUP_ENABLE wakes a
  light sleep (not a deep sleep, as ESP-IDF's RTC_GPIO_TRIG_EN notes), and a touch measurement that raises the touch
  interrupt during a sleep wakes either, the wake delay counting from the measurement's end. The ULP and UART wakeups
  (section 9.3.10) and sleep rejection (9.3.11) are not modeled, so a program that sleeps on one of them sleeps on. A
  deep sleep loses the SRAM, and the RTC memories if RTC_CNTL_PWC powers them down; a power-on loses every memory. What
  a lost memory reads is a pseudorandom pattern here. RTC_MEM_CONF's CRC of the RTC fast memory, which ESP-IDF's deep
  sleep entry and the ROM's wake stub check both read, is a CRC-32 here; the chip's algorithm is unverified. ESP-IDF's
  classic_peripherals program measures 199,629 us of esp_timer time across a 200,000 us light sleep here. To measure:
  the same program on the DevKit, which prints that time and the ROM's `rst:0x5 (DEEPSLEEP_RESET)` after its deep sleep.
- **ESP32-3. Clocks.** The CPU and APB clocks follow RTC_CNTL_CLK_CONF's SOC_CLK_SEL (the PLL, the crystal, or the 8 MHz
  RC clock) with DPORT_CPU_PER_CONF's CPUPERIOD_SEL or SYSCON's divider, the RTC slow clock ANA_CLK_RTC_SEL, and
  REF_TICK the source's own divider in SYSCON (Table 7.2-5). LEDC, the LACT timer, and the RMT count REF_TICK, and the
  UARTs count it or the APB clock by TICK_REF_ALWAYS_ON. The RC clocks run at exactly 150 kHz, 8 MHz, and 31.25 kHz,
  where a chip's vary from part to part. The audio PLL (7.2.7) clocks I2S at its formula's frequency, at once when it
  has power, and SOC_CLK_SEL 3 is taken as the crystal. The crystal is 40 MHz whatever the module, a 32.768 kHz crystal
  is always there, and DPORT_PERIP_CLK_EN gates nothing. To measure: print `esp_clk_slowclk_cal_get()`, the slow clock
  period ESP-IDF measured at boot in microseconds times 2^19 (`esp_private/esp_clk.h`); the simulator prints about
  3495250 (150 kHz), and the chip's RC oscillator gives another value (its spread is unverified).
- **ESP32-4. Resets, DPORT, and the boot mode.** A software CPU reset, a watchdog's CPU reset stage, and DPORT's
  APPCPU_RESETTING restart one core and leave the peripherals; the other resets restart the chip, and those of the whole
  chip its RTC domain too. RTC_CNTL's software stalls, DPORT_PERIP_RST_EN and PERI_RST_EN (which reset a block and hold
  it), the flash boot protection of section 11.3.4, and GPIO_STRAP's sample at a whole-chip reset are modeled.
  Unverified: with an erased flash, which of rst:0x7 (timer group 0's watchdog) and rst:0x10 (the RTC's) comes first;
  and that a whole-chip reset ends a software stall. The ROM's download mode is entered with GPIO0 low, but no loader
  has been tried with it, and nothing drives EN or GPIO0 from a USB bridge's DTR and RTS. To measure: the boot messages
  of a DevKit with an erased flash, and with LEDC's clock enabled, LEDC_HSCH0_HPOINT (0x3FF59004) after a write and
  after DPORT_LEDC_RST is set and cleared (0 here).
- **ESP32-5. Interrupt matrix.** The sources the simulator raises are WIFI_MAC (0), the timer groups' level sources (14
  to 21), GPIO and GPIO_NMI (22 and 23), FROM_CPU 0 to 3 (24 to 27), SPI2 and SPI3 (30 and 31), I2S0 and I2S1 (32 and
  33), UART0 to UART2 (34 to 36), PWM0 and PWM1 (39 and 40), LEDC (43), TWAI (45), RTC_CORE (46), RMT (47), PCNT (48),
  I2C_EXT0 and I2C_EXT1 (49 and 50), the DMA of SPI2 and SPI3 (53 and 54), and the timers' and LACT timers' edge sources
  (58, 59, 61, 62, 63, and 65). The other sources in ESP-IDF's `interrupts.h` never rise: 1 to 13 (the radios, SLC, and
  UHCI), SPI0 and SPI1 (28 and 29), SDIO_HOST (37), ETH_MAC (38), PWM2 and PWM3 (41 and 42), EFUSE (44), RSA (51),
  SPI1's DMA (52), WDT, TIMER1, and TIMER2 (55 to 57), the watchdogs' edge sources (60 and 64), and MMU_IA, MPU_IA, and
  CACHE_IA (66 to 68). Section 8.3.4's NMI mask, which the PID controller asserts, is not modeled. A timer's interrupt
  follows its raw status and its CONFIG's LEVEL_INT_EN and EDGE_INT_EN whatever INT_ENA_TIMERS says, and the watchdog's
  follows INT_ENA whatever WDTCONFIG0's WDT_LEVEL_INT_EN says; which bits gate them on the chip is unverified (ESP-IDF's
  `timer_ll.h` and `mwdt_ll.h` set both). DPORT_PRO_DCACHE_DBUG0 and APP_DCACHE_DBUG0 read 0x80, the cache idle, as
  ESP-IDF waits for; the header's reset value is 0.
- **ESP32-6. Cache, MMU, and the memory map.** As S3-9: flash reads through the MMU go straight to the flash, so code
  and data in flash stay readable while DPORT_PRO_CACHE_CTRL's CACHE_ENABLE is clear, data written through SPI1 is
  visible at once, and the cache controls' flushes finish at once. Each CPU reads flash through its own MMU table, and
  SRAM1 is on both buses, its words reversed on the instruction bus. The APP CPU runs the PRO CPU's ROM code with its
  data 0x3F10 further on (`Esp32Bus.MakeAppRom`), since the ROM's ELF file has that data for both CPUs but only one's
  code; how the chip separates them is unverified. DPORT's BOOT_REMAP (section 3.3.2.1) is not modeled. External RAM
  (0x3F800000 to 0x3FBFFFFF, SOC_EXTRAM_DATA_LOW to HIGH) is not mapped, so a program built for a WROVER module with
  PSRAM finds none and an access there takes LoadProhibited or StoreProhibited. SRAM0's cache region (0x40070000 to
  0x4007FFFF) is RAM whatever the cache uses, and the 0x504 bytes below SRAM2 (from 0x3FFADAFC), which the rev 3 ROM's
  ELF file fills, are memory here (unverified on the chip). An access through an invalid MMU entry takes
  InstructionFetchError, LoadProhibited, or StoreProhibited; what the chip raises is unverified.
- **ESP32-7. SPI0, SPI1, and the flash.** As S3-10: SPI0 and SPI1 are the ESP32-S3's SPI memory engine with the classic
  offsets translated. The flash is busy for a W25Q32JV data sheet's typical times (45 ms for a sector, 150 ms for a 64
  KB block, 0.4 ms for a page) and SPI1's USR stays set for its clocks, but no classic board's flash has been timed. The
  JEDEC ID is the one the engine gives for its size. Flash encryption (SPI_ENCRYPT at 0x3FF5B000, chapter 17) is
  storage, so an encrypted image is read as stored. To measure: as S3-10, time `ESP.flashEraseSector()` on a sector no
  partition uses with `micros()`; the simulator gives 45.1 ms.
- **ESP32-8. RTC_CNTL and the RTC watchdog.** The RTC watchdog's stages, actions, and write protection are modeled,
  and WDT_PAUSE_IN_SLP stops it while the chip sleeps. The RTC_CORE interrupt rises only for the watchdog's interrupt
  stage and the sleep wakeup: the brown-out detector (section 9.3.5; RTC_CNTL_BROWN_OUT is storage) and the touch, SAR,
  and ULP interrupts never set. The regulators (9.3.2 to 9.3.4), the power gating (9.3.8) apart from DG_WRAP_PD_EN's
  choice of deep sleep, and the RTC_CNTL_STORE registers are storage (the store registers keep their values across
  resets other than power-on, as the RTC domain does). TIME_UPDATE reads TIME_VALID (bit 30) set at all times.
- **ESP32-9. Timer groups.** The two timers, the LACT timer (on REF_TICK or the APB clock by LACT_USE_REFTICK), the
  watchdog, and the slow clock calibration, which takes RTC_CALI_MAX cycles of the clock it measures, are modeled; the
  prescaler takes 0 as 65536 and 1 as 2 (section 10.2.1). LACT_RTC_ONLY does nothing. The watchdog's interrupt gating is
  ESP32-5's.
- **ESP32-10. GPIO, IO_MUX, and RTC IO.** A pad carries the signal that GPIO_FUNCn_OUT_SEL_CFG or its IO_MUX function
  gives it (`ClassicGpio.Edges.cs`: the UARTs' and SPI2's and SPI3's own pads), each edge at its own time: the UARTs'
  TXD, RTS, and DTR, I2C's SCL and SDA, SPI2's and SPI3's clocks, data, and chip selects, I2S's BCK, WS, and serial
  data, the RMT's symbols with their carrier, LEDC's and MCPWM's waves, and TWAI's bits. The UARTs, I2C, SPI, I2S, the
  RMT, PCNT, MCPWM, and TWAI read their inputs from the pads through GPIO_FUNCn_IN_SEL_CFG or IO_MUX. The other output
  signals are driven low. `ClassicGpio.PadChanged` tells a board of the edges on
  the pads in `FollowedPins`, with `EdgeAge`. `MksDlc32` still takes I2S0's frames, LEDC's frequency and duty, and the
  SD card's bytes from the models. The delay through the matrix is not modeled. The pads' reset states, the pulls in
  RTC_IO, the RTC GPIOs, and pad hold are modeled; the drive strength, the sleep fields (SLP_SEL, MCU_*), the RTC GPIOs'
  interrupts, and the sigma-delta modulators' outputs are not. A pad with no driver and no pull reads high. What an open
  or a held pad reads is unverified on a chip. To measure: `pinMode(4, INPUT_OUTPUT)`, `attachInterrupt(4, isr, CHANGE)`
  with an ISR that counts, toggle the pin 1,000 times with `digitalWrite`, and print the count: 999 here, since the
  first write was no change.
- **ESP32-11. UART.** UART0 to UART2 (`ClassicUart`) are the ESP32-S3's model with the classic registers: they send and
  receive bit by bit on their pads, with parity, frame, and break errors, the FIFOs' sizes from MEM_CONF, the receive
  timeout, RTS, CTS, DTR, and DSR, XON and XOFF, AT command detection, and baud rate detection, counting the APB clock
  or REF_TICK. RS485 works as the ESP32-C3's (S3-14), unmeasured. IrDA's receiver, UHCI, the wakeup from light sleep, and FIFOs that grow over one another in the shared memory
  (section 19.2) are not modeled, and TX_IDLE_NUM makes no gap between frames, as on the ESP32-S3 (S3-14). Taken from
  the ESP32-S3 or assumed, and unverified on a chip: MEM_TX_STATUS's fields (as MEM_RX_STATUS's), UART1's receive FIFO
  reset emptying UART2's too, the timeout's unit with REF_TICK, RXFIFO_FULL at the threshold itself, and an input that
  nothing is routed to reading high, and TXFIFO_EMPTY rising with an empty FIFO when its threshold is 0. To measure:
  with GPIO17 (UART2's TXD) routed to its RXD, print `micros()` around `Serial2.write()` of 64 bytes and
  `Serial2.flush()` at 9600 baud (about 67 ms here), and UART_MEM_TX_STATUS after writing 5 bytes.
- **ESP32-12. SPI2 and SPI3.** As masters they drive their clock, data lines, and chip selects bit by bit in the manual's
  four modes (section 20.4.1), with dual and quad phases, and read Q (or D with SPI_SIO) from its pad, unless a device is
  connected to the controller itself (`ClassicSpi.Device`), as the DLC32's SD card is. CS_SETUP puts one clock before the
  first cycle in full duplex and SETUP_TIME + 1 in half duplex (register 20.8). Phases have any length in either bit and
  byte order, CTRL2's MISO and MOSI delays move the signals, and the DMA works with a channel from DPORT_SPI_DMA_CHAN_SEL.
  As slaves (`ClassicSpi.Slave.cs`) they follow the clock and CS0 on their pads in the four modes, by the buffer or by DMA,
  in full duplex and with the commands of half duplex; ESP-IDF's spi_slave driver exchanges 16 and 200 bytes with its
  master driver in every mode (`tests/Sketches/ClassicSlaves`). Not modeled: a slave with three lines (SPI_SIO), CS_DELAY,
  SPI1's DMA, SPI_ST, DMA_STATUS, and the EOF descriptors' addresses. Taken from the manual's tables, ESP-IDF, or the
  ESP32-S3, and unverified on a chip: which lines the controller lets go of in each phase and their levels between
  transactions; the master's sampling time by CTRL2; the slave's edges by CK_I_EDGE and its delays (Table 20.4-2), with an
  output 3.5 APB cycles after the clock through IO_MUX and 5.5 through the matrix; Q let go outside a selection; a
  transaction with USR clear not being taken, and USR clearing at its end; TRANS_DONE after a selection without a clock;
  bits past the length reading high; a half-duplex address being ignored; the byte order leaving the address and DMA data
  alone; DMA without a channel using the buffer; two controllers sharing a DMA channel; and data past 64 bytes without DMA
  not starting again at W0. To measure: `tests/Sketches/ClassicSlaves` with the wires its header names, and, as S3-16,
  `SPI.transferBytes()` of 1,000 bytes at 1 MHz timed with `micros()`; the simulator gives 8,021 us.
- **ESP32-13. I2S.** I2S0 and I2S1 send and receive in the standard formats as masters or slaves on their pads, by the
  FIFO or by DMA, with SIG_LOOPBACK, from the 160 MHz PLL clock or the audio PLL (`ClassicI2s`, `ClassicI2s.Receiver.cs`).
  I2S0 also has PDM (`ClassicI2s.Pdm.cs`) and the DAC and ADC modes (`ClassicI2s.Analog.cs`). ESP-IDF's i2s_std driver
  sends and receives as a master and a slave at once without a lost sample, Arduino's analogContinuous reads two pins, and
  ESP-IDF's dac_continuous sends a ramp (`tests/Sketches/ClassicSlaves`). Not modeled: the camera and LCD modes with their
  parallel data (section 22.5), MCLK on the CLK_OUT pins, RX_MONO and TX_MONO, A-law and u-law, the hung interrupts,
  TIMING's delays but for TX_BCK_IN_INV, a slave's time from clock to data, raw PDM, and a PDM transmitter as a slave. PDM's
  filters are the model's own (linear upsampling and a second-order modulator, and a third-order sinc filter), and HPF,
  PRESCALE, and SINC_OSR2 do nothing. Unverified on a chip: a frame sends the words that are in the FIFO as it begins, and
  they leave it as it ends; the lines keep their levels while the transmitter is stopped; INT_RAW reads 0x20 at reset, the
  FIFO being empty, where the header gives 0; I2S_STATE's reset bits clear while a FIFO is held in reset; a slave begins at
  a change of WS, so it misses a frame whose WS level was there before; words that find the receive FIFO full are lost;
  RX_SHORT_SYNC; a loopback whose transmitter is a slave takes the receiver's clocks; and the order of the ADC's results in
  memory. The order of the 16-bit halves, the half-filled first word of one channel, and TX_MSB_RIGHT follow ESP-IDF's
  guide and drivers and FluidNC (`tests/Sketches/Dlc32I2s` is the sketch to check them on a DLC32); 32-bit samples with
  CHAN_MOD 1 and 2 follow the manual. A board reads the DACs' voltage only at the end of a stretch of time. To measure:
  `tests/Sketches/ClassicSlaves` on the DevKit with the wires its header names.
- **ESP32-14. LEDC.** The timers, HPOINT, fades, RST and PAUSE, the clock selections, and the interrupts are modeled
  (`ClassicLedc`). The duty's fraction bits change only the averaged duty, not the pulses. A pulse that passes the
  period's end stays high, as the manual's text says, and a fade with DUTY_SCALE 0 ends at the first overflow; both are
  unverified. The DLC32's logic probe draws the laser's PWM from time 0, not from the timer's phase. To measure:
  `ledcAttach(2, 5000, 8)`, `ledcFade(2, 0, 255, 500)`, and print `ledcRead(2)` at 250 ms and at 600 ms; the ESP-IDF
  fade ends at its target here.
- **ESP32-15. Blocks with no model, and the models' limits.** These are storage, with the headers' reset values: the
  SD/MMC host, the Ethernet MAC, UHCI0 and UHCI1, the SDIO slave (HINF, SLC beyond the link registers the ROM reads, and
  SLCHOST), the PID controller (chapter 13, 0x3FF1F000), the FRC timers (0x3FF47000), the RTC I2C controller, and the
  ULP coprocessor (the ESP32-S3's `Ulp` model is not attached), whose programs never run. Their interrupts never rise
  (ESP32-5). PCNT is `ClassicPcnt`, with its eight units and glitch filters; MCPWM0 and MCPWM1 are the ESP32-S3's
  `Mcpwm`, with the S3's measured carrier and fault handler; and TWAI is the ESP32-S3's `Twai`, bit
  by bit on its pads (S3-17). I2C0 and I2C1 are the ESP32-S3's `I2c` in the classic layout (`I2c.ForEsp32`: the S2's 16 command registers
  and older opcodes, SCL periods in APB cycles), and the RMT is `OlderRmt.ForEsp32`; ESP-IDF's classic_peripherals
  program reads a BME280's chip ID and sends 30 WS2812 pixels through them. As a master on its pads, I2C lets a part
  answer, hold SCL low, and win the arbitration, and TIME_OUT follows TIME_OUT_REG (0 taken as no limit). As a slave it
  answers 7-bit and 10-bit addresses, with the FIFOs or, by FIFO_ADDR_CFG_EN, with its memory at 0x100; Arduino's Wire
  takes and sends more bytes than the FIFO holds as a slave (`tests/Sketches/ClassicSlaves`), its answer waiting before
  the master asks, as this chip's driver needs. NONFIFO_EN (a master working from the memory) and a slave's TIME_OUT are
  not modeled. The STOP after a missing acknowledge, what follows a lost arbitration, and when a slave takes its next
  byte from the FIFO (one more than it sends) and what it sends with an empty one are the ESP32-S3's; that, RX_REC_FULL
  and TX_SEND_EMPTY rising every NONFIFO_RX_THRES and NONFIFO_TX_THRES bytes, and TXFIFO_EMPTY being set at reset are
  unverified here. The RMT sends with its carrier and idle level and receives with its filter, idle threshold, and
  errors; Arduino's driver receives an infrared remote's frame that another channel sends. Its carrier's times count the
  APB clock or REF_TICK, as register 30.11 and ESP-IDF have it, where section 30.2.4 says the channel's clock.
  Unverified: the carrier starting anew with each level and resting while the channel is idle; the idle level being the
  end marker's without IDLE_OUT_EN, as the ESP32-S2's manual says; a received time rounded to the nearest tick; CHn_ERR
  staying until MEM_WR_RST (from ESP-IDF's driver); and a transmitter working whatever MEM_OWNER says. To measure:
  `tests/Sketches/ClassicSlaves`.
- **ESP32-16. AES and RSA.** Both are modeled (`ClassicAes`, `ClassicRsa`) and finish at once, where the chip takes
  some cycles; ESP-IDF's mbedTLS port gives FIPS-197's AES blocks and the right modular exponentiation, product, and
  remainder through them in the classic_peripherals program. AES_ENDIAN's byte and word orders other than its reset
  value are not modeled. RSA's results for an even modulus, MULT_MODE 4 to 7, and an Rb other than R squared mod M
  follow the arithmetic as `ClassicRsa` describes it; the chip's are unverified. To measure: time
  `mbedtls_aes_crypt_ecb` on one block and `mbedtls_mpi_exp_mod` on 2048-bit numbers with `esp_cpu_get_cycle_count()`;
  the simulator gives a few hundred cycles for the AES block.
- **ESP32-17. Random number generator.** WDEV_RND (0x3FF75144, and 0x60035144 on the AHB bus) returns a xorshift
  sequence that starts from another state at every run and reset; section 18.3 describes each value read as a true random
  number from thermal noise and asynchronous clock mismatch.
- **ESP32-18. eFuse.** As S3-22: the write-disable and read-disable bits and the 3/4 coding scheme (section 5.3.1.3) are
  not enforced, a program command burns at once, and the timing registers are not read. The factory values are the
  model's: the MAC address 24:0A:C4:00:00:01 unless the board gives one, chip revision 3, and the ESP32-D0WD-V3 package;
  the ADC calibration fields are not programmed. The EFUSE interrupt source never rises.
- **ESP32-19. Wi-Fi and Bluetooth.** The radio is not simulated: the Wi-Fi MAC, the front end, SLC, and the analog I2C
  master answer what ESP-IDF waits for at start-up, and a program has a network only through the Wi-Fi bridge, which
  needs the program's symbol table (docs/reference). Without it the driver starts and sends and receives nothing. Bluetooth (BT
  at 0x3FF51000 and the baseband) is storage, and its interrupt sources (2 to 9) never rise; what ESP-IDF's Bluetooth
  controller does then is unverified.
- **ESP32-20. The DevKit board.** The simulator's only classic ESP32 board is the MKS DLC32 (`MksDlc32`). A DevKit's USB
  serial bridge, its EN and BOOT buttons (EN resets through `Esp32.Reset`; BOOT, GPIO0, is sampled at a whole-chip
  reset), and its LED (GPIO2 on many DevKits; the ESP32-DevKitC-32E's is unverified) are not modeled as a board, and the
  app opens no window for one.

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

No ESP32-S2 board is at hand, and the simulator has none (docs/reference), so no entry below has been measured, and the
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
  storage. Otherwise as S3-1 for timing (one core), S3-3 for the debug option, and S3-4 for region protection
  (an address with nothing there takes InstructionFetchError, LoadProhibited, or StoreProhibited here, and so does a part of a
  peripheral register, which the S2 may not do; unverified), the permission control registers (SENSITIVE at 0x3F4C1000, chapter 14; 16 of its registers read 0 at reset where the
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
  GPIO_STRAP samples GPIO0 at a power-on reset, not the other strapping pins.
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
- **S2-8. Clocks.** The CPU clock follows SYSTEM_SYSCLK_CONF's SOC_CLK_SEL and SYSTEM_CPU_PER_CONF (docs/reference); SOC_CLK_SEL
  3 (the audio PLL) is taken as the crystal, and SOC_CLK_SEL 2 as 8 MHz, where ESP-IDF's `clk_tree_defs.h` gives
  RC_FAST_CLK as about 8.5 MHz. The RTC slow clock is the approximate 90 kHz of `clk_tree_defs.h`
  (SOC_CLK_RC_SLOW_FREQ_APPROX), unmeasured. REF_TICK is not modeled (S2-5), and SYSTEM_PERIP_CLK_EN0 and 1 gate nothing.
- **S2-9. Resets and SYSTEM.** As S3-7 for the software CPU reset and the watchdogs' CPU reset stages, which reset the
  chip, and for the stall. SYSTEM_PERIP_RST_EN0 and 1 are storage: a peripheral held in reset keeps its registers. The
  flash boot protection (chapter 12) is not modeled. 39 RTC_CNTL registers read other values at reset than the header
  gives, among them OPTIONS0 (0, where the header gives 0x1C00A000), WDTCONFIG0 (0, 0x13214), WDTCONFIG1 to 4, CLK_CONF
  (0, 0x01583218), and SWD_WPROTECT (0, 0x8F1D312A); RTC_CNTL_WDTWPROTECT reads the key, as on the S3.
- **S2-10. Interrupt matrix.** The sources the simulator raises are the timer groups' timers and watchdogs (15 to 17 and
  19 to 21), GPIO (23), FROM_CPU 0 to 3 (28 to 31), UART0 and UART1 (37 and 38), RTC_CORE (49), RSA, SHA, and AES (54 to
  56), and the system timer's three targets (71 to 73). The other sources in ESP-IDF's `interrupts.h` never rise, among
  them the Wi-Fi sources, GPIO_NMI and the second GPIO pair (24 to 26), DEDICATED_GPIO (27), the SPI, I2S, UHCI, LEDC,
  TWAI, USB (48), RMT, PCNT, and I2C sources, the LACT and edge sources (S2-6), CACHE_IA (70), the permission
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
  and finish at once, without the S3's times (S3-20). The S2 moves AES's and SHA's DMA data through its crypto DMA (0x6003F000), which is
  storage, and nothing runs the AES model's DMA blocks, so an AES operation in DMA mode never finishes.
- **S2-14. Random number generator and eFuse.** As S3-21: WDEV_RND (0x60035110) returns a xorshift sequence that starts
  from another state at every run and reset. As S3-22 for eFuse, with the MAC address 7C:DF:A1:00:00:02 unless the program's board gives
  one.
- **S2-15. Wi-Fi.** The Wi-Fi bridge serves the ESP32-S3 and the classic ESP32 only (docs/reference), and the S2's Wi-Fi MAC is
  storage, so a program's Wi-Fi driver gets no answer from the MAC; what `esp_wifi_start` does then is unverified.
- **S2-16. RMT.** `OlderRmt.ForEsp32S2` transmits: CircuitPython for the ESP32-S2-DevKitC-1 lights its status NeoPixel
  through it. It has the classic ESP32's receiver, carrier, and idle level (ESP32-15), but the S2's pads are not joined to
  them, so a program that receives with the RMT (an infrared remote's codes, for example) waits for RX_END, which never
  comes. CARRIER_EFF_EN, carrier removal in the receiver, and TX_SIM's synchronized start are not modeled.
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
  than edges, and I2S0 transmits only and reaches no pad, without the camera and LCD modes or the audio PLL; CONF's
  TX_BIG_ENDIAN, TX_LSB_FIRST_DMA, and TX_DMA_EQUAL are not modeled.

## Designs with more than one microcontroller

The microcontroller furthest behind in time runs next, until it passes the next one by at most one instruction.

- **MC3. One instruction of skew.** A microcontroller that has run ahead reads another's pin change up to one of its
  own instructions late (at most 5 cycles, for CALL). Exact would mean undoing that instruction, or running all of them
  one cycle at a time.

## The circuit simulation

- **N1. Circuits the solver cannot settle.** Op-amps, transistors, and diodes are piecewise models; the solver moves
  each to the region its voltages call for and solves again, up to 30 times. Parts that switch each other back and
  forth instantly (an op-amp whose output turns on a transistor that pulls down its own + input) never agree. The nets
  on which the later tries differ then read "unknown" on the meter and in the status bar, Messages names them, and the parts on
  them keep the last known voltage; the rest of the circuit has its voltages. Real parts settle such a loop by their delays or oscillate; the models have no delays (C19, C27).
- **N2. Board families are wired in by hand.** `CircuitSimulation` adds Arduino and bare AVR chips (through
  `BoardKinds`), Picos, and ESP32 boards each by its own method (`AddBoard`, `AddPico`, `AddEsp`), so another family
  means another method and more references in `UBoardSim.Circuit`. A small interface that a family implements would
  keep that in one place; it is worth doing when the next family comes to the breadboard, not before.
- **N3. `CircuitSimulation` does everything.** Its nine partial files build the netlist and the boards, connect pins
  to the electrical network, interleave the microcontrollers, and run the timed parts, SPI and I2C, and the analog
  steps. Separating the scheduler from the network management is possible, but the two are tied by their timing;
  revisit with N2.

## uCSim, the assembly programming app

- **U1. uCSim's four processors, and what they lack.** uCSim is a second app in this repository, for assembly programming without a
  board (see the reference's "uCSim"): an editor with a listing, step and step back, register, memory, stack, and watch
  panels, run-time checks, instruction help with an explanation of each step, and an exercise checker. It began with the
  68HC11 (`UBoardSim.Hc11` and `UBoardSim.Mc68hc11`, brought from HC11Sim with its app, checker, and tests). The student chooses
  the processor: the 68HC11, the AVR (ATmega328P), the RISC-V core of the ESP32-C3 (RV32IMC), and
  the Cortex-M0+ of the RP2040, sharing uBoardSim's CPU cores so a fix to a core reaches both apps. The app, the
  exercise checker, and `ucsim --processor` are written against one processor interface (`IProcessor` in
  `UBoardSim.Ucsim/Processors`: assemble, list, step, step back, run, registers described by name, width, role, and
  named flag bits, one or more memory spaces, the stack, saved states, the instruction reference and step explanations,
  and the debug target), with the 68HC11 behind an adapter (`Hc11Processor`) and its debug target (`IHc11DebugTarget`,
  which the simulator implements over `CoreExecutionControl`). The toolbar's processor selector lists the 68HC11, the
  ATmega328P (`AvrProcessor`), the ESP32-C3 (`RiscVProcessor`), and the RP2040 (`ArmProcessor`), the last three over
  uBoardSim's chips; the window follows the chosen processor. What is missing: for the 68HC11, the SPI as a slave, the COP timer
  (CONFIG has it off), EEPROM programming, the full-output handshake's three-state variation, and the wired-OR modes. The ATmega328P's assembler takes sections named after `.text`, `.data`, `.bss`, `.noinit`, and `.progmem` only (no `.eeprom` or `.rodata`), and puts those
  of one kind together in the order of their lines, where avr-ld keeps each name's lines together. None of the GNU assemblers has
  subsections, labels such as `1$` or in quotes, or `.ascii <65>`; the RISC-V one's `.insn` takes 16-bit instructions by their number only. It
  puts `.iram1` in SRAM and `.rtc.text`, `.rtc.data`, `.rtc.rodata`, `.rtc.bss`, and `.rtc_noinit` in RTC memory; a program wakes from deep sleep
  at once, without the time of the ROM and the bootloader. The Cortex-M0+'s puts no code there. Both place a section of the program's own by its flags, beside `.text`, `.rodata`, `.data`, or `.bss`. The
  caches start empty, where a real chip's still have lines of the start-up code. For the ESP32-C3 the I/O Registers panel does not list the DMA controller, I2S, CAN, the cryptographic blocks, or ADC2. For the RP2040 only core 0 runs, and the boot ROM's contents
  are absent (a program that reads them stops with a message). The Serial Port panel shows UART0 only for it, and the I/O
  Registers panel does not list DMA's channels 4 to 11, USB, or the real-time clock. PWM's interrupt is seen up to 16 cycles late, and
  the time the chip takes to start again after a reset is not counted.
  Programs from other assemblers open from `.hex` and `.s19` files, not from `.elf` (whose names and `.bss` size would help). Programs built with ESP-IDF or
  the Pico SDK do not open, as uCSim does not run their start-up code.
  Decided for every processor: the window keeps one layout, and the processor changes what fills it. Pins and registers
  carry the chip's names only (PB5, not an Uno's D13); a board's names belong to uBoardSim. The assemblers take the GNU
  assembler's syntax, and the help lists what differs from the maker's own (Microchip's AVR assembler, for one). The
  registers and the ports are open at first, and every other peripheral starts folded. The I/O register panel is one
  panel that draws the registers and named bits a processor lists, grouped by peripheral (`IProcessor.Peripherals`), and the
  68HC11's port LEDs, keypad, and display. The interrupt buttons and the
  pin view come from the processor's lists too.
  The ATmega328P's Step Back runs the program again, at most 20 million instructions (10 million for the ESP32-C3 and the RP2040), since the peripherals' state and
  their scheduled events cannot be saved. SRAM starts as 0 in uBoardSim, where a chip's holds anything at power-on, so a
  program that does not clear its .bss may work there and not on the chip; uCSim stops such a program at the read.
- **U2. SPI parts and a master in mode 2.** The SPI parts are on their wires, bit by bit, and take MOSI as SCK rises. An
  AVR in SPI mode 2 changes MOSI at that same edge, so a real part's hold time is barely met or not met, and whether it
  works is not measured; here it does. Mode 1 fails, as every bit is one late. The Feathers' and the DLC32's SPI still
  hands whole bytes to the parts on those boards, which are connected to the controllers and not to their pins (B1,
  S3-16, ESP32-12).
- **U3. uCSim has no Android app.** HC11Sim also built an Android app (APK); uCSim has the desktop and browser
  versions only, and an Android app is not planned for now.
- **U4. Two probes' Motorola-spec results are the simulator's own.** The Wookie golden tests run every program in both
  behaviors, and `tools/measurements/wookie/goldens/gen_spec.py` works out the Motorola documents' results for the
  instruction programs and the interrupt-latency probes from Wookie's results and the manual's rules, without the
  simulator. `P_rti_pseudo` and `P_prio` time interrupts against a polling loop that its timing model does not cover,
  so their `.spec` files hold the simulator's values (checked only in size: one RTI period plus 11 E cycles, and 8 E
  cycles). The default behavior has not been compared with real 68HC11 silicon; there is none at hand.
- **U5. STOP ends the program by default.** On a 68HC11, reset sets S and STOP does nothing while S is set. The labs
  end programs with STOP, so uCSim's default (Settings' **STOP ends the program**) halts at any STOP, though reset sets S
  as on the chip; with the setting off it follows the chip. The exercise checker always uses the default.
- **U6. Mistakes uCSim cannot see.** The 68HC11 simulator stops at a register, flag, or variable used before it has a value, at data that runs, at a
  stack that underflows, and at memory that is not there, and says the likely cause (`RegisterValues`, `ErrorExplainer`). It cannot report a mistake
  the program's data never reaches (a signed branch while every value is below 128), or a pointer that writes past its own table into another
  variable's memory. The other processors have the same checks (`ReplayedProcessor.Mistakes.cs`). They also do not report a word read at an address that is no multiple of 4
  on the ESP32-C3, which that chip carries out, nor a table in the ATmega328P's flash read with `ld`, which reaches SRAM or an I/O register.
- **U7. Two features of Wookie that uCSim has in another form.** Printing: uCSim saves the source and the listing as text, for any program that
  prints. Running a program against a file of tests (Wookie's `test.txt`): uCSim has exercise files (Check Exercise) and does not read Wookie's.

## Boards outside the breadboard

The parts list's boards are the Arduino boards (the Nano ESP32 among them), the Raspberry Pi Pico and Pico 2, the XIAO
ESP32C3, and the Feather ESP32-S3 TFT and Reverse TFT. The XIAO ESP32C3, the Feather
ESP32-S3 TFT and Reverse TFT, the Nano ESP32, and the MKS DLC32 open from the Boards menu in windows of their own,
each with its own program loader and run loop, and their pins reach no net. All but the DLC32
are also parts on the breadboard; a lab built on the DLC32 cannot be simulated with its circuit.

- **B1. The ESP32 boards on the breadboard.** The XIAO ESP32C3 and XIAO ESP32C6 (`CircuitSimulation.Esp.cs`), the Feather ESP32-S3 TFT
  and Reverse TFT (`CircuitSimulation.Feather.cs`), and the Arduino Nano ESP32 (`CircuitSimulation.NanoEsp32.cs`) are on
  the breadboard. The XIAO ESP32C6 has no window of its own, and no drawn LED (GPIO15; which level lights it is not
  known here); its pads' thresholds, pulls, and drive are the ESP32-C3's, not checked against its data sheet; and the ESP32-C6-DevKitC-1 is
  simulated but not in the parts list. The MKS DLC32 is not, though its classic ESP32 has its UARTs, I2C, SPI, I2S, and RMT on its pads
  (ESP32-10). The Fio is simulated but not in the parts list either. On the Feathers:
  - SPI2, SPI3, and the RMT's transmitters drive the pins edge by edge, and SPI reads MISO from its pin (S3-17, S3-18). A
    chip select, clock, or data line wired on the breadboard makes every transfer on that bus go bit by bit, the board's
    own display's too, which is slower to simulate.
  - The UARTs and I2C drive and read the pins (S3-14, S3-17), as tests/Sketches/FeatherBus checks on both boards with
    wired loopbacks and a BME280. Only the unwired case was measured on a Feather (tools/measurements/feather_bus).
  - TFT_I2C_POWER switches the STEMMA QT socket's supply and the pull-ups, and the Adafruit boards' sensors start over when their supply
    comes back, as does the display. The display's glass goes dark at once, and its frame memory is kept, where a real one's then holds anything.
  - Of a CircuitPython program's folder, only settings.toml, boot.py, lib, the modules and packages the program imports, and the files and folders that
    its strings name go to the CIRCUITPY drive. A file whose name the program puts together from parts, with no string that names its folder,
    does not. What the program writes comes back to the folder when the design stops, not before, and a file it deletes stays in the folder.
  - Wi-Fi joins at the driver's edge (S3-24). Three ESP32 boards and the simulator gave the same events and reasons at
    about the same times (tools/measurements/wifi_boards). Not simulated: promiscuous mode, a signal that
    weakens, and frames on the air (a beacon is not sent).
  - ESP-NOW (tools/measurements/esp_now, a XIAO ESP32C3 and an ESP32-C6): messages of two boards never collide, a station that joined a
    router hears every message although a real one's power saving loses some, and a failed message's 24 ms was measured for
    10 bytes only. The program's functions run in the network stack's task here and in the Wi-Fi task on a board, up to 10 ms later
    in CircuitPython, whose clock ticks 100 times a second.
  - A phone on this computer's network reaches a board's TCP servers when the user allows it, but not its UDP ports, and
    it does not find the board by name (mDNS, as in http://feather.local).
  - The TFT's pads at setup() start were measured; the Reverse TFT's are taken to be the same (same chip and module).
  - A wired Feather runs about 4 times slower than one with nothing wired (B2).
  On the Nano ESP32:
  - Not compared with a real board. The circuit on its header pins is from Arduino's schematic (ABX00083 V0.3); VIN's
    4.7 V (the Schottky diode's drop) and the RGB LED's forward voltages (2.0 V red, 3.2 V green) are assumed.
  - VIN is an output only: a supply wired to it is reported as a short circuit, where the board would run from it.
  - It runs compiled programs only, not CircuitPython.
  - A debugger's files for VS Code and the Arduino IDE are written for it, but were not tried.
  On the XIAOs:
  - Wi-Fi and Bluetooth LE work in a design as the Feathers' do, with the same gaps (S3-24, S3-26); the XIAO's own window has
    neither. The controller's answers and times are those measured on a Feather.
  - Of the output signals the GPIO matrix routes to a pin, GPIO_OUT, the LEDC channels, UART0's and UART1's TX, I2C0's SDA
    and SCL, SPI2's, I2S's, the sigma-delta modulator's, and the RMT's transmitters' drive it.
  - The UARTs send and receive bit by bit at their baud rate, through the matrix or UART0's IO MUX pins; what S3-14
    measured holds here too, untried on a XIAO. On the ESP32-S2 a UART still sends its bytes at once
    and reaches no pin.
  - I2C0 drives SCL and SDA bit by bit from its timing registers and reads both
    lines, with S3-17's measured behavior taken for the C3 too. A loopback and a BME280 on
    the breadboard answer as on a XIAO (tests/Sketches/XiaoBus), but only the unwired case was measured
    (tools/measurements/xiao_bus); the wired line is not checked on a XIAO.
  - The board is always powered from USB. How BOOT pulls GPIO9 low (here straight to ground) was not checked against a schematic.
- **B2. Speed.** In a Release build a sketch that polls in a loop without sleeping runs about 4.5 times slower than
  real time on the Pico and about 7 times slower on the Pico 2 (the chips' own speed: the breadboard adds 10 to 15%).
  A sketch that waits in delay() sleeps its cores, which the simulator skips ahead. The XIAO ESP32C3 ran its
  blinking sketch at 9% of real time in the app's Debug build; its idle rounds last at most 3.2 µs, so a sketch in
  delay() is not skipped ahead as the Pico's is.
  On an Apple M1 with nothing else running, a Feather in a design runs CircuitPython that computes without waiting at 43% of
  real time, and the example program with six I2C boards at a little over real time on average: its first 20 s take 19 s, its seconds between
  50% (reading the sensors and redrawing the display) and 280%. In the app's window, drawn without a graphics processor, the same program runs at 75 to 80%: drawing
  takes the rest. The window runs a design that is behind again as soon as it has handled its input (`RunLoop`) and makes up
  to a second of lag up. On a Windows laptop (Intel Core
  Ultra 7 255H) the program ran at 39% before that (18 to 80%) and at 98% since: a simulated second takes 0.92 s to compute, so a
  slower computer falls behind. Since the two cores of an ESP32-S3 run in the order of their cycles, and its peripherals see each
  access at its own, the program with six boards takes 15% longer, and one that keeps both cores computing 29%. A core that runs while the other one waits takes several turns at once (`Esp32S3.BusyChunk`), and
  the peripherals are looked at only when one has something due or the program reaches one; together these save about 14% of the
  program's work. Translating the Xtensa code to .NET code was tried, with the same results and cycles as the interpreter: it gained
  6 to 9% once it was warm, which does not pay for its size, and the browser could not use it.
- **B3. The RP2350's pads use the RP2040's values.** The input thresholds, pull resistors, and output resistance of
  the Pico 2's header pins are the RP2040 datasheet's, not checked against the RP2350 datasheet or a Pico 2.
- **B4. The Pico boards' power and buttons.** The boards are always powered from USB: VBUS, VSYS, and 3V3 are fixed,
  so a supply wired to VSYS is reported as a short, and 3V3_EN held low does not turn off 3V3. The Pico W and Pico 2 W are not offered.

## Parts planned but not built

- **P4. Newer AVR chips.** The ATmega4809 and the Arduino Nano Every are built from Microchip's data sheet (section
  "ATmega4809"). The tinyAVR 0/1/2-series and the AVR DA/DB/DD families are not. The ATmega4809's core and
  peripherals (`Peripherals/Xt`) are classes placed at base addresses, which those families can use: an ATtiny3227
  needs its memory map, pins, TCD0 or second TCA, 12-bit ADC, and event numbers, and an AVR128DB48 also its op-amps,
  MVIO, DAC, zero-cross detectors, and 24-bit flash addresses.
- **P6. SAMD21.** Microchip's ATSAMD21 (Cortex-M0+), here the ATSAMD21E18 of Adafruit's QT Py; the Arduino Zero, the MKR
  boards, and Adafruit's M0 boards use the family. The RP2040's Cortex-M0+ core serves it; the chip's peripherals
  (SERCOM, TC, TCC, the generic clocks, EIC, the event system, DMAC, ADC, DAC, and USB) are new work, from the data sheet
  and then checked on two QT Py boards.
- **P7. Camera, microphones, and speakers, to check on real ones.** The OV5640 camera breakout sees through the computer's camera, the
  microphones (MAX4466, MAX9814, SPH0645, MP34DT01-M) hear its microphone, and speakers, buzzers, and the PAM8302 and MAX98357A
  amplifiers play on its speakers. All are modeled from their data sheets. Open:
  - The MAX98357A's data sheet says that 11.025, 12, 22.05, and 24 kHz are not supported; the model plays them as any other rate.
    Whether the PDM board pulls SEL down is not known (the model does). A real SPH0645 is said to have a steady offset in its samples;
    the model has none.
  - The camera's polarity bits (0x4740) and mirror bits follow Linux's and Espressif's drivers, not the data sheet. How its JPEG
    quantization follows QS is an assumption. Left out: exposure, gain, white balance, the color matrix (`saturation`), gamma, sharpness,
    RGB555, RGB444, YUV420, and YUV444, JPEG modes but 2, and a lens that focuses: the autofocus firmware's commands end without
    a zone in focus.
  - A camera on a Pico, or on another part than an ESP32-S3, goes edge by edge, far slower than real time, and was not tried. The ESP32's own
    camera mode (I2S0) is missing (ESP32-15).
  - On a Windows PC the computer's camera, microphone, and speakers work. To try: choosing among several there, all three in a browser, and a camera and
    microphone on a Mac. Linux has none of them.
  - A PDM or I2S microphone at 16 kHz takes most of real time on a fast computer (0.75 to 1.05 s a second on an M1).
- **P8. Bare chips that are not DIPs.** The RP2040, the RP2350A, the ESP32-S3, the ESP32-C3, and the ESP32-C6 are there as virtual DIPs (docs/reference/breadboard.md), which run only from the
  supplies, crystal, flash, and USB wired to them. Open:
  - The other chips: the RP2350B (QFN-80, 48 GPIOs), the RP2354 (flash inside), and the ESP32s with flash or PSRAM inside.
  - The RP2040's own circuit: capacitors are not missed, the chip draws no current from its supplies, its inputs' thresholds are those at 3.3 V at any
    IOVDD, and its flash, crystal, and USB signals stay out of the circuit, so a logic analyzer sees none of them. Two exchanged QSPI wires make the flash
    silent; a real one could answer wrongly instead.
  - The RP2350's: the same, but that its core draws 14 mA, whatever it does (table 1693's USB boot mode). The regulator's square wave is its average, its soft start,
    current limit, and thermal shutdown are missing, and VREG_STS does not follow the circuit. QSPI_SD1 high in BOOTSEL does not start the UART boot. From the
    data sheet, not compared with a board.
  - The ESP32s': from the data sheets and hardware design guidelines, not compared with a bare chip. Capacitors are not missed, the chips draw no current, their inputs'
    thresholds are those at 3.3 V, and the signals of the flash, crystal, and USB stay out of the circuit. A program that uses the flash pins as GPIOs does not reach them.
    A QIO program runs without /WP and /HOLD wired. A crystal that is not 40 MHz stops the chip, where a real one would run at a wrong speed. The order in which the
    supplies and the enable pin must rise is not checked, and no brown-out detector follows the supply between 3.0 V and nothing. The Serial Monitor on UART0 needs no wire.
  - The W25Q flash on SPI: its dual and quad reads, block protection, SFDP table, status register 3's write, and erase suspend are missing, it draws no current,
    and its times are those fitted to a Pico's W25Q16JV, whatever its size.
- **P9. A development board as a packaged part.** Built (docs/manual/own-board.md): packaged parts have pins in two rows or at any place, and
  the example is a Feather-shaped RP2040 board with USB, a battery, and a charger. Open:
  - The battery's charge stays as set. The MCP73831's filters (about 1 ms) and its limit on its own temperature are not modeled, nor are the AP2112K's
    thermal shutdown and the ripple of either.
  - The LSM6DSR's SPI, auxiliary pins, and finite state machine (C13).
  - On the finished board, a part with wire legs cannot be turned.
  - The USB connector has VBUS, D+, D-, and GND. A USB-C socket's CC1 and CC2, with their 5.1 kΩ resistors to ground, are drawn on the breakout and explained in its
    settings, but have no pins: a design does not show that a circuit board without the resistors gets no power from a USB-C to USB-C cable.
  - The bare AVR chips, the logic chips, and most linear ICs still take their supply only from a net that is a supply itself, not from one
    behind a diode or an AP2112K.
  - A design cannot check a circuit board: missing decoupling capacitors do nothing, and the example has none. Wires have no capacitance, so a signal behind a
    weak pull-up rises at once: a bus that would be too slow on a real board works here.
- **P10. Boards on a battery.** Built for the Feathers (CircuitSimulation.FeatherPower.cs) and for packaged boards. Open:
  - A Feather's own current is not drawn from its battery or from USB, and nothing limits what its 3V pin gives.
  - The Picos, XIAOs, and Nanos, and the Arduinos, always act as on USB: their cables cannot be pulled out, and the XIAOs' BAT pads and the Pico's VSYS on a battery are missing.
  - The Feathers' charge light is missing, and their charger's current (200 mA) is from the schematic, not measured. The suspend that a pulled cable causes is from the
    controller's 3 ms, not measured on a real Feather.
  - A packaged part shows its sockets only when they have a place on its front panel.
- **P5. DC motor.** Built, narrowed to what it leaves out: the `dc-motor` part (docs/reference, "DC motor") is the Mabuchi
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
  relays and Sonoff's MINIR4M use the chip. The core is written and tested (`UBoardSim.RiscV`; see the reference's "The
  RISC-V core"), and the chip runs on it (`Esp32C3`; see the reference's "The ESP32-C3 chip"): its memory map with SRAM0
  and SRAM1, the ROM, the RTC FAST memory, and the flash through one 128-entry MMU table; ROM loading; the interrupt
  matrix and the CPU's interrupt controller; the performance counter, GPIO, and trigger CSRs; the CPU clock selection;
  and, as the ESP32-S3's models, UART0 and UART1, USB Serial/JTAG, the system timer, the timer groups and watchdogs,
  RTC_CNTL, GPIO and IO_MUX's pulls, eFuse, SPI0 and SPI1, and SHA; the GPIO matrix with the C3's field widths; and,
  as the S3's models in the C3's layouts, LEDC, I2C0, SPI2, the GDMA (moving SPI2's data), and the RMT, with the ADC
  controller's one-time sampling. ESP-IDF's hello_world boots from the mask ROM on UART0 and USB Serial/JTAG and
  restarts, and an ESP-IDF v6.0 program drives GPIO, LEDC, I2C, SPI2 with and without DMA, the RMT, and the ADC on the
  XIAO's pins; `XiaoEsp32C3` is the board, which the app opens in a window with its USB Serial/JTAG console and a GDB
  server (`RiscVGdbStub`). Not built:
  - Peripherals: the Wi-Fi and Bluetooth radios (a program has both through `BoardRadio`, at the driver's
    functions), Assist Debug, and Permission Control. They are register memory. The GDMA serves SPI2, I2S, AES, SHA,
    copies from memory to memory, and the ADC's continuous conversions. External memory encryption (XTS_AES) is storage, as on the S3 (S3-10).
  - What a computer sends the ROM in download boot mode, which GPIO9 low at a reset selects (GPIO2 is not sampled); the triggers (tselect to
    tcontrol hold values but never fire), the debug mode CSRs, and PMP checks; and the performance counter's events other
    than CYCLE.
  - Measured on the XIAO ESP32C3 (`tools/measurements/c3_audit`, checked by the C3 audit test): 0x800 to 0x802 read
    the same values as mpcer, mpcmr, and mpccr; the peripheral bus ignores 8 and 16-bit writes outside the UART
    FIFOs; the eFuse controller answers at 0x60008800 and 0x6001A000 reads 0; GPIO_STRAP; LEDC's duty read back on its
    pin; and a 100 ms light sleep on the RTC timer wakes with cause 4 (the timer).
  - Measured on a XIAO ESP32C3 and an ESP32-C6 (`tools/measurements/c3_c6_sleep`): light sleeps ended by the timer, by a pin's level, and by a
    UART's edges, refused sleeps, deep sleeps by the timer and the C6's EXT1, and a restart. The simulator's end within 60 us, or 1 % where a
    wave of the chip's own oscillator ends them; an ESP32-C3 starts again after esp_restart in 86 ms, where the XIAO takes 96. A UART wakes the chip at ACTIVE_THRESHOLD + 3 rising edges. Not modeled on the C6: a UART's
    wakeup by its FIFO or by characters, light sleep without the TOP power domain (and what the program saves for it), and the CPU's power-down
    alone. A CPU reset (esp_restart) leaves the peripherals and the pins as they
    are on both, as on the boards; which of the C3's permission control registers it clears is not known (all, here). Unchecked: the C3's deep sleep ended by a pin, and the wakeups by the radios (neither chip has them here).
  - Unchecked against the C3: the RTC_CNTL bits the S3's model reads at the C3's offsets beyond sleep's; and the I2C model's timing, which
    takes the APB clock as 80 MHz (true on the PLL only).
  - Measured on a XIAO ESP32C3 and an ESP32-C6 and in the simulator: AES, SHA, RSA, the C6's ECC, and memory copies
    (`tools/measurements/c3_c6_engine_times`); registers without a clock and in reset (`c3_c6_clock_gates`); ADC
    conversions and the analog I2C bus (`c3_c6_analog_times`); and the RMT and the C6's pulse counter
    (`c3_c6_rmt_pcnt`); the pads' input enable, inversions, pulls, and hold, the sigma-delta modulator, and I2S in the standard formats
    and PDM (`c3_c6_pads_and_sound`; the order of the modulators' ones is this model's own, and the sigma-delta modulator's density is up to
    1 in 256 off, as on the ESP32-S3); and the ADC's continuous conversions, filters, monitors, and calibration (`c3_c6_adc_stream`). The
    ADC's codes are those that the measured chip's own eFuses turn back into the pin's voltage, without noise or offset: 3.3 V
    read 3260 on the C6 and 3226 here, and a grounded pin 3 on the XIAO and 0 here. Its filters keep a fraction, where the
    chips round to whole codes by a rule that was not found, so a result differs by up to 2; the XIAO's with a factor of 1
    alternated between 4095 and 0 at the top of the range, which is not modeled. Left: burst copies of 1 to 4 bytes take 27 to 90 cycles too long; AES's OUT channel reports its
    end as the work starts, not near its end; with SAR_CLK_DIV 4 or 8 a conversion's time is up to 5.5 % off; the
    registers that hold a peripheral's state (UART, I2C, RMT, GDMA, RSA) and the C3's SYSTEM clock line read other values
    than the boards' while the clock is off; and RMT symbols under 10 ticks, which the chips repeat (S3-18). The
    temperature sensor's code comes from ESP-IDF's formula at 30 °C, not from a measured reading.
  - Not run: an Arduino-ESP32 program on the XIAO ESP32C3 (analogWrite, Wire, SPI, and analogRead use the ESP-IDF
    drivers the peripheral program runs, but its USB CDC console uses the USB Serial/JTAG controller's interrupts, which
    ESP-IDF's hello_world does not), in the app's window or elsewhere, and Espressif's riscv32-esp-elf-gdb against
    `RiscVGdbStub` with a program's ELF file (see D2 and D6). A program built from an ELF file for the C3 declares chip
    revision v1.99 as its highest, which is not checked against ESP-IDF.
  - Measured on the same boards (`tools/measurements/c3_c6_uhci`): UHCI, for the ESP32-S3 too. Taken, not measured: the time the DMA needs
    for bytes that waited before it started (4 APB cycles each), and a frame's start after a break. The FIFO timeouts of HUNG_CONF and the
    values of STATE0 inside a frame are not modeled.
  - Measured on the same boards (`tools/measurements/c3_c6_i2c_clear`): SCL_SP_CONF's pulses that free an I2C bus. What SCL does when a
    program stops them halfway depends on the moment and is only roughly the same. The ESP32-S3 makes a STOP instead (S3's I2C).
  - Measured on a XIAO ESP32C3 and an ESP32-C6 (`tools/measurements/c3_c6_fast_gpio`): the dedicated GPIO's CSRs, when a pin's change comes
    back to them (5 CPU cycles after the write on the C3, 6 on the C6), and the pulses the glitch filters drop. Not modeled: with no filter,
    a pulse of one CPU cycle (6.25 ns) never sets the C6's GPIO_STATUS, and one in 50 missed the C3's. GPIO_IN's own delay and the time by
    which a filter delays a level are taken as the filter's time, unmeasured. The ESP32-S3's pin filter is taken to be the C3's.
  - The ESP32-C3's instructions, cache, and peripheral bus take a XIAO's cycles (`tools/measurements/c3_cycles`, `Esp32C3Timing`).
    Not modeled: the fraction of a cycle that loads and stores wait while the core fetches from the same memory (lw 1.25, sw 1.125
    to 1.25); for code in RTC memory, the 2 cycles more after a division, and up to 1 cycle of a load or store there whose value the next instruction
    uses (the ESP32-C6's LP SRAM is unmeasured for code); the cache's preload, lock, and invalidation of part of it (all of it goes); and what is in the 24 cycles of a miss
    beyond the flash's clocks when the CPU runs at 80 MHz (unmeasured, taken as 24). The ESP32-S3's ULP-RISC-V
    coprocessor (`Peripherals/Ulp.cs`) has its own RV32IMC interpreter and does not use this core.
- **E2. ESP32-C6.** For the Arduino Nesso N1 and the Seeed Studio XIAO ESP32C6; Shelly's Gen4 relays use the chip. The
  chip runs on E1's core (`Esp32C6`; see the reference's "The ESP32-C6 chip"), with the HP core's settings taken from the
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
  - Peripherals: SOC_ETM (and LEDC's ETM events and tasks), Assist Debug, the TEE and APM permission blocks, and
    the super watchdog. They are register memory. The GDMA serves SPI2, I2S, AES, SHA, copies from memory to memory, and
    the ADC's continuous conversions, UHCI, and PARL_IO. LEDC, the RMT, SPI2, I2S, the sigma-delta modulator, I2C0, PCNT, MCPWM, and the UARTs
    (`Esp32C6Uart` lists what it leaves out) reach the pins.
  - The radio: Wi-Fi and Bluetooth LE work at the driver's and controller's edges, with the S3's gaps (S3-24, S3-26), for compiled
    programs with their symbol table: no table is kept for CircuitPython's C6 images. The calibrations Espressif's code starts read as
    done at once, and the front end's measurements as 0, so Wi-Fi starts sooner than on a board; the registers are known from what
    that code waits for, not from a manual. Wi-Fi 6's own functions (target wake time) and Bluetooth's periodic advertising are not there.
  - The 802.15.4 radio (`Esp32C6Ieee802154`, its registers known from Espressif's published driver, since the manual does not describe
    them): one C6 is at hand, so only what a radio does alone is measured (tools/measurements/c6_radio154). Taken without a second one:
    when a receiver reports a frame, that a receiver takes neither of two frames that overlap, the quality it gives (always 255), and
    that a radio which hears a wrong acknowledgment goes on waiting. Boards hear one another at the sender's power less 50 dB, wherever
    they are. It shares no air with Wi-Fi and Bluetooth, and does not reach real Zigbee or Thread devices.
  - Speed: two boards that run Zigbee take 1.8 s for a second of the design on the Mac. Longer steps through their sleep do not help:
    their own timers end most of them first.
  - Unchecked against the C6: MCPWM (the S3's model, clocked by PCR_PWM_CLK_CONF, and its
    values after a reset); SPI2 and I2C0 on their lines; and the fast RC oscillator's frequency, about 16.2 MHz on the
    board measured and 17.5 here.
  - The LP UART and LP I2C are measured (`tools/measurements/c6_low_power_buses`). They differ from the board in this: the fast RC
    oscillator that clocks them (16.2 MHz there, 17.5 here), the order of the characters that a full FIFO keeps after it overflows (the
    board reads its memory as a ring with 4 characters taken ahead), the raw interrupts and status bits of CTS and DSR, and SCL's slow rise
    on the pads' weak pull-ups, which makes the bus 5 to 10 % slower on the board.
  - The parallel IO is measured (`tools/measurements/c6_parallel_io`). It differs from the board in this: on 8 lines the board now and then
    sends a transaction's first word twice (once in 72 transactions of one build, always for one transaction of another), where here only the
    first transaction on 16 lines does, as the board always does; a later transaction of one word on 16 lines raises TX_EOF again at each
    clock on the board; and data that change at the clock edge where the receiver takes them come out mixed on the board, and as they were
    before the edge here. TX_GATING_EN (ESP-IDF's driver refuses it on this chip), a transmitter clock from a pin, and the ends by the valid
    line on 16 lines are unmeasured.
  - The LP core's interrupt by the radio and its wakeup by the ETM (the LP timer's and LP IO's follow the headers, unmeasured); its debug module; the stall and clock gating of its sleep flow; the PMU's power states in light sleep (see E1);
    delegation of interrupts to user mode (mideleg holds its value, and the user trap CSRs never take a trap); what a computer sends the
    ROM in download boot mode; the triggers, debug mode, and PMP and PMA checks; and the performance counter's events other than CYCLE.
  - Unchecked against the C6: whether INTPRI's controller registers (section 1.6.2 names them) are the same registers
    as those at 0x20001000, which the ROM and ESP-IDF use and which the manual does not list; the CLINT timer's clock
    (the CPU clock here); the SPI memory controllers' addresses (0x60002000 and 0x60003000, from ESP-IDF, where Table
    5.3-2 lists XTS_AES and a reserved block); the strapping value 0x6C apart from its GPIO8 and GPIO9 bits; the LP
    core's mvendorid, marchid, and mimpid (0 here); how the hardware
    takes 8 and 16-bit peripheral accesses; and the eFuse values (chip revision v0.1, block revision v0.3), which are
    not read from a module.
  - Not run: an app window for either board, the Arduino Nesso N1, and Espressif's
    riscv32-esp-elf-gdb against `RiscVGdbStub`; the LP core is not a GDB thread. The LP core's instruction timing
    is estimated, since the manual does not give it. The HP core's instructions, its waits for peripherals, and its cache
    take the cycles an ESP32-C6 board measured at 160 MHz (`tools/measurements/c6_cycles`), with these left out: the
    fraction of a cycle that some loads, stores, and AMOs wait because the core fetches from the same memory (1.25 cycles
    a 32-bit load where the simulator takes 1); the cycle more that a backward branch takes until the core has seen it;
    and the time an invalidation of the cache takes. A program reads 4 KB of the flash through SPI1 in 0.8 ms, where the
    board takes 0.7. The peripherals' waits at other CPU speeds were not measured.

## What other open-source simulators have

The feature lists of simavr, rp2040js, and Espressif's fork of QEMU, read on 2026-12-25, name these that uBoardSim lacks. Nothing in
rp2040js's list is missing here.

- **O1. simavr.** AVR chips with USB (the ATmega32U4 of the Arduino Leonardo and Micro, the ATmega8U2 to 32U2, and the AT90USB162), the
  ATmega16, 32, 64, 128, 162, 164 to 1284, 169, 1280, and 1281, and the ATtiny13 and 1634.
- **O2. Espressif's QEMU.** Flash encryption (S3-10), with keys in the eFuses; a boot with Secure Boot on the ESP32; and the classic ESP32's PSRAM
  (ESP32-6), SD/MMC host, and Ethernet MAC (ESP32-15).

## Limits within existing parts

C34 (the standard-particle values) changes what a program sees; the others change little a program sees, or only analog
accuracy or appearance.

| ID | Part | Not modeled |
| --- | --- | --- |
| C1 | 74HC, 74LS, and CD4000 logic | How long a chain of delays takes: each output follows its input after its data sheet's typical delay, in the right order, but all the changes that follow from one happen at one moment of the simulated time, so a microcontroller never reads a net before a slow chip has changed it. One delay for each output, the same for every input and for both edges; load, temperature, and the spread between chips; set-up and hold times and the shortest clock pulse. One delay for the CD4015B's clock and reset (the data sheet's reset is 200 ns at 5 V) and for the CD4511B's data, BL, and LT (BL and LT are faster). Analog switches (CD4016, 4051, 4053, 4066) and the wired gates and flip-flops of the ideal parts change at once. The Schmitt-trigger inputs' thresholds below 5 V (taken in proportion) and an open 74LS14 input's voltage are unverified |
| C3 | CD4029B | The count sequence from the preset states 10 to 15 |
| C4 | CD4016B, CD4051B, CD4053B, CD4066B | How a closed switch's resistance changes with the signal's voltage (it is the typical one at 5, 10, and 15 V: SCHS051J, SCHS047O section 5.5, SCHS026E section 4.5; between them the conductance is a straight line, and below 5 V that line goes on, unverified); a signal outside the supplies |
| C5 | LED, seven-segment display | Forward voltage, current, and brightness |
| C6 | Matrix keypad | Contact resistance |
| C7 | HD44780 LCD (1602, 2004, I2C backpack) | What V0's voltage does to the contrast (only an open V0 is reported; the TC1602A sheet gives 4.8 to 5.2 V from V0 to VDD as the operating voltage, and nothing on how the characters fade outside it); the oscillator's spread (the times are the data sheet's at 270 kHz, and a controller may run from 190 to 350 kHz or be another make); the 4 µs the address counter takes after the busy flag clears; and points the data sheet leaves open, taken as follows: an instruction sent while busy is lost but its halves are counted, the busy flag read is the one at E's rise even if E stays high, and a data read after a data write gives the byte written |
| C8 | SSD1306, SH1107 OLED | The SSD1306's other oscillator settings (0xD5's upper half: the data sheet, Rev 1.1, gives only 370 kHz typical, which sets the scrolling speed), and what its RAM holds after 0x2E stops the scrolling (the columns stay moved and the rows go back; the sheet says only to write the RAM again). The SH1107's display offset and multiplex ratio are taken to work as the SSD1306's (tables 10-1 and 10-2); its data sheet was not checked |
| C9 | ILI9341 TFT | The scan line read (0x45); COLMOD's 18-bit reads on a parallel bus. Partial mode's rows outside the area are white whatever 0xB6 sets (the reset value puts no voltage on a normally white panel). Not given by the data sheet: the level at the dummy clock of 0x04 and 0x09 (low here), what 0xD9, which it lacks, does to those two (the byte named, the first being a dummy), and whether 0x52 reads 0 with the brightness control off (it reads the value written). The identification bytes are those of a chip with nothing programmed (0x00, 0x80, 0x00). The backlight does not follow 0x51 to 0x5F, since the modules light it from the LED pin. The ST7789V is taken to scroll as the ILI9341 does (data sheet V1.11, sections 8.2.26, 8.2.30, and 9.2.2) |
| C42 | ST7789 TFT | LCMCTRL (0xC0) is from the ST7789V data sheet, and CircuitPython's settings on the Feathers then show red as red; the colors on a real Feather are still to be looked at. The gamma, voltage, and frame rate commands change nothing |
| C10 | MFRC522 RFID | The time a card takes to program its memory, and the crystal's start-up; how long a CRC, the self-test, and the Mem command take (the data sheet does not say; none here); whether the CRC bytes of an answer enter the FIFO with RxCRCEn set (they do not here); collisions and RxAlign (there is one card); speeds above 106 kBd; the timer's gating by MFIN and AUX1; the test signals; the registers' effect on the reading distance; the cipher itself (Crypto1), which no register shows; other kinds of cards. The card is blank at each start of a run |
| C12 | MPU6050 | XDA, XCL (auxiliary I2C bus), and the DMP. Not given by the documents: the low-pass filter's order (first order here, with the listed bandwidths), what an axis in standby reads (its last value here), the output while the gyroscope starts (right from the first sample here), the time of a device reset (none here), and whether a real one sets INT_STATUS's bits with their interrupts disabled (it does here) |
| C13 | LSM6DSOX | The finite state machine, the machine learning core, the sensor hub, OIS, DEN, and SPI. The step counter counts the steps set in the part's settings, not the acceleration, since ST does not publish its algorithm. Not given by the data sheet: the filters' order (first order here), the accelerometer self-test's typical value (0.5 g here), and what an empty FIFO reads (0 here). |
| C14 | BME280 | Noise |
| C15 | Gas sensor (MQ-2) | Heater warm-up |
| C17 | A4988 | The current limit |
| C18 | Static RAM | Access times |
| C19 | Op amps | Offset, bandwidth, and slew rate (inputs draw no current) |
| C20 | LM317, LM337 | Thermal shutdown (the data sheets give no temperature for it). Between 15 V and 40 V from IN to OUT (35 V for the LM317LZ), the current limit is a straight line between the typical values |
| C21 | LM386 | BYPASS and bandwidth |
| C22 | MC1488, MC1489 | Short-circuit current limit; MC1489 response-control pins |
| C23 | MAX232 | Charge pumps (VS+ and VS- are not driven) |
| C24 | 74LS122, 74LS123, 74LS221, CD4538B | Pulse width change for small capacitors |
| C25 | CD4046B | SFOUT's output resistance, which the data sheet does not give (100 Ω here) |
| C26 | LM336Z-2.5 | ADJ's effect is proportional to its current, set to give the data sheet's typical ±120 mV over a 10 kΩ potentiometer |
| C27 | Bipolar transistors | Breakdown, leakage, the Early effect, and hFE change with current |
| C28 | MOSFETs | Above a VGS of 7 V the saturation current continues onsemi's figure 1 in a straight line; the gate's capacitance and the effect of temperature |
| C29 | Arduino Uno breadboard footprint | The 0.16 in offset between D7 and D8 |
| C30 | DLC32 machine axes | Acceleration limits and switch bounce |
| C31 | DLC32 | The touch screen |
| C32 | NE555, NE556, LMC555 | The outputs' curves away from the straight lines used. NE555 HIGH is VCC less 1.37 V behind 2.5 Ω, within 0.07 V of the typical drop from 1 to 100 mA (SLFS022K, figure 5-4), and LOW is 5 Ω (figure 5-1, at 5 V; above 40 mA a real one's rises faster). HIGH is about 3.6 V with an LED and 330 Ω at VCC = 5 V, just above a CD4000 input's guaranteed VIH of 3.5 V. The LMC555's resistances come from its typical output voltages at 1.5, 5, and 12 V (SNAS558O, section 5.5) |
| C33 | DRV2605L haptic driver | The exact ROM waveforms: each effect is its strength from the datasheet's effects list (SLOS854 12.1.2), held, ramped, or in pulses whose proportions are a guess, for the time that Adafruit's breakout takes (tools/measurements/feather_i2c_boards; libraries 1 to 5 and 7); the libraries' rated and overdrive voltages and rise and brake times (Table 1), and library 6's times (for LRAs); overdrive, braking, and the time offset registers (0x0D to 0x10); closed-loop back-EMF control, LRA resonance tracking and LRA_PERIOD, and the motor's own spin-up and spin-down; auto-calibration's results (it passes and leaves A_CAL_COMP and A_CAL_BEMF unchanged) and diagnostics' (which pass); a library written while an effect plays, which the chip does not take; audio-to-vibe; RATED_VOLTAGE and OD_CLAMP scaling (full scale is VIN); negative signed RTP values (braking, shown as no drive); the PWM input's filtering (OUT+ follows IN at once); VBAT; over-temperature and over-current flags; the OTP memory |
| C34 | PMSA003I air quality sensor | The sensor's correction between standard-particle (CF=1) and environment concentrations (both read the values set; a real one's were equal up to 4 µg/m³, the most there was to measure), a new start after its supply is switched off and on during a run, why a real one's messages fail (3.6 % of the reads of the one measured with five other boards on its cables, whatever they did, and 1.4 % alone, with no dependence on the bus speed or its update; the sensor takes up to 100 mA at 5 V, which its board's charge pump makes from VIN, so about twice that at 3.3 V: a supply of its own was not tried; tools/measurements/feather_i2c_boards; they are simulated only when chosen), the counts' relation to the concentrations (each is set on its own), the SET and RESET pins, the fan, and how its readings settle after power-up |
| C35 | LTR-390UV light and UV sensor | Noise; the window factor; the light sensor's spectral response (lux and UV index are set directly); INT's strength when low; the registers the data sheet does not describe (0x01 to 0x03, 0x1B to 0x20, 0x27 to 0x2E), which read their reset values and keep nothing: writing them moved a real one to address 0x52 |
| C36 | DS18B20 | A conversion shorter than the data sheet's longest (750 ms at 12 bits), which is the only time it gives. Under parasite power, that a supply below 3.0 V during a conversion or copy always resets the sensor (the data sheet says only that it is not enough), that a low of over 960 µs always does (it says it may), and the current, taken as 5 kΩ (1 mA at 5 V, typical); an open VDD is taken as one at GND. The alarm flag is taken as clear from power-on until a conversion |
| C37 | HX711 | Noise, 80 readings a second (RATE high), a signal on channel B (it reads 0), and a reading that ends while the last one is clocked out (dropped here; the data sheet does not say) |
| C38 | Servo | Its speed is the SG90's commonly quoted 60° in 0.1 s at 4.8 V, not checked against a maker's data sheet; its load, its supply's effect on the speed, and its current are not modeled |
| C39 | DS1307 | The kilohertz square waves' phase (taken to fall as the seconds advance) and SQW/OUT while the clock is halted (taken as low) |
| C40 | E-paper display (Waveshare 2.9 in V2 and V3, SSD1680) | Not compared with a real module. From the SSD1680 data sheet (rev 0.14), the panel's specification (rev 2.1), the module's schematic, and Waveshare's library; what they leave open is taken as follows. The glass: how fast the particles move (a time constant of 120 ms at 15 V, fitted to the library's four-gray waveform); no ghosts that build up, no effect of temperature on the speed, and no wear. Times: frame rate codes other than 50 and 100 Hz (25 Hz a step), 5 ms for a software reset and for powering up, and 1 ms each for the temperature, the loading of a waveform, the detections, the CRC, and the pattern fills. The waveforms in the one-time memory are V3's; a V2's own full update takes about 4.0 s, and its waveform is not known. The temperatures at which the four-gray (90 °C) and fast (100 °C) waveforms are chosen have a range of ±5 °C. RST leaves 0x21 and the bank that partial updates alternate alone, and only 0x12 resets them (inferred from Waveshare's and ESPHome's programs). Commands sent while BUSY is high are lost, but the status read answers. The module's supply lasts 50 ms with RST low, and works from 2.5 V. No effect: VCOM, VGH, the end-of-update option, programming the one-time memory. The CRC and the user ID in the one-time memory read 0. The 3-wire SPI of the BS jumper is not modeled. Which end of the glass the header is at was not checked. While the design is stopped the glass is drawn blank, though its picture is kept for the next run |
| C41 | CAN Pal (TJA1051T/3) | The levels, resistances, thresholds, and the 1 ms limit on a low TX are the data sheet's typical values (rev. 9, tables 7 and 8), not compared with a board. The delay from TX to RX (up to 250 ns), the bus's capacitance (a bus without termination works here, with a warning, and fails on a bench), wire length, current limits, and the board's 5 V converter's start-up |

## Order of work

What the simulator's own code still needs, first to last. Items 1 to 7 need no board that is not at hand; items 8 to 10 wait for one,
and move up when it comes. What a student sees comes before small differences in timing.

1. uCSim: what the modern processors have that it does not show yet, from the same check (the two cores, low-power processors, caches,
   and perhaps how instructions pass through the pipeline).
2. The example design of an RP2040 board of one's own, compared with a real one: the microSD card, the motion sensor, the buttons, the lights, and the charger.
3. What the check of every chip's blocks (docs/reference/features.md) found missing that a program can meet, on the chips at hand: the
   C6's event matrix, and Wi-Fi's promiscuous mode.
4. The Picos: what is left of the RP and RP2350 entries, small differences in timing and settings that few programs use; as they come up.
5. The ESP32-S3: the other S3 entries.
6. The ESP32-C3 and ESP32-C6: E1's remaining peripherals, then the rest of E2.
7. Small leftovers on the boards at hand: what is left of B1 for the Feathers and the XIAOs, the component limits, G24, M4, and the
   circuit's N1 to N3 and MC3 when a lab circuit or another board family meets them.
8. The ESP32, checked on an ESP32-DevKitC-32E: ESP32-15's blocks without a model that a sketch meets (the ULP, the
   SD/MMC host), then the other ESP32 entries, and D6 and B1 for that board.
9. The newer AVR chips (P4): the ATmega4809's entries against an Arduino Nano Every, then the ATtiny3227 and the AVR128DB48.
10. The SAMD21 (P6), checked on the QT Py boards.
11. The ESP32-S2: S2-8, S2-5, S2-6, and S2-7, from the manual, since no board is at hand; then the other S2 entries.

What needs a person, another computer, or a decision:

- The Windows version on a Windows computer as students have: the Feather's speed with the six boards (B2). A real phone with the
  Mac's Bluetooth, and with a radio board (S3-26).
- The first Feather labs: what the lab handouts show when they are written.
- The camera, microphone, and speakers of the user's PC in a design (P7), then the real breakouts when they come.

- The PMSA003I's failed messages with the sensor on a supply of its own.
