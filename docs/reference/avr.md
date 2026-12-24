# Arduino boards and the AVR chips

What of the AVR microcontrollers and their boards is simulated, and how it differs from avr8js.

## What is simulated

[GAPS.md](../../GAPS.md) lists what is not yet simulated.

The core simulates an Arduino Uno with parts wired to it (see [Boards and parts](parts.md)): `ArduinoUno` connects an ATmega328P (32 KB flash, 2 KB SRAM, 1 KB EEPROM, 16 MHz)
to all of its simulated peripherals, maps the Uno's pin numbers (D0 to D13, A0 to A5) to the ports, and runs
programs in real time or faster. It has a power-on reset, the reset button, and sleep. The program starts at address
0; the Uno's bootloader is not simulated.

`ArduinoMega2560` does the same for an ATmega2560 (256 KB flash, 8 KB SRAM, 4 KB EEPROM, 16 MHz) and the Mega's pin
numbers (D0 to D53, A0 to A15). Both boards derive from `AvrBoard`, which takes the chip's description
(`AvrChipConfig`: memory sizes, peripheral configurations, default fuses, and power-on reset thresholds) and the
header pin map. The ATmega2560 adds to the ATmega328P's peripherals:

- Ports A to L (port G has 6 pins). INT0 to INT7: INT3:0 (D21, D20, D19, D18) detect edges asynchronously, so an
  edge wakes the CPU from any sleep mode; INT7:4 (D2 and D3 for INT4 and INT5; PE6 and PE7 are not on the headers)
  sample the pin with the I/O clock. The pin change groups are PB0 to PB7, PE0 with PJ0 to PJ6, and PK0 to PK7.
- Timer/Counter3, 4, and 5: 16-bit, with three output compare units (OCnC as well as OCnA and OCnB), input capture,
  and an external clock input each. Timer/Counter1 also has OC1C.
