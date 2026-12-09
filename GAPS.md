# Gaps

What uBoardSim does not yet simulate. The goal for every microcontroller is a simulation that matches its datasheet in
every detail, so any difference from the datasheet is a gap. Each entry has an ID. A commit that closes a gap removes
its entry; a commit that finds a new gap adds one. The README describes what is simulated; this file lists what is not.

The AVR chips, the breadboard parts, and the RP2040 have been audited. The ESP32-S3, ESP32, ESP32-S2, and RP2350 have
not; until they are, the "not modeled" statements in their README sections are the record of their gaps.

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
- **M5. ADC CKADC2 phase.** A conversion the program starts does not depend on the phase of the ADC clock.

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
7. G11, M4, M5, T85-4, T85-11, and M2, measured on the validation hardware; MC3 if exact multi-microcontroller timing
   becomes worth its cost.
8. Audit the ESP32-S3, ESP32, ESP32-S2, and RP2350 the same way and add their entries here.
9. E1's remaining peripherals and the C3 and C6 against the XIAO ESP32C3 and the ESP32-C6-DevKitC-1, then the rest of E2.
