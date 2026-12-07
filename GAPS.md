# Gaps

What uBoardSim does not yet simulate. The goal for every microcontroller is a simulation that matches its datasheet in
every detail, so any difference from the datasheet is a gap. Each entry has an ID. A commit that closes a gap removes
its entry; a commit that finds a new gap adds one. The README describes what is simulated; this file lists what is not.

The AVR chips and the breadboard parts have been audited. The ESP32-S3, ESP32, ESP32-S2, RP2040, and RP2350 have not;
until they are, the "not modeled" statements in their README sections are the record of their gaps.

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

An STK500 and an ATmega48-20PU, the original ATmega48. It differs from the ATmega48PA in its signature (0x1E 0x92 0x05
rather than 0x1E 0x92 0x0A), in having no BODS or BODSE in MCUCR, and in a stronger low-frequency crystal driver (Atmel
application note AVR512).

- **V1. ATmega48.** The original ATmega48 as a chip option, with its signature and without BOD disable.

## Every AVR chip

### CPU and instruction set

- **G1. Instruction availability per chip.** The CPU executes every AVR instruction on every chip. No simulated ATtiny
  has MUL, MULS, MULSU, FMUL, FMULS, FMULSU, JMP, or CALL (all are avr-gcc architecture avr25), and only the ATmega2560
  has ELPM, EIJMP, and EICALL. A missing instruction must stop the simulation with a clear error; the datasheets leave
  its effect undefined.
- **G2. Assembler instruction set per chip.** The assembler checks instructions against the ATmega328P set only
  (`AvrInstructionSet.NotOnAtmega328P`). It must check against the selected chip.
- **G3. Stack pointer width.** The ATtiny2313A has only SPL; the CPU always uses SPH:SPL.

### Clocks

- **G4. Clock sources.** CKSEL and SUT set only the frequency and the start-up time. On the ATmega328P family, PB6 and
  PB7 are never GPIO, even with the internal oscillator selected. The 128 kHz oscillator and the external clock input
  are not offered.
- **G5. CKOUT.** The clock output fuse (CLKO pin) is not modeled.
- **G6. OSCCAL.** Stored; writing it does not change the clock frequency.
- **G7. Prescaler reset (GTCCR).** TSM, PSRSYNC, and PSRASY on the ATmega parts, and TSM and PSR10 on the ATtiny24/44/84
  and ATtiny2313A/4313, have no hook.

### Fuses, reset, and lock bits

- **G8. WDTON.** The watchdog-always-on fuse is not modeled.
- **G9. RSTDISBL.** The reset pin cannot be used as I/O.
- **G10. EESAVE.** Chip erase and EEPROM preservation are not modeled (needs G12).
- **G11. Self-programming.** The ATtiny parts and the ATmega48PA have no SPM; SPMCSR has no hook on them.

### Programming and debugging

- **G12. ISP serial programming.** The SPI programming protocol (Programming Enable; read and write flash, EEPROM, fuses,
  lock bits; read the signature) is not modeled.
- **G13. debugWIRE.** DWEN and DWDR are not modeled.
- **G14. JTAG and OCDR on the ATmega2560.** The JTAG pins are handled; the protocol and MONDR (OCDR) are not.

### Timing details shared by several peripherals

- **G15. Compare match after a TCNT write.** The datasheets say a TCNT write blocks a compare match on the next timer
  clock. The code (from avr8js) evaluates the compare at the write. To be tested against the datasheet and fixed if
  wrong.
- **G16. External clock synchronization on T0 and T1.** The 2.5 to 3.5 cycle delay and the f/2.5 limit.
- **G17. ADC data register lock.** Reading ADCL must lock ADCL and ADCH until ADCH is read.
- **G18. Analog comparator delay.** ACO changes at once; the 1 to 2 cycle synchronization delay is not modeled.

## ATmega328P family and ATmega2560

- **M1. USART multi-processor mode.** MPCM is stored, but a receiver with MPCM set still accepts data frames.
- **M2. Read-while-write.** Reading the RWW section while RWWSB is set reads the flash as it is.
- **M3. USART synchronous XCK input.** The 2-cycle synchronization delay of an external XCK and the f/4 limit.
- **M4. Timer2 asynchronous wake-up timing.** The cycle-exact start of a wake-up from power-save on the timer clock.
- **M5. ADC CKADC2 phase.** A conversion the program starts does not depend on the phase of the ADC clock.

G11 covers ATmega48PA self-programming; G14 covers the ATmega2560's JTAG.

## ATtiny25/45/85

- **T85-1. USI.** USICR, USISR, USIDR, and USIBR have no hooks. Missing: three-wire and two-wire modes, the 4-bit counter
  and its overflow interrupt, the start condition detector and its interrupt, the clock sources (Timer/Counter0 compare
  match, external edge, USICLK and USITC strobes), SDA hold and SCL stretching in two-wire mode, and PRUSI. TinyWireM,
  TinyWireS, and USI SPI libraries need it.
