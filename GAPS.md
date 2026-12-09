# Gaps

What uBoardSim does not yet simulate. The goal for every microcontroller is a simulation that matches its datasheet in
every detail, so any difference from the datasheet is a gap. Each entry has an ID. A commit that closes a gap removes
its entry; a commit that finds a new gap adds one. The README describes what is simulated; this file lists what is not.

The AVR chips, the breadboard parts, the RP2040, the RP2350, and the ESP32-S3 have been audited. The ESP32 and ESP32-S2
have not; until they are, the "not modeled" statements in their README sections are the record of their gaps.

## How the AVR entries were found

1. **Register map.** `avr-gcc -mmcu=<chip> -E -dD` on `<avr/io.h>` lists every I/O register and named bit the toolchain
   knows for the chip.
2. **Simulator hooks.** Each chip model's I/O addresses with a read hook, a write hook, or neither.
3. **Datasheet chapters.** Each chapter checked against the source for behavior that is not a register: fuses, timing
   delays, programming interfaces, and instruction availability.

A register with no hook is a gap unless it is plain storage. These have no hook and are not gaps: GPIOR0 to GPIOR2,
EEDR and EEAR (read by the EEPROM at the strobe), SPL, SPH, and SREG (the CPU's), TWBR, TWAR, and TWAMR (read by the TWI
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

An ATmega48-20PU, the original ATmega48, programmed with a USB ISP programmer. The simulator offers it as a chip of
its own: the ATmega48PA with the signature 0x1E 0x92 0x05 and without BODS and BODSE in MCUCR. DIP parts of the
ATtiny85, ATtiny84A, ATtiny2313A, and ATmega328P are to join it, and an Arduino Mega 2560 can run measurement sketches
on the ATmega2560 with no programmer. The programmer has no debugWIRE, JTAG, or high-voltage programming, so no
measurement may program RSTDISBL or DWEN.

- **V2. Timer timing.** An Arduino Uno and an Arduino Mega measured it (`tools/measurements/v2_timers`), and the
  simulator follows: the prescaler starts from 0 one cycle after a PSRSYNC write, so a prescaled timer first counts
  N + 1 cycles after it (the datasheet's "1 to N+1"); TSM with PSRSYNC halts a timer at clk/1 too, and a released
  timer counts from the cycle after the release; a TCNT write blocks the CTC clear; a T0 edge counts in the third
  cycle; ICR1 holds the count 2 cycles after an ICP1 edge, a cycle earlier than a T1 edge counts; and ACO changes 6
  cycles after the comparison rises and 4 after it falls, with the bandgap against AIN1 switched between 0 and 5 V at
  16 MHz (an analog delay before the 2-cycle synchronizer, which the simulator gives in nanoseconds and ignores the
  input difference for). A follow-up (`tools/measurements/v2b_flags`) showed that clearing a timer flag in the cycle
  a match sets it leaves it clear, and that a timer released from TSM at clk/1 or clk/8 counts as the simulator now
  does. Open: Timer2's prescaler and the ATtiny parts' comparators, which take the same delays unmeasured.

- **V3. CLKO in sleep.** The datasheet does not say what CLKO outputs in the sleep modes. The simulator stops it in
  power-down and power-save, where the oscillator stops, and keeps it running in the others. The ATmega48, with CKOUT
  programmed, can show it.

- **V4. DWDR without a debugger.** On the ATmega328P with DWEN unprogrammed, DWDR reads 0xFF and ignores writes, as
  an Arduino Uno measured (`tools/measurements/v2_timers`), and the simulator does the same. The ATmega48 to 168 and
  the ATtiny25/45/85 and 24/44/84 are not measured, and keep DWDR as plain storage.
- **V5. ATtiny2313A DWDR.** The ATtiny2313A/4313 datasheet describes DWDR but gives it no address, and its register
  summary lists 0x1F as reserved. The ATtiny2313A can show whether any I/O address behaves as DWDR.

## Every AVR chip

### CPU and instruction set

- **G19. Undefined opcodes and instructions a chip lacks.** The datasheets leave both undefined. An Arduino Uno R3
  and an Arduino Mega measured the ATmega328P's and ATmega2560's reserved opcodes and the instructions of other AVR
  cores (`tools/measurements/g19_opcodes`), with Timer1 cycle counts, and the simulator runs them as measured. Still
  open: the ATmega48PA, 88PA, and 168PA and the ATtiny parts, which run reserved opcodes as NOP and stop at
  instructions they lack (the ATmega48 can be measured with the programmer setup); ELPM Rd, Z and ELPM Rd, Z+ on the
  ATmega328P, which stop; whether 0x95B8 resets the watchdog, as WDR (0x95A8) does; and SPM's 4 cycles on the ATtiny
  parts, which take the ATmega parts' measured count.

### Clocks

- **G4. Clock start-up delays.** The fuses choose the clock, its start-up times, and the XTAL pins on every AVR chip
  (the Arduino Mega has no fuse properties: its ATmega2560 runs with the Mega's fuses, a 16 MHz crystal). The
  datasheets give the reset delays at VCC = 5 V: 4.1 ms and 65 ms on the ATmega chips (4 ms and 64 ms for the
  ATmega2560's 128 kHz oscillator) and 4 ms and 64 ms on the ATtiny chips. The watchdog oscillator that times them
  changes with the supply voltage; the simulator uses the 5 V delays at every voltage. The ATtiny25/45/85's PLL clock
  table gives its power-down start-up as 14 CK, 1K or 16K CK, and 4 or 64 ms, and its additional delay from reset as
  4 ms; the simulator times the reset time-out as 14 CK and 4 ms, as for the other sources, and the ATtiny85 can
  measure it.
- **G6. OSCCAL.** Stored; writing it does not change the clock frequency. The datasheets give only typical curves
  of the RC oscillator's frequency against OSCCAL, so the model waits for the ATmega48's measured frequency at each
  OSCCAL value.

### Fuses, reset, and lock bits

- **G9. RESET as a weak port pin.** RSTDISBL makes RESET a port pin on every chip that has it (PC6, PB5, PB3, and
  PA2). The ATtiny25/45/85 datasheet calls that pin a weak I/O pin; the simulator drives it as strongly as the other
  pins.
- **G11. Lock bits by SPM on the ATtiny chips.** The ATtiny datasheets list writing the lock bits by SPM among the
  flash write times but describe only reading them with RFLB; the simulator lets RFLB only read. An ATtiny can show
  whether SPM with RFLB writes the lock bits.

### Programming and debugging

- **G12. Serial programming's lock bits.** Lock bit mode 3 should also stop reading the flash and EEPROM; the
  simulator stops only writing. To be measured on the ATmega48 with the programmer (a chip erase clears the lock bits
  afterward). The ATmega328P family's and the ATmega2560's datasheets give no tWD_FUSE; the simulator uses tWD_FLASH
  (4.5 ms).
- **G13. DWDR.** With DWEN programmed, RESET is the debugWIRE line, pulled up, which neither resets the chip nor works
  as a port pin. DWDR (I/O 0x31 on the ATmega328P family, 0x22 on the ATtiny25/45/85, 0x27 on the ATtiny24/44/84)
  reads 0xFF and ignores writes on the ATmega328P, as measured, and is plain storage on the other parts; see V4 and V5
  for what remains open. The debugWIRE
  wire protocol is out of scope: a debugger connects to the simulator's GDB server instead.
- **G14. OCDR on the ATmega2560.** A write to OCDR sets IDRD, and a read returns OCDR's 7 low bits with IDRD as bit 7,
  as the datasheet describes and as an Arduino Mega 2560 reads it (`tools/measurements/v6_ocdr`, on a board with the
  Mega's standard high fuse, 0xD8, which leaves OCDEN and JTAGEN unprogrammed); with no debugger to clear it, IDRD
  stays set until a reset. The JTAG protocol (boundary scan, programming, and on-chip debugging) is out of scope: a
  debugger connects to the simulator's GDB server instead.

## Debugging

Students write their programs in Arduino IDE 2 or VS Code. A debugger in either connects to a chip through a GDB server,
which a simulator can provide in place of a hardware debugger.

- **D2. Arduino IDE 2 and VS Code configuration.** `tools/debugging` holds VS Code launch configurations (avr-gdb for
  the AVR boards, arm-none-eabi-gdb for the Pico boards, xtensa-esp32s3-elf-gdb for the Feather, and
  riscv32-esp-elf-gdb for the XIAO ESP32C3) and Arduino IDE 2 `platform.local.txt` files (for the Arduino AVR Boards,
  rp2040:rp2040, and esp32:esp32 platforms) that point a debugger at the GDB server. avr-gdb's command line and its
  machine interface (which VS Code's C/C++ extension uses), gdb-multiarch on the RP2040 and RP2350 (pico-examples'
  hello_serial) and on the ESP32-C3 (a short program in SRAM, with no ELF file), and Espressif's GDB on the ESP32-S2
  (ESP-IDF's hello_world) and the ESP32-S3 (CircuitPython) were tried against the server; riscv32-esp-elf-gdb, VS Code
  itself, and the Arduino IDE 2 were not. The Arduino IDE's debugger is the cortex-debug extension, made for ARM, and whether it works with avr-gdb
  must be tried on the desktop.
- **D4. CircuitPython debugging.** GDB debugs the CircuitPython interpreter, not the student's Python. CircuitPython
  has the REPL and print but no step debugger. What the simulator should offer is an open design question.
- **D6. Espressif chips while halted.** A halt stops the cores and their cycle counters (CCOUNT, and the ESP32-C3's
  mpccr), and the peripherals run on; whether CCOUNT counts while an Xtensa core is halted for debugging, and whether
  mpccr counts while the ESP32-C3's core is halted, are not established. Espressif's OpenOCD also enables the
  ESP32-S2's, ESP32-S3's, and ESP32-C3's super watchdog auto-feed at a halt; the simulator has no super watchdog. A
  step can enter an interrupt handler. GDB's `load` does not program the flash. The ESP32-C3's debug mode CSRs (dcsr,
  dpc, dscratch) are not in its target description, since the core does not have them.

## ATmega328P family and ATmega2560

- **M2. Read-while-write.** The datasheet leaves undefined what happens when the CPU reads the RWW section (an
  instruction fetch, LPM, or an interrupt vector) while RWWSB is set; it says only that the software may end up in an
  unknown state. The simulator reads the flash as it is. Measuring it needs a chip with a boot loader section (the
  ATmega88 and up), such as the ATmega328P of the validation hardware; the ATmega48 has none.
- **M4. Timer2 asynchronous wake-up timing.** The cycle-exact start of a wake-up from power-save on the timer clock.
- **M5. ADC clock phase.** An Arduino Uno and Mega measured it (`tools/measurements/m5_adc`): the ADC prescaler starts
  when ADEN is set, a conversion the program starts waits for the next ADC clock edge, so its end moves in steps of
  one ADC clock, and the simulator does the same at prescalers 2, 8, and 128. Open: a conversion started two cycles
  after ADEN at prescaler 128 sets ADIF up to 5 cycles later in the simulator than on the chips; a conversion started
  by the same write that sets ADEN, which takes no wait (not measured); and a differential conversion the program
  starts, which takes 13 ADC clocks where the datasheet gives 14 while CKADC2 is high (the ATmega2560).

G14 covers the ATmega2560's JTAG.

## ATtiny25/45/85

- **T85-11. USI output latch (all three ATtiny families).** With an external clock, DO (or SDA) changes one CPU cycle
  after the USCK edge that opens the output latch, and the latch holds 1 after a reset; the datasheet gives neither
  the delay nor the reset value. The reset value is the one AVR310's start condition needs. Both can be measured on
  a chip.
- **T85-4. Timer/Counter1 flag and read-back synchronization.** The datasheet says TCNT1 and the flags OCF1A, OCF1B,
  and TOV1 read back after a synchronization delay, and its synchronization figure gives "1 PCK", "~1 CK", and "1..2
  PCK" delays without saying clearly which signal has which. The simulator reads them without delay. A TCNT1 write is
  simulated: it reaches the counter a cycle later, or two in asynchronous mode (the datasheet's most). Only an ATtiny85
  can settle this.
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
the datasheet. RP-2, RP-5, RP-11, RP-15, and RP-17 carry a proposed measurement.

- **RP-1. XIP cache.** XIP reads go straight to the flash array, without wait states, whatever XIP_CTRL says. XIP_CTRL,
  FLUSH, STAT, CTR_HIT, CTR_ACC, and the STREAM registers are plain storage: STAT reads 0 (its reset value is 0x2, and
  FLUSH_READY reads 1 once a flush ends), the counters never count, a streaming read never fetches, and DREQ_XIP_STREAM
  (37) never asserts. XIP_AUX, the DMA's fast access to the XIP FIFOs, is plain storage. The XIP SRAM at 0x15000000 is
  the cache's own memory on the chip; the simulator keeps it as separate storage that is always accessible, so disabling
  or flushing the cache changes nothing, flash lines never appear in it, and CTRL.POWER_DOWN does not make its accesses
  fail (the header: a bus error). Writes to the XIP window are ignored; with CTRL.ERR_BADWRITE set, its reset value, a
  write to an alias other than 0x10000000 should fault, and a write to that alias deallocates a matching cache line.
- **RP-2. Flash timing and the SSI.** The flash (a W25Q16JV, as on the Pico) programs and erases at once and never reads
  BUSY; Winbond's datasheet gives a page program of 0.4 ms and a 4 KB sector erase of 45 ms, typical. The SSI's BAUDR,
  RX_SAMPLE_DLY, and frame timing are ignored, SR never reads BUSY, TXFLR reads 0, its interrupts (IMR, ISR, RISR, and
  the clear registers) and DMA (DMACR, DREQ_XIP_SSITX and DREQ_XIP_SSIRX, 38 and 39) are not modeled, and CTRLR0 starts
  at 0x00070000 where the header gives 0. XIP reads ignore the SSI's configuration, so a program that breaks boot2's
  setup still runs from the flash. To measure: time `EEPROM.commit()` (a sector erase and its pages programmed) with
  `micros()`; the simulator returns in microseconds.
- **RP-3. Resets, the power-on state machine, and the watchdog.** RESETS rebuilds only PWM, the ADC, SPI, I2C, DMA, PIO,
  and USB in their reset state. The timer held in reset stops counting but keeps its count, alarms, and interrupt
  registers; the UARTs, IO_BANK0, PADS_BANK0, IO_QSPI, PADS_QSPI, the PLLs, the RTC, SYSCFG, and BUSCTRL keep their
  registers; and a block held in reset still answers its registers. RESET_DONE follows RESET at once. PSM's FRCE_ON,
  FRCE_OFF, and WDSEL are storage and DONE always reads 0x1FFFF, so FRCE_OFF's PROC1 bit, which pico-sdk's
  `multicore_reset_core1` sets and clears, leaves core 1 running. A watchdog reset restarts the whole chip, where the
  headers have it reset the blocks that RESETS.WDSEL and PSM.WDSEL select; either core's SYSRESETREQ restarts the whole
  chip too, and what it resets on the hardware is unverified. WATCHDOG TICK's COUNT field reads 0, and CTRL.PAUSE_JTAG
  is ignored.
- **RP-4. Oscillators, PLLs, and clock generators.** The crystal oscillator is stable as soon as it is enabled
  (STARTUP's delay is ignored); its DORMANT and COUNT registers are storage, so the dormant word does not stop the chip
  and a count never counts down. The ring oscillator runs at its nominal 6.5 MHz whatever CTRL.FREQ_RANGE, FREQA, FREQB,
  and DIV say (its spread across chips, voltage, and temperature is unverified); RANDOMBIT alternates 0 and 1; COUNT and
  DORMANT are storage; and STATUS lacks DIV_RUNNING. The PLLs lock at once, and FBDIV's and the VCO's ranges are not
  checked. The GPOUT0 to GPOUT3 generators are storage (function 8 on GPIO 21, 23, 24, and 25 drives nothing), the GPIN
  inputs read as stopped, the glitchless muxes switch at once, CLK_SYS_RESUS and the CLOCKS interrupt (IRQ 17) are not
  modeled, ENABLED0 and ENABLED1 read all ones whatever ENABLE, KILL, SLEEP_EN, and WAKE_EN say, and a CLK_USB_DIV or
  CLK_ADC_DIV INT of 0 divides by 1 (the header describes 0 as the largest divisor). The frequency counter finishes at
  once, sets only DONE in FC0_STATUS (never PASS, RUNNING, WAITING, FAIL, SLOW, FAST, or DIED), and reports the exact
  frequency, ignoring FC0_REF_KHZ, MIN_KHZ, MAX_KHZ, INTERVAL, and DELAY.
- **RP-5. SysTick's reference clock.** The chip never drives the Cortex-M0+'s SysTick reference, so SysTick with
  CLKSOURCE 0 never counts, and SYST_CALIB reads 0 (NOREF clear, so software can select the reference). The headers do
  not say what the RP2040 drives there; the datasheet's answer is unverified. To measure: run SysTick with CLKSOURCE 0
  and a reload of 0xFFFFFF for 100 ms of `micros()`, then print the count and SYST_CALIB.
- **RP-6. SYSCFG, SYSINFO, and VREG_AND_CHIP_RESET.** SYSCFG is storage: PROC0_NMI_MASK and PROC1_NMI_MASK do not make
  the selected interrupts their core's NMI, PROC_IN_SYNC_BYPASS and PROC_IN_SYNC_BYPASS_HI change nothing (see RP-9),
  PROC_CONFIG's HALTED bits do not follow a debugger's halt, DBGFORCE has no effect, and MEMPOWERDOWN leaves every
  memory accessible. SYSINFO's GITREF_RP2040 reads 0; the hardware's value is unverified, and any board can read it at
  0x40000040. VREG's VSEL and the brown-out detector (BOD) have no effect, and VREG.ROK reads 0 (not in regulation) on a
  running chip.
- **RP-7. Bus fabric and BUSCTRL.** Every access takes the core's zero-wait-state cycle count: the cores and DMA never
  contend for an SRAM bank or a peripheral, APB registers take no extra cycles (how many the bridge adds is unverified),
  and XIP adds none (RP-1). BUSCTRL is storage: BUS_PRIORITY changes nothing, BUS_PRIORITY_ACK reads 0 where the header
  has it go to 1 once the arbiters take the new priorities, PERFCTR0 to PERFCTR3 never count, and PERFSEL0 to PERFSEL3
  read 0 where their reset value is 0x1F.
- **RP-8. SIO.** Each divider's result is ready at once: DIV_CSR.READY never reads 0, and QUOTIENT and REMAINDER read
  within the hardware's 8 cycles return the final result (what the hardware returns then is unverified). The
  interpolators are storage: ACCUM, BASE, and CTRL hold what is written, and the lane results (PEEK, POP, and FULL),
  BASE_1AND0, and the ACCUMn_ADD aliases compute nothing. GPIO_HI_OUT and GPIO_HI_OE do not drive the QSPI pins. Reading
  an empty FIFO returns 0 (the hardware's value is unverified). GPIO_IN's synchronizer is in RP-9.
- **RP-9. GPIO, pads, and IO_QSPI.** An input reaches SIO, PIO, and the other peripherals in the cycle it changes; the
  headers describe a 2-flip-flop synchronizer on each GPIO input to SIO and to PIO (bypassed only through
  PROC_IN_SYNC_BYPASS and INPUT_SYNC_BYPASS), which delays it 2 cycles. IRQOVER in GPIOn_CTRL is ignored; STATUS lacks
  OUTFROMPERI, OEFROMPERI, IRQFROMPAD, and IRQTOPROC; DORMANT_WAKE_INTE, INTF, and INTS read 0 and ignore writes. A pad
  with both pulls enabled reads high, where pico-sdk's `gpio.h` describes a bus keeper that holds the pin's last level;
  a pin with no pull, no driver, and no outside level reads low. Drive strength, slew rate, the Schmitt trigger, and
  VOLTAGE_SELECT have no effect. IO_QSPI's STATUS and interrupt registers read 0 (IO_IRQ_QSPI, 14, is never raised),
  only SS's OUTOVER acts, and PADS_QSPI is storage. The UART's CTS and RTS, the clock inputs and outputs (function 8),
  and USB's VBUS and overcurrent pins (function 9) drive and read nothing.
- **RP-10. RTC.** Plain storage. CTRL.RTC_ACTIVE never sets, so pico-sdk's `rtc_set_datetime`, which waits for it, never
  returns. The date and time never advance on clk_rtc, CLKDIV_M1 and the leap-year control do nothing, the alarm in
  IRQ_SETUP_0 and IRQ_SETUP_1 never matches (MATCH_ACTIVE never sets, which pico-sdk's alarm functions also wait for),
  and RTC_IRQ (25) is never raised.
- **RP-11. UART.** A byte written to UARTDR leaves at once, so the transmit FIFO always reads empty: UARTFR's TXFF and
  BUSY never set, TXRIS rises with each write rather than at the UARTIFLS level, and the transmit DREQ is always ready.
  RXRIS and RTRIS both rise with each received byte, where the hardware raises RXRIS at the UARTIFLS level and RTRIS
  after the line is idle with data waiting. With LCR_H.FEN clear the FIFOs stay 32 deep (the hardware holds one
  character). The RX pin is not read; loopback (CR.LBE), break (LCR_H.BRK), the error bits in UARTDR and UARTRSR (FE,
  PE, BE, and OE), CTS and RTS flow control, the modem status interrupts, IrDA (CR.SIREN and UARTILPR), and
  DMACR.DMAONERR are not modeled; CR.TXE and CR.RXE are ignored. To measure: time `Serial1.write()` of 64 bytes and
  `Serial1.flush()` at 9600 baud with `micros()`; the line needs about 67 ms (640 bit periods), and the simulator
  returns at once.
- **RP-12. SPI.** RTRIS rises as soon as the controller is idle with data waiting, rather than after the PL022's
  timeout, and SSPICR's RTIC does not clear it. With SPH clear the hardware raises CSn between frames, and the gap this
  adds between back-to-back frames is not modeled (its length is unverified). In device mode the controller reads no
  pins and drives no TX pin: it reaches a controller only on the same `ISpiDevice` bus. The TI and Microwire formats'
  signal timing and CR1.SOD are not modeled.
- **RP-13. I2C.** Each SCL period takes HCNT+LCNT+SPKLEN+7 cycles of clk_sys; the DW_apb_i2c's formulas give
  HCNT+SPKLEN+7 for the high period and LCNT+1 for the low (unverified against the datasheet), and the high period also
  waits for SCL to rise through the pull-up. The SDA and SCL pins are not driven (the README's I2C entry); 10-bit
  addressing, general calls, IC_SLV_DATA_NACK_ONLY, MASTER_ON_HOLD, spike suppression, and SDA_HOLD and SDA_SETUP timing
  are not modeled. After an abort the transmit FIFO accepts commands again at once, where the hardware holds it flushed
  until IC_CLR_TX_ABRT is read. IC_TAR and the SCL counts take writes while the controller is enabled; the headers allow
  them only while IC_ENABLE[0] is 0.
- **RP-14. ADC.** CS.READY reads 1 as soon as EN is set, with no start-up time. Conversions are exact: noise, offset,
  and nonlinearity are not modeled, and ERR and ERR_STICKY never set. A DIV with a fraction starts conversions at the
  next whole cycle instead of averaging 1 + INT + FRAC/256. An input with no voltage set reads 3.3 V or 0 V from its
  pin's digital level, so a floating input reads 0.
- **RP-15. PWM.** A phase-correct slice's period is 2 TOP counts; pico-sdk's `pwm.h` says phase-correct mode halves the
  output frequency, which gives 2 (TOP + 1) (as does the datasheet's period formula, unverified here). The B input is
  sampled once each 64 cycles, so edges closer together are missed (the hardware samples each cycle; its maximum input
  rate is unverified), and it is read only from GPIO 2n + 1, not also GPIO 2n + 17. PH_ADV and PH_RET take effect at
  once. To measure: count slice 0's wraps with a DMA channel paced by DREQ_PWM_WRAP0 for 10,000 transfers, timed with
  `micros()`, with the slice phase-correct at TOP 3 and DIV 255: 8 × 255 cycles a wrap by the formula, 6 × 255 in the
  simulator.
- **RP-16. DMA.** Clearing CTRL.EN does not pause a busy channel. DREQ_XIP_STREAM, DREQ_XIP_SSITX, and DREQ_XIP_SSIRX
  never assert (RP-1, RP-2). CHn_DBG_CTDREQ, FIFO_LEVELS, and CHAN_ABORT read 0. Transfers take one cycle each and never
  wait for the cores or for each other (RP-7).
- **RP-17. PIO.** Inputs are read in the cycle they change, without the 2-cycle synchronizer, and INPUT_SYNC_BYPASS is
  storage. EXECCTRL.OUT_STICKY is not modeled. DBG_PADOUT and DBG_PADOE can read bits 30 and 31, which the header says
  are 0 on the RP2040. To measure: on a pin a state machine drives, with no wiring, run `set pins, 1`, three `in pins,
  1`, and a `push`; the pushed bits show the cycle the new level arrives in, and the simulator shows it in the first
  `in`.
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
their estimated cycle counts appear only as a measurement (RP2350-5). The TICKS block, the timers' DBGPAUSE and SOURCE,
the boot RAM's WRITE_ONCE registers, SYSINFO's CHIP_ID (0x30004927, revision 3, which appendix C gives for both the A3
and A4 steppings), and the GPIO coprocessor's instructions as pico-sdk's `gpio_coproc.h` issues them match these sources
and have no entry. Where a shared model's gap is the RP2040's, the entry refers to it.

The owner's Raspberry Pi Pico 2 W runs pico-sdk programs or Arduino sketches (the arduino-pico core) that print to USB
serial, and no measurement below needs wiring; a program built for the Pico 2 runs on it except for the LED and the
radio (RP2350-22). The chip's stepping is unverified: appendix C tells A3 from A4 by the boot ROM's byte at 0x13 (3 or
4), and which errata apply depends on it. Every entry changes what some program can see. Measurable on the Pico 2 W:
RP2350-2 (the factory OTP rows), RP2350-5, RP2350-7 (the ring oscillator), RP2350-8 (SYSRESETREQ), RP2350-11, RP2350-12
(WDATA_RDY's 57 cycles), RP2350-14, RP2350-19, and RP2350-21 (GITREF_RP2350); RP2350-5, RP2350-7, RP2350-8, RP2350-11,
RP2350-14, and RP2350-19 carry a proposed measurement.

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
  signature handling are the ROM's own; what it reads from the chip differs. OTP is blank (RP2350-3), so the factory
  rows (CHIPID0 to CHIPID3, RANDID0 to RANDID7, ROSC_CALIB, LPOSC_CALIB, NUM_GPIOS, and INFO_CRC0 and INFO_CRC1) read 0:
  pico-sdk's `pico_get_unique_board_id`, which asks the ROM's `get_sys_info` for the chip information, cannot return a
  board's factory ID. `LoadUf2` writes each block of the rp2350-arm-s, absolute, and data families at its own address;
  it skips the rp2350-arm-ns family (0xE48BFF5B) and does not place blocks in a partition as the ROM's UF2 download
  would (how the ROM places them is unverified here). BOOTSEL mode's mass storage and PICOBOOT interfaces take no
  transfers (as RP-18), UART boot is never chosen (the QSPI data lines read low), and there is no RUN pin, so
  CHIP_RESET's HAD_RUN_LOW and DOUBLE_TAP never set.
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
- **RP2350-5. Cortex-M33 core.** The private peripheral bus outside the System Control Space reads 0 and ignores writes:
  DWT (whose CYCCNT never counts, so a cycle count taken with it reads 0), ITM, and FPB do nothing, DEMCR holds what is
  written and its TRCENA enables nothing, and EPPB at 0xE0080000 (NMI_MASK0, NMI_MASK1, and SLEEPCTRL) is not modeled,
  so no interrupt becomes an NMI and SLEEPCTRL's LIGHT_SLEEP and WIC sleep do nothing. MSPLIM and PSPLIM are not checked
  (no stack overflow UsageFault), floating-point context is stacked at once rather than lazily (FPCCR.LSPEN is ignored
  and LSPACT never sets), and FPCCR resets to 0xC0000004 where `m33.h` gives 0x20000472. MVFR0 to MVFR2 read 0x10110021,
  0x11000011, and 0x00000040 where `m33.h` gives 0x60540601, 0x85000089, and 0x00000060; which the chip reads is
  unverified. To measure: read CPUID, FPCCR, and MVFR0 to MVFR2 (0xE000ED00, 0xE000EF34, 0xE000EF40 to 0xE000EF48) at
  the start of a program, and time 10,000 iterations of a loop of an LDR, an ADD, and a taken branch with SysTick on the
  processor clock (CLKSOURCE 1); the simulator's cycle counts are estimates.
- **RP2350-6. Coprocessors.** MCR, MRC, MCRR, MRRC, and CDP to the GPIO coprocessor, the DCP, and the RCP take the
  core's estimated cycles; the coprocessors' own timing is not modeled. The DCP's refined quotients and roots are
  replaced by the correctly rounded result, so ddiv_fast and sqrt_fast can differ from the hardware in the last bit, and
  the bit layouts of RCMP, RXVD, and REFD are the model's own (README). The RCP's canary values come from the model's
  own hash of the salt and tag (the datasheet does not give the function), its random delays are not modeled (erratum
  E26 concerns them), and a failed check raises a fault where the model's source says the hardware stops the core.
- **RP2350-7. Oscillators, PLLs, and clock generators.** As RP-4 for the frequency counter, the GPOUT generators, the
  GPIN inputs, the glitchless muxes, CLK_SYS_RESUS, the PLLs' locking and ranges, and the oscillators' DORMANT and COUNT
  registers, with these differences. The ring oscillator runs at a nominal 96 MHz before its divider whatever FREQA,
  FREQB, CTRL.FREQ_RANGE, RANDOM, and PHASE say, so clk_ref at boot is 12 MHz; section 8.3.1 gives a nominal 11 MHz at
  boot, between 4.6 and 19.6 MHz. DIV starts at 0xAA08 (section 8.3.7's default divisor of 8; the header's description
  says 32). RANDOMBIT alternates 0 and 1, where it reads the oscillator's output, and RANDOM's LFSR is not modeled. The
  crystal oscillator is stable at once (section 8.2.4: STARTUP's default delay is 1 ms). The low-power oscillator is
  taken as 32.768 kHz (unverified). ENABLED0 and ENABLED1 read 0 whatever runs. CLOCKS_IRQ (30), PLL_SYS_IRQ (42), and
  PLL_USB_IRQ (43) are never raised, and the PLLs' LOCK_N sticky bit and interrupt registers are storage. To measure:
  print pico-sdk's `frequency_count_khz(CLOCKS_FC0_SRC_VALUE_ROSC_CLKSRC)` in a program; the simulator reports 96,000
  kHz over the boot ROM's divisor exactly.
- **RP2350-8. Resets, the power-on state machine, the watchdog, and reset reasons.** As RP-3 for RESETS, PSM (DONE reads
  0x01FFFFFF, so `multicore_reset_core1` leaves core 1 running), and the watchdog's whole-chip reset. A watchdog reset
  sets CHIP_RESET.HAD_WATCHDOG_RESET_PSM whatever PSM.WDSEL and POWMAN.WDSEL select, and POWMAN.WDSEL is storage; either
  core's SYSRESETREQ restarts the whole chip and leaves CHIP_RESET at 0 and the watchdog's REASON as it was; what it
  resets and reports on the hardware is unverified. HAD_BOR, HAD_DP_RESET_REQ, HAD_RESCUE, HAD_GLITCH_DETECT,
  HAD_SWCORE_PD, and the other watchdog reasons never set. To measure: in a program that writes a mark to a watchdog
  scratch register and then calls `NVIC_SystemReset()`, print POWMAN.CHIP_RESET (0x4010002C), WATCHDOG.REASON
  (0x400D8008), and the scratch registers after the restart; the simulator prints 0, the earlier REASON, and the kept
  scratch values.
- **RP2350-9. Power manager.** STATE requests take effect at once and power nothing down: the switched-core power-down,
  its wake-ups (PWRUP0 to PWRUP3, the timer alarm), CURRENT_PWRUP_REQ, LAST_SWCORE_PWRUP, POW_DELAY, SEQ_CFG,
  DBG_PWRCFG, and BOOTDIS are storage. VREG (VSEL and its other fields), VREG_CTRL, VREG_LP_ENTRY and VREG_LP_EXIT, BOD
  and its low-power registers, and LPOSC have no effect, and VREG_STS keeps its reset value. The always-on timer is
  storage: READ_TIME never advances from SET_TIME, the alarm never fires, POWMAN_IRQ_TIMER (45) and POWMAN_IRQ_POW (44)
  are never raised, and TIMER's USING_XOSC, USING_LPOSC, USING_GPIO_1KHZ, and USING_GPIO_1HZ never set, so pico-sdk's
  `aon_timer_get_time` returns the set time and `powman_timer_set_1khz_tick_source_xosc` and `_lposc` hang on a running
  timer. EXT_TIME_REF and the GPIO time references read no pin. A write without the 0x5AFE password sets BADPASSWD and
  is ignored, as the header describes.
- **RP2350-10. Glitch detector.** Storage. Section 10.9 has a detector that fires set its TRIG_STATUS bit and, while the
  block is armed, reset the switched-core domain for about 120 µs and set CHIP_RESET.HAD_GLITCH_DETECT; the simulator
  has no supply glitches, so TRIG_STATUS stays 0, and TRIG_FORCE sets nothing and resets nothing. ARM, DISARM,
  SENSITIVITY, and LOCK hold what is written: their values (ARM's 0x5BAD, DISARM's 0xDCAF, SENSITIVITY's inverted
  copies) select nothing, and LOCK locks nothing.
- **RP2350-11. TRNG.** A sample is ready the moment it is asked for: TRNG_BUSY reads 0, EHR_VALID sets at once, and
  SAMPLE_CNT1 and TRNG_CONFIG's source selection have no effect. The bits come from a pseudorandom generator with a
  fixed seed, so every run reads the same sequence (pico-sdk's `get_rand_32` included). The health tests (AUTOCORR_ERR,
  CRNGT_ERR, and VN_ERR), AUTOCORR_STATISTIC, RST_BITS_COUNTER, the BIST counters, and RNG_DEBUG_EN_INPUT are not
  modeled, and TRNG_IRQ (39) is never raised. RNG_VERSION reads 0x8C, where the header gives a reset of 0 with fields
  that describe the configuration; the hardware's value is unverified. To measure: with RND_SOURCE_ENABLE set and
  SAMPLE_CNT1 at its reset value, time with `time_us_32()` until TRNG_VALID reads 1, and print RNG_VERSION (0x400F01C0);
  the simulator takes no time.
- **RP2350-12. SHA-256.** Each 16th word is digested at once: WDATA_RDY never goes low (the header: for 57 cycles after
  the 16th word), SUM_VLD never goes low while a block is written, and ERR_WDATA_NOT_RDY never sets. A byte or halfword
  write to WDATA reaches the model as a word (RP2350-16's lane replication), where the header has the block assemble
  bytes and halfwords into words, so pico-sdk's `sha256_put_byte` gives a wrong digest. DREQ_SHA256 (54) never asserts
  and CSR.DMA_SIZE is storage, so pico-sdk's `pico_sha256` with DMA waits forever.
- **RP2350-13. HSTX.** HSTX_CTRL's CSR, BIT0 to BIT7, EXPAND_SHIFT, and EXPAND_TMDS hold what is written. HSTX_FIFO at
  0x50600000 is unmapped, so a write to it faults; no pin is driven (HSTX is function 0 on GPIO 12 to 19), DREQ_HSTX
  (52) never asserts, and clk_hstx drives nothing.
- **RP2350-14. QMI and the flash.** As RP-2 for program and erase timing (the 4 MB flash takes the W25Q16JV model's
  commands). Direct mode exchanges each DIRECT_TX write serially at once: IWIDTH (dual and quad) and OE are ignored,
  BUSY and TXFULL never set, TXEMPTY always reads 1, and the receive FIFO reports full at 4 entries (its depth is
  unverified). M0_TIMING, M0_RFMT, M0_RCMD, M0_WFMT, M0_WCMD, and the M1 registers are storage: XIP reads go straight to
  the flash through ATRANS0 to ATRANS3 whatever they say, and nothing answers chip select 1 (no PSRAM, as on the Pico 2
  W). The JEDEC ID reads 0xEF4015 and the device ID 0x14, a 16 Mbit part's, for the 4 MB flash; the Pico 2 W's flash
  part and its IDs are unverified. SFDP (5Ah) and the quad commands are ignored. DREQ_XIP_QMITX and DREQ_XIP_QMIRX (50
  and 51) never assert. To measure: print the JEDEC ID read with pico-sdk's `flash_do_cmd` (0x9F), and time
  `flash_range_erase` of one 4 KB sector and `flash_range_program` of one 256-byte page with `time_us_32()`; the
  simulator returns in microseconds.
- **RP2350-15. XIP cache.** The cache is not modeled: XIP_CTRL (EN_SECURE, EN_NONSECURE, WRITABLE_M0 and M1, SPLIT_WAYS,
  MAINT_NONSEC, and the untranslated-window bits), STAT, CTR_HIT, CTR_ACC, and the STREAM registers are storage, so the
  counters never count, a streaming read never fetches, and DREQ_XIP_STREAM (49) never asserts. Maintenance writes at
  0x18000000 are ignored and reads there return 0, so pinning, cleaning, and invalidating change nothing (erratum E11
  included). The 16 KB at 0x13FFC000 are separate SRAM that is always accessible; the header says there is no
  cache-as-SRAM window and that cache lines are used as SRAM by pinning them, so a program that uses the region without
  pinning lines works here, and what it reaches on the hardware is unverified. The untranslated window at 0x1C000000
  reads the flash whatever XIP_CTRL.NO_UNTRANSLATED_SEC says. XIP_AUX at 0x50500000 is unmapped, so a DMA or core access
  to the streaming or direct-mode FIFOs faults.
- **RP2350-16. Bus fabric and BUSCTRL.** As RP-7: no wait states, contention, or APB bridge cycles, and BUSCTRL is
  storage (BUS_PRIORITY_ACK reads 0, the performance counters never count; erratum E27 is moot). An 8 or 16-bit write to
  a peripheral is replicated to every lane of the word, which is wrong for SHA-256's WDATA (RP2350-12); whether other
  blocks assemble narrow writes is unverified. CORESIGHT_PERIPH (0x40140000 to 0x4014FFFF), DFT (0x40150000), and
  CORESIGHT_TRACE (0x50700000) are unmapped and fault, DREQ_CORESIGHT (53) never asserts, and PROC0_IRQ_CTI and
  PROC1_IRQ_CTI (40 and 41) are never raised. Section 10.6 says the ROM's IDAU map is mirrored every 32 KB up to
  0x0FFFFFFF; the simulator faults above 0x8000, and whether the ROM's contents are mirrored there is unverified.
- **RP2350-17. SIO.** The interpolators are storage, as RP-8 (erratum E1, OVERF with right rotation, is moot), and so is
  the TMDS encoder: TMDS_CTRL and TMDS_WDATA hold what is written and the PEEK and POP registers compute nothing.
  GPIO_HI_OUT and GPIO_HI_OE keep only GPIO 32 to 47, so their QSPI and USB bits (24 to 31) read back 0 and drive
  nothing. Reading an empty FIFO returns 0 (unverified, as RP-8), and the FIFO depth of 4 is unverified. Erratum E2
  (SPINLOCK writes mirrored at +0x80) is not modeled.
- **RP2350-18. GPIO, pads, and IO_QSPI.** As RP-9 for the input synchronizer, IRQOVER, drive strength, slew rate, the
  Schmitt trigger, VOLTAGE_SELECT, both pulls reading high, IO_QSPI and PADS_QSPI as storage (IO_IRQ_QSPI, 23, is never
  raised), and the CTS, RTS, clock, and USB functions. IRQSUMMARY's NONSECURE and DORMANT_WAKE registers read 0, and
  DORMANT_WAKE_INTE, INTF, and INTS hold what is written and never wake. Function 0 (JTAG on GPIO 0 to 3, HSTX on GPIO
  12 to 19) and function 9 (QMI chip select 1, the trace port, and the clock inputs and outputs) drive and read nothing.
  Erratum E9 (input leakage with the pad's input enabled) affects only the A2 stepping and is not modeled; E3 (A2) is
  moot while ACCESSCTRL is not enforced.
- **RP2350-19. Timers.** LOCKED, once set, blocks only TIMEHW (and so the time written through TIMELW); the header says
  it disables write access to the timer, and which registers it locks on the hardware is unverified. To measure: on
  TIMER1, which pico-sdk leaves unused, set LOCKED, write ALARM0, INTE, and TIMELW and TIMEHW, and print what each reads
  back.
- **RP2350-20. Peripherals shared with the RP2040.** The UARTs as RP-11, SPI as RP-12, I2C as RP-13, the ADC as RP-14,
  PWM as RP-15, DMA as RP-16 with DREQs 49 to 54 never asserting (RP2350-12 to RP2350-16), PIO as RP-17, and USB as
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
and no measurement below needs wiring. Every entry changes what some program can see. S3-2 stops programs, and S3-3,
S3-6, S3-7, S3-9, and S3-11 let a program run in the simulator that fails or behaves differently on the chip. Measurable
on the Feather: S3-1, S3-3, S3-4, S3-6, S3-7, S3-10, S3-11, S3-12, S3-13, S3-14, S3-15, S3-16, and S3-21, each with a
proposed measurement; the others follow from the manual and the headers.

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
- **S3-2. Processor Instruction Extensions (PIE).** The vector instructions of chapter 1 (the EE instructions; in the
  decoder, op0 0xE and 0xF and the QRST group's op1 6 and 7) take the IllegalInstruction exception. Their state (section
  1.5: eight 128-bit QR registers, QACC_H and QACC_L, ACCX, SAR_BYTE, FFT_BIT_WIDTH, and UA_STATE) does not exist; user
  registers 0 to 18, which RUR and WUR reach, are plain storage. `tie.h` makes PIE coprocessor 3 ("cop_ai", with a
  208-byte save area); CPENABLE bit 3 is stored, and no Coprocessor3Disabled exception is taken. The processor's own
  8-bit GPIO_OUT and GPIO_IN interface goes with them (section 1.5.2: EE.WR_MASK_GPIO_OUT, EE.SET_BIT_GPIO_OUT,
  EE.CLR_BIT_GPIO_OUT, and EE.GET_GPIO_IN), which ESP-IDF's dedicated GPIO driver uses (`dedic_gpio_cpu_ll.h`), and
  SYSTEM_CPU_PERI_CLK_EN's and CPU_PERI_RST_EN's DEDICATED_GPIO bits are storage. A program built with ESP-DSP's or
  ESP-NN's ESP32-S3 assembly, or one that uses dedicated GPIO, stops with an IllegalInstruction panic.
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
- **S3-6. Clocks.** The CPU runs at 240 MHz, the APB clock at 80 MHz, the system timer at 16 MHz, and the RTC slow clock
  at 150 kHz, all fixed divisions of one clock, whatever SYSTEM_SYSCLK_CONF (SOC_CLK_SEL and PRE_DIV_CNT) and
  SYSTEM_CPU_PER_CONF (CPUPERIOD_SEL and PLL_FREQ_SEL) select. Table 7.2-2 gives 80, 160, or 240 MHz from the PLL and
  XTAL_CLK or RC_FAST_CLK over PRE_DIV_CNT + 1, with XTAL_CLK / 2 (20 MHz) after reset (section 7.2.4.1), and Table
  7.2-4 makes the APB clock the CPU clock when the CPU does not run from the PLL. So the ROM and the second-stage
  bootloader run at 240 MHz here, and a program that lowers the CPU frequency runs as fast as before. RC_SLOW_CLK is 136
  kHz by default (section 7.2.3), and RTC_CNTL's choice of slow clock (the 32 kHz crystal or RC_FAST_CLK / 256) is not
  read. The timer groups' RTC calibration (TIMG_RTCCALICFG) finishes at once and reports the slow clock's count whatever
  RTC_CALI_CLK_SEL selects. SYSTEM_PERIP_CLK_EN0 and 1 read 0xFFFFFFFF at reset (the header: 0xF9C1E06F and 0x600) and
  SYSTEM_SYSCLK_CONF 0x000A8001 (the header: 0x1), and a peripheral whose clock is gated keeps running and answering. To
  measure: after `setCpuFrequencyMhz(80)`, print the change in `ESP.getCycleCount()` across `delay(1000)`: 80 million by
  Table 7.2-2, 240 million in the simulator.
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
  (SPI_MEM_CLOCK, dummy cycles, and the DDR modes) are ignored. The PSRAM answers the AP Memory quad commands with no
  timing. Flash encryption is not modeled (the external memory encryption block at 0x600CC000, `soc.h`, and
  SYSTEM_EXTERNAL_DEVICE_ENCRYPT_DECRYPT_CONTROL are storage): an encrypted image is read as stored. 19 SPI0 registers
  read other values at reset than the header gives: CTRL, CTRL1, CTRL2, CLOCK, USER, USER1, USER2, MISC, CACHE_SCTRL,
  SRAM_CLK, and others read 0 (CTRL 0x2CA000, CLOCK 0x30103, and USER1 0x5C000007 in the header), TX_CRC reads 0
  (0xFFFFFFFF), and RD_STATUS reads 0x200 (0). To measure: time `ESP.flashEraseSector()` on a sector no partition uses
  with `micros()`; a 4 KB sector erase takes milliseconds on serial flash (the in-package flash's figure is unverified),
  and the simulator returns in microseconds.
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
- **S3-13. GPIO, IO_MUX, and RTC IO.** A pin shows GPIO_OUT (or the RTC IO output) whatever signal GPIO_FUNCn_OUT_SEL
  routes to it, and its output enable is GPIO_ENABLE whatever OEN_SEL says. The peripherals' outputs (LEDC, the RMT,
  MCPWM, the sigma-delta modulator, the UARTs, SPI, I2C, and I2S) never change a pin's level, so GPIO_IN and the
  peripherals that read pins (PCNT, the RMT receivers, MCPWM capture) do not see them; the board takes them from the
  peripheral models instead. IO_MUX is storage apart from each pad's FUN_WPU and FUN_WPD: MCU_SEL (the IO_MUX function),
  FUN_IE (input enable), FUN_DRV, the sleep fields, and FILTER_EN do nothing. A pin with no pull, no driver, and no
  outside level reads high, as does one with both pulls. Only GPIO_PINn's interrupt enable bit 13 (ESP-IDF's
  GPIO_LL_INTR_ENA) acts; the NMI enable (bit 14) raises nothing, and GPIO_PCPU_NMI_INT and GPIO_CPUSDIO_INT read 0.
  GPIO_FUNCn_IN_SEL_CFG reads 0x3C (constant low) at reset where the header gives 0 (which the chip holds is
  unverified). To measure: drive a 1 kHz wave on the red LED's pin (GPIO13) with `ledcAttach` and count its rising edges
  with an ESP-IDF PCNT channel on the same pin (its `io_loop_back` flag set); the chip counts about 1,000 a second, and
  the simulator 0.
- **S3-14. UART.** A byte written to UART_FIFO leaves at once, so the transmit FIFO always reads empty (TXFIFO_CNT 0)
  and TXFIFO_EMPTY and TX_DONE stay raised, TX_DONE even at reset (the header's INT_RAW reset value is 0x2). RXFIFO_TOUT
  rises as soon as the receive FIFO holds a byte, where section 26.4.4 waits for UART_RX_TOUT_THRHD idle bit times, and
  the receive FIFO holds 128 bytes whatever UART_MEM_CONF's RX_SIZE (section 26.2: 1024 bytes of RAM shared by the three
  UARTs' FIFOs). Received bytes arrive at the host's pace, not the baud rate's. Parity, frame, and break errors from the
  line, hardware and software flow control, RS485, IrDA, AT command detection, the receive filter (RX_FILT), and wakeup
  from light sleep are not modeled. 23 registers read other values at reset than the header gives: CLKDIV, CONF0, CONF1,
  CLK_CONF, MEM_CONF, ID, DATE, and 11 others read 0 (CLKDIV 0x2B6, CONF0 0x1000001C, and CLK_CONF 0x03701000 in the
  header), and LOWPULSE, HIGHPULSE, POSPULSE, and NEGPULSE read 0 where the header gives 0xFFF. To measure: time
  `Serial1.write()` of 64 bytes and `Serial1.flush()` at 9600 baud with `micros()`; the line needs about 67 ms (640 bit
  periods), and the simulator returns at once.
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
- **S3-17. I2C, I2S, TWAI, LCD_CAM, and the SD/MMC host.** I2C0 and I2C1 work only as masters: slave mode, 10-bit
  addressing, a device stretching SCL, the SCL and SDA filters (FILTER_CFG), and the SCL timeouts (TO, SCL_ST_TIME_OUT,
  and SCL_MAIN_ST_TIME_OUT) are not modeled, the pins are not driven, and a device on the board's bus sees every
  transaction whatever pins the program routes; 14 I2C registers read other values at reset than the header gives (CTR
  0, where the header gives 0x20B, and FIFO_CONF 0, where it gives 0x408B, for example). The I2S controllers drive no
  bit clock, word select, or data pin, and in slave mode move no frames; 15 of their registers read other values at
  reset than the header gives (RX_CONF and TX_CONF 0, where the header gives 0x9600 and 0xB200, for example). TWAI never
  loses arbitration and does not count stuff bits. LCD_CAM's YUV and RGB converters, delay modes, and line interrupt are
  not modeled, and LCD_MISC reads 0 where the header gives 0x22. The SD/MMC host transfers at once, and its clock
  dividers, bus width, and FIFO mode are not modeled; STATUS, CDETECT, VERID, and HCON read the model's values where the
  header gives 0 (which the chip reads is unverified).
- **S3-18. LEDC, RMT, MCPWM, PCNT, and the sigma-delta modulator.** Their outputs are not pin levels (S3-13): LEDC and
  the sigma-delta modulator report a frequency and a duty cycle, and the RMT reports a finished frame as WS2812 bits, so
  another waveform a transmit channel plays (an infrared code, for example) reaches no part, and the carrier
  (CHnCARRIER_DUTY and CARRIER_EN) does not modulate it. The RMT's transmit channels count the APB clock over their
  DIV_CNT and ignore RMT_SYS_CONF's group clock (SCLK_SEL and SCLK_DIV_NUM), which the receive channels read; a DIV_CNT
  of 0 divides by 1 for transmit and by 256 for receive (the chip's meaning of 0 is unverified). The RMT's DMA
  connection (`soc_caps.h`: SOC_RMT_SUPPORT_DMA) and its receive filter are not modeled, and 33 RMT registers read other
  values at reset than the header gives (CH0CONF0 to CH3CONF0 0, where the header gives 0x710200, and SYS_CONF 0, where
  it gives 0x05000010, for example). MCPWM's shadow registers, dead time, carrier, fault handling, synchronization, and
  one-time software force are not modeled, and TIMERn_CFG0 reads 0 where the header gives 0xFF00. PCNT's glitch filter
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
  README's Wi-Fi entry), and Bluetooth is absent. These blocks are register memory: the SDIO slave (HINF at 0x6000B000,
  SLC at 0x60018000, and SLCHOST at 0x60015000), APB_CTRL (SYSCON, 0x60026000: the flash and SRAM access attributes,
  CLK_OUT_EN, SPI_MEM_ECC_CTRL, and the retention controls; 31 registers read 0 at reset where the header's values are
  not), PERI_BACKUP (0x6002A000, which saves peripheral registers in light sleep), and Assist Debug (0x600CE000: the
  stack pointer and memory region monitors and PC logging). USB_WRAP (0x60039000) acts only through OTG_CONF's PHY_SEL,
  and OTG_CONF reads 0 at reset where the header gives 0x1C0000. The USB-OTG controller has no host mode and moves data
  only by its internal DMA, not through the FIFO registers. Table 4.3-3 lists the RTC slow memory at 0x60021000 to
  0x60022FFF as well as at 0x50000000; here 0x60021000 to 0x60022FFF is register memory, separate from the memory at
  0x50000000, that takes only 32-bit accesses.

## Designs with more than one microcontroller

The microcontroller furthest behind in time runs next, until it passes the next one by at most one instruction.

- **MC3. One instruction of skew.** A microcontroller that has run ahead reads another's pin change up to one of its
  own instructions late (at most 5 cycles, for CALL). Exact would mean undoing that instruction, or running all of them
  one cycle at a time.

## Parts planned but not built

- **P1. 2.9 in e-paper display.**
- **P2. PAL composite video display** (TVout).
- **P3. Lab cabinet chips.** The list of cabinet chips missing from the catalog was lost; it must be rebuilt from the
  cabinet inventory.
- **P4. Newer AVR chips.** The tinyAVR 0/1/2-series, the megaAVR 0-series (the ATmega4809 of the Arduino Nano Every),
  and the AVR DA/DB/DD families are not simulated. They are programmed and debugged through UPDI, have Configurable
  Custom Logic (CCL) and an event system, and use a different register model (`PORTA.DIR`, `TCA0.SINGLE.CTRLA`), so
  each family is new peripheral work on the existing CPU core. Whether to add one is to be decided; the ATmega4809 is
  the first to evaluate. Validating one would need a UPDI programmer, which the validation hardware does not have.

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
    Bluetooth radios, Assist Debug, Permission Control, the sigma-delta modulator, and the dedicated GPIO signals of
    the GPIO matrix (the GPIO CSRs hold their values but reach no pin). They are register memory. The GDMA serves only
    SPI2; the ADC's digital controller (pattern tables, timer, DMA, filters, and thresholds) is storage.
  - The peripherals' pins: a pin shows GPIO_OUT whatever signal the matrix routes to it, so an LEDC wave is reported
    by `Ledc.Output` and RMT and SPI traffic reach the board's parts whichever pins carry them; IO_MUX's function
    selection and OEN_SEL are not read.
  - Download boot mode (the strapping register keeps 0x0D whatever BOOT does at a reset); the triggers (tselect to
    tcontrol hold values but never fire), the debug mode CSRs, and PMP checks; the performance counter's events other
    than CYCLE; and cache and flash timing.
  - Unchecked against the C3: sleep and its wakeup sources (the ESP32-S3's model), the RTC_CNTL bits the S3's model
    reads at the C3's offsets, whether 0x800 to 0x802 are the same registers as mpcer, mpcmr, and mpccr (the mask ROM
    uses them; the manual does not list them), how the hardware takes 8 and 16-bit peripheral accesses, the eFuse
    controller's address (0x60008800, where the ROM and ESP-IDF reach it, against 0x6001A000 in Table 3.3-3); the ADC's
    codes, which rise linearly to the top of ESP-IDF's documented range for each attenuation (the transfer curve and
    eFuse calibration are not modeled); the LEDC, I2C, and RMT models' timing, which takes the APB clock as 80 MHz (true
    on the PLL only); and the RMT's group clock divider, which the transmit channels do not use.
  - Not run: an Arduino-ESP32 program on the XIAO ESP32C3 (analogWrite, Wire, SPI, and analogRead use the ESP-IDF
    drivers the peripheral program runs, but its USB CDC console uses the USB Serial/JTAG controller's interrupts, which
    ESP-IDF's hello_world does not), in the app's window or elsewhere, and Espressif's riscv32-esp-elf-gdb against
    `RiscVGdbStub` with a program's ELF file (see D2 and D6). A program built from an ELF file for the C3 declares chip
    revision v1.99 as its highest, which is not checked against ESP-IDF.
  - The ESP32-C3's instruction timing is estimated, since its manual does not give it. The ESP32-S3's ULP-RISC-V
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

C1, C7 (reads), C9, C10, C12 (INT), and C16 change what a program sees; the others change only analog accuracy or
appearance.

| ID | Part | Not modeled |
| --- | --- | --- |
| C1 | 74HC, 74LS, and CD4000 logic | Propagation delays |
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
| C14 | BME280 | Measurement time, IIR filter, and oversampling noise |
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

## Order of work

1. Debugging: D2.
2. G12 and G6 once the ATmega48 is measured.
3. The rest of G19 and V4, and V5, on the ATmega48 and the ATtiny parts; V3 on the ATmega48.
4. D4, then D6.
5. Component limits that change what a program sees (C1, C7 reads, C9, C10, C12 INT, C16), then P1, P2, P3, and the
   decision on P4, then the rest.
6. The RP2040: RP-10 and RP-3, which stop or mislead pico-sdk's own functions; then RP-5, RP-11, RP-15, RP-17, and RP-2
   measured on the RP2040 boards; then the other RP entries.
7. The RP2350: RP2350-9, RP2350-12, RP2350-13, and RP2350-15, which stop or mislead pico-sdk's own functions
   (`aon_timer`, `pico_sha256`, and HSTX and XIP_AUX accesses that fault), and RP2350-2's factory OTP rows; then
   RP2350-5, RP2350-7, RP2350-8, RP2350-11, RP2350-14, and RP2350-19 measured on the Pico 2 W; then RP2350-4 and
   RP2350-1, the Non-secure state and the RISC-V cores; then the other RP2350 entries.
8. The ESP32-S3: S3-2 and S3-9, which stop or mislead ESP-IDF and Arduino programs, then S3-11 and S3-7; then S3-6,
   S3-1, S3-15, S3-14, S3-16, S3-13, S3-12, S3-10, S3-3, S3-4, and S3-21 measured on the Feather ESP32-S3 TFT; then the
   other S3 entries.
9. G11, M4, T85-4, T85-11, and M2, measured on the validation hardware; MC3 if exact multi-microcontroller timing
   becomes worth its cost.
10. Audit the ESP32 and ESP32-S2 the same way and add their entries here.
11. E1's remaining peripherals and the C3 and C6 against the XIAO ESP32C3 and the ESP32-C6-DevKitC-1, then the rest of
    E2.