- USART1, USART2, and USART3 (the Arduino core's Serial1 to Serial3), each with its own pins and clock domain.
- The ADC with 16 inputs (MUX5 selects ADC8 to ADC15), the differential inputs with gains of 1, 10, and 200 and their
  two's complement results, the 2.56 V reference, and DIDR2. The comparator's negative input can be ADC0 to ADC15.
- PRR0 and PRR1 (Timer/Counter3 to 5 and USART1 to 3). MCUCR has JTD (written twice within 4 cycles to change) and
  no BODS. With the JTAGEN fuse programmed (the factory setting; the Mega's fuses leave it unprogrammed) and JTD 0,
  PF4 to PF7 (A4 to A7) belong to the JTAG interface: they are not port pins, TCK, TMS, and TDI have their pull-ups
  on, also through a reset, and TDO is tri-stated. The JTAG protocol itself is not modeled.
- Differential ADC conversions that free running mode starts take 14 ADC clocks (they wait for CKADC2, half the ADC
  clock), and an auto-triggered differential conversion after the first is reported, as the datasheet says to turn
  the ADC off between them.
- A 17-bit program counter: CALL, RCALL, ICALL, EICALL, and interrupts push 3-byte return addresses and take one
  more cycle. SPM programs 128-word pages anywhere in the 256 KB, with RAMPZ, from a boot loader section of 512 to
  4096 words; the no-read-while-write section is the last 4096 words. The signature is 1E 98 01, and the default
  fuses are the Mega's (low 0xFF, high 0xD9, extended 0xFD: BOD at 2.7 V), with BOOTRST unprogrammed.
- The enhanced power-on reset: 1.4 V rising and 1.3 V falling (typical).
- The output compare modulator: when OC0A and OC1C both drive PB7 (D13), the pin is their logical AND with PORTB7
  0 and their OR with PORTB7 1. The datasheet's text does not give the mapping; it is taken from its timing example,
  where the PORTB7 = 0 output shows the resolution reduction that only AND produces.
- The 10 kΩ pull-up resistors on the Mega's SDA (D20) and SCL (D21).
- The external memory interface: with SRE set in XMCRA, data-space addresses 0x2200 to 0xFFFF go to the memory on
  the bus (`ExternalMemory.Memory`, such as the `StaticRam` part), including a stack placed there. The interface
  takes AD7:0 (port A, D22 to D29), A15:8 (port C, D37 to D30), WR (PG0, D41), RD (PG1, D40), and ALE (PG2, D39),
  whatever DDRx holds; XMM2:0 in XMCRB gives high address pins back to port C, and the memory then sees the port's
  level on them, as the datasheet uses to reach all 64 KB. Each access drives the address, pulses ALE, and pulses WR
  with the data on AD7:0, or RD while the memory drives it; AD7:0 is then released, and with XMBK the bus keeper
  holds its last level. An access takes one cycle more than an internal one, and with 1, 2, or 3 wait states (SRW,
  for the sector that SRL2:0 sets) 2, 3, or 4 more; a return address pushed or popped there takes 3 more, or 5, 7,
  or 9. A read with nothing on the bus gets the bus keeper's level (the low address byte), the pull-ups of PORTA,
  or 0 for floating lines.
- The ADC reports (`UnsettledConversion`) a differential conversion started within 125 µs of selecting a new
  differential input or changing the reference, which the datasheet says to discard; it still gives the exact
  result, as a Mega did (see [Measured on real boards](measurements.md#measured-on-real-boards)).
- The STK500v2 boot loader runs from the boot loader section when it is loaded there with the Mega's fuses (high
  0xD8). The boot loader is GPL software, so it is not in this repository; the tests download it from a fork of the
  Arduino AVR core at a fixed commit. The `Stk500v2Programmer` part uploads through it as the Arduino IDE (avrdude) does.

`ArduinoNano` and `ArduinoFio` are ATmega328P boards with the Uno's pins (D0 to D13, A0 to A5) and two more analog
inputs, A6 and A7, which are analog inputs only (the Arduino core's eightanaloginputs variant). The Nano runs at
16 MHz and 5 V; the Fio at 8 MHz and 3.3 V, which is also its ADC's AVCC and AREF. Their fuses are those of the
Arduino core's boards.txt (high 0xDA: a 1024-word boot loader section) with BOOTRST unprogrammed.

All the boards also have:

- Flash that starts erased (0xFFFF), as on a chip that holds only what has been programmed.
- Unconnected input pins that read their pull-up level: 1 with PORTx set (and PUD clear), 0 without it. A floating
  input has no defined level on the chip; the simulator reads it as 0.
- Timer/Counter2's asynchronous mode (ASSR AS2), counting a clock on TOSC1 (`AsynchronousClockHz`: a 32.768 kHz
  watch crystal on a board built for one; nothing on an Uno, whose TOSC1 and TOSC2 carry the 16 MHz crystal, or on
  a Mega, which does not connect them). It keeps counting in ADC noise reduction, power-save, and extended standby,
  stops in power-down and standby, keeps real time when CLKPR changes the CPU clock, and latches writes to TCNT2,
  OCR2A, OCR2B, TCCR2A, and TCCR2B two TOSC1 edges later, with their update busy flags in ASSR set until then. With
  AS2 set, TOSC1 and TOSC2 are disconnected from their port (PB6 and PB7 on the ATmega328P, PG4 and PG3 on the
  ATmega2560). After a wake-up, TCNT2 reads its value from before the sleep until the next TOSC1 edge.
- Boot lock modes 3 and 4 disable interrupts while the CPU executes from one section with the vectors in the other:
  BLB02:01 in the application section with the vectors in the boot loader section, BLB12:11 the other way round.
- The ADC reports the first conversion after the reference changes, which both datasheets say may be inaccurate.

Ported from avr8js, with its tests:

- The CPU: every instruction that avr8js implements, interrupts, and clock events.
- GPIO: PINx, DDRx, and PORTx, the external interrupts INT0 and INT1, and the pin change interrupts. PINx reads
  through the input synchronizer: an IN reads a pin's change from the second cycle after it, so an IN right after an
  OUT reads the old level, as on the chip.
- Timer0, Timer1, and Timer2: normal, CTC, fast PWM, phase correct, and phase and frequency correct modes, output
  compare pins, external clock input, and the overflow and compare match interrupts. A compare match sets its flag
  and changes its pin at the timer clock after TCNT equals OCR, so fast PWM is high for OCR + 1 counts, and a TCNT
  write blocks the compare matches of the next timer clock. The T0, T1, and ICP1 pins pass through a synchronizer
  and edge detector: an edge takes effect 3 cycles after the pin changes, and a pulse shorter than a cycle is not
  seen. Timer1's input capture unit
  captures on ICP1 (D8) or the analog comparator, with edge select and the noise canceler.
- The timer prescalers: Timer0 and Timer1 share a prescaler and Timer2 has its own. Each runs freely from reset, so a
  timer that selects clk/N counts at the prescaler's ticks, 1 to N cycles after the clock select. GTCCR PSRSYNC and
  PSRASY reset them, and TSM holds them in reset so the timers they clock, clk/1 included, stop and start together.
  As an Arduino Uno and Mega measured (`tools/measurements/v2_timers`), a prescaler starts from 0 one cycle after the
  write that resets or releases it.
- SPI: transfers, clock rates, modes, data order, and the transfer complete interrupt. In master mode, SCK and MOSI
  carry the clock and the data bits on the pins, MISO is an input read at each bit's sampling edge, and SS low as an input leaves master mode. In
  slave mode, the SPI shifts bits in from MOSI and out on MISO on the edges of the SCK that a master drives, while SS
  is low.
- USART0: asynchronous transmit and receive, baud rate, frame format, and its three interrupts. TxD carries each
  frame bit by bit at the baud rate. The transmit buffer passes a byte written to UDR0 to the shift register at once
  when it is idle, else after the frame in progress, and UDRE is set again then; a write while UDRE is clear is lost,
  and TXC is set when the last frame ends with the buffer empty. The receiver samples the frames that arrive on RxD, and sets FE for a stop
  bit of 0 and UPE for a parity error. Received characters go into the two-character receive buffer, with a third
  waiting in the shift register; DOR marks the character after one that was lost. With MPCM set, the receiver takes
  only address frames (the ninth bit, or with fewer data bits the first stop bit, set) and ignores data frames. In
  synchronous mode, XCK (D4) clocks the frames: as an output (master) it runs continuously at f/(2(UBRR+1)), as an
  input (slave) the edges applied to it shift the bits two cycles later, through XCK's synchronizer, and UCPOL selects
  the edges. In master SPI mode (MSPIM), XCK, TxD, and RxD are SCK,
  MOSI, and MISO, with the four data modes, either bit order, and a double-buffered UDR.
- ADC: single conversions on the analog inputs, the temperature sensor, and the 1.1 V bandgap, the voltage
  references, the prescaler, left adjust (a change of ADLAR rearranges the result at once), and the conversion complete
  interrupt; reading ADCL locks ADCH and ADCL until ADCH is read, so a conversion that ends in between is lost; auto triggering from each of the
  seven trigger sources, free running mode, and the conversion times of the first, normal, and auto-triggered
  conversions. An analog input pin that the program makes an output converts, and compares on the analog comparator,
  as its output level (0 V, or the supply voltage when high); as an input, it reads the voltage applied to it.
- Analog comparator: AIN0 (D6) against AIN1 (D7), the 1.1 V bandgap as the positive input, an ADC input as the
  negative input (ACME), the toggle, falling edge, and rising edge interrupts, and Timer1 input capture (ACIC). ACO
  follows the inputs through the output synchronizer, 2 cycles later.
  DIDR0 and DIDR1 disable the digital input buffers of the analog pins. While ACD is set, ACO reads 0, so setting
  ACD while ACO is 1 and clearing it while the inputs give 1 are output edges that set ACI as ACIS1:0 selects;
  changing ACIS1:0 sets nothing (measured).
- TWI (I2C): master transmitter and master receiver, the bit rate, and the TWI interrupt. Devices on the bus are
  modeled by a handler (`ITwiEventHandler`). On the Uno, each transfer also appears on SDA (A4) and SCL (A5) as
  open-drain lines: START, the address and data bits, ACK or NACK, and STOP, at the SCL rate. A device can hold SCL
  low after the acknowledge bit of a byte and before each bit of its data bytes (clock stretching), and the TWI
  waits for it. The slave receiver and slave
  transmitter modes follow the lines: the own address with TWAMR's mask, the general call, TWEA, every slave status
  code, the bus error, SCL held low while TWINT is set, and waking from sleep on an address match. As a master, the
  TWI loses arbitration to another master's 0 (0x38, or 0x68, 0x78, or 0xB0 when that master addresses it), and a
  START waits for a busy bus to be free. The I2C master part drives the bus from outside.
- EEPROM: reading, the three programming modes with the master write enable sequence, and the ready interrupt.
- The watchdog: interrupt, system reset, and interrupt and system reset modes, the timed change sequence, and WDR.
  With the WDTON fuse programmed, it runs in system reset mode from reset, with WDE locked to 1 and WDIE to 0.
- The system clock prescaler (CLKPR), and OSCCAL: a reset loads the calibration byte (0xB5 on the ATmega328P, the
  value of the chip that measured it), and with the internal 8 MHz oscillator a write moves the clock along the curve
  an ATmega328P measured (4.13 MHz at 0 rising to 9.34 MHz at 126, then 6.17 MHz at 128 rising to 13.42 MHz at 254,
  scaled so that the calibration byte gives 8 MHz). The ATmega48PA, 88PA, 168PA, and 2560 load OSCCAL without
  changing the clock, since their curves were not measured.
- Sleep modes: idle, ADC noise reduction, power-down, power-save, standby, and extended standby, each stopping the
  clocks the datasheet lists, so a stopped peripheral keeps its state and continues when its clock runs again. Only
  the wake-up sources of each mode wake the CPU (outside idle, INT0 and INT1 wake only at a low level), after the
  oscillator start-up time (16K CK from power-down with the Uno's fuses, 6 cycles from standby). Entering idle or
  ADC noise reduction mode starts an ADC conversion. PRR stops single peripherals, whose registers then read 0 and
  ignore writes. MCUCR BODS turns the brown-out detector off for a sleep.
- Power-on reset and the brown-out detector: the board's supply voltage (`SupplyVolts`) below the power-on
  threshold, or below VBOT for more than 2 µs, holds the chip in reset with PORF or BORF set, until the reset
  time-out (19 CK + 65 ms on the ATmega328P with the Uno's fuses, 14 CK + 65 ms on the ATmega2560; `ResetTimeout`)
  after the supply recovers. `PowerOn`, `PressReset` (a press and release
  of the reset button), and a watchdog reset also hold the chip in reset for the time-out, and the watchdog counts
  from the end of it. BODLEVEL2:0 selects VBOT (1.8, 2.7, or 4.3 V, typical values),
  with 50 mV of hysteresis. The fuses (`AvrFuses`) are the Uno's, except that
  BOOTRST is unprogrammed, so the program starts at address 0.
- Self-programming: SPM from the boot loader section loads the page buffer, erases and writes 64-word pages (3.4 ms),
  sets RWWSB for the read-while-write section (LPM reads that section as 0xFF until RWWSRE, as an ATmega328P
  measured) and halts the CPU for the no-read-while-write section, programs the
  boot lock bits, and reads the fuses, lock bits, and signature row with LPM. BOOTRST and BOOTSZ1:0 set the reset
  address, the lock bits forbid SPM writes, and the SPM ready interrupt works. MCUCR IVSEL moves the interrupt
  vectors to the boot loader section, and PUD disables the pull-ups.
- Serial programming (ISP): with RESET held low, a programmer on MOSI, MISO, and SCK (PB3, PB4, and PB5) enables
  programming with 0xAC 0x53, then reads the signature, calibration byte, fuses, and lock bits, writes flash and
  EEPROM pages and EEPROM bytes, reads them back, writes the fuses and lock bits, and erases the chip (keeping the
  EEPROM with EESAVE programmed). RDY/BSY reads busy for each write's minimum wait delay, lock bit mode 2 stops
  writes, and mode 3 also makes the flash and EEPROM read as 0xFF, as an ATmega328P measured. SCK's high and low periods must be longer than 2 CPU clocks (3 at 12 MHz and above). Every AVR chip has it,
  on its own pins (PB0 to PB2 on the ATtiny85, PA4 to PA6 on the ATtiny84, PB5 to PB7 on the ATtiny2313A, and PB1 to
  PB3 on the ATmega2560). As on the chip, new fuses take effect when RESET rises and the chip leaves programming mode:
  the clock source, CKDIV8, the start-up time, BOOTRST, and the other fuses. When the design stops, the app keeps what
  the programmer wrote: the flash becomes the chip's program, and the fuses and lock bits its properties. A bare chip may run without a program, blank, for a programmer to program.

A pin recorder (`PinRecorder`) records the level of any pins, with the cycle of each change, and writes a VCD file
for GTKWave or another waveform viewer: a logic analyzer for the serial line, the SPI bus, PWM, and the parts.

What is simplified or left out:

- Timing: the simulator applies pin changes and peripheral events at instruction boundaries, so an edge can come
  up to one instruction late. The USART's XCK synchronizer delay as a slave is not modeled. In SPI slave mode, SCK high and low
  periods of 2 cycles or less lose the edge that ends them.
- Reset: a new board starts its program at cycle 0, at the end of its power-on reset. The reset time-out is the
  one for these boards' CKSEL3:0 and SUT1:0 fuses; other values of those fuses do not change it. The reset and
  brown-out thresholds are the datasheet's typical values, without their spread from
  chip to chip.
- I2C: a released line is high when the board has pull-up resistors on it (the Mega), when the pin's internal
  pull-up is on (the Wire library turns both on), or when `AvrI2cBus.PullUpResistors` is set for a module with
  resistors; otherwise it floats and reads 0. The Uno, the Nano, and the Fio have no pull-up resistors on A4 and A5
  (the Fio's schematic runs them straight to its header). As a master, the TWI releases SCL at the end of its low
  period and counts its high period from when the line rises, so a device stretching the clock or another master
  with a longer low period delays it; a master that pulls SCL low first ends the high period, and the TWI's low
  period starts at that fall (clock synchronization). With nothing pulling SCL up, the line never rises and the
  transfer waits, as on the chip. The TWI checks arbitration in the address and data bytes it sends. In a design
  (`AvrI2cBus.WiredToCircuit`), SDA and SCL are wires: the pull-up resistors are parts of the circuit (the Mega's
  are 10 kΩ resistors to its 5 V), and a master reads an address's or byte's acknowledge bit, and each data bit it
  reads, from SDA while SCL is high, so another microcontroller's TWI on the wires answers it.
- Lock bits: a forbidden LPM read returns 0x01, measured on an ATmega2560 only. While RWWSB is set, instruction
  fetches and interrupt vectors in the read-while-write section read the flash as it is (not measured).
- Timer2's asynchronous mode: the synchronization of its interrupt flags ("3 processor cycles plus one timer
  cycle") and the start of a wake-up "on the following cycle of the timer clock" are not modeled, because the
  datasheet does not say whether a timer cycle is a TOSC1 cycle or a prescaled count; nor the oscillator's start-up
  time, which the datasheet gives only as up to one second. The datasheet does not say what a register reads while
  its update is pending; the simulator reads its previous value.
- ADC: a conversion the program starts after ADEN waits for the next ADC clock edge, counted from ADEN, as an
  Arduino Uno and Mega measured (`tools/measurements/m5_adc`); a differential conversion the program starts still
  takes 13 ADC clocks, where the chip takes 14 when CKADC2 is high.
- Sleep: the reserved sleep modes (SM2:0 = 4 and 5) stop no clock. BODS turns the BOD off in power-down,
  power-save, standby, and extended standby, and not in idle or ADC noise reduction mode.
- ATmega2560: the JTAG protocol (TAP states, scan chains, and on-chip debugging). The external memory interface's
  pin edges in an access all happen at the cycle of the access, not spread over its clock cycles, and the address
  and ALE activity that internal SRAM accesses cause while SRE is set is not shown. With SRE clear, the datasheet
  does not say what data space above internal SRAM reads; the simulator reads 0 and ignores writes. The Mega's USB interface chip (an ATmega16U2) is not simulated: USART0 is the serial
  connection to the computer, and the programmer part's reset stands in for the pulse on RESET when the port opens.
- The Mega's boot loader, as built in the Arduino AVR core, handles a watchdog reset by calling the program at word
  0 with EICALL; its startup code has set EIND to 1 (the boot loader section is above 128 KB), so the call goes to
  word 0x10000. The simulator runs that code as the chip would: the CPU runs through erased flash into the boot
  loader section, which runs again with MCUSR now 0 and starts the program after its time-out of about 0.8 s.

Parts: a matrix keypad, the CD4015B shift register, the CD4511B BCD to 7-segment latch and decoder, a
common-cathode 7-segment display, LEDs, an ST7789V TFT display on SPI, a serial terminal on the UART pins (the
Arduino's USB serial adapter and the Serial Monitor), which sends and receives frames bit by bit, and an SPI master
on the SPI pins, which drives SCK, MOSI, and SS for a program that uses the SPI in slave mode, an I2C master on
the SDA and SCL pins, which waits for a slave that stretches the clock, an STK500v2 programmer, which uploads
through a boot loader on the serial pins, a static RAM for the Mega's external memory interface, and three I2C
sensors of the STEMMA QT and Qwiic kits: the VL53L1X time-of-flight distance sensor, the LSM6DSOX accelerometer and
gyroscope, the BME280 temperature, pressure, and humidity sensor, the PMSA003I air quality sensor, and the LTR-390UV
light and UV sensor; the MAX17048 battery fuel gauge; and the
DRV2605L haptic motor driver with its vibration motor.

uBoardSim also reads Intel HEX files, the program files that avr-gcc, the Arduino IDE, and Microchip Studio write,
so it runs compiled C programs. The tests run four programs built with avr-gcc; two of them run on the tic-tac-toe
board's parts (keypad, shift register, 7-segment latch and display, LEDs, and screen) and use most of the
peripherals.

uBoardSim has its own assembler for GNU as (avr-as) syntax, the syntax of avr-gcc, the Arduino toolchain, and
avr-objdump. See [Assembler](assembler-and-debugger.md#assembler). Its disassembler gives the same text as avr-objdump for every 16-bit
opcode, and its debugger has breakpoints, data watches, and step, step over, and step out (see
[Disassembler and debugger](assembler-and-debugger.md#disassembler-and-debugger)).

The Xtensa LX7 processor core of the ESP32-S3 is written and tested (see [The Xtensa core](esp32.md#the-xtensa-core)), and
`UBoardSim.Esp32` models the chip around it well enough to boot ESP-IDF's hello_world from Espressif's mask ROM through
the second-stage bootloader to `app_main`, with both cores running, and to run the official CircuitPython firmware for
the Adafruit ESP32-S3 TFT Feather to its REPL over emulated USB, with the console drawn on the board's TFT (see
[The ESP32-S3 chip](esp32.md#the-esp32-s3-chip)), to run a code.py placed on its CIRCUITPY drive, and to reload when code.py
is saved over USB. The Arduino Nano ESP32 board wraps the same chip with 16 MB of flash and 8 MB of octal PSRAM, which
ESP-IDF's octal PSRAM driver finds, and the app opens it in a window for programs compiled for it. The classic ESP32
(two Xtensa LX6 cores) boots ESP-IDF's hello_world and FluidNC 4.1.1, which runs the MKS DLC32 V2.1 laser and CNC
controller's stepper drivers and laser output (see [The classic ESP32 chip](esp32.md#the-classic-esp32-chip)). The ESP32-S2 (one
Xtensa LX7 core) boots ESP-IDF's hello_world from its mask ROM and restarts as the program asks (see
[The ESP32-S2 chip](esp32.md#the-esp32-s2-chip)); it has no board yet. The RP2040 (two Arm Cortex-M0+ cores) boots pico-sdk
programs through its boot ROM and second-stage bootloader (see [The RP2040 chip](rp2040-rp2350.md#the-rp2040-chip) and
[The Cortex-M0+ core](rp2040-rp2350.md#the-cortex-m0-core)). The RP2350 (two Arm
Cortex-M33 cores or two RISC-V Hazard3 cores) boots pico-sdk programs through its boot ROM (see [The RP2350 chip](rp2040-rp2350.md#the-rp2350-chip) and
[The Cortex-M33 core](rp2040-rp2350.md#the-cortex-m33-core)). Both run their PWM, ADC, SPI, I2C, DMA, PIO, and USB peripherals (see
[The RP2040 and RP2350 peripherals](rp2040-rp2350.md#the-rp2040-and-rp2350-peripherals)), and the app runs both on the Raspberry Pi
Pico and Pico 2 boards, with their LED, GPIO pins, analog inputs, and serial console over UART0 and USB. The RV32
core serves the ESP32-C3, the ESP32-C6, and the RP2350's Hazard3 cores (see
[The RISC-V core](processor-cores.md#the-risc-v-core)); the ESP32-C3 (one RV32IMC core) runs on it, booting ESP-IDF's hello_world from
its mask ROM with its console on UART0 and USB Serial/JTAG, and restarting as the program asks (see
[The ESP32-C3 chip](esp32.md#the-esp32-c3-chip)); the Seeed Studio XIAO ESP32C3 board wraps it, and the app opens it in a
window. The ESP32-C6 (an RV32IMAC HP core and an RV32IMAC LP core) runs on it too, booting ESP-IDF's hello_world the
same way and running an ESP-IDF LP core program (see [The ESP32-C6 chip](esp32.md#the-esp32-c6-chip)); the Seeed Studio XIAO
ESP32C6 and Espressif's ESP32-C6-DevKitC-1 boards wrap it, and the app does not show them yet.

Boards for future development:

- Boards with other processors, which need a new CPU core and peripherals behind `IBoard`: the Arduino UNO R4
  (Renesas RA4M1, Arm Cortex-M4) and the Arduino GIGA R1 WiFi (STMicroelectronics STM32H747, Cortex-M7 and
  Cortex-M4).

Where avr8js differs from the AVR Instruction Set Manual or the ATmega328P or ATmega2560 datasheet, uBoardSim follows the manual
or the datasheet; see [Differences from avr8js](#differences-from-avr8js).

## Differences from avr8js

### Instructions

Each row follows the "Status Register (SREG) and Boolean Formula" section for that instruction in the AVR Instruction
Set Manual (Atmel document 0856). `tests/UBoardSim.Tests/ManualFlagTests.cs` tests each row.

| Instructions | Manual | avr8js |
|:--|:--|:--|
| ADD, ADC, SUB, SUBI, SBC, SBCI, CP, CPC, CPI | H is the carry out of, or borrow from, bit 3 | H from bit 0 |
| NEG | H = R3 + Rd3 (bit 3); V is set if and only if the result is 0x80 | H from bit 0; V never set |
| SBIW | H is not affected | H changed (from bit 0) |
| SBC, SBCI, CPC | Z keeps its previous value when the 8-bit result is 0x00, and is cleared otherwise | Z cleared when the 9-bit difference is -256 (for example 0x00 - 0xFF - C), although the 8-bit result is 0x00 |
| FMULSU | Z is set when the result is 0x0000 | Z set when the result is not zero |

Two avr8js instruction tests expected the bit-0 half carry (`SUB r0, r1` when the result overflows, and `NEG r20`).
In `InstructionTests.cs` they expect H as the manual gives it, with a comment at each.

avr8js runs every instruction it knows on every chip. Here each chip runs only its own instructions
(`AvrChipConfig.Instructions`, from each datasheet's Instruction Set Summary): the ATtiny parts have no multiply
instructions and no JMP or CALL, the ATmega48PA and ATmega88PA have no JMP or CALL, and only the ATmega2560 has ELPM,
EIJMP, and EICALL; no simulated chip has SPM Z+, XCH, LAS, LAC, LAT, or DES. The datasheets leave the effect of another
instruction undefined, so the CPU stops at it (`AvrCpu.Unsupported`, the `UnsupportedInstruction` event): it runs no
more instructions and takes no interrupts, while the peripherals run on, so the watchdog can still reset it. A reset
starts the program again. The app reports the stop in Messages. A CPU made without a chip runs every instruction, as
the instruction tests expect. Opcodes that are no instruction at all run as NOP, as in avr8js.

The ATmega328P and ATmega2560 instead run both as an Arduino Uno R3 and an Arduino Mega 2560 were measured to
(`tools/measurements/g19_opcodes`), cycles included. The decoder ignores bits 6 and 5 of RET and RETI (1001 0101 0xx0
1000 returns as RET, 0xx1 1000 as RETI), of IJMP and EIJMP (1001 0100 0xxe 1001), and of ICALL and EICALL (1001 0101
0xxe 1001), and bit 3 of BLD, BST, SBRC, and SBRS, so 0xFFFF, erased flash, is SBRS r31, 7 and skips the next
instruction when bit 7 of r31 is set. The other reserved opcodes that were measured (the reserved forms in the load,
store, and one-operand groups, 0x0001 to 0x00FF, and 0x95B8) run as NOP. Of the other cores' instructions, XCH, LAS,
LAC, LAT, and DES run as NOP, SPM Z+ runs as SPM, and on the ATmega328P ELPM (r0), EIJMP, and EICALL run as LPM (r0),
IJMP, and ICALL. The program does not stop at these, but the CPU reports each the first time it runs at an address
(`AvrCpu.ReservedOpcodeRun`), and the app lists it in Messages with what the chip runs it as, up to five for each
microcontroller in a run. SPM takes 4 cycles, as measured on both chips.

The ATtiny24, ATtiny44, and ATtiny84, which differ only in memory, run them as an ATtiny84A was measured to (`tools/measurements/g19_attiny`, on an MPLAB PICkit 5): its
the reserved opcodes and the other cores' instructions run as on the ATmega328P, and the instructions the ATtiny parts
lack run too, each reported the same way: MUL, MULS, MULSU, FMUL, FMULS, and FMULSU as NOP (one cycle), JMP and CALL
as on a chip that has them (3 and 4 cycles), and ELPM Rd, Z and ELPM Rd, Z+ as LPM Rd, Z and LPM Rd, Z+. SPM takes
4 cycles, and 0x95B8 does not reset the watchdog. The ATtiny2313A and ATtiny4313 run them as an ATtiny2313A was
measured to (`tools/measurements/g19_attiny2313a`), with the same results; JMP and CALL past the end of the flash wrap,
as the chip's narrower PC does. The ATtiny25/45/85 were not measured and stop as above.

The ATtiny25, ATtiny24, and ATtiny2313A, whose data space ends below 0x100, have SPL but no SPH: their stack pointer
has 8 bits and wraps from 0x00 to 0xFF, and SPH reads 0 and ignores writes.

### Interrupts

Each row follows the sections "Reset and Interrupt Handling", "Interrupt Response Time", and "Sleep Modes" of the
ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A). `InterruptTimingTests.cs` tests each
row.

| Behavior | Datasheet | avr8js |
|:--|:--|:--|
| Interrupt response time | 4 cycles (5 with a 22-bit program counter) | 2 cycles |
| After RETI | One more instruction runs before a pending interrupt is served | The pending interrupt is served at once |
| After SEI | The next instruction runs before a pending interrupt is served (so SEI then SLEEP sleeps first) | The pending interrupt is served at once |
| SLEEP | Sleeps when SMCR.SE is set; an interrupt wakes the CPU, 4 cycles more | No operation |

The avr8js tests that count the cycles of taking an interrupt expect 4 cycles in uBoardSim, with a comment at each.

avr8js also drops a clock event that a clock event's callback schedules after resetting the CPU, as a watchdog
reset does, and runs only one due clock event after each instruction, which delays the others; uBoardSim keeps the
event and runs every event that is due (`CpuTests.cs`).

### Peripherals

Each row follows the register description for that peripheral in the datasheet. The tests marked "(datasheet)" in
the test file for each peripheral test each row.

| Peripheral | Datasheet | avr8js |
|:--|:--|:--|
| SPI mode | Mode 1 is CPOL = 0, CPHA = 1; mode 2 is CPOL = 1, CPHA = 0 | Mode 1 and mode 2 reversed (its test also reverses the CPOL and CPHA bit values, so it passes) |
| SPSR | SPIF and WCOL are read only; writing SPSR changes only SPI2X | Writing SPSR clears SPIF whatever is written, and writing 1 to WCOL sets it |
| SPIF, WCOL | Cleared by reading SPSR with the flag set, then accessing SPDR (or, for SPIF, by taking the interrupt) | Cleared by every SPDR write that starts a transfer; not cleared by reading SPDR |
| PINx of an unconnected input | Reads 1 with the pull-up enabled (PORTx set, PUD clear) | Reads 0 until a level is applied from outside (tested in `GpioTests` and `ArduinoUnoTests`) |
| UCSR0A | RXC, UDRE, FE, DOR, and UPE are read only; TXC is cleared by writing 1 | Every write clears RXC, TXC, UDRE, FE, DOR, and UPE |
| USART transmit buffer | UDR0 and the shift register: UDRE is set again as soon as the shift register takes the byte, a write while UDRE is clear is lost, only writing UDR0 clears UDRE (taking the interrupt does not), and writing UDR0 does not clear TXC | UDRE and TXC cleared by each write and both set one character time later; taking the UDRE interrupt clears UDRE |
| USART receive buffer | Two characters, and a third in the shift register; a start bit while it waits loses it and sets DOR on the next character; FE, DOR, UPE, and RXB8 are those of the character at the head of the buffer | One character, replaced by the next; DOR is never set |
| UCSR0B | Disabling the receiver flushes the receive buffer; writing UCSR0B with the receiver enabled leaves it; RXB8 is read only | Writing UCSR0B with RXEN set before and after clears RXC; disabling the receiver leaves the character; RXB8 is written |
| SPI slave mode | Writing SPDR loads the byte to send, and the master's SCK shifts it out while SS is low | Writing SPDR starts a transfer as in master mode (tested in `SpiSlaveTests`) |
| TIFR0, TIFR1, TIFR2 | A flag is cleared by writing 1 to it; writing 0 leaves it | Writing TIFRn clears every flag, whatever is written (tested in `InputCaptureTests`) |
| Compare match timing | A match (TCNTn equal to OCRnx) sets OCFnx and changes OCnx at the next timer clock; a TCNTn write blocks the compare matches of the next timer clock | The flag and the pin change in the timer clock that makes TCNTn equal to OCRnx, one timer clock early; a TCNTn write blocks nothing (tested in `CompareMatchTests`) |
| Timer prescaler | Free running from reset and shared by Timer/Counter0 and Timer/Counter1: a prescaled clock counts at the prescaler's ticks; GTCCR resets and holds it | Each timer counts from its clock select write; GTCCR is plain storage (tested in `PrescalerTests`) |
| Phase correct PWM after a reset | The counter counts up from BOTTOM | The counter starts counting down from 0, below BOTTOM, so the compare outputs do not follow OCRnx (analogWrite on a timer in phase correct mode drives no PWM) until the program writes TCNTn (tested in `ArduinoUnoTests` and `MegaSketchTests`) |
| OCIEnC, OCFnC | Setting OCIEnC with OCFnC set requests the interrupt; writing 1 to OCFnC clears it and withdraws the request | TIMSKn and TIFRn writes do not reach the compare match C interrupt (tested in `ArduinoMega2560Tests`) |
| Fast PWM, OCnC | OCnC is set (non-inverting) or cleared (inverting) at BOTTOM, as OCnA and OCnB are | OCnC is not changed at BOTTOM (tested in `ArduinoMega2560Tests`) |
| EIFR INTF0, INTF1 | An edge sets the flag whatever EIMSK holds; in low level mode the flag stays clear | The flag is set only with the interrupt enabled in EIMSK, and is set in low level mode |
| ADCSRA ADEN | Clearing ADEN during a conversion ends it | The conversion completes |
| ADCSRA ADIF | Cleared by writing 1; writing 0 leaves it | Writing 1 sets it; writing 0 clears it |
| ADCSRA ADSC | Writing 0 has no effect during a conversion | Writing 0 clears ADSC during a conversion, so a program polling ADSC stops waiting early |
| Temperature sensor | 314 mV at +25 °C (typical) | 378.125 mV for 25 °C |
| TWCR TWINT | Cleared by writing 1; writing 0 leaves it | Writing 0 clears it |
| TWI interrupt | Taking the interrupt does not clear TWINT | Taking the interrupt clears TWINT |
| TWI after reset and after STOP | Status 0xF8 with TWINT clear; TWINT is not set after a STOP (a program waits for TWSTO to clear) | TWINT set |
| TWSR | The status bits are read only | Writing TWSR stores all bits |
| TWDR | Writing TWDR while TWINT is clear sets TWWC and is ignored | The write is stored |
| EEPROM programming time | 3.4 ms erase and write, 1.8 ms erase only, 1.8 ms write only | 3.6 ms erase and write |
| EEPROM during a write | The EEPROM cannot be read, and EEPM cannot be changed | Reads and EEPM changes take effect |
| EEAR | The address has 10 bits (1 KB), or 12 bits (4 KB) on the ATmega2560 | Not masked |
| WDTCSR WDE | Forced to 1 while WDRF is set in MCUSR; after a watchdog reset, the watchdog runs at 16 ms | Not forced; the watchdog stops after a reset |
| Watchdog reset | The chip stays in reset for the reset time-out (19 CK + 65 ms with the Uno's fuses) | The CPU resets and runs at once |
| WDTCSR WDIF | Cleared by writing 1; writing 0 leaves it | Writing 0 clears it |
| MCUSR | Flags are cleared by writing 0; writing 1 has no effect | Writing stores all bits |

The avr8js TWI tests waited for TWINT after the STOP condition, which would never end on an ATmega328P; their
programs wait for TWSTO to clear instead. The avr8js watchdog interrupt test expects the interrupt on the
instruction after SEI; it runs one instruction more.