- **T85-2. Self-programming.** SPMCSR has no hook, so ATtiny boot loaders such as Micronucleus cannot run.
- **T85-3. Timer/Counter1 dead time.** DTPS1, DT1A, and DT1B have no hooks; complementary outputs switch with no dead
  time.
- **T85-4. Timer/Counter1 synchronization delays.** The one or two cycle delay between a register write or a compare
  match and its effect.
- **T85-5. TSM and PSR0.** Stored; they do not halt or reset the Timer/Counter0 prescaler.
- **T85-6. Source comment.** The ADC configuration comment calls ADTS2:0 = 111 "not simulated"; the datasheet lists no
  trigger there, so the comment must say it is reserved.
- **T85-7. Reset pin as I/O (PB5).** See G9.
- **T85-8. Clock options.** Only the internal 8 MHz oscillator, the same divided by 8, and the 16 MHz PLL are offered;
  not the crystal on PB3 and PB4, the 128 kHz oscillator, or the 6.4 MHz ATtiny15 compatibility mode.
- **T85-9. debugWIRE.** See G13.

## ATtiny24/44/84

- **T84-1. USI.** As T85-1 (DI PA6, DO PA5, USCK PA4). PRUSI is stored but stops nothing.
- **T84-2. Self-programming.** See G11.
- **T84-3. Prescaler reset (GTCCR TSM, PSR10).** See G7.
- **T84-4. Crystal clock.** Not offered; it must take PB0 and PB1 from GPIO when chosen.
- **T84-5. Reset pin as I/O (PB3).** See G9.
- **T84-6. debugWIRE.** See G13.

## ATtiny2313A/4313

- **T313-1. USI.** As T85-1 (DI PB5, DO PB6, USCK PB7).
- **T313-2. Self-programming.** See G11.
- **T313-3. BODCR.** BODS and BODSE are stored, but the brown-out detector stays on in sleep.
- **T313-4. Prescaler reset (GTCCR TSM, PSR10).** See G7.
- **T313-5. Stack pointer.** See G3.
- **T313-6. Crystal clock.** Not offered; it must take PA0 and PA1 from GPIO when chosen.
- **T313-7. Reset pin as I/O (PA2).** See G9.
- **T313-8. Pin numbering.** The Arduino pin numbers must be checked against ATTinyCore's x313 variant.

## App and toolchain

- **A1. Serial Monitor for bare chips.** Attach the Serial Monitor to a chosen pin and decode the software serial that
  ATTinyCore and SoftwareSerial produce, at a chosen baud rate, in both directions.
- **A2. Arduino-compiled sketches on the ATtiny parts.** No sketch built by ATTinyCore for the ATtiny85, ATtiny84, or
  ATtiny4313 is run in a test.

## Designs with more than one microcontroller

With one microcontroller, the design's time is that chip's clock, to the cycle. With two or more, the chips run in
turns of 1 µs (`CircuitSimulation.TurnSeconds`), and a timed part measures a pulse only to the turn.

- **MC1. WS2812 (NeoPixel, LED ring, NeoPixel matrix).** A 0 bit is a high of about 0.35 µs and a 1 bit about 0.7 µs
  (threshold 0.6 µs), which 1 µs turns cannot tell apart, so the part needs a design with one microcontroller.
- **MC2. Other timed-pulse parts** (DS18B20, DHT22, HC-SR04, infrared receiver, servo, TM1637, HX711, A4988). Their
  timing is quantized to 1 µs with several microcontrollers; the 1-Wire slots (1 to 15 µs) are the most exposed.

## Parts planned but not built

- **P1. 2.9 in e-paper display.**
- **P2. PAL composite video display** (TVout).
- **P3. Lab cabinet chips.** The list of cabinet chips missing from the catalog was lost; it must be rebuilt from the
  cabinet inventory.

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

1. Instruction set per chip: G1, G2, G3.
2. Multi-microcontroller timing: MC1, MC2.
3. USI on the three ATtiny families (T85-1, T84-1, T313-1), then A1 and A2.
4. Shared timing details: G7, G15, G16, G17, G18, T85-3, T85-4, T85-5, M1, M2, M3.
5. Fuses and clocks: G4, G5, G6, G8, G9, G10, T84-4, T313-6, T85-8, T313-3; V1.
6. Self-programming: G11.
7. Programming and debug interfaces: G12, G13, G14.
8. Component limits that change what a program sees (C1, C7 reads, C9, C10, C12 INT, C16), then P1, P2, P3, then the
   rest.
9. M4, M5.
10. Audit the ESP32-S3, ESP32, ESP32-S2, RP2040, and RP2350 the same way and add their entries here.
