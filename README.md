# uBoardSim

A cross-platform simulator of microcontroller boards and the parts wired to them, for teaching. Written in C# (.NET 10).
The boards are the Arduino Uno R3, the Arduino Mega 2560 R3, the Arduino Nano (classic), the Arduino Nano Every, and the
Arduino Fio; the AVR core is a C# port of [avr8js](https://github.com/wokwi/avr8js), the AVR simulator library behind
Wokwi. The parts (keypads, logic chips, displays) work on any board; see [Boards and parts](#boards-and-parts). The "u"
stands for μ (micro).

The repository also holds uCSim, an app for assembly programming without a board, built on the same processor cores;
it runs the 68HC11, the ATmega328P, the ESP32-C3, and the RP2040 (see [uCSim](#ucsim)).

uBoardSim was written in collaboration with the generative AI model Claude Opus 5.5 (Anthropic).

## Status

[GAPS.md](GAPS.md) lists what is not yet simulated.

The core simulates an Arduino Uno with parts wired to it (see [Boards and parts](#boards-and-parts)): `ArduinoUno` connects an ATmega328P (32 KB flash, 2 KB SRAM, 1 KB EEPROM, 16 MHz)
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
  result, as a Mega did (see [Measured on real boards](#measured-on-real-boards)).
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
avr-objdump. See [Assembler](#assembler). Its disassembler gives the same text as avr-objdump for every 16-bit
opcode, and its debugger has breakpoints, data watches, and step, step over, and step out (see
[Disassembler and debugger](#disassembler-and-debugger)).

The Xtensa LX7 processor core of the ESP32-S3 is written and tested (see [The Xtensa core](#the-xtensa-core)), and
`UBoardSim.Esp32` models the chip around it well enough to boot ESP-IDF's hello_world from Espressif's mask ROM through
the second-stage bootloader to `app_main`, with both cores running, and to run the official CircuitPython firmware for
the Adafruit ESP32-S3 TFT Feather to its REPL over emulated USB, with the console drawn on the board's TFT (see
[The ESP32-S3 chip](#the-esp32-s3-chip)), to run a code.py placed on its CIRCUITPY drive, and to reload when code.py
is saved over USB. The Arduino Nano ESP32 board wraps the same chip with 16 MB of flash and 8 MB of octal PSRAM, which
ESP-IDF's octal PSRAM driver finds, and the app opens it in a window for programs compiled for it. The classic ESP32
(two Xtensa LX6 cores) boots ESP-IDF's hello_world and FluidNC 4.1.1, which runs the MKS DLC32 V2.1 laser and CNC
controller's stepper drivers and laser output (see [The classic ESP32 chip](#the-classic-esp32-chip)). The ESP32-S2 (one
Xtensa LX7 core) boots ESP-IDF's hello_world from its mask ROM and restarts as the program asks (see
[The ESP32-S2 chip](#the-esp32-s2-chip)); it has no board yet. The RP2040 (two Arm Cortex-M0+ cores) boots pico-sdk
programs through its boot ROM and second-stage bootloader (see [The RP2040 chip](#the-rp2040-chip) and
[The Cortex-M0+ core](#the-cortex-m0-core)). The RP2350 (two Arm
Cortex-M33 cores or two RISC-V Hazard3 cores) boots pico-sdk programs through its boot ROM (see [The RP2350 chip](#the-rp2350-chip) and
[The Cortex-M33 core](#the-cortex-m33-core)). Both run their PWM, ADC, SPI, I2C, DMA, PIO, and USB peripherals (see
[The RP2040 and RP2350 peripherals](#the-rp2040-and-rp2350-peripherals)), and the app runs both on the Raspberry Pi
Pico and Pico 2 boards, with their LED, GPIO pins, analog inputs, and serial console over UART0 and USB. The RV32
core serves the ESP32-C3, the ESP32-C6, and the RP2350's Hazard3 cores (see
[The RISC-V core](#the-risc-v-core)); the ESP32-C3 (one RV32IMC core) runs on it, booting ESP-IDF's hello_world from
its mask ROM with its console on UART0 and USB Serial/JTAG, and restarting as the program asks (see
[The ESP32-C3 chip](#the-esp32-c3-chip)); the Seeed Studio XIAO ESP32C3 board wraps it, and the app opens it in a
window. The ESP32-C6 (an RV32IMAC HP core and an RV32IMAC LP core) runs on it too, booting ESP-IDF's hello_world the
same way and running an ESP-IDF LP core program (see [The ESP32-C6 chip](#the-esp32-c6-chip)); the Seeed Studio XIAO
ESP32C6 and Espressif's ESP32-C6-DevKitC-1 boards wrap it, and the app does not show them yet.

Boards for future development:

- Boards with other processors, which need a new CPU core and peripherals behind `IBoard`: the Arduino UNO R4
  (Renesas RA4M1, Arm Cortex-M4) and the Arduino GIGA R1 WiFi (STMicroelectronics STM32H747, Cortex-M7 and
  Cortex-M4).

Where avr8js differs from the AVR Instruction Set Manual or the ATmega328P or ATmega2560 datasheet, uBoardSim follows the manual
or the datasheet; see [Differences from avr8js](#differences-from-avr8js).

## The app

The app edits a design on a breadboard and runs it. It runs on Windows, macOS, and Linux (`src/UBoardSim.Desktop`)
and in a web browser (`src/UBoardSim.Browser`), with one user interface (`src/UBoardSim.App`, Avalonia 12).

```
dotnet run --project src/UBoardSim.Desktop
```

**Releases.** The Release workflow (`.github/workflows/release.yml`) builds the desktop app for Windows (x64), macOS
(Apple silicon and Intel), and Linux (x64) and publishes the builds as a GitHub release named for the build's date and
time in UTC (for example v2026.1130.2100), with notes on installing and GitHub's generated notes (merged pull
requests and a link to the changes since the last release). It runs only when started
by hand: on GitHub, Actions > Release > Run workflow, which also offers to mark the release a pre-release (the
default) and runs the tests first unless that box is cleared (about 15 more minutes). One Linux runner builds all four, with
`tools/make_release.sh`, which also runs on a computer with the .NET SDK and `zip`. Each build is self-contained
(.NET included). The Windows and Linux builds are each one program file with the runtime and libraries inside
(uBoardSim's folder also holds the CircuitPython image in `firmware/`). The macOS builds are app bundles with an ad hoc signature
over the whole bundle (`codesign` on a Mac, `rcodesign` on the Linux runner), without which macOS reports a downloaded
app as damaged; the signature names no developer, so macOS asks before opening them the first time, and the release
notes say how to allow them. Their Contents/MacOS holds only the program and its native libraries, and
uBoardSim's CircuitPython image is in Contents/Resources/firmware.

**Crash reports.** uBoardSim and uCSim (`src/UBoardSim.Reporting`) keep a session log of each run's actions in
`<app>/logs` under the user's local application data (Help > Open log folder in uBoardSim). An exception nothing
catches writes a crash report there: the build (its date and time and the commit it was built from), the platform,
the exception with the source file and line of each frame (release builds carry their debug information inside the
program files), and the last 300 actions; the open design or program is saved beside it as a recovery file. The
user's home folder is written as `~`. A panel then shows the report and offers **Report on GitHub**, which copies
the report and opens a new issue on this repository with as much of it as fits in the address, **Copy report**, and
**Open log folder**. A crash that ends the app shows the same panel the next time it starts. Help > Report a problem
in uBoardSim, and Report a problem in uCSim's About box, open a new issue with the build and platform. The browser
versions write no files: the report of a crash that ends the page is kept in the browser's local storage, and the next
visit shows it.

**Work kept in the browser.** The browser versions keep the open design (uBoardSim, with its programs) or program
(uCSim) and its name in the browser's local storage every two seconds when it has changed, and open it again on the
next visit, so a reload or a closed tab loses nothing. It stays with that browser on that computer until the site's
data is cleared; Save still keeps a copy on the computer, and New starts over. When the browser refuses to keep it
(storage full or blocked), Messages or the status bar says so once. A design named in the address (`?project=`,
`?example=`) opens in place of the kept one.

**Editing.** Click a part in the parts list, then click the breadboard to place it. Drag a part to move it; a leg
that lands on a breadboard hole or a board socket is in that hole. Drag one leg of a resistor, LED, or capacitor to
move that leg alone. Drag from a hole or a pin to another hole or pin to add a wire, in the color chosen on the
toolbar. Drag a wire to put a bend where it was grabbed, drag a bend to move it, and double-click a bend to remove
it. Shift and drag a wire to move the whole wire: its bends move with it, and each end goes to the hole or pin under
its new place (the wire stays put where an end would land on none). The arrow keys move the selected wire or part one
hole. R turns the selected part a quarter turn, Delete removes it (with its wires), and Ctrl+Z and Ctrl+Y undo
and redo. Ctrl+C copies the selected part with its settings, turn, legs, and program; Ctrl+X copies it and removes it
with its wires; Ctrl+V makes a copy follow the mouse, with a new name, until a click drops it (Esc cancels). Wires
are not copied. The copy lasts until the app closes, so a part can go from one design to another (a board's program
is named relative to the design file it came from). Drag empty space or use the right button to pan; the wheel zooms. View > Turn a quarter turn turns the view
to match a breadboard that sits on the bench the other way. Every part's pins are marked in lime green, so the
places that connect stand out from the breadboard's holes. The status bar names the pin or hole under the mouse and
the part pins on its net. The right panel shows the selected part's settings (a resistor's resistance, an LED's
color, the board's program), and the Nets tab lists the nets. Projects are saved as `.ubsim` files (JSON: the parts,
their places, and the wires; nets are worked out from them). Save asks for an optional note about this version; the
file keeps a running list of the notes, each with the date and time it was saved, and File > Version notes lists them
under Messages. Enter saves, Escape cancels the save, and a blank note adds nothing to the list. Undo never removes a
note. File > Examples opens a design that ships with the app:

- **Tic-Tac-Toe**: the Tic-Tac-Toe build's design.
- **The digital electronics labs**, each lab's build on an 830-point breadboard with a 5 V bench supply,
  wired as the lab's figures draw it (every chip decoupled, every unused input tied):
  - Lab 1: 555 clock, too fast to see blink (NE555 astable, 4.7 kΩ, 10 kΩ, 0.1 µF: about 583 Hz on an LED).
  - Lab 2: Slow 555 clock counting in binary on four LEDs (the 1.9 Hz clock, 10 kΩ, 33 kΩ, 10 µF, that the later
    labs keep, clocking a CD4029 counting up in binary).
  - Lab 3: Priority encoder from gates, with a NAND-only A0 (74LS04, 74LS08, 74LS32, and 74LS00; a DIP switch sets
    D3 to D0).
  - Lab 4: Gated D latch, and a JK flip-flop dividing the clock by two (74LS00 and 74LS04 latch with a slide switch
    for D; 74LS112 with buttons that pull J, K, PRE, and CLR LOW).
  - Lab 5: Decade counter shown on a 7-segment digit (74LS90, SN74LS47, and the common-anode KYX-3101B).
  - Lab 6: 8-bit shift register walking a bit across eight LEDs (CD4015 cascaded, a DATA button).
  - Lab 7: Step button counting 0 to 6 and starting over (74LS221 one-shot, 74LS90 truncated to MOD-7 through a
    74LS08 and a 74LS32, a RESET button), and Two decade counters counting 0 to 99 (two 74LS90s on the 555 clock).
  - Lab 8: 4-bit bus loading a register (74LS125 buffer, 74LS173 register, seven buttons), and H-bridge turning a
    DC motor either way from two buttons (Part C's board: 2N4403 and 2N4401 transistors with 1 kΩ and 330 Ω base
    resistors, 150 Ω control-node resistors, a 1N5817 across each transistor, and an RF-300FA motor; PB1 turns it
    one way, PB2 the other, and neither or both brake it). The lab builds the H-bridge on a small breadboard of its
    own, and so does the example.

  The NE555's HIGH (about 3.6 V with its clock LED) is close to the CD4000's guaranteed VIH of 3.5 V;
  CMOS inputs switch near half the supply, so the counter and register run (see GAPS.md, C32).

**Schematic.** The Schematic tab draws the design from its nets: a symbol for each part (breadboards are left
out), with each pin labeled by its net's name. Pins with the same label are connected. A net takes a supply's name
(5V, 3V3, GND), else the name of the board pin on it (D13, A0), else N1, N2, and so on; a pin that nothing else
connects to is marked with an x. A board shows only its connected pins, power and analog on the left and digital on
the right; a chip shows pins 1 to n/2 down the left and the rest up the right, as on the package. Parts are placed
in columns, the board first and then each part after the part it connects to; dragging a symbol moves it, and the
project keeps that place. Connections cannot be edited in the schematic, so it always matches the breadboard.
Clicking a symbol selects the part, and while the design runs, LEDs light and the status bar gives the voltage of
the pin under the mouse.

**What boards keep.** A board remembers from one run to the next what a real one keeps with its power off: an AVR its
EEPROM, a Pico the flash its program's UF2 file does not write, and an ESP32 board its data partitions (Arduino's
Preferences and EEPROM libraries, Bluetooth bonds, a file system). An e-paper display keeps its picture too. Loading
another program leaves them, as an upload does. **Program > Erase what the boards saved** starts them anew, and so does
opening a design; they are not saved in the design's file. A phone that paired with a board before its memory was erased
has to forget it first, as with a real board.

**Running.** Program > Load HEX or assembly loads the board's program: an Intel HEX file, or GNU as assembly (`.S`,
`.s`, or `.asm`), which is assembled with assembly errors listed under Messages. A project saved on the desktop
records the program file's path, relative to the project file, and loads it when the project is opened. Run (F5)
builds the circuit from the nets and powers the board on; the design runs at real time while the computer keeps up
(the status bar shows the speed). While it runs, LEDs light, the 7-segment digit and the screen show what the
circuit drives, a click on a keypad key or a pushbutton holds it down until the mouse button is released (with Shift, until the next click on it, so
that several can be down at once) and draws it in orange, the board's reset button works, and the status bar gives the voltage of the pin under the mouse. The Serial Monitor shows what the board sends
and sends a line to it, with the line ending and baud rate chosen below it. A bare chip gets a Serial Monitor from its
properties: Serial Monitor TX is the chip pin the program's serial output leaves on (software serial on any pin, or
the USART's TXD), Serial Monitor RX the pin it drives (through 1 kΩ, as the Uno's adapter does), and Baud its rate.
With more than one Serial Monitor connection, each line shows its part's name first, and the box sends to the first
board's, else the first chip's. Stop (Shift+F5) goes back to editing.

**Logic analyzer.** The Logic analyzer tab records any part's pins while the design runs. Check the channels (the
filter box narrows the list), then press Record and Stop. The channels are listed while the design is stopped too:
Record then arms the analyzer (the button reads Cancel until the run), and the recording starts with the next run,
from its first step, so a board's start-up is in it. A pin reads high at half the board's supply or more, and
each change is placed at the simulation's time when the circuit's solved voltage crosses that level (or, for a pin
only the board reads, when the board's drive changes). The wheel zooms about the pointer, dragging pans, and Fit shows
the whole recording; the orange line under the pointer gives the time from the start. Decoders read the recording:
UART (a line and its baud rate, idling high or low; 8 data bits, no parity, one stop bit), SPI (SCK, MOSI, and
optionally MISO and CS, in modes 0 to 3, 8 bits most significant first), I2C (SCL and SDA: start, repeated start,
address, data, ACK and NAK, stop), and I2S (BCK, WS, and DATA, Philips or MSB-aligned). Their results are drawn under
the waveforms, red where a framing or parity error was found, and listed with their times; clicking a line in the
list shows it. Save .vcd writes the recording as a Value Change Dump file, which PulseView and GTKWave open. A
recording keeps at most 2,000,000 changes.

**Meter.** The Meter tab is a digital multimeter on the running design. DC volts reads the red lead's pin less the
black lead's (type or choose any part pin; the black lead starts on the board's first GND pin). DC current reads the
current through a resistor (from lead 1 to lead 2), an LED or diode (from A to K), or a transistor's collector without
opening the circuit, as a clamp meter does. Three times a second it shows the average over the simulation's time since the last reading, so a PWM
output reads as its average, as on a real meter, with the value now and the least and greatest values since the leads
were placed. Resistance is not measured.

**The browser version.** `dotnet publish src/UBoardSim.Browser -c Release` builds a static site (the `wwwroot`
folder of the published output) that any web server can host, such as GitHub Pages. It needs the wasm-tools workload
(`dotnet workload install wasm-tools`), which links SkiaSharp's native code into the WebAssembly (without it the page
stops at its loading message) and compiles Release builds ahead of time; the interpreter runs the simulator far below
real time. `tools/make_pages.sh FOLDER` builds uBoardSim's and uCSim's browser versions into one site, with a landing
page, uBoardSim in `uboardsim/`, and uCSim in `ucsim/`, and the releases carry each as a zip
(`tools/make_release.sh`). The Pages workflow (Actions > Pages > Run workflow) publishes that site at
https://bfiegelatmissouri.github.io/uBoardSim/. The page's address can open a design: `?example=tic-tac-toe`
opens the example, `?project=URL` opens a project file, `?hex=URL` loads the board's program (a HEX file or
assembly), and `&run=1` starts it; URLs may be relative to the page. For example,
`index.html?example=tic-tac-toe&hex=sketch.hex&run=1`.

**Boards.** The boards are the Uno R3, the Mega 2560 R3, the Nano, the Nano Every, the Raspberry Pi Pico, the Raspberry
Pi Pico 2, the Arduino Nano ESP32, the Seeed XIAO ESP32C3, and the Adafruit Feather ESP32-S3 TFT and Reverse TFT. The
Mega's headers are in the Uno's places, with the communication header, A8 to A15, and the double header (D22 to D53)
added; its SPI is on D50 to D53. The Nano has 30 legs 0.6 in apart and sits across the breadboard's center gap; A6 and
A7 are analog inputs only. The Fio is simulated but not yet in the parts list.

The Arduino Nano Every (ATmega4809) has the Nano's 30 legs in the same places. Program > Load program gives it a HEX
file built for it with the Arduino IDE (the "Arduino megaAVR Boards" platform) or an assembly program with
avr/iom4809.h's names (`PORTB_DIR`, `VPORTA_IN`, `TCA0_SINGLE_PER`). A4 and A5 are each on two of the chip's pins, as
on the board, one for the ADC and one for the TWI, and A6, A7, and AREF are digital pins too. D13 carries the board's
LED and its 330 Ω. The Serial Monitor is the USB port, a sketch's Serial; Serial1 is on D0 and D1. The board keeps its
EEPROM from one run to the next, and avr-gdb can debug it. GAPS.md, "ATmega4809", lists what no chip has confirmed.

The Pico (RP2040) and Pico 2 (RP2350A, its Arm or RISC-V cores) have 40 legs in two rows 0.7 in apart, named as the boards'
pinouts name them (GP0 to GP22, GP26 to GP28, RUN, ADC_VREF, 3V3, 3V3_EN, VSYS, VBUS, AGND, and the GND pins, which
are joined). Program > Load program gives one a UF2 file, built for the pico or pico2 board (with the Arduino-Pico
core or the Pico SDK); a design records its path as it does a HEX file's. A
board runs with its boot ROM, the same image the Pico window fetches or is given (Boards > Raspberry Pi Pico and Pico
2); without it the board does nothing and the Messages say so. The board is powered from USB: 3V3 is 3.3 V, VBUS 5 V,
VSYS 4.7 V, and ADC_VREF 3.3 V through the board's 200 Ω. A header pin that something is wired to drives its net as
its pad does, an output through 0.5 V over its drive strength (125 Ω at the default 4 mA: the datasheet's VOL of at
most 0.5 V at that current), a pull-up or pull-down through 65 kΩ (50 to 80 kΩ in the datasheet), and both pulls as a
bus keeper; the net reaches the pin through the RP2040 datasheet's thresholds (low at or below 0.8 V, high at or above
2.0 V), and GP26 to GP28 reach the ADC as voltages. RUN has a pull-up, and held low it holds the chip in reset. The
Serial Monitor shows what the board sends over its USB serial port (Arduino's Serial) and UART0 (the Pico SDK's
default console), and sends to both; Run > Press Reset resets the chip. The board runs a round of its chip at a time
(64 cycles of each core, or every core asleep until its next event) in turns with the design's other
microcontrollers and parts, so its pins change on the round boundaries, within about half a microsecond. GP23 to GP25
and GP29 are the board's own (the regulator's mode, VBUS sense, the LED, and VSYS / 3), and the LED on GP25 lights on
the drawing.

The XIAO ESP32C3 has 14 legs in two rows 0.6 in apart: D0 to D6 down one side from the USB end, and D7 to D10, 3V3,
GND, and 5V back up the other, as Seeed's pin map gives them. Program > Load program gives it a program compiled for
it, in the forms its window takes (Arduino's `.ino.merged.bin`, or `.ino.bin` or `.ino.elf` with the bootloader and
partition table beside it; ESP-IDF's application `.bin` or `flasher_args.json`), read from the file when the design
runs. It runs with the ESP32-C3 mask ROM its window downloads (Boards > Seeed Studio XIAO ESP32C3); without it the
board does nothing and the Messages say so. The board is powered from USB: 3V3 is 3.3 V and 5V 5 V. A header pin that
something is wired to drives its net as its pad does: an output through 0.66 V over its rated current (33 Ω at the
20 mA the pins start with: the datasheet's VOH of at least 0.8 VDD at 40 mA, scaled by FUN_DRV), a pull-up or
pull-down through the datasheet's 45 kΩ. An output is GPIO_OUT's bit or an output signal the GPIO matrix routes to the
pin that the simulator has as a level: the LEDC channels' (analogWrite's PWM switches the net high and low), UART0's
and UART1's TX (UART0's also on D6 through its IO MUX function), and I2C0's SCL and SDA, which the Arduino core makes
open drain, so a part's pull-ups hold the lines high. The UARTs receive from their RX pins, and I2C0 reads the
acknowledge and the bits a part sends on SDA, so Serial1 to another board and an I2C part such as a BME280 work.
While the pin is not an output, the net reaches it through the datasheet's thresholds (low at or below 0.825 V, high
at or above 2.475 V) and reaches the ADC as a voltage. The pads start as a XIAO's did at the start of an Arduino
sketch (tools/measurements/c3_pads): GPIO9, 20, and 21 (D9, D7, and D6) pulled up, the other header pins with no pull,
and a pin with no pull and nothing driving it reads low. The Serial Monitor shows what the board sends over its USB
port (Arduino's Serial, and the ROM's and bootloader's messages) and sends to it; Run > Press Reset presses RESET.
The board runs a round of its chip at a time (64 instructions, or 3.2 µs while the core waits) in turns with the
design's other microcontrollers. See GAPS.md, B1, for what does not reach the pins yet.

The Arduino Nano ESP32 has 30 legs in two rows 0.6 in apart, as Arduino's pinout gives them from the USB end: D13, 3V3, B0,
A0 to A7, VBUS, B1, GND, and VIN down one side, and D12 to D2, GND, RST, D0, and D1 down the other. Program > Load program
gives it a program compiled for it, in the forms its window takes; it does not run CircuitPython. It needs the ESP32-S3 mask
ROM, which running the design downloads. Powered from USB, 3V3 is 3.3 V, VBUS 5 V, and VIN 4.7 V. Its pins drive and read
their nets as the Feathers' do, with what Arduino's schematic puts on them: 976 kΩ from D13 to ground, 976 kΩ and an LED
behind 499 Ω from 3V3 to B0 (red) and to B1 (green), so a button from B0 to GND lights the red LED, and 499 Ω in series with
TX (D1). RST has 5.1 kΩ to 3V3, and held low it holds the chip in reset. The drawing shows LED_BUILTIN and the RGB LED, and a
click on RESET presses it. The core fades the RGB LED for about 0.9 s before setup(); a second reset in that time asks for
Arduino's recovery program, which a sketch build does not contain, so the board does not start again until the design is run
again. It has Wi-Fi and Bluetooth as the Feathers do.

The Feather ESP32-S3 TFT and Reverse TFT have Adafruit's Feather headers seen from the display side, USB at the left:
the long one RST, 3V (twice, joined), GND, A0 to A5 (GPIO18, 17, 16, 15, 14, and 8), SCK, MOSI, MISO, RX, TX, and DB
(GPIO43, UART0's TX); the short one BAT, EN, USB, D13, D12, D11, D10, D9, D6, D5, SCL, and SDA. RX, TX, SCL, and SDA
are GPIO2, 1, 41, and 42 on the TFT and GPIO38, 39, 4, and 3 on the Reverse TFT. Program > Load program gives one a
CircuitPython file (`code.py`, copied to the CIRCUITPY drive with a `lib` folder beside it), which runs on
CircuitPython 10.3.2 for the board, or a program compiled for it in the forms its window takes. Running the design
downloads what is missing first: the ESP32-S3 mask ROM, and for the Reverse TFT its CircuitPython image (the TFT's
ships with the app). The board is powered from USB: 3V is 3.3 V and USB 5 V. Its pins drive and read their nets as the
XIAO's do, with the ESP32-S3 datasheet's 45 kΩ pulls and thresholds, and its pads start as a Feather ESP32-S3 TFT's
did at the start of an Arduino sketch (tools/measurements/s3_pads); a pin with no pull and nothing driving it reads
low. GPIO_OUT, the LEDC channels, the three UARTs' TX, and both I2C controllers' SCL and SDA drive the pins, and the
UARTs and I2C read them, so Serial1 to another board and an I2C part on SCL and SDA work; SPI and the RMT do not reach
the pins yet (GAPS.md, B1). The board's 10 kΩ
pull-ups on SCL and SDA hold those nets high while TFT_I2C_POWER is on, as CircuitPython and the Arduino core turn it
on. The drawing shows the TFT's screen, the NeoPixel, and the red LED; a click on Reset resets the chip, and the
buttons (BOOT on the TFT; D0, D1, and D2 on the Reverse TFT, D0 pulling GPIO0 low and D1 and D2 pulling their pins
to 3.3 V) are held while the mouse button is down, or, with Shift, until the next click. The Serial Monitor is the board's USB serial port. Nothing is on
the STEMMA QT connector.

**File > Examples > Feather: six Adafruit I2C boards on STEMMA QT cables, in CircuitPython** opens a Feather with a BME280, LSM6DSOX,
VL53L1X, PMSA003I, LTR-390UV, and DRV2605L chained to it. Its program goes to `uBoardSim examples/feather-i2c-sensors/code.py` in
your documents, with Adafruit's libraries in the `lib` folder beside it, as on a CIRCUITPY drive. **Edit program**, in the Feather's properties
and the Program menu, opens it in VS Code, or in the computer's text editor without VS Code (`ProgramEditor`); any other editor works too. Files that are there already are left as they are.

Saving a Feather's CircuitPython program while the design runs copies it to the board, which starts it anew, as saving to a real
CIRCUITPY drive does. (Changed libraries need Run.)

These boards and the Feathers have STEMMA QT sockets. Drag from one board's socket to another's for a cable, which joins their GND,
power, SDA, and SCL; each socket takes one cable. The header pins work too, on the breadboard. (The Feather's socket is always
powered here; on the board, TFT_I2C_POWER switches it.)

A Feather, a XIAO ESP32C3, or a Nano ESP32 on the breadboard has Wi-Fi. The design's boards share one room: a router that leads to this computer's
network and the internet, and any access point a board starts. The board's properties hold the design's network name and
password: with a name set, a board that asks for another does not find it, and a wrong password is refused, as on a real
network; without one, any name and password work. Boards that joined the same name reach one another (192.168.50.2, .3,
and so on), broadcasts included; boards under different names do not. A board can join an access point another board
starts, and loses it when that stops. CircuitPython takes the name and password from its code or from a `settings.toml` beside
`code.py`, which is copied to the CIRCUITPY drive; a compiled program needs its .elf file beside it. The Messages show
when each board joins and its address, and where the servers it runs are on this computer.

The Feathers, XIAOs, and Nano ESP32s in a design have Bluetooth LE too, among themselves: a board advertises, scans, connects as a client or a
server, reads, writes, notifies, and pairs with another, with Arduino's BLE library or CircuitPython's `_bleio` (on which
`adafruit_ble` is built). A compiled program needs its .elf file beside it, as for Wi-Fi. Two things a real
board does as well: a program with Arduino-ESP32 3.3.12's library cannot connect to a
CircuitPython board, which asks for longer packets at once, and the library takes that for a failure (a real Feather and an
ESP32-C6 did the same, 12 times of 12; `tools/measurements/ble_hci/measured_early_mtu.txt`); and CircuitPython as a client asks for
up to 300 ms between exchanges, so finding a server's services takes some seconds. While CircuitPython scans or waits on a
connection it keeps its processor busy, and the design runs at a fraction of real time.

Phones nearby reach a board's Bluetooth in one of two ways, chosen under **Bluetooth phones** in the board's properties
before the design runs; the Messages say what phones can find. The choice is not saved.

**This computer's Bluetooth** offers the services of the first board that advertises, one board at a time. An app should look for the board's service, not its name: Windows shows phones the computer's name, and a
Mac sends the board's only if it is short (8 letters beside one 128-bit service). Neither sends the program's own
advertising data, so beacons do not work, and each keeps some services for itself (Windows: Device Information; macOS: that,
Battery, Current Time, and HID), which the Messages name. The computer connects to the board once at the start to learn its
services, so the program sees one short connection; a program that does not advertise again after it is started again.
Pairing is between the phone and the computer, and between the computer and the board without a passkey. On a Mac, macOS asks once
whether uBoardSim may use Bluetooth. This was tried on a Mac with a real Feather in a phone's place, with Arduino and
CircuitPython, and on a Windows 11 PC with a phone and a CircuitPython program: finding the service, reading, notifications,
writing, leaving, and advertising again. Some computers' Bluetooth cannot offer services at all, which the
Messages say; `tools/windows_bluetooth_check` is a small program that finds out. The browser version has no Bluetooth.

**Radio board** (Bluetooth radio board): an ESP32-S3 or ESP32-C3 board on USB, such as another Feather, is the radio of the
first board in the design whose program has Bluetooth. Phones see just what the program sends: its name, whole, its advertising
data, its services, and its pairing, under the radio board's address. Load the sketch in `tools/bluetooth_radio` on the board
once with the Arduino IDE (esp32 platform, **USB CDC On Boot** enabled), and choose its port. The radio keeps real time, so a
design that runs slower than real time answers late; the other boards in the design do not hear the one with the radio. A real
Feather and a real XIAO ESP32C3 were the radio and an ESP32-C6 the phone when this was tried, with an Arduino sketch.

The properties also list the boards' TCP ports to offer on this computer (80 unless changed): a server on one
is at localhost under the same port, or one from 8000 more when that is taken (http://localhost:8080). Checking "Let
other devices connect" offers them to this computer's network too, so an app on a phone reaches the board; the
Messages give the address, which is this computer's, not the board's 192.168.50.2. Anyone on that network can then
connect, so the box starts unchecked in every session and is not saved with the design, and the computer's firewall may
ask first. The network has to let its devices reach one another. The Feather window has the same choice beside its
Ports. UDP ports are not offered, and the browser version offers none.

**Microcontroller chips.** The ATmega328P (under Microcontrollers in the parts list) is the Uno's chip on its own,
in the 28-pin DIP, for a circuit built around it: it sits across the breadboard's center gap, and its pins have the
datasheet's names (PD0 to PD7, PB0 to PB5, PC0 to PC5, RESET, VCC, AVCC, AREF, the two GND pins, XTAL1, and XTAL2).
It runs from the supply wired to VCC (1.8 to 5.5 V, with GND at 0 V), not from a board; without it, the chip does
nothing and the Messages say so. Its properties are its low, high, and extended fuse bytes and the frequency of its
crystal or external clock. The low fuse chooses the clock (CKSEL3:0, SUT1:0, CKDIV8): a crystal or ceramic resonator
on XTAL1 and XTAL2 or a low-frequency crystal (at the frequency given), an external clock on XTAL1, or the internal
8 MHz or 128 kHz oscillator, divided by 8 with CKDIV8 programmed (CLKPR starts at 0011), with the start-up times
the datasheet gives for each (19 CK plus 0, 4.1, or 65 ms after a reset; 6 CK to 16K CK after power-down). A design
without fuse settings keeps its Clock setting's meaning: 16 MHz is a crystal (low fuse 0xFF, as Arduino's boot loader
sets), 8 MHz the internal oscillator (0xE2), and 1 MHz the same with CKDIV8 (0x62, as the chip comes from the
factory). The crystal itself is not simulated, only its frequency. With the internal oscillator, XTAL1 and XTAL2 are
PB6 and PB7 (D20 and D21, as MiniCore numbers them), and with an external clock XTAL2 is PB7; otherwise they are the
oscillator's, and read 0. RESET has the chip's internal pull-up; held low, it holds the chip in reset, and the
program starts 65 ms after it is released (with the default fuses). With RSTDISBL programmed (high fuse bit 7), pin 1
is PC6, a port pin, and external reset does not work; otherwise PINC6 reads 0, and DDC6 and
PORTC6 store what is written without effect on the pin, as an ATmega328P measured. WDTON programmed
(high fuse bit 4) keeps the watchdog on. A reserved CKSEL or SUT setting holds the chip in reset, since what the chip
does is undefined. With CKOUT programmed, PB0 is CLKO, which outputs the system clock (after CLKPR) from reset on:
its edges, two in every CPU cycle, are finer than the simulator's step of one CPU cycle, so the net carries the
square wave's average (half the supply, which a digital input reads as neither level) and a logic analyzer on it
draws the edges from the clock's frequency. CLKO runs in idle and ADC noise reduction and stops in the other
sleep modes, as an ATmega328P on its internal oscillator measured (`tools/measurements/v3_clko`). Each chip
and board gets its own program: select it, then Program > Load (Run asks for any without one). A design can hold
several microcontrollers, boards and chips. The one furthest behind in the design's time always runs next, for the
cycles of its own clock, until it passes the next one (by at most one instruction), a part's timer, or a capacitor
step; a pin's change reaches the others through the circuit at once, so each sees another's change within one of its
own instructions. An ESP32 board, which runs its chip in rounds of up to 64 instructions, takes each change at the
time it happened, for the peripherals that time or count edges. So one can be another's I2C slave:
its TWI answers, through the wires and the pull-up resistors on SDA (PC4) and SCL (PC5), the master's address and
bytes, and holds SCL low while its program handles each one. The Serial Monitor, the screen, and the toolbar's Reset
belong to the first board (or the first chip, with no board).

The ATmega168PA, ATmega88PA, and ATmega48PA (also under Microcontrollers) are the ATmega328P with less memory: 16, 8,
and 4 KB of flash, 1 KB, 1 KB, and 512 bytes of SRAM, and 512, 512, and 256 bytes of EEPROM, with the same pins, pin
names, clocks, and peripherals. Their differences from the ATmega328P are simulated: BODLEVEL is in the high fuse and
BOOTSZ and BOOTRST in the extended fuse; the boot loader section is 128 to 1024 words (none on the ATmega48PA, so no
IVSEL); the ATmega88PA's and ATmega48PA's interrupt vectors are one word each; and the pages are 64 words on the
ATmega168PA and 32 on the ATmega88PA. The ATmega48PA has no boot loader section: with SELFPRGEN (extended fuse bit 0)
programmed, SPM runs from anywhere in the flash and halts the CPU for each page erase or write, and BLBSET only reads the fuses and lock bits with LPM. The original ATmega48 (without the PA suffix) is offered too: it is the ATmega48PA with
the signature 0x1E 0x92 0x05 and without BODS and BODSE, so the brown-out detector stays on in sleep.

The ATtiny85, ATtiny45, and ATtiny25 (also under Microcontrollers) are the 8-pin DIP chips that differ only in their
memory sizes (8, 4, and 2 KB of flash; 512, 256, and 128 bytes of SRAM and of EEPROM). Pin 1 is RESET, pin 4 GND,
pin 8 VCC, and pins 2, 3, 5, 6, and 7 are PB3, PB4, PB0, PB1, and PB2. A program's pins 0 to 4 are PB0 to PB4, as the
Arduino cores for these chips number them; the analog inputs A1 to A3 are ADC1 (PB2), ADC2 (PB4), and ADC3 (PB3), and
A0 is ADC0 on RESET. With the RSTDISBL fuse unprogrammed (the default), PB5 is RESET: DDB5, PORTB5, and PINB5 read 0,
but the ADC reads the voltage on RESET. With RSTDISBL programmed (high fuse bit 7), PB5 is a port pin, the program's
pin 5, and RESET no longer resets the chip. The fuse properties (low, high, and extended) and the crystal or external clock's frequency set the clock.
The low fuse chooses the clock (CKSEL3:0, SUT1:0, CKDIV8): the internal 8 MHz oscillator (0xE2, the default; 0x62, the
1 MHz a new chip runs at, with CKDIV8 programmed), the 16 MHz PLL clock (0xF1), the 128 kHz oscillator, a crystal or a
low-frequency crystal on XTAL1 (PB3) and XTAL2 (PB4), an external clock on CLKI (PB3), or the ATtiny15 compatibility
mode (a 1.6 MHz system clock with the prescaler disabled, and Timer/Counter1's PLL always on at 25.6 MHz). SUT1:0 set
the reset time-out (14 CK and 0, 4, or 64 ms) and the wake-up from power-down. With the PLL as system clock, PLLE reads
1 and LSM cannot be set. CKOUT outputs the clock on PB4, except during reset and with a crystal, which uses PB4. A
design without fuse settings takes the low fuse from its clock: 8 MHz, 1 MHz, 16 MHz (the PLL), or a crystal at any
other frequency. Simulated: port B with INT0 (PB2) and the pin change interrupt, Timer/Counter0 (PWM on PB0 and
PB1), Timer/Counter1 (the prescaler of 1 to 16384, CTC with OCR1C, PWM on OC1A (PB1) and OC1B (PB4) with their
complements on PB0 and PB3, the buffered compare registers, and the 64 MHz PLL clock with PCKE), the ADC (the 1.1 V and
2.56 V references, the differential inputs with gains of 1 and 20, unipolar or bipolar, and the temperature sensor),
the analog comparator, the EEPROM, the watchdog, the sleep modes, PRR, CLKPR, and the USI (DI/SDA on PB0, DO on PB1,
USCK/SCL on PB2; see below). Timer/Counter1's dead time generator (DTPS1, DT1A, DT1B) delays the rising edges of its PWM outputs, and its
synchronization delays at CK are as an ATtiny85 measured: a TCNT1 write reaches the counter four cycles later (two
with the PLL clock, unmeasured), a start counts first five cycles after the TCCR1 write, and OCF1A and OCF1B are set
at the timer clock after the match. Self-programming: with SELFPRGEN (extended fuse bit 0) programmed, SPM runs from
anywhere in the flash on 32-word pages (16 on the ATtiny25), a page erase or write halts the CPU for 4.5 ms (the
datasheet's maximum), CTPB
erases the page buffer, and RFLB and RSIG read the fuses, lock bits, and signature row with LPM (byte 3 of the row is
the second calibration byte); as measured on the ATtiny85, SPM with RFLB writes the lock bits from R0 while the CPU
runs on, and LPM then reads LB2 as programmed with LB1; there is no SPM ready interrupt. DWDR (I/O 0x22) reads 0xFF and ignores writes, as measured on the ATtiny85.

The ATtiny84, ATtiny44, and ATtiny24 (also under Microcontrollers; the A versions have the same registers) are the
14-pin DIP chips with 8, 4, and 2 KB of flash and 512, 256, and 128 bytes of SRAM and of EEPROM. Pin 1 is VCC, pin 14
GND, and pin 4 RESET (PB3); pins 2, 3, and 5 are PB0, PB1, and PB2, and pins 13 down to 6 are PA0 to PA7. A program's
pins follow the clockwise pin mapping of ATTinyCore, its default: 0 to 7 are PA0 to PA7, and 8, 9, and 10 are PB2,
PB1, and PB0; A0 to A7 are ADC0 to ADC7 (PA0 to PA7). With RSTDISBL programmed (high fuse bit 7), PB3 is a port pin,
the program's pin 11, and RESET no longer resets the chip; unprogrammed, DDB3, PORTB3, and PINB3 read 0. The fuse
properties and the crystal or external clock's
frequency set the clock, as on the ATtiny85: the internal 8 MHz oscillator (0xE2, the default; 0x62 with CKDIV8),
the 128 kHz oscillator, a crystal or a low-frequency crystal on XTAL1 (PB0) and XTAL2 (PB1), or an external clock on
CLKI (PB0), with the start-up times SUT1:0 select. CKOUT outputs the clock on PB2, except during reset. A design
without fuse settings takes the low fuse from its clock: 8 MHz, 1 MHz, or a crystal at any other frequency. Simulated: ports A and B
with INT0 (PB2) and both pin change interrupts, Timer/Counter0 (PWM on PB2 and PA7), Timer/Counter1 (16-bit, the
ATmega328P's modes, PWM on PA6 and PA5, input capture from PA7 or the analog comparator), the ADC (the 1.1 V
reference, the 0 V and 1.1 V inputs, the temperature sensor, and the differential pairs with gains of 1 and 20,
reversed with MUX5, unipolar or bipolar; ADLAR is in ADCSRB), the analog comparator (AIN0 on PA1, AIN1 on PA2), the
EEPROM, the watchdog, the sleep modes (standby included), PRR, CLKPR, and the USI (DI/SDA on PA6, DO on PA5, USCK/SCL
on PA4). Self-programming works as on the ATtiny85, with 32-word pages (16 on the ATtiny24); byte 3 of the signature
row is reserved and reads 0xFF. DWDR (I/O 0x27) reads 0xFF and ignores writes, as measured on an ATtiny84A.

The ATtiny4313 and ATtiny2313A (also under Microcontrollers) are the 20-pin DIP chips with 4 and 2 KB of flash and 256
and 128 bytes of SRAM and of EEPROM. Pin 1 is RESET (PA2), pin 10 GND, and pin 20 VCC. A program's pins 0 to 16 follow
the DIP's pins 2 to 19, skipping GND: PD0 (RXD), PD1 (TXD), PA1, PA0, PD2 to PD6, and PB0 to PB7. With RSTDISBL
programmed (high fuse bit 0), PA2 is a port pin, the program's pin 17, and RESET no longer resets the chip;
unprogrammed, DDA2, PORTA2, and PINA2 read 0. The fuse properties and the crystal or external clock's frequency set the clock, as on the ATtiny85: the internal
oscillator at 8 MHz (0xE4, the default; 0x64 with CKDIV8) or 4 MHz (0xE2), the 128 kHz oscillator, a crystal on XTAL1
(PA0) and XTAL2 (PA1), or an external clock on CLKI (PA0), with the start-up times SUT1:0 select. CKOUT outputs the
clock on PD2, except during reset. A design without fuse settings takes the low fuse from its clock: 8, 4, or 1 MHz,
or a crystal at any other frequency. Simulated: ports A, B, and D with INT0 (PD2), INT1 (PD3), and the three pin change
interrupts, Timer/Counter0 (PWM on PB2 and PD5) and the 16-bit Timer/Counter1 (PWM on PB3 and PB4, input capture from
PD6 or the analog comparator), which share TIMSK and TIFR, the USART on PD0 and PD1, the analog comparator (AIN0 on
PB0, AIN1 on PB1), the EEPROM, the watchdog, the sleep modes (SM1 and SM0 are MCUCR bits 6 and 4), PRR, and CLKPR.
The USI has DI/SDA on PB5, DO on PB6, and USCK/SCL on PB7, and USIBR at I/O address 0x00. BODCR's BPDS and BPDSE
turn the brown-out detector off for a sleep, by the same timed sequence as the ATmega328P's BODS. There is no ADC.
DWDR, which the datasheet gives no address, is I/O 0x27 as on the ATtiny84: it reads 0xFF and ignores writes, as
measured on an ATtiny2313A.
Self-programming works as on the ATtiny85, with 16-word pages (32 on the ATtiny4313); byte 3 of the signature row is
the 4 MHz oscillator's calibration byte. As an ATtiny2313A measured (`tools/measurements/t2313_audit`): SPM with RFLB
writes the lock bits as on the ATtiny85; a page erase or write takes 4.271 ms; an EEPROM erase or write alone takes
1.772 ms and both 3.406 ms; OSCCAL follows that chip's measured curves for the 8 MHz and 4 MHz oscillators (its
calibration bytes, 0x61 and 0x64, are the simulated chip's), with bit 7 reading 0, and a reset loads the 8 MHz byte
whichever oscillator the fuses select; and on the ATtiny2313A, data addresses 0xE0 to 0xFF repeat SRAM from 0x60, and
0x100 and up repeat the first 256 bytes.

The USI of all three families (datasheet section "USI – Universal Serial Interface") shifts USIDR by a USICLK strobe,
a Timer/Counter0 compare match A, or either edge of USCK, and counts in its 4-bit counter the strobes, the compare
matches, both USCK edges, or the USITC strobes, as USICS1:0 and USICLK select; an overflow sets USIOIF and copies USIDR
to USIBR. DO takes USIDR bit 7 through the output latch, which with an external clock opens on the edge that does not
shift, in the same cycle, as an ATtiny85 measured in three-wire mode (a cycle after SCL in two-wire mode). In three-wire mode DO overrides PORTx; in two-wire mode SDA and SCL are open drain with
their pull-ups off, the start detector sets USISIF and holds SCL low from its next falling edge until USISIF is
cleared, mode 11 also holds SCL low after an overflow until USIOIF is cleared, a stop sets USIPF, and USIDC reads 1
while USIDR bit 7 differs from SDA. The start detector needs no clock, so a start wakes the chip from any sleep mode;
PRUSI stops the rest.

**Parts catalog.** The parts list groups the parts (boards, microcontrollers, breadboards, basic parts, diodes,
transistors, power, displays and input, sensors, LEDs and sound, relays, logic, linear ICs, 74LS TTL, 74HC CMOS,
CD4000 CMOS) and has a search box. The logic chips are those of the lab's 74LS and CD4000 drawers that have no analog
timing, and the shift registers of Wokwi's parts list, with each pin named as in its datasheet (~ marks an
active-low pin, as ~1CLR):

- 74LS: 00, 02, 04, 05 (open collector), 08, 10, 11, 14, 20, 30, 32, 47 (open collector), 73, 74, 75, 85, 86, 90, 112,
  125, 138, 139, 151, 157, 173, 174, 175, 240, 244, 245, 257, 273.
- CD4000: 4001, 4011, 4013, 4015, 4016, 4017, 4020, 4023, 4027, 4029, 4040, 4046, 4049, 4051, 4053, 4066, 4069, 4070, 4071, 4081,
  4093, 4511, 4543, 40106.
- 74HC: 595 (shift register with output latches), 165 (parallel-load shift register), and the NLSF595 (a 595 with
  open-drain outputs, pins named as in onsemi's datasheet).

The monostables (74LS122, 74LS123, 74LS221, CD4538B) are listed with them but are timed by their external resistor
and capacitor; they are described with the analog parts below.

A chip works only with its supply pin (VCC or VDD) on a supply and its ground pin (GND or VSS) on GND; a 74LS chip
also needs 4.75 to 5.25 V, and a 74HC chip 2 to 6 V. Each output follows its inputs after the chip's typical propagation delay (a CMOS chip's grows as its supply falls; the CD4029B's is its data sheet's at 5, 10, and 15 V), which decides races as on the breadboard (a pulse shorter than the delay does not pass); all the changes that follow from one happen at one moment of the simulated time. The pins'
electrical models:

| Family | Inputs | Outputs |
|:--|:--|:--|
| 74LS | Each input sources current, as 1.5 V behind 6 kΩ (about 0.25 mA into a grounded input; an open input sits near 1.5 V and reads high). Low at 0.8 V or less, high at 1.4 V or more (the typical switching point; the datasheet guarantees high only from 2.0 V); between, the input keeps its level. | High: 3.4 V behind 120 Ω. Low: 0 V behind 30 Ω. An open-collector output that is off is released. |
| 74HC | Low at 45 % of VCC or less, high at 55 % or more (a typical chip switches near half; the data sheets guarantee 30 % and 70 %); between, the input keeps its level. An open input keeps its last level. | VCC or 0 V behind 50 Ω. An open-drain output that is off is released. |
| CD4000 | Low at 45 % of VDD or less, high at 55 % or more (as for the 74HC); between, the input keeps its level. An open input keeps its last level. | VDD or 0 V behind 800 Ω. The CD4511B's high outputs are 0.58 V below VDD behind 34 Ω at 5 V and 25 Ω from 10 V. The CD4066B, CD4051B, and CD4053B switches are 470, 180, and 125 Ω when closed at 5, 10, and 15 V, and the CD4016B's 580, 250, and 200 Ω (TI's typical values). |

Schmitt-trigger inputs switch at their data sheets' typical thresholds: 1.6 V rising and 0.8 V falling for the 74LS14;
2.9 V and 1.9 V at 5 V for the CD40106B and CD4093B, or 3.3 V and 2.3 V with both of a CD4093B gate's inputs joined. The
CD4051B's and CD4053B's switches have the resistance for the voltage from VEE to VDD; VEE goes to VSS or a negative
supply, and a warning says when it is open. The CD4029B counts in decades from a preset of 10 to 15 as it would in binary
until it reaches 0 or 9; the datasheet's sequence for those states is not modeled. The CD4543B shows 6 with segment a
and 9 with segment d, as its datasheet does (the CD4511B shows them without); PH high complements its outputs. The
CD4046B phase-locked loop is described with the analog parts below.

**Potentiometers and pushbuttons.** A potentiometer (a trimmer with three legs in a row: the ends 1 and 3 and the
wiper W) splits its resistance at the wiper's position, set in its settings; while the design runs, the settings'
slider or the mouse wheel over the part turns it, and the project keeps the position. A pushbutton (a 6 mm tactile
switch that straddles the breadboard's center gap) has legs 1 and 2 joined inside, as are 3 and 4; while the design
runs, clicking it presses it until the mouse button is released, joining the pairs.

**Contact bounce.** Pushbuttons, keypads, slide and DIP switches, the joystick's press, and the rotary encoder have a checkbox in their settings, "Contacts bounce", which is off for a new part. With it on, a contact opens and closes a few times over 0.5 to 6 ms, most often less than 2 ms, before it stays, so a program must debounce it as on a real board. With it off, a contact changes once.

**Modules.** The switches, sensors, LEDs, relays, and logic parts of Wokwi's parts list sit on a row of header pins
(the DIP switch and the bar graph straddle the gap). Their settings show their pins' use; their controls (switches,
sliders, and buttons) change them while the design runs, and the project keeps a switch's or a slider's value. A click on a
part selects it while the design runs too, which shows its controls. While running, clicking a slide switch moves its lever, clicking one of the DIP switches flips it, clicking a PIR sensor or a
joystick holds motion or the stick's press until the mouse button is released, and clicking the left or right half of
a rotary encoder turns it one detent (its center presses it); the mouse wheel moves a sensor's or a slide
potentiometer's first slider.

| Part | Model |
|:--|:--|
| Slide switch, DIP switch | Contacts of 0.05 Ω closed and open otherwise. |
| Slide potentiometer, analog joystick | 10 kΩ tracks from VCC to GND, the slider or the axis at its position (the joystick's axes rest at 0.5). Pressing the stick joins SEL to GND, which needs a pull-up. |
| Photoresistor module | A 10 kΩ resistor from VCC to AO and the LDR from AO to GND, 50 kΩ at 10 lux with gamma 0.7. DO, pulled up through 10 kΩ, is low while AO is below the threshold. |
| NTC temperature module | A 10 kΩ resistor from VCC to OUT and a 10 kΩ thermistor (beta 3950) from OUT to GND. |
| Gas sensor (MQ-2) | The sensor from VCC to AOUT and a 10 kΩ load to GND, with Rs = 10 kΩ × 17.8 × ppm^−0.455 (a fit to the datasheet's LPG curve). DOUT is low while AOUT is above the threshold. The heater is not modeled. |
| PIR sensor (HC-SR501) | With 4.5 V or more on VCC, OUT is 3.3 V from motion until the delay after the last motion. |
| Rotary encoder (KY-040) | CLK and DT pulled up through 10 kΩ; a detent pulls them low and releases them in turn, 2 ms apart, CLK first clockwise. SW joins GND while pressed. |
| RGB LED, LED bar graph | LEDs of 2.0 V (red) and 3.2 V (green and blue), common cathode or anode; the bar graph's segments are the LED part's colors and voltages. |
| Buzzer | 10 kΩ across its pins; the canvas shows the frequency of the voltage across it while it sounds. |
| Relay module | With 4 V or more on VCC, IN above 2.5 V (or below it, active low) joins COM to NO; otherwise COM joins NC. |
| DPDT relay | A 178 Ω coil that pulls in at 3.75 V across it and drops out below 0.5 V. |
| Clock generator | 0 V and 5 V behind 10 Ω, starting high, at the frequency set. |
| Logic gates, multiplexer, D flip-flops | Ideal parts with no supply pins: an input reads low at 1.5 V or less and high at 3.5 V or more (an open input reads low), and an output is 0 V or 5 V behind 10 Ω. |
| Text label | Text on the breadboard that connects to nothing. |

**I2C modules.** Character LCDs (16x2 and 20x4, on their parallel pins or behind a PCF8574 I2C backpack), OLEDs
(SSD1306 128x64 and SH1107 128x128), sensors (MPU-6050, BMP180, BME280, LSM6DSOX, VL53L1X, PMSA003I, LTR-390UV),
a DS1307 real-time clock, and a DRV2605L haptic motor driver work on a circuit's SDA and SCL wires: a microcontroller's I2C controller (an Uno's or a bare ATmega328P's TWI)
talks to them bit by bit. Each module watches its two lines: a START or STOP is SDA changing while SCL is high, it
reads each bit as SCL rises, and it drives SDA (open drain) only while SCL is low, for its acknowledges and the bits
of a byte read from it. A line reads low at 1.0 V or less and high at 2.3 V or more, so 3.3 V and 5 V buses both work.
Like most such modules, each has 10 kΩ pull-ups from SDA and SCL to its supply pin, draws 5 mA from its supply (a
1 kΩ load), and answers only with 1.8 V or more on its supply. A sensor's readings are controls in its properties,
and the I2C address of the LCD backpack and the OLEDs is a setting.

| Part | Model |
|:--|:--|
| HD44780 LCD (16x2, 20x4) | 8-bit and 4-bit buses, initialization by instruction, clear, home, entry mode, display, cursor and blink, cursor and display shift, function set, eight user characters, and the A00 character set. The busy flag, address counter, and data can be read back, in parallel and through the I2C backpack. Instructions take the data sheet's times (37 µs; clear and home 1.52 ms; the reset at power-on 10 ms), and what is sent meanwhile is lost. The parallel LCD takes RS, RW, and D0 to D7 on E's falling edge, with 2.7 V or more on VDD, and its weak pull-ups make an open RW high; a warning says when the contrast pin (V0) is not connected, but its voltage does not change the picture. |
| LCD I2C backpack (PCF8574, 0x27) | P0 RS, P1 RW, P2 E, P3 backlight, P4 to P7 D4 to D7, as LiquidCrystal_I2C expects. |
| SSD1306 OLED (0x3C) | Commands and display data, page, horizontal, and vertical addressing, start line, segment remap, COM scan direction, contrast, inverse, display on and off; upright with segment remap and reversed COM scan, as Adafruit_SSD1306 and U8g2 set them. Display offset, the multiplex ratio, and continuous scrolling (sideways, and sideways with up) work too, a scroll step every 2 to 256 frames. |
| SH1107 OLED (0x3C) | 16 pages of 128 columns in page or vertical addressing; upright without segment remap or COM reversal; display offset and multiplex ratio. |
| MPU-6050 (0x68, 0x69 with AD0 high) | WHO_AM_I, sleep after power-up, device reset, the ranges, the sample rate, the measurement registers, cycle mode, axes in standby, the low-pass and high-pass filters, the self-tests with their factory trim, the 1024-byte FIFO, and INT (pulsed or latched, active high or low, push-pull or open drain) for data ready, FIFO overflow, free fall, motion, and zero motion. |
| BMP180 (0x77) | The datasheet's example calibration; temperature and pressure measurements whose raw values the datasheet's calculation turns into the readings set. |
| BME280 (0x77), VL53L1X (0x29) | The Feather sensors' models. The BME280 takes its typical time for each measurement, has 16 to 20 bits by its oversampling, and follows a change through its IIR filter when a program turns it on, and the VL53L1X its timing budget and then its period between measurements, as measured on real ones (tools/measurements/feather_i2c_boards). |
| LSM6DSOX (0x6A, 0x6B with DO high) | Samples at the output data rates after each sensor's turn-on time, the full scales, filters, user offsets, self-tests, and timestamp; the FIFO with its six modes, tags, and compression; and free fall, wake-up, inactivity, 6D, tap and double tap, the step counter, significant motion, and tilt, in their registers and on INT1 and INT2. While the design runs, a button taps the board and a slider sets the steps a minute. |
| PMSA003I air quality sensor (0x12) | Adafruit's breakout (STEMMA QT): each read returns the sensor's 32-byte frame from its start ("BM", length 28, the PM1.0, PM2.5, and PM10 concentrations as standard particles and in the environment, both the values set, the six particle counts per 0.1 L, and the checksum), as Adafruit's PM25 libraries read it. It first answers 0.95 s after power-up. With "Simulate failed messages" checked (it is not at first), about 1 read in 28 fails as a real sensor's does: cut short, so its checksum is wrong, or not answered. Its values change every 1.02 s, as a real one's. The sensor's own correction between standard and environment values and its fan are not modeled. |
| LTR-390UV light and UV sensor (0x53) | Adafruit's breakout (STEMMA QT): PART_ID 0xB2, enable, light or UV mode, gain (1x to 18x), resolution (13 to 20 bits) with its conversion time and the measurement rate, data ready and power-on status cleared by reading MAIN_STATUS, and the 20-bit results, whose counts Adafruit's drivers convert back to the lux and UV index set. As measured, any write to MAIN_CTRL starts the conversion over, and a result not yet read stays ready through a change of mode, so a driver's first light reading after power-up can be 0. A result outside the thresholds sets the status's interrupt bit until the status is read, and pulls INT low if the program enabled it (INT_CFG's source, INT_PST's persistence; 10 kΩ holds INT at 3.3 V). |
| DS1307 (0x68) | The time registers in 24-hour or 12-hour mode, the clock-halt bit, 56 bytes of RAM, and the open-drain SQW/OUT pin (1 Hz, 4.096, 8.192, or 32.768 kHz, or a level), which needs a pull-up. The clock starts at the computer's time and runs with the simulation. |
| DRV2605L haptic motor driver (0x5A) | Adafruit's breakout (product 2305, STEMMA QT) with an ERM coin vibration motor on OUT+ and OUT-, from TI's datasheet (SLOS854): the register map and reset values (STATUS 0xE0, DEVICE_ID 7; MODE 0x40, standby), DEV_RESET, STANDBY, the internal trigger (GO), the external edge and level triggers on IN (IN/TRIG), the analog or PWM input followed from IN's voltage, real-time playback from RTP_INPUT (signed or unsigned), and diagnostics and auto-calibration that pass after the times measured with an ERM. GO plays the waveform sequencer (registers 0x04 to 0x0B: effects from the selected ROM library and waits of 10 ms steps) and clears itself at the end. Each ROM effect is its strength from the datasheet's effects list for the time that a real breakout takes in that library (`tools/measurements/feather_i2c_boards`): a strong click 68 ms in library 1, and the 1000 ms alert 979 ms. N_ERM_LRA selects ERM or LRA. OUT+ is driven at the drive level times VIN, so a meter across the motor or the logic analyzer shows the drive; the drawing shakes the motor and rings it while driven. In standby the outputs are pulled to GND through 15 kΩ. |

**SPI modules.** LED matrices with MAX7219 drivers, a Nokia 5110 LCD (PCD8544), 2.8 in ILI9341 TFTs (one with an FT6206
capacitive touch controller on I2C), a 2.9 in e-paper module, a microSD card module, and an MFRC522 RFID reader. They
are on their wires, on any pins of any microcontroller, whether its SPI peripheral or a program that clocks the bits out
itself (shiftOut, software SPI) drives them. They take a bit from MOSI at each rising edge of the clock while chip
select is low, most significant bit first, and change MISO, at 3.3 V, at each falling edge: SPI modes 0 and 3. In mode 1
every bit arrives one late, so a sketch with that mistake fails. The e-paper module has no MISO: its answers come on
DIN. Inputs read low at 1.0 V or less and high at 2.3 V or more. While running, holding the mouse button on the touch
TFT's screen touches it, and clicking the RFID reader holds its card at it or takes it away.

| Part | Model |
|:--|:--|
| MAX7219 LED matrix (chain of 1 to 8) | 16-bit words shift through the chain on CLK's rising edge and latch on CS (LOAD) rising; matrix 0 is at DIN. The digit, shutdown, scan limit, intensity, and display test registers; digit n lights row n - 1, bit 7 at the left. |
| Nokia 5110 (PCD8544) | Commands and display data by DC with CE low; function set, display control, X and Y addresses, horizontal and vertical addressing; RST resets it. The backlight lights with BL at 2 V or more. |
| ILI9341 TFT | The ST7789 model's commands and frame memory, as a 240x320 panel in BGR order, upright at Adafruit_ILI9341's rotation 0. It answers reads of its identification and status (one bit late, after the data sheet's dummy clock), power mode, MADCTL, pixel format, image format, signal mode, self-diagnosis, brightness settings, ID1 to ID3, ID4 (0x9341), and pixels. It scrolls vertically between fixed areas (0x33 and 0x37), as the ST7789 modules do, and has partial mode (0x12 and 0x30, white outside the area) and idle mode (0x39, 8 colors). |
| E-paper 2.9 in (Waveshare V2, SSD1680) | A 296x128 black and white panel. The controller has both RAMs, windows and address counters in every entry mode, pattern fills, border, gate settings, temperature register, deep sleep, and the update sequence of 0x22 and 0x20, with BUSY high until it is done. Updates play the waveform that the program loads, or the one in the chip, frame by frame on the glass, so a full update (about 2 s) flashes, a fast one takes 1 s, a partial one 0.64 s, and four grays 2.3 s, plus about 0.1 s to power the panel up. A partial update over the wrong old picture leaves remains, as on a real panel. The picture stays with the power off, and into the next run. RST also switches the panel's supply, as on the module, so a long reset takes its power. Commands sent while BUSY is high are lost. |
| FT6206 touch (0x38) | Vendor and chip IDs, and one touch point, in coordinates that run from the screen's opposite corner (Adafruit's examples map them back). |
| microSD card | A 16 MB card, blank and formatted FAT16 at each run, answering the SD library's commands in SPI mode; CD is joined to GND. |
| MFRC522 RFID | Every command, the FIFO with its water level, the error, status, and interrupt bits, the timer, IRQ (open drain until a program makes it push-pull), CRC_A added and checked by the chip, soft power-down, and the self-test. Frames take their bits' time at 106 kBd. A MIFARE Classic 1K card with a 4 or 7-byte UID answers REQA, WUPA, anticollision, SELECT, and HLTA, and after authentication with key A or B its 64 blocks read, write, increment, decrement, restore, and transfer as each sector's access bits allow. The card starts each run blank, with the keys FF FF FF FF FF FF. |

**Timed-protocol parts.** These parts measure the pulses a program makes, and make theirs, with the design's time;
their own pulses come from timers that stop a running microcontroller when they are due. While a microcontroller runs,
its clock is the design's time, to the cycle, with one microcontroller in the design or several. Inputs read low at 1.0 V or less and high at 2.3 V or more.

| Part | Model |
|:--|:--|
| HC-SR04 ultrasonic sensor | A TRIG pulse of 10 µs or more starts a measurement; about 0.5 ms after it ends, ECHO is high 58.3 µs a centimeter (343 m/s, there and back), or 38 ms past 400 cm. Needs 4.5 V. |
| DHT22 | After the host holds SDA low 0.8 ms or more: 80 µs low, 80 µs high, 40 bits (50 µs low, then 26 µs or 70 µs high) of humidity and temperature in tenths and a checksum. 10 kΩ pull-up on the module. |
| DS18B20 | 1-Wire reset and presence, write and read slots (sampled and held 30 µs into the slot), Read, Match, Skip, and Search ROM, Alarm Search (answered when the last conversion was at or beyond TH or TL), Convert T (750 ms at 12 bits, 93.75 ms at 9; read slots read 0 until it is done, and the temperature reads 85 °C before the first), Write, Read, Copy, and Recall Scratchpad, Read Power Supply, with Dallas CRC-8; its serial number comes from its name. DQ needs a 4.7 kΩ pull-up. With VDD at GND it runs from DQ, which then needs a strong pull-up while it converts or copies; without one the sensor starts again and reads 85 °C. |
| WS2812 LEDs (single, ring, matrix) | 24 bits each (green, red, blue) from DIN at 800 kHz (a high pulse over 0.6 µs is a 1), the rest passed to DOUT; a low of 50 µs shows the colors. Needs 3.5 V. |
| TM1637 4-digit display | START, STOP, bytes least significant bit first with an acknowledge; the data, address, and display control commands; segments A to G in bits 0 to 6, the colon in bit 7 of the second digit; a key scan that finds no key. 10 kΩ pull-ups on the module. |
| HX711 load cell amplifier | DT low when ready; 24 bits on SCK's rising edges, most significant first, and 1 to 3 more pulses for the next gain; 10 readings a second, the first 400 ms after power-up or a change of channel or gain; SCK high for 60 µs powers it down. The reading is 100 counts a gram at gain 128 on channel A; channel B reads 0. |
| Infrared receiver and remote | The remote's 20 buttons send NEC frames (address 0x00) to every receiver: a 9 ms burst, 4.5 ms of space, 32 bits, and a final burst, on DAT (low during a burst). Commands: POWER 162, MENU 226, TEST 34, + 2, BACK 194, PREV 224, PLAY 168, NEXT 144, 0 104, - 152, C 176, 1 48, 2 24, 3 122, 4 16, 5 56, 6 90, 7 66, 8 74, 9 82. No repeat codes. |
| Servo | Each PWM pulse from 400 µs to 2600 µs sets the horn: 544 µs for 0° to 2400 µs for 180°. It turns 60° in 0.1 s. Needs 4 V. |
| A4988 driver and stepper motor | The driver steps on STEP's rising edges by the microstep MS1 to MS3 choose, forward with DIR high, and drives each coil with VMOT times the cosine or sine of the electrical angle; it needs 3 V on VDD and 8 V on VMOT. The motor's shaft follows its two 20 Ω coils' field, 1.8° a full step. |

**Packaged parts.** A design can become a part that others place, study, and build on: an I2C board of your own, say,
with its microcontroller's firmware. File > Make this design a part gives the open design a title, an author, a
version, and a description, and a list of pins, in order along the part's header, each standing for a pin of the
design written as part.pin (u1.PC4, bb.j17). Files can come with the part (its source, a sketch, notes) for others to
learn from; each can be saved as a copy wherever the part is. Parts of the design checked for the front panel (a
keypad, a screen, buttons, switches, LEDs, digits) show on the placed part as they are arranged in the design, and
work while the design runs: keys, buttons, and switches take clicks, the wheel turns knobs, and screens and LEDs show;
the rest stay inside. File > Add this part to My parts puts it in the parts
list's My parts group, with the programs loaded for its microcontrollers; Save As keeps it as a .ubpart file to share,
and File > Import a part file adds one to My parts. A placed part is a purple board with its title above its header
pins. A design that places one keeps a copy of the part's design, so it opens on another computer; the placed part's
properties open that design in a window of its own, and offer the version in My parts when it differs. When the
design runs, each placed part is replaced by the parts inside it, under ids that start with the part's id and a slash
(part1/u1), each of its pins wired to the pin it stands for; a part may place other parts. My parts is kept in the
user's application data folder (uBoardSim/parts), or the folder the UBOARDSIM_PARTS environment variable names.

**Analog parts.** Capacitors (ceramic and electrolytic, with their capacitance set in the part's settings) charge
and discharge: while any capacitor can, the design runs in time steps of 10 µs, and each capacitor is stepped by the
backward Euler method. A capacitor between two supply nets (a decoupling capacitor) costs nothing. A part of the
circuit that has stopped changing is not stepped until something on it changes; its capacitors then start from the
voltage they held. Op-amps, transistors, and diodes are piecewise models: the solver moves each to the region its
voltages call for and solves again, up to 30 times; when they still disagree (parts that switch each other back and
forth instantly, with no resistor or capacitor to slow them), it keeps its last try and Messages names the nets
whose voltages may be wrong. A design can run
without a board, powered by bench supplies (DC power supply, 0 to 30 V): a supply holds its + terminal its voltage above
its − terminal once either is on a supply or GND, and in a design with no other ground the first supply's − terminal
is ground. The linear ICs:

| Parts | Model |
|:--|:--|
| NE555, LMC555, NE556 | Three 5 kΩ resistors from VCC through CV set the comparators' references (2/3 and 1/3 of VCC). TRIG below the lower reference sets the flip-flop; THR above CV resets it unless TRIG is still low; RESET below 0.7 V resets it first, and RESET left open reads high. Set: the output is VCC less 1.37 V behind 2.5 Ω (NE555, NE556) or VCC behind 150 Ω at 5 V (LMC555), and DIS is open. Reset: the output is low (behind 5 Ω, or 37.5 Ω for the LMC555 at 5 V), and DIS is shorted to GND through 10 Ω. A comparator changes at the end of the time step in which its input crosses, so each edge can be up to 10 µs late. |
| LM311, LM393, LM339 | Open-collector outputs that sink to ground through 20 Ω while + is below −. No hysteresis, strobe, or offset. |
| UA741, TL081, MC1458, LM358, LF353, TL072, TL082, NE5532, LM324, TL074, TL084 | A gain of 100,000 on the difference of the inputs, behind 50 Ω, the output limited to the datasheet's typical swing (1.5 V from each rail; the LM358 and LM324 down to 20 mV above V−, and the NE5532 2 V from each rail). The inputs draw no current; offset, bandwidth, and slew rate are not modeled. |
| ULN2003A, ULN2803A | An input at least 2 V above E turns its output on: 0.9 V above E behind 20 Ω. Each output has its clamp diode to COM. |
| 7805, 7806, 7808, 7812, 7815, 7824, 78L05, 78L12, 7905, 7912, 7915 | With IN and GND on supply nets, OUT is held at the regulator's voltage, or 2 V short of the input when the input is too low (reported). The output supplies any current. |
| LM317T, LM317LZ, LM337T | With IN on a supply net, OUT holds the typical reference voltage from ADJ (1.25 V above it; 1.25 V below it for the LM337T), but no closer than 2 V to IN. The typical ADJ pin current (50 µA out of ADJ; 65 µA into ADJ for the LM337T) flows through the resistor from ADJ. Leads ADJ, OUT, IN (LM337T: ADJ, IN, OUT) left to right with the marking toward you, as TI and onsemi number them; ST's LM317LZ differs. The current limit is the typical 2.2 A up to 15 V from IN to OUT, falling to 0.4 A at 40 V (0.2 A for the LM317LZ). OUT always passes the typical minimum load current (3.5 mA; 1.5 mA for the LM317LZ and LM337T), so with a lighter load it drifts toward IN. Thermal shutdown is not modeled. |
| LM386 | From the datasheet's schematic: 50 kΩ from each input to GND, VOUT at half the supply with no input, and a gain of 2 × 15 kΩ over the resistance between the input stage's emitters, 150 Ω plus the 1.35 kΩ from GAIN1 to GAIN8 with whatever is connected across it: 20 with nothing there, 200 with the pins joined, and with a capacitor there 200 at frequencies where the capacitor's impedance is small. VOUT is limited to the rails; the datasheet gives the swing only as a graph. BYPASS and the bandwidth are not modeled. |
| MC1488 | Each unit inverts (units 2 to 4 are NANDs); its inputs switch at TTL levels (0.8 V and 1.9 V above GND). The output is 2 V inside each supply, the datasheet's typical level into 3 kΩ at ±9 V (±7 V), behind 20 Ω. The short-circuit current limit is not modeled, and an input left open reads low. |
| MC1489 | Each input has 5 kΩ to GND (the datasheet's 3 to 7 kΩ). The output goes low when the input rises past the typical 1.25 V turn-on threshold and high again when it falls past the typical 1.0 V turn-off threshold; it is the typical 4 V high and 0.2 V low. The response-control pins are not modeled. |
| MAX232 | The drivers invert, with TTL inputs (0.8 V and 2 V), and put out the typical ±7 V into 3 kΩ, behind 20 Ω. The receivers have 5 kΩ to GND, switch at the typical 1.7 V and 1.2 V thresholds, invert, and put out the datasheet's minimum 3.5 V high and maximum 0.4 V low. The charge pumps are not modeled: the drivers swing whether or not the capacitors are there, and VS+ and VS− are not driven. |
| 74LS122, 74LS123, 74LS221, CD4538B | A trigger empties the timing capacitor (between CEXT and REXT/CEXT, or CX and RX/CX) and lets it charge through the timing resistor from the supply; the pulse ends when the capacitor reaches the level that makes it last K × R × C, the datasheets' formula: K = 0.45 for the 74LS122 and 74LS123 (onsemi's nominal value for C of 1000 pF or more), ln 2 for the 74LS221, and 1 for the CD4538B. CLR low ends the pulse and holds Q low. The 74LS units trigger when A low and B high becomes true with CLR high (on the 74LS122, A1 and A2 not both high, and B1 and B2 both high), and the 74LS122 and 74LS123 also on CLR rising; the CD4538B triggers on +TR rising with −TR high or −TR falling with +TR low. The 74LS122, 74LS123, and CD4538B restart the pulse on a trigger during it; the 74LS221 does not. The 74LS122's RINT is its internal 10 kΩ to REXT/CEXT. The 74LS chips' CEXT is taken as ground (onsemi: an internal connection to ground on the 74LS122 and 74LS123); the CD4538B's CX pins must be wired to VSS. Inputs and outputs are those of the 74LS and CD4000 families above. The pulse width's change for small capacitors is not modeled. |
| CD4046B | The VCO runs at (VCOIN − VSS) / (VDD − VSS) / (R1 × C1), plus 1 / (R2 × C1) when R2 is in place, from the resistors from R1 and R2 to VSS and the capacitor between C1A and C1B as they are when the design starts. The datasheet gives the VCO only as graphs; this formula matches TI's application-note example (10 kHz at VCOIN = VDD / 2 with R1 = 100 kΩ and C1 = 500 pF), and the real part runs slower than it at high frequencies. VCOOUT's edges fall on the 10 µs time steps, so its frequency is right on average and each period is off by up to a step; INH high stops it low. Phase comparator I is SIGIN XOR COMPIN. Phase comparator II drives PC2OUT high after a rising edge on SIGIN and low after one on COMPIN, and releases it once both have come; PP is low while PC2OUT is driven. Inputs and outputs are those of the CD4000 family; SFOUT follows VCOIN 1.8 V below it into a resistor to VSS (10 kΩ or more) and is off while INH is high; the zener from ZENER to VSS holds 5.5 V at 50 µA. |
| LM3900 | Each amplifier, from the datasheet's typical values: the + input's current is mirrored out of the − input (mirror gain 1); the − input sits at its bias point through its 1 MΩ input resistance and draws the 30 nA input bias current; the output is 2,800 times the − input's fall below the bias point, behind the 8 kΩ output resistance, from halfway between the supplies when the currents balance, limited to 0.09 V above GND and 0.5 V below VCC. The inputs sit at 0.6 V, the + input behind 100 Ω; the datasheet does not give these two values. |
| LM336Z-2.5 | A 2.5 V reference diode, under Diodes: from + (cathode) to −, 2.490 V at 1 mA with 0.2 Ω (the datasheet's typical values) on either side of it; forward, 0.7 V plus 2.5 Ω. Leads ADJ, +, − as ST's datasheet draws them; ADJ on the wiper of a 10 kΩ potentiometer from + to − trims it by about 120 mV each way, or about 70 mV with a diode at each end. |

**DC motor.** A small brushed DC motor (Basic parts > DC motor), the Mabuchi RF-300FA-12350 "solar motor" that the
lab's H-bridge drives, on two flexible leads, + (red) and − (black). Electrically it is the winding's resistance and
inductance in series with a back EMF proportional to the speed, stepped through time by the backward Euler method as
the capacitors are; while it changes speed the design runs in 10 µs steps. Mechanically the torque, the torque
constant times the current, turns the rotor's inertia against viscous friction, Coulomb friction while it turns, and
static friction that a standing rotor must overcome; the speed is advanced implicitly, so a long step stays stable. So
it draws its stall current at the start, speeds up, slows as its back EMF rises, reverses with the polarity, and stops
quickly when an H-bridge joins its leads (braking). Current from + to − turns it clockwise seen from the shaft end.
The parameters come from Mabuchi's datasheet, at the nominal 3 V: no load, 3500 r/min at 0.022 A; stall, 2.51 mN·m at
0.39 A.

| Quantity | Value | From |
|:--|:--|:--|
| Winding resistance | 7.69 Ω | 3 V over the 0.39 A stall current |
| Torque and back-EMF constant | 7.72 mN·m/A (7.72 mV·s/rad) | The no-load back EMF, 3 V less 0.022 A × 7.69 Ω, over 3500 r/min |
| Friction at no load | 0.170 mN·m | The torque constant times the 0.022 A no-load current, half Coulomb and half viscous (2.3 × 10⁻⁷ N·m·s/rad) |
| Static friction | 0.170 mN·m | Taken equal to the no-load friction: it starts at about 0.17 V |
| Inductance | 1.5 mH | An estimate; the datasheet gives none |
| Inertia | 2.0 × 10⁻⁷ kg·m² | An estimate for the rotor and a tape flag; the datasheet gives none (a 26 ms mechanical time constant) |

The stall torque that follows, 7.72 mN·m/A × 0.39 A less the friction, is 2.8 mN·m, 13 % above the datasheet's 2.51
mN·m: the datasheet's torque and speed constants do not agree exactly, and the model keeps the no-load figures and
the stall current. The breadboard draws the motor from the side beyond its legs, with a tape flag on the shaft that
turns at a hundredth of the motor's speed, an arrow and CW or CCW for the direction, and the speed in RPM on the can;
the schematic draws a circle with M. Hovering over a lead shows the speed and current, and the meter reads the
current. Brush and commutation ripple, temperature, and any load on the shaft are not modeled (GAPS.md, P5).

**Diodes and transistors.** Diodes have two flexible leads, A and K (the band); transistors have three leads in a row,
E, B, and C, left to right with the flat face (or a metal can's tab) toward you, except the BC547C (C, B, E), the
TO-220 parts (B, C, E, the metal tab away from you), and the 2N7000 (S, G, D). Each is piecewise linear, fit to its
datasheet as below; the schematic draws them as boxes for now.

| Parts | Model |
|:--|:--|
| 1N4148 | 0.6 V plus 14 Ω forward: 0.67 V at 5 mA (within the 0.62 to 0.72 V of the 1N4448, the same die) and 0.74 V at 10 mA (the 1N4148's maximum is 1.0 V). |
| 1N4150 | 0.68 V plus 1.5 Ω: 0.70, 0.83, and 0.98 V at 10, 100, and 200 mA, within the datasheet's limits there. |
| 1N4001, 1N4004, 1N4007 | 0.7 V plus 0.23 Ω: 0.93 V at 1 A, the datasheet's typical value. |
| 1N5404, 1N5408 | 0.7 V plus 0.1 Ω: 1.0 V at 3 A, onsemi's maximum (other makers give 1.2 V). |
| 1N5817 (Schottky) | 0.306 V plus 0.144 Ω, through the datasheet's maximum 0.32 V at 0.1 A and 0.45 V at 1 A. |
| KBP02M (bridge) | Four diodes of 0.7 V plus 0.3 Ω each, 1.0 V at 1 A, the datasheet's maximum per diode. Leads +, AC1, AC2, − left to right. |
| 1N4733A, 1N4735A, 1N4742A, 1N751A (zeners) | In reverse, the zener voltage at the datasheet's test current (5.1 V at 49 mA, 6.2 V at 41 mA, 12 V at 21 mA, 5.1 V at 20 mA) with the maximum dynamic impedance there (7, 2, 9, and 17 Ω) on either side of it; forward, 0.7 V plus 2.5 Ω (1.2 V at 200 mA, the 1N47xxA maximum) or, for the 1N751A, 0.7 V plus 4 Ω (1.5 V at 200 mA). |
| 2N3904, 2N3906, PN2222A, 2N2222A, PN2907A, 2N2907A, 2N4401, 2N4403, 2N5401, BC547C, MPSA06, 2N3053 | Off, active, or saturated. The base-emitter junction is a voltage plus a resistance within the datasheet's VBE(sat) or VBE(on) limits at its test current. Active, the collector current is beta times the base current: the middle of the datasheet's hFE range where it gives one (200 for most, 520 for the BC547C), otherwise its minimum (150 for the 2N5401 and 2N3053, 100 for the MPSA06). Saturated, the collector reaches the datasheet's maximum VCE(sat) at its test current, with 0.1 Ω around it. Breakdown, leakage, the Early effect, and hFE's change with current are not modeled. |
| MPSA13, TIP102, TIP120 (Darlingtons) | The same model with the minimum hFE (10000 for the MPSA13, 1000 for the TIP parts), a base-emitter voltage of 1.3 or 1.2 V, and the maximum VCE(sat) (1.5 V at 100 mA, 2.0 V at 3 A). |
| MJE3055T, TIP31A, TIP32A (power) | The same model with the minimum hFE at the datasheet's test current (45, 25, 25) and the maximum VCE(sat) (1.1 V at 4 A, 1.2 V at 3 A). |
| 2N7000 (N-channel MOSFET) | Drain to source is open below 2.1 V gate to source, the datasheet's typical threshold; its conductance rises linearly to the typical 1.8 Ω at 4.5 V and to the typical 1.2 Ω at 10 V, and stays there above that. Its body diode conducts from source to drain, 0.68 V at 10 mA. In saturation it passes 0.075 A at a gate voltage of 3 V, 0.40 A at 4 V, 0.82 A at 5 V, 1.27 A at 6 V, and 1.70 A at 7 V (onsemi's figure 1), whatever the drain voltage. |
| C106B1 (SCR) | Leads K, A, G. The gate is 0.55 V behind 1 kΩ to K. A gate current of at least the typical 15 µA fires it while A is above K; it stays on until its anode current falls below the typical 0.19 mA holding current. On, A to K is 1.0 V plus 0.3 Ω, 2.2 V at 4 A (the datasheet's maximum). |

The meter's DC current reads a diode's current from A to K (a zener's reverse current is negative) and a transistor's
collector current, a MOSFET's drain current, an SCR's anode current, and a DC motor's current from + to −. The 1N270 germanium diode is not in the catalog:
no datasheet for it was found.

**Feather ESP32-S3 TFT.** Boards > Feather ESP32-S3 TFT (CircuitPython) opens a window for the Adafruit Feather
ESP32-S3 TFT running CircuitPython 10.3.2, whose unmodified image ships with the app (`firmware/circuitpython`). The
first time, it asks to download the ESP32-S3 mask ROM from Espressif's esp-rom-elfs release on GitHub, which is not in
this repository because its release does not state a license for redistribution; it checks the file's SHA-256 digest
and keeps it in a `uBoardSim/firmware` folder in the user's local application data, so later runs work offline. The
window shows the board's screen, NeoPixel, and red
LED, with its RESET and BOOT buttons (BOOT is held while the mouse button is down). The program tab edits the program:
before the first run it is the drive's starting code.py, and Save to CIRCUITPY writes it over USB while CircuitPython
runs, which restarts the program. CircuitPython runs the first of code.txt, code.py, main.txt, and main.py that it
finds on the drive, so when another of those files comes before the one being edited, saving says which file runs
instead; Open from CIRCUITPY loads the file that runs into the editor, and the tab is named for it. The CIRCUITPY tab
lists the drive's files and its free space. Add files and Add folder copy files from the computer into the selected
folder (a library's .mpy file or folder goes in lib, which a new drive has), leaving out hidden files such as
.DS_Store; New folder, Delete, Open in editor, and Save to computer work on the selected file or folder; and Erase
drive starts over with the starting code.py. Delete and Erase drive act on a second click. A copy that does not fit
changes nothing. While CircuitPython runs, these go over USB as a computer's file manager does, and CircuitPython
restarts the program after a change; while the board is paused, they wait for Run. The drive is kept between
sessions: stopping the board or closing the window saves it as `CIRCUITPY.img` in a `uBoardSim/feather` folder in the
user's local application data, and the next window starts with it, with the program that runs in the editor. A write
CircuitPython has not finished, within about a second of a save, may not be kept. The Serial tab is the USB serial
console (Ctrl-C enters the REPL and Ctrl-D leaves it), and the Sensors and pins tab sets what the BME280, VL53L1X, LSM6DSOX, PMSA003I, and LTR-390UV on the STEMMA QT connector measure,
the voltages on A0 to A5, the CPU temperature, and the battery's voltage and charge. While the board runs, the
toolbar shows the emulated time and its speed as a percentage of real time.

Wi-Fi: the board joins an access point that takes any network name but an empty one, and any password, whether
`wifi.radio.connect` asks for it or settings.toml does (`CIRCUITPY_WIFI_SSID` and `CIRCUITPY_WIFI_PASSWORD`). The
access point is a router at 192.168.50.1 on channel 6 that leases the board 192.168.50.2 by DHCP and reaches the
internet through this computer, as a home router does: it answers name lookups with this computer's, and it passes
the board's TCP connections, UDP datagrams (NTP, for one), and pings on through this computer's own connections. The
router's address stands for this computer, so a server running on this computer is reachable from the board at
192.168.50.1. A scan (`wifi.radio.start_scanning_networks`) finds the access point on channel 6, under the name the
program last asked to join. The board can also start its own access point (`wifi.radio.start_ap`), which a simulated
computer joins, taking its address from the board's DHCP server (192.168.4.2, the board being 192.168.4.1). The
board's TCP ports in the Ports box (80 to start with; numbers separated by commas) are forwarded to this computer,
through whichever network the board is on, so a server on the board is reachable at `http://localhost:<port>/`, or at
8000 more than the port if this computer will not give it (in use, or kept for administrators); the status line says
where each is. Open in browser opens port 80: CircuitPython's web workflow (its file browser and serial console, with
`CIRCUITPY_WEB_API_PASSWORD` in settings.toml) or a program's own web server. The radio is not simulated: Espressif's
Wi-Fi driver runs as it would up to the radio, and the bridge stands in for the rest (see `WifiBridge` under the
ESP32-S3 chip). For CircuitPython it needs the 10.3.2 image the app ships, whose symbol table the app keeps. A compiled
program has Wi-Fi when its symbol table is beside it: the .elf file with the program's name (sketch.ino.elf for
sketch.ino.bin or sketch.ino.merged.bin, firmware.elf for firmware.bin), or for ESP-IDF's flasher_args.json, the .elf
of the application it names.

Load program runs a program compiled for the Feather ESP32-S3 TFT instead of CircuitPython: an Arduino sketch, a
PlatformIO project, or an ESP-IDF application. It takes the files the build makes: Arduino's `sketch.ino.merged.bin`
(written whole), `sketch.ino.bin`, or `sketch.ino.elf`; PlatformIO's `firmware.bin` or `firmware.elf`; or ESP-IDF's
application `.bin` or `flasher_args.json`. An application goes in the first application partition (factory, else
app0) of the partition table beside it, with the bootloader beside it, found by the names Arduino
(`sketch.ino.bootloader.bin`, `sketch.ino.partitions.bin`), PlatformIO (`bootloader.bin`, `partitions.bin`), and
ESP-IDF (`bootloader/bootloader.bin`, `partition_table/partition-table.bin`, or the offsets in `flasher_args.json`)
give them; without them it uses the bootloader and partition table of the CircuitPython image. An ELF file is made
into an application image as esptool's elf2image does (for ESP-IDF's hello_world, byte for byte the image esptool
made). A file built for another chip, or one that does not fit the board's 4 MB of flash or its partition, is refused
with a sentence saying why. Reload loads the files again after the program is compiled again, and CircuitPython goes
back to CircuitPython and its drive. The Serial tab shows what the program sends over USB, as a USB serial device
(Arduino's USB-OTG TinyUSB mode) or through the USB Serial/JTAG port (its Hardware CDC mode, where the ROM's boot
messages also appear), and the UART0 tab what UART0 sends, where the ROM and the bootloader write their messages.

Boards > Feather ESP32-S3 TFT (Arduino, PlatformIO, ESP-IDF) opens the same board for compiled programs only, for a
course that programs it in C or C++: it needs only the ESP32-S3 ROM (no CircuitPython download), has no editor,
CIRCUITPY tab, or CircuitPython button, and Run waits for a program. An application needs its bootloader and partition
table beside it (or a merged image): this window never borrows CircuitPython's. The window remembers
the last program it loaded and loads it again, paused, in the next window, so a student compiles, presses Reload, and
starts where they left off.

Boards > Feather ESP32-S3 Reverse TFT (CircuitPython) and (Arduino, PlatformIO, ESP-IDF) open the same windows for the
Reverse TFT (Adafruit 5691): its TFT is on GPIO42 (CS), 40 (DC), and 41 (RST), its NeoPixel's power on GPIO21, and
in place of BOOT it has the D0, D1, and D2 buttons. Its CircuitPython 10.3.2 image is downloaded the first time, as
the ROM is, and its CIRCUITPY drive is kept apart from the TFT's.

**MKS DLC32 V2.1.** Boards > MKS DLC32 V2.1 opens a window for the Makerbase laser and CNC controller. The first time, it
asks to download the ESP32 mask ROM from Espressif's esp-rom-elfs release, kept as the ESP32-S3 ROM is.

- Flash: the board's 4 MB of flash is kept between sessions, with what the program wrote to it, such as FluidNC's
  settings and the `config.yaml` uploaded to it, so the next session starts the same program with them. Load program
  writes a program compiled for the ESP32 into the flash, in the forms the Feather window takes, with the bootloader
  at 0x1000. Each file goes over the 4 KB flash sectors it covers, and the rest of the flash keeps what it held, as
  with esptool. For FluidNC, choose `wifi/firmware.bin` in FluidNC's release folder, which finds `bootloader.bin`,
  `partitions.bin`, and `littlefs.bin` beside it. `littlefs.bin` (FluidNC's file system) is written only into an
  erased partition, as FluidNC's install-fs script would write it the first time, so loading FluidNC again keeps its
  `config.yaml`. Erase flash erases the whole flash, as esptool's erase_flash does.
- Board: the left panel shows the 74HC595 shift register's outputs (I2SO.0 to I2SO.7), each A4988 driver's position
  in steps (a step with DIR high counts up) and DIR level, whether the drivers are enabled, the laser output's duty
  cycle and frequency on GPIO32, and the beeper. The limit switch and probe buttons press and release the switches.
- Serial: the board's USB serial port (its CH340 on UART0), with buttons for FluidNC's real-time commands (`?`, `!`,
  `~`, and Ctrl-X). Upload file sends a file, such as a `config.yaml` from FluidNC's configuration files, to FluidNC's
  file system with its `$Xmodem/Receive` command, as fluidterm does; FluidNC reads a new `config.yaml` when it
  restarts (`$Bye` or Reset).
- Machine: each axis is a carriage on a rail, with the axis's limit switch at one end. A step moves the carriage toward
  the switch or away from it, as the DIR level and the motor's wiring say; the switch closes when the carriage reaches
  it, so FluidNC's homing (`$H`) finds it; and steps against the hard stops (1 mm past the switch, and the travel from
  it) are lost and counted. The Machine tab sets each axis's steps per millimeter, travel, and wiring (the defaults
  match FluidNC's `MKS_DLC32_v21_laser.yaml`, whose homing is turned off), shows each carriage's distance from its
  switch, and moves the carriages to the middle of their travel, where they start. The machine stays where it is
  across resets and new programs. Clearing Machine connected leaves the switches to the buttons. Inertia,
  acceleration limits, and switch bounce are not modeled.
- Wi-Fi: this computer joins the access point FluidNC starts (SSID FluidNC, the board at 192.168.0.1) when FluidNC's
  `firmware.addrinfo` is beside the `firmware.bin` loaded (or an ELF file with the program's name beside another
  program); the window remembers where it was for the flash's program. Open WebUI opens FluidNC's web page in this
  computer's browser at `http://localhost/`; FluidNC's WebSocket is on the same port, and its telnet server is at
  port 23 of this computer. A port this computer will not give (in use, or kept for administrators) is offered at
  8000 more than its number instead, where the WebUI may not find its WebSocket. The radio is not simulated:
  Espressif's Wi-Fi driver runs as it would up to starting the access point, and the frames FluidNC's network stack
  sends to the driver go to this computer instead, which gets its address (192.168.0.2) from FluidNC's DHCP server.
  The symbol table says where the driver's functions are. Set to station mode (`$Sta/SSID`, `$Sta/Password`, and
  `$WiFi/Mode=STA`, then `$Bye` to restart), FluidNC instead joins the simulated access point described under the
  Feather window (192.168.50.2), and the same ports are forwarded to it there.
- Path: the X and Y carriages' path in millimeters from their switches (FluidNC's machine coordinates after homing),
  red where the laser is on (darker for more power) and gray where it is off.
- SD card: the microSD card's files (a 256 MB card formatted FAT32, as cards are, which FluidNC finds in `/sd`, for
  `$SD/List` and `$SD/Run=file.gcode`). Add files copies files from the computer, Delete and Save to computer work on
  the selected file, Erase card replaces it with an empty one, and clearing Card in the socket takes it out of the
  board. Change the files while FluidNC is not reading the card. Files FluidNC writes, such as an upload to
  `/sd/name`, appear there too.
- Logic analyzer: as in the main window, on the board's signals: GPIO16, GPIO17, and GPIO21 (I2S0's BCK, WS, and DATA,
  or the GPIO levels the program drives on them); the shift register's outputs I2SO.0 to I2SO.7; the laser's PWM on
  GPIO32; UART0's TX and RX (GPIO1 and GPIO3); the limit and probe inputs; and the microSD card's CS, SCK, MOSI, and
  MISO. Some are drawn from what the peripherals send, since those peripherals are modeled by their data rather than
  their pins: each I2S0 frame one BCK period at a time; the LEDC PWM from its frequency and duty (as a steady level
  above 1 MHz); each byte UART0 receives at the baud rate (8 data bits, no parity, one stop bit), while its TX is drawn
  from the pin's own edges; and each SPI2 byte in mode 0 at SPI2's clock, starting when the program starts the transfer
  or when the one before it ends. A change the program makes is placed at the start of the 64-instruction slice that
  makes it.
- Storage: the flash and the card are kept as `flash.sparse` and `sdcard.sparse` in a `uBoardSim/dlc32` folder in the
  user's local application data. They hold only the parts that are not erased (flash) or zeros (card), so they take
  little space.
- Not modeled: the touch screen.
- FluidNC's official `MKS_DLC32_v21_laser.yaml` gives the Z limit input (GPIO34) without `:low`, so with the board's
  pull-up and no switch pressed, FluidNC reports that input as active at startup and enters an alarm; the X and Y
  inputs are active low.

**Raspberry Pi Pico and Pico 2.** Boards > Raspberry Pi Pico and Pico 2 opens a window for either board, chosen at
the top left: the Pico (an RP2040 with 2 MB of flash) or the Pico 2 (an RP2350A with 4 MB of flash, running its Arm
or RISC-V cores, as the program was built). Load UF2 writes a UF2 file into the flash, as copying it to the board's drive in BOOTSEL mode does, and starts
the board again from power-on; a file with no blocks for the chosen chip (built for the other board) is refused. Run and Pause
start and stop the board, Reset restarts the chip with the program still in flash, and BOOTSEL holds the button down
while it is pressed (pico-sdk programs can read it; held through a reset, it starts the boot ROM's USB mode, which is
not modeled).

- Boot ROM: neither ROM ships with the app. The Pico 2's (`bootrom-combined.bin` from the A4 release of
  raspberrypi/pico-bootrom-rp2350) is downloaded on first use, checked against its SHA-256 digest, and kept in the
  firmware cache folder. The Pico's 16 KB ROM has no published file to download: Choose ROM file takes one built from
  raspberrypi/pico-bootrom-rp2040 or read from a board, and keeps it in the same folder. A chosen file must be the
  chip's ROM size and start with the ROM's "Mu" marker and the chip's number.
- Pins: the board's 40 header pins in their places, with each GPIO's level and whether the chip drives it (out) or
  reads it (in). A click on a GPIO drives it high from outside, the next low, and the next not at all; a pin the chip
  drives keeps the chip's level. Outside drives last through resets.
- LED: the green LED on GP25, dimmed by the duty cycle while PWM drives it.
- Serial console: what UART0 sends (GP0 and GP1, where pico-sdk's stdio goes by default), what the board sends over
  its USB serial port (the computer on the cable enumerates the board and opens the port, as for
  `pico_enable_stdio_usb`), and, while a PIO block drives GP0, the 115200 baud serial on that pin. Text typed in the
  box goes to UART0's receiver with a carriage return, a byte at a time as the program empties the receive FIFO, and
  to the USB serial port.
- Analog: the voltages on GP26 to GP28 (ADC0 to ADC2; empty for the pin's logic level) and the chip's temperature,
  which its temperature sensor reads. GP29 (ADC3) reads VSYS / 3 with VSYS at 4.7 V, as when USB powers the board,
  and GP24 reads VBUS present.
- Speed: the status line shows the emulated time and its speed as a percentage of real time. Busy loops run well
  below real time; while both cores sleep, time skips ahead to the next timer alarm.

**Seeed Studio XIAO ESP32C3.** Boards > Seeed Studio XIAO ESP32C3 opens a window for the board, which runs programs
compiled for it. The first time, it asks to download the ESP32-C3 mask ROM from Espressif's esp-rom-elfs release,
kept as the ESP32-S3 ROM is. Load program takes a program in the forms the Feather window takes, built for the
ESP32-C3, with the bootloader at 0 (ESP-IDF's application `.bin` with `bootloader/bootloader.bin` and
`partition_table/partition-table.bin` beside it, or `flasher_args.json`), and starts the board again from power-on;
a file built for another chip is refused with a sentence saying why. Run and Pause start and stop the board, Reset
presses the RESET button, BOOT holds GPIO9 low while it is pressed, and Reload loads the files again after the program
is compiled again. The left panel shows the header pins D0 to D10 with their GPIO numbers, each pin's level, and
whether the chip drives it (out) or reads it (in). The USB Serial/JTAG tab shows what the program and the ROM send
through the USB-C port (the chip's USB Serial/JTAG controller), and text typed in the box goes to it with a carriage
return; the UART0 tab shows what UART0 sends. The XIAO also goes on the breadboard (see Boards).

**Arduino Nano ESP32.** Boards > Arduino Nano ESP32 opens a window for the board (an ESP32-S3 with 16 MB of flash and
8 MB of octal PSRAM), which runs programs compiled for it with the Arduino IDE's "Arduino Nano ESP32" board (FQBN
esp32:esp32:nano_nora), PlatformIO, or ESP-IDF. It uses the ESP32-S3 mask ROM, downloaded once as for the Feather.
Load program takes a program in the forms the Feather window takes: Arduino's `.ino.merged.bin` (Sketch > Export
Compiled Binary), or `.ino.bin` or `.ino.elf` with `.ino.bootloader.bin` and `.ino.partitions.bin` beside it, with the
bootloader at 0; a file built for another chip, or one whose partitions do not fit in 16 MB, is refused with a sentence
saying why. Run and Pause start and stop the board, Reset presses the RESET button, B1 to GND holds the B1 pin (GPIO0)
low while it is pressed, and Reload loads the files again after the program is compiled again. The left panel shows the
Nano's two 15-pin headers as Arduino's datasheet lists them, from the USB connector's end: D13, 3V3, B0, A0 to A7,
VBUS, B1, GND, and VIN on one side and D12 to D2, GND, RST, D0, and D1 on the other, each digital pin with its GPIO
number (the core's default "By Arduino pin" numbering turns D0 to D13 and A0 to A7 into these GPIOs inside the sketch,
so the chip sees only GPIO numbers), its level, and whether the chip drives it; and LED_BUILTIN (D13, GPIO48, lit
high) and the RGB LED (red GPIO46, green GPIO0, blue GPIO45; common anode, so a color lights while its pin is low).
The USB (Serial) tab shows what the sketch's Serial sends through the USB-C port (the chip's USB-OTG controller with
TinyUSB, the board's default USB mode) and what the USB Serial/JTAG port sends, and text typed in the box goes to
both; the UART0 (Serial0) tab shows what UART0 sends on D1 (TX), where the bootloader writes. A GDB server serves the
chip as in the Feather window. The core's DFU interface is not modeled (see
GAPS.md, S3-25). The Nano ESP32 also goes on the breadboard (see Boards).

**Limits.** The parts list holds the parts above and the Tic-Tac-Toe build's parts. A design with a board or a
microcontroller chip runs only once each has a program.

## uCSim

uCSim is a second app in this repository, for assembly programming without a board: an assembler and simulator of the
68HC11 (see [The 68HC11 core](#the-68hc11-core)), of the ATmega328P (see [The ATmega328P](#the-atmega328p)), of the
ESP32-C3 (see [The ESP32-C3](#the-esp32-c3)), and of the RP2040 (see [The RP2040](#the-rp2040)). It includes an instruction reference (Help tab) and an exercise checker driven by exercise files (Check Exercise tab).
The app, the checker, and the command-line tool reach the processor through one interface, on the same cores as
uBoardSim's boards; the toolbar's **Processor** selector lists them (`GAPS.md`, U1). uCSim is not affiliated with
or endorsed by the authors of Wookie, or by Motorola, Freescale, or NXP.

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Ucsim/` | The layer under the app: the processor interface (`Processors/`), the exercise checker (`Checking/`), the guide, and the number converter |
| `src/UBoardSim.Ucsim.App/` | The user interface (Avalonia): the editor, List View, Help, Check Exercise, and the panels |
| `src/UBoardSim.Ucsim.Desktop/` | The desktop app (Windows, macOS, Linux) |
| `src/UBoardSim.Ucsim.Browser/` | The browser app (WebAssembly) |
| `src/UBoardSim.Ucsim.Cli/` | A developer command-line tool, `ucsim`: `asm`, `run`, `labcases`, and the `difftest` harness, for the processor `--processor` names (not needed to use the app) |

### The ATmega328P

Choosing **ATmega328P (AVR)** in the toolbar changes the assembler, the registers, the memory, the help, and the guide to
the AVR's; everything else in the window works as it does for the 68HC11. The assembler is uBoardSim's (see
[Assembler](#assembler)), so a program has the bytes avr-gcc gives it, and the simulator is uBoardSim's chip with its
peripherals, at 16 MHz.

- Numbers are written `0x`, and code addresses are flash byte addresses, as the GNU tools give them. A program starts at
  `main`, after its start-up code, with the cycle count at 0. It ends when `main` returns, or at a loop or a sleep that
  nothing can interrupt, once no timer drives a pin, no byte is on its way out of the serial port, and the watchdog is not
  about to reset the chip.
- The Memory panel shows data (the registers, I/O registers, and SRAM), flash, or EEPROM. INT0 and INT1 hold PD2 and PD3
  low while pressed in.
- The **I/O Registers** panel shows every I/O register by peripheral, as for the 68HC11, with the ports open at first and the timers, the A/D
  converter, the serial ports, and the rest folded; which are open is remembered. A click on a bit inverts it, as the
  program's write would, and a value can be typed in. A click on a PINB, PINC, or PIND bit drives that pin from outside.
  Pointing at a register or a bit says what it is for. The panel draws the list a processor gives
  (`IProcessor.Peripherals`), so another processor needs a list, not a panel.
- A program stops with a message at what a chip does without a sign: reading SRAM it never wrote, running past its end,
  a stack that grows into the variables or out of SRAM, and a `pop` or `ret` from an empty stack.
- Back runs the program again from its start to one instruction earlier, with the changes made by hand at their places,
  since the peripherals' state cannot be saved. It is offered for the first 20 million instructions.
- `ucsim -p avr asm FILE.S` writes the listing and an Intel HEX file; `ucsim -p avr run FILE.S` runs the program and prints
  the registers and variables.

### The ESP32-C3

Choosing **ESP32-C3 (RISC-V)** changes the same things to the RV32IMC core's. The assembler takes the GNU assembler's
syntax, with ESP-IDF's register names (`#include "soc/gpio_reg.h"`), and gives the bytes the GNU assembler and linker do
without linker relaxation. The simulator is uBoardSim's chip at 160 MHz, with the cycles measured on a real one.

- A program starts at `main` with `sp` at the end of SRAM, `.bss` cleared, interrupts off, and the watchdogs off. It ends
  when `main` returns, or at a loop or a `wfi` that nothing can interrupt, once the LED PWM controller drives no pin, no
  byte is on its way out of the serial port, and no watchdog is about to reset the chip.
- Registers, addresses, and words are 32 bits. The Memory panel shows SRAM, the program in flash, the constants in flash,
  or RTC memory, and changes to the one that holds the address typed. GPIO9 holds that pin low while pressed in.
- The I/O Registers panel lists the pins, their IO MUX, interrupts, and outputs, the interrupt controller, the timers, the
  LED PWM controller, UART0, the clocks, and the CPU's control registers, with the pins open at first.
- A program stops with a message at what a chip does without a sign, among them a peripheral used without its clock and a
  byte or halfword written to an I/O register. Once the program sets `mtvec`, exceptions go to its own routine instead.
- Back is offered for the first 10 million instructions.
- `ucsim -p rv32imc asm FILE.S` writes the listing and an Intel HEX file; `ucsim -p rv32imc run FILE.S` runs the program
  and prints the registers and variables.

### The RP2040

Choosing **RP2040 (Cortex-M0+)** changes the same things to the Cortex-M0+ core's. The assembler takes the GNU
assembler's unified syntax, with the pico-sdk's register names (`#include "hardware/regs/sio.h"`) and literal pools
(`ldr r0, =value`, `.ltorg`), and gives the bytes the GNU assembler and linker do. The simulator is core 0 of uBoardSim's
chip at 125 MHz; it needs no boot ROM.

- A program starts at `main` as after the pico-sdk's start-up code: `sp` at the end of SRAM, `.bss` cleared, interrupts
  on, and every peripheral out of reset. It ends when `main` returns, or at a loop or a `wfi` that nothing can interrupt,
  once PWM and PIO drive no pin, no byte is on its way out of the serial port, and the watchdog is not about to reset the
  chip.
- **Peripherals start in reset**, in Settings, leaves the peripherals in reset as the chip itself does, for a program that
  releases them through the RESETS register. The guide's Resets topic shows how.
- Registers, addresses, and words are 32 bits. The Memory panel shows SRAM, the program in flash, or the constants in
  flash, and changes to the one that holds the address typed. GPIO15 holds that pin low while pressed in.
- The I/O Registers panel lists SIO's pins, the pins' functions, interrupts, and pads, the resets, the timer, PWM, UART0,
  SysTick, the interrupt controller, the A/D converter, and the watchdog, with SIO's pins open at first.
- A program stops with a message at what a chip does without a sign, among them a peripheral used while in reset, a read
  of SRAM it never wrote, and a HardFault (an unaligned access is one) when it has no `isr_hardfault` of its own.
- Back is offered for the first 10 million instructions.
- `ucsim -p cortex-m0plus asm FILE.S` writes the listing and an Intel HEX file; `ucsim -p cortex-m0plus run FILE.S` runs
  the program and prints the registers and variables.

### Running uCSim

Desktop app, from the repository folder:

```
dotnet run --project src/UBoardSim.Ucsim.Desktop
```

`tools/make_release.sh` builds uCSim with uBoardSim, as self-contained zips for Windows, macOS (`uCSim.app`), and
Linux. The Mac app is not signed: the first time, Control-click uCSim.app and choose Open; if macOS still refuses,
open System Settings > Privacy & Security and choose Open Anyway.

**Opening .asm files from Explorer or Finder**: double-clicking an `.asm` file opens it in uCSim once uCSim is the
file type's default app. If the editor has changes that were not saved, uCSim asks before replacing them.

- Windows: each time uCSim starts, it adds itself to Explorer's **Open with** list for `.asm` files (for the current
  user; no administrator rights). Windows does not let a program make itself the default, so set it once:
  right-click an `.asm` file, choose **Open with > Choose another app**, select uCSim, and select **Always**. If
  `uCSim.exe` is moved, start it once from its new place. Each file opened this way opens in a new window.
- Mac: the app declares `.asm` files (as "68HC11 assembly source"), so it appears under **Open With** once it is in
  Applications and has been opened once. To make it the default, select an `.asm` file, choose **File > Get Info**,
  choose uCSim under **Open with**, and click **Change All**. A file opened from Finder while uCSim is running opens
  in the running window.
- Linux: `uCSim file.asm` opens the file; a file manager can use that command.

Browser version (a static website; any modern browser, including Safari on an iPad):

```
dotnet workload install wasm-tools        # once
dotnet publish src/UBoardSim.Ucsim.Browser -c Release -o out/ucsim-browser
cd out/ucsim-browser/wwwroot
python3 -m http.server 8000
```

Then open `http://localhost:8000`, or `http://<the computer's IP address>:8000` on a tablet on the same network. The
page must be served over HTTP; opening `index.html` directly from the file system shows only the loading page, as does
a build made without the wasm-tools workload. `tools/make_pages.sh` builds it together with uBoardSim's browser
version (see "The browser version").
Browsers that support a save dialog (Chrome, Edge) save files normally; Safari does not let web pages save files, so
on an iPad, copy the source text out of the editor instead. Opening files works everywhere. On a screen narrower than
900 pixels or shorter than 600 (a phone, or a tablet in portrait), the side panels move into a **Simulator** tab next
to Source and List View, and the toolbar becomes one row that scrolls sideways.

The command-line tool assembles and runs programs:

```
dotnet run --project src/UBoardSim.Ucsim.Cli -- --processor hc11 run tests/Hc11Programs/largest.asm   # assemble and run
dotnet run --project src/UBoardSim.Ucsim.Cli -- --processor hc11 asm myprog.asm --strict               # writes myprog.lst and myprog.s19
```

`--processor` (or `-p`) names the processor; `hc11`, the 68HC11, is the default and for now the only one (a
processor the selector lists as not yet available, such as `avr`, is refused). `--mode`
picks the processor mode as Settings does in the app: `expanded` (Rug Warrior Expanded, the default), `bootstrap`
(Rug Warrior Bootstrap), `briefcase`, or `full` (Full Memory); both commands warn about code or data where the mode
has no memory. `--strict` turns on strict Motorola syntax. `--wookie` gives Wookie's results where Wookie and the
Motorola documents disagree. `run --chip-stop` makes STOP act as on a 68HC11, as when Settings' **STOP ends the
program** is off; the run then names the first STOP that did nothing because S was set.

### Which 68HC11

uCSim does not simulate one particular 68HC11 part:

- The instruction set is the M68HC11 CPU's, which is the same on every 68HC11 part.
- The control registers at $1000-$103F follow the MC68HC11A8 layout in the M68HC11 Reference Manual (M68HC11RM
  Rev. 6.1). For example, port A bit 3 is output only, as on the A8; E-series parts can also make it an input.
- The memory map comes from the processor mode (Full Memory, Briefcase, Rug Warrior Bootstrap, or Rug Warrior
  Expanded), as in Wookie, not from a part's RAM, ROM, and EEPROM sizes. There is no EEPROM or ROM programming.
- The SCI, SPI, and A/D registers store values only, as in Wookie.
- Times are given for a 2 MHz E clock (an 8 MHz crystal).

About (toolbar) gives the same summary.

### The screen

Toolbar: New, Open, Recent (the 8 files opened or saved most recently; desktop version), Save, Save As, Save LST,
**Assemble**, **Step**, **Back**, **Run/Stop**, **Reset**, **Processor**, **Settings**, and About (the build, the
chosen processor and which part of it uCSim simulates, and Report a problem; crash reports are described under
[The app](#the-app)).

**Processor** (toolbar) chooses the processor the program is written for: the 68HC11, with which uCSim starts,
the ATmega328P, the ESP32-C3, or the RP2040. The window title names the chosen processor ("untitled.asm - uCSim
(68HC11) ..."), as do About and the CPU panel's title. What belongs to a processor comes from it: the CPU panel's
registers and flags, the processor modes and the processor's own choices in Settings, the Help tab's instructions,
directives, and syntax, the Source editor's coloring and tips, the peripherals in the I/O Registers panel, and the
Serial Port panel (for the ATmega328P and the ESP32-C3). The rest of the window stays as it is.

**Settings** holds the choices that are usually set once: the processor mode (Full Memory, Briefcase, Rug Warrior
Bootstrap, or Rug Warrior Expanded, the default), the Run speed, **Strict Motorola syntax**, **STOP ends the program**
(see [STOP and the S bit](#stop-and-the-s-bit)), the code text size (Smaller text and Larger text; also F1 and F2), the **Tab width** (2 to 16 spaces; 8, as in Wookie, by default), **Show tabs**, and a button that restores the default panel layout. Escape, Close, or a click outside the
page closes it.

**Panels**: the window is columns of panels. The **Program** panel holds the Source, List View, Help, and Check
Exercise tabs; the others are CPU, Variable Watch, Stack, I/O Registers, Memory, Pin Scope, Serial Port, Memory Map,
and Number Converter. At first there are three columns: CPU, Variable Watch, and Stack on the left; Program in the
middle; the rest on the right. Click a panel's title to collapse or expand it. In the title, ▲ and ▼ move the panel up
or down, and ◀ and ▶ move it to the column on that side, at the same height. Moving a panel past the outermost column
adds a column, and a column with no panels disappears, so the number of columns is up to you. The Program panel's
column takes the width the other columns leave; drag the dividers between columns to resize them, and the divider
below the Program panel when other panels share its column. When the columns do not fit the window, the other columns
are narrowed in proportion until the window is wider again. On a phone-sized screen all panels are in one column.
uCSim keeps the layout. The CPU panel's title shows the processor mode.

The Register/Variable breakpoint and IRQ and XIRQ (held low until pressed again) are at the top of the List View. Wookie sets breakpoints only in its List View (its
Source Code View has none), and uCSim does the same.

uCSim remembers the window's place and size, the processor, the processor mode, the behavior, strict syntax, the code font size,
the tab width, Show tabs, Cycles, the run speed, the register and Variable Watch bases, decimal memory, the panel layout (columns, order, widths, the Program panel's height, and which
panels are expanded), and the recent files between runs (Wookie's Window, Load/Save Settings, done automatically). They are kept in
`settings.json` in the application-data folder (on Windows, `%APPDATA%\uCSim`; on a Mac, `~/Library/Application Support/uCSim`); deleting that file restores the
defaults.

Keyboard shortcuts, as in Wookie:

| Key | Action |
|:--|:--|
| F10 | Start/Stop (also F5) |
| Space or F11 | Step (Space only when the cursor is not in a text box) |
| Shift+F11 | Step Back (uCSim only) |
| F1, F2 | Smaller and larger code text (also the A- and A+ buttons, and Ctrl+minus and Ctrl+plus) |
| Ctrl+N | New |
| Ctrl+L | Open |
| Ctrl+S | Save (to the file opened or saved last; asks for a file the first time) |
| Ctrl+A | Save As, when the cursor is not in a text box (in a text box, Ctrl+A selects all); also Ctrl+Shift+S |
| Ctrl+P or Ctrl+T | Save LST (Wookie prints; uCSim saves the listing, which any editor can print) |
| Ctrl+X | Exit (desktop version, when the cursor is not in a text box; in a text box, Ctrl+X cuts) |
| F7 | Assemble (uCSim only) |

On a Mac, Cmd works in place of Ctrl.

- **Source editor**: line numbers (the same numbers the assembler's messages use), and colors that show how the
  assembler reads each line: labels (column 1) blue, instructions purple, directives teal, operands brown, comments
  green, and an unknown mnemonic red. A moment after each change the text is assembled in the background (nothing is
  loaded), so a column mistake shows while typing: an instruction typed in column 1 is blue like a label, a space
  inside an operand turns the rest of the line comment-green, and `INCA A` shows the A as a comment. Lines with an
  error have a red background, lines with a warning amber, the word the message is about is underlined, and pointing
  at the line shows the message. Pointing at an instruction or directive shows its Help entry. Tabs stay tabs and
  line up at every 8 columns, as in Wookie (the Tab width in Settings changes this for the Source editor and the List View;
  the file and the .LST file keep the tabs as written); Enter keeps the indentation of the line above. **Show tabs** (Settings)
  draws each tab as → and each space as ·, to find a space where a tab belongs.
- **Back** (Shift+F11): steps back one instruction, undoing its changes to the registers, memory, the stack, the
  ports, and the timer, up to 10,000 instructions (also after Run stops at a breakpoint or an error). Stepping back
  past a click on an input LED returns that input to its level at the time. Editing a register, memory, or a
  variable starts the history again.
- **Last** (under the List View): after each Step, what the instruction did and why its condition codes came out as
  they did, or why a branch was or was not taken, for example "CMPA: A − M = $7F − $80 = $FF ... signed 127 −
  (−128) = 255, outside −128 to 127. N = 1 (bit 7 of $FF), Z = 0 (the values differ), V = 1 (signed overflow), C = 1
  (borrow: unsigned, the first value is smaller)." With Wookie behavior (see "Wookie behavior and Motorola spec"),
  where a flag differs from the Motorola rule, the explanation says so. It covers the arithmetic, compare, logic, load and store, shift,
  increment and decrement, multiply and divide, branch, and bit instructions.
- **Source / List View**: after assembling, the List View shows the listing, highlights the next instruction, and
  shows errors in red. Double-click or double-tap an instruction to set or delete a breakpoint (shown as BKPT); as in Wookie, uCSim asks
  Yes or No first. **Cycles** (under the List View) shows each instruction's E-clock cycles after its bytes (`4~`):
  the counts in the Motorola reference guide (Wookie's differ for a few instructions; WookieQuirks.md, W13). The saved .lst file
  keeps Wookie's format.
- **Run speed** (Settings): full speed, or 1,000, 100, 10, or 2 instructions per second. At 100 per second or
  slower the List View follows the program; at 10 per second or slower the Last line explains each instruction.
- **M68HC11 CPU**: every register is editable (type a value, then Tab). The CCR bits are toggle buttons. **Base**
  shows the registers in hex, decimal, or binary, in turn (one column in binary, so 16 bits fit); a leading `$` or `%`
  enters hex or binary in any base.
- **Variable Watch**: labeled RMB lines first, then FCB and FDB lines in source order, as in Wookie. RMB rows are
  Wookie's: RMB 1 is a 1-byte row; RMB n (n >= 2) is n/2 2-byte rows named LABEL, LABEL2, LABEL4, ..., plus a 1-byte
  row if n is odd. FCB and FDB tables get one row per element: `TABLE FCB 23,7,91` gives 1-byte rows TABLE, TABLE+1,
  and TABLE+2, and `W FDB $1234,7` gives 2-byte rows W and W+2. A table shows at most 8 rows; Add watches any other
  address. An unlabeled FCB or FDB line that directly follows another continues its table (TABLE+3, ...); any other
  unlabeled line is named by its address ("$B100"). Unlabeled RMB lines and FCC, ZMB, BSZ, and FILL lines are not
  listed. (Wookie shows a list such as `FCB 23,7,91` as one row holding its first byte, and splits a list only where a
  comma is followed by a space, pairing FCB bytes into 2-byte rows; see "Differences from Wookie".) As in Wookie: **Base** (labeled with the current base) shows the values in hex, decimal, or binary
  (`%00000001 00101100`), in turn; a value is changed by typing over it (Wookie's Modify; a leading `$` or `%` enters
  hex or binary in any base); **Delete** removes a row; and **Add** watches a byte or a word at any address, with an
  optional name. Assembling again rebuilds the list from the program, as Wookie does.
- **Stack**: from SP+1 to the stack base, each byte labeled with its source (A, B, XH, XL, RetH, RetL, CCR, ...). The
  values follow the registers' base (hex, decimal, or binary).
- **Memory**: 256 bytes at a time. X = no memory mapped, faded = never written, red = changed by the last step or run.
  **Decimal** shows the bytes in decimal (the addresses and column headings stay in hex; Set then takes a decimal
  value). **Show ASCII** adds each row as characters ($20-$7E; other bytes as `.`), as in Wookie. **Clear** sets every
  byte of memory to $00 without loading the program's code and data again (Reset loads them); the registers and the
  I/O registers ($1000-$103F) keep their values, and Back cannot undo it.
- **I/O Registers**: the control registers $1000-$103F by peripheral, with each register's address, value, and named bits.
  The ports are open at first, and the timer, the pulse accumulator, the SCI, the SPI, the A/D converter, and the rest
  are folded; which are open is remembered. Type a new value in a register's box (Wookie's Register Watch, Modify), or
  click a bit to invert it: a click on a set flag that a 1 clears clears that flag alone, and a click on an input pin's
  bit in PORTA, PORTC, PORTD, or PORTE changes the level applied to the pin. 16-bit registers such as TCNT are one row.
- **Ports**, in the I/O Registers panel: each port also has a row of LEDs. Each bit shows O (output) or I (input); click an
  input LED to change the level applied to that pin. **Active High** or **Active Low** sets whether a lit LED means 1 or 0.
  Port C has a **STRA** button that applies one active edge to the strobe A input. The display and the keypad are at the
  panel's top.
- **Display** (Briefcase mode): four characters. A write to PORTB shows that character at the position given by
  port C bits 1-0, where 0 is the rightmost character. **Segments** (the default) draws them on a 14-segment display,
  as Wookie does: uppercase letters, digits, and punctuation ($20-$5F) show; lowercase letters and control codes show
  nothing; bit 7 is ignored. With Segments off, the display shows plain ASCII characters. "Incorrect PIOC Setup"
  appears unless PIOC bits HNDS, OIN, PLS, and INVB are 0 (PIOC $00 or $02), as in Wookie; the reset value $03 shows
  it. While it shows, a write to PORTB is ignored: the character is lost, not shown later when PIOC is corrected.
- **Keypad** (Briefcase mode): a 16-key keypad on port C, as in Wookie's Keypad window. Keys 0-F are in four rows:
  0-3, 4-7, 8-B, C-F. Key k joins row pin PC(k / 4) to column pin PC(4 + k mod 4). With DDRC = $0F, the columns
  PC7-PC4 read 1, except that while a key is held, its column reads 0 when the program drives its row low. A key is
  down only while the mouse button holds it, and a press does not set STAF or latch PORTCL. With any other DDRC value
  the keypad does nothing, and "DDRC is not set properly!" appears, as in Wookie. While the keypad drives PC7-PC4,
  their input LEDs cannot be clicked.
- **Pin Scope**: up to four port pins as waveforms over the last 100 to 10,000,000 cycles, with frequency, duty
  cycle, and period from the last complete period, at the 68HC11's E clock of 2 MHz or the ATmega328P's CPU clock of 16 MHz. Wookie's Pin Scope shows one pin, chosen
  with Attach (port A-D, pin 0-7), with a window-size slider from 0 to 250,000 clocks and the period in seconds; for
  a loop that toggles a port C pin every 9 E cycles, both report 111111.111 Hz and 50.00% duty.
- **Serial Port** (ATmega328P): what the program sends from USART0, as text or in hex, the baud rate and frame it has set,
  and a box for text to send to it. The text arrives on PD0 (RXD) as frames at the program's baud rate, so the Pin Scope
  shows them, and the program loses bytes that it does not read in time. A byte shows when the program writes it to UDR0,
  a frame before its last bit leaves PD1. The 68HC11's serial port is not simulated.
- **Memory Map**: the current processor mode's regions (RAM, the control registers, the vectors, and the addresses
  with no memory) and, after Assemble, where the program's code, data, and RMB variables are; a block where the mode
  has no memory is red.
- **Number Converter**: a number written as the assembler writes it (`$7F`, `%01111111`, `@177`, `'A`, `127`, `-1`)
  in hex, unsigned decimal, signed 8-bit and 16-bit decimal, binary, and ASCII. With the ATmega328P chosen it reads and
  writes the GNU assembler's forms (`0x7F`, `0b01111111`, `0177`, `'A'`).

#### I/O behavior

$1000-$103F are the 68HC11 control registers, following chapters 7 (Parallel Input/Output) and 10 (Main Timer and
Real-Time Interrupt) of the M68HC11 Reference Manual (M68HC11RM Rev. 6.1):

- Port A ($1000): bits 0-2 input only, bits 3-6 output only, bit 7 bidirectional with its direction in PACTL bit 7
  (DDRA7). This is the MC68HC11A8 arrangement the Reference Manual describes; on E-series parts bit 3 is also
  bidirectional (DDRA3 in PACTL), which is not modeled.
- Port B ($1004) output only; port C ($1003) bidirectional under DDRC ($1007); port D ($1008) six bits under DDRD
  ($1009); port E ($100A) input only.
- Reading a port returns the output latch for output bits and the applied input level for input bits
  (with DDRC = $F0, writing $60 and applying 1 to pins 0 and 1 reads back $63). A write to port A, C, or D stores only the bits that are
  outputs at the time of the write, as in Wookie. A pin switched from output to input keeps the level it had, as
  in Wookie (its input LED then shows that level until clicked): with DDRC = $0F, writing $F5 after $3C reads $35.
- PIOC reads $03 after reset. STAF is read-only. (In Wookie, a write to PIOC can set STAF, which then reads back but
  requests no interrupt; WookieQuirks.md, W22.)
- PORTCL reads the port C pins until an STRA edge has latched a value.
- Strobe A: an active STRA edge (rising when PIOC EGA = 1, the reset value) copies the port C pins into PORTCL
  ($1005) and sets STAF. Reading PIOC while STAF = 1, then reading PORTCL, clears STAF. STAF with STAI = 1 requests
  an IRQ interrupt, which uses the IRQ vector at $FFF2.
- TCNT ($100E) counts E-clock cycles from reset, including the instruction that reads it, plus 2 (Wookie gives the
  same values), divided by the TMSK2 prescaler (1, 4, 8, or 16).
- TOF sets when TCNT passes $FFFF; RTIF sets every 8192 E cycles times 1, 2, 4, or 8 (PACTL RTR1-RTR0); OC1F-OC4F
  and I4/O5F set when TCNT reaches TOC1-TOC5; an edge on PA2, PA1, or PA0 chosen in TCTL2 copies TCNT into TIC1-TIC3
  and sets IC1F-IC3F. Each requests its interrupt when enabled in TMSK1 or TMSK2, in the Reference Manual's priority
  order, below IRQ. Writing 1 to a TFLG1 or TFLG2 bit clears it. As in Wookie, output compares do not change the
  port A pins.
- TOC1-TOC4 and TI4/O5 reset to $FFFF, SPCR to $04, SCSR to $C0, INIT to $01, and CONFIG to $0C.
- Pulse accumulator (PACTL PAEN set): in event mode PACNT counts PA7 edges (falling when PEDGE = 0, rising when
  PEDGE = 1) and each sets PAIF; in gated mode PACNT counts every 64 E cycles while PA7 is high (PEDGE = 0) or low
  (PEDGE = 1), and the gate's closing sets PAIF. PACNT passing $FF sets PAOVF. Both request interrupts when enabled
  in TMSK2. Wookie counted PA7 edges the same way.
- The SCI, SPI, A/D, and remaining registers store values but have no behavior. Wookie does not simulate the SCI, SPI,
  or A/D either (writing SCDR, SPDR, or ADCTL there changes no flag).

In every mode but Briefcase, ports B and C are the external bus, as in the 68HC11's expanded mode and in Wookie:
PORTB, PORTC, and PORTCL read 0, even right after a write, and the display does not change. DDRC and PIOC still read
back what was written, and the other registers work as in Briefcase mode (`tests/Hc11Golden/probes/P_ports_*`).

#### Processor modes

| Mode | Memory | Program starts at |
|:--|:--|:--|
| Full Memory | all 64 KB | the first instruction |
| Briefcase | $0000-$01FF, $1000-$103F, $C000-$FFFF | the first instruction |
| Rug Warrior Bootstrap | $0000-$01FF, $1000-$103F, $8000-$FFFF | $0000 |
| Rug Warrior Expanded | $0000-$01FF, $1000-$103F, $8000-$FFFF | the first instruction |

The Rug Warrior modes are for the Rug Warrior robot board, a 68HC11 with 32 KB of external RAM at $8000-$FFFF. In
Bootstrap mode, as in the 68HC11's special bootstrap mode (where a program loaded into internal RAM runs from $0000),
the program starts at $0000, so it must be placed there. The memory maps and start addresses are the ones Wookie
uses.

Loading a program presets the vectors as Wookie does. In every mode, $FFFE holds the program's start address
($C000 in Rug Warrior Bootstrap mode). In Briefcase mode, each interrupt vector from $FFDA to $FFF6 points to a 3-byte
pseudo-vector in RAM ($00CA-$00F4), where a program puts a JMP to its routine. In Rug Warrior Bootstrap mode, as in the
68HC11's bootstrap mode, the CPU reads its vectors from $BFC0-$BFFF, and $BFDA-$BFF6 point to the same pseudo-vectors.
In Full Memory and Rug Warrior Expanded modes the interrupt vectors are not set (WookieQuirks.md, "Interrupt vectors
in each mode").

#### Illegal opcodes

An illegal opcode, including a fetch from memory the program never wrote, follows the Reference Manual (section 5.6.2)
when the program has set the illegal opcode vector at $FFF8: the registers are stacked with the address of the illegal
opcode as the return address, I is set, and execution continues at the vector. When the vector is not set, the
simulation stops with "Illegal opcode fetched at xxxx" and PC on the illegal opcode. Wookie always stops with the
message and does not use the vector.

### Help

- **Help tab**: "Using uCSim", a guide to the app (getting started, writing a program, addressing modes, assembler messages, Step,
  Back, Run, and Reset, breakpoints, the run-time errors, the panels, processor modes and the memory map, I/O,
  interrupts, the differences from Wookie, the Number Converter, cycles and timing, files, shortcuts, and the
  exercise checker); the assembler directives (ORG, EQU, FCB, FDB, FCC, RMB, BSZ, ZMB, FILL, END, OPT, PAGE, NAM, TTL,
  SPC); then every 68HC11 instruction with its operation, flag effects, and each addressing mode's syntax, opcode,
  bytes, and cycles; search by name or by words ("stack", "branch if", "directive"). All text is written for this
  project from the Freescale reference documents.
- **Explain** (under the List View): opens the Help entry for the next instruction while stepping.
- **Assembler messages** say what is wrong and, where it can tell, what to do. Each message appears under its line
  in the List View, and the first error is also in the status bar; double-clicking a message selects its line in
  the Source tab. Examples:
  - a mistyped mnemonic or directive: `LDDA` gives "Did you mean LDAA?", `ORGG` gives "Did you mean ORG?";
  - a mnemonic in column 1: "LDAA is in column 1, so it is read as a label ...; start the line with a tab";
  - an undefined label that differs from a defined one in case or by a typo: "Did you mean ONES? Labels are
    case-sensitive";
  - a duplicate label names the line that defined it first.
- **Warnings** for programs Wookie assembles without comment but that probably do not do what was meant: a space
  that ends the operand early (`LDAA # 5`, `LDAA COUNT + 1`), code or data that overwrites earlier bytes (two ORG
  lines that overlap), a value that does not fit in 16 bits, division by zero, a negative RMB/BSZ/ZMB/FILL count,
  and bytes that pass $FFFF.

### Exercise checker

The **Check Exercise** tab checks a program against an exercise described in a **exercise file** (JSON) and reports what passes.
It does not grade: there are no points or scores. Every result says that passing the checks does not mean an exercise is
complete or correct, and shows the exercise file's `notChecked` text (what the exercise requires that the file does not
check). No exercise is built into uCSim; the program supplies general checks, and each exercise file turns on the ones it
needs.

An exercise is for one processor, named by its `processor` field: `hc11` (the 68HC11, also when the field is missing),
`avr` (the ATmega328P), `rv32imc` (the ESP32-C3), or `cortex-m0plus` (the RP2040). The app checks it with that processor chosen in the toolbar, and otherwise says which one to
choose. For the ATmega328P, a program ends when main returns or at a loop that nothing interrupts, where the table below
says STOP; `set` changes `.byte`, `.word`, `.space`, `.ascii`, `.equ`, `NAME =`, and `#define` lines; outputs can be
`@R0` to `@R31`, `@X`, `@Y`, `@Z`, `@SP`, and `@SREG`; a value of two bytes has its low byte first in memory; the header
is the leading `;`, `//`, or `/* */` comments; and a subroutine starts at its label, which `orgPattern` matches, and ends
at the next `.global` or section, or at the line `endPattern` matches, with RET counted for RTS. `maxStop` and
`insDesOnlyInSubroutine` are the 68HC11's alone, and an error in an exercise for another processor.

The Check Exercise tab has three parts:

- **Check my program**: checks the program in the Source tab against the chosen exercise. Each check shows pass or
  not passed, the details, and the exercise file's hint for a check that did not pass. Each test case shows expected and
  actual values.
- **Exercise file**: an editor for the open exercise file next to the full format reference. **New exercise** puts a starter exercise
  in the editor, **Apply** uses the edited text, and **Save exercise file...** saves it. Anyone can add test cases
  here.
- **Check many programs**: checks a .zip of programs (every .asm, .S, and .s file inside; for example, all submissions downloaded
  from a learning management system) or several assembly files, and lists checks passed, cases passed, and the checks not passed for each program. Select a program to see
  its full report. An optional reference solution supplies the expected outputs for cases without expected values
  (random cases); the random seed (default 1) gives every program the same random values. When a file name has the
  form `name_..._file.asm`, the part before the first `_` is shown as the submitter's name. **Save results
  (.csv)...** and **Save all reports (.zip)...** save the results.

#### Complete and shared exercise files

An exercise file can check more than its author wants to share (for example hidden test cases). Keep a complete file
for checking and give others a separate, shorter file.

#### Loading an exercise file

1. **Open exercise file...** on the Check Exercise tab. The app remembers the file for the next start (the browser version
   keeps it in the browser's local storage; the desktop version in the user's application-data folder).
2. Browser version: a file named `exercises.json` next to `index.html` on the web site that hosts the app loads at start.
   Put an exercise file there, so users do not need to open anything.
3. Desktop version: a file named `exercises.json` next to the program loads at start.

An exercise's `detect` pattern selects it automatically, for example from a header line "* Largest value".

##### The example exercise file

- `tests/Hc11Programs/examples.json`: two example exercises, "Largest value in a table" and "Count the one bits with a subroutine",
  that use most fields. Their reference programs are `tests/Hc11Programs/largest.asm` and `tests/Hc11Programs/bitcount.asm`.

#### General checks

Each runs only when the exercise file sets its field. The format reference in the app (and `src/UBoardSim.Ucsim/Checking/ExerciseFileFormat.cs`)
describes every field.

| Check | Exercise file fields | How it is decided |
|:--|:--|:--|
| Assembler errors and warnings | (always) | any message from the assembler |
| Results | `outputs`, `cases` | each test case is run to STOP and the outputs (registers such as `@A`, `@D`, `@CCR`, or memory at labels) are compared with the expected values |
| Simulator errors | `cases` | any run-time error, or no STOP, in a results test case |
| Inputs changed | `inputs` | the input bytes after STOP differ from before |
| Stack balanced | `stackBalanced` | SP back at its LDS value at STOP |
| Header fields | `header.fields` | each field's regular expression must match a line of the leading comment block |
| Description, pseudocode | `header.requireDescription`, `requirePseudocode`, headings, minimum words or lines | text under the heading in the header |
| Pseudocode constructs | `header.forbiddenInPseudocode` | regular expressions that must not match a pseudocode line |
| Comments | `minCommentPercent`, `countGroupComments` | share of instructions with a comment; with `countGroupComments`, a comment on the adjacent instruction line also counts |
| Branch labels | `branchLabelPattern` | every branch or JMP target must match; JSR and BSR targets are exempt |
| Forbidden or required instructions | `forbiddenMnemonics`, `requiredMnemonics` | mnemonics used in the program |
| STOP count | `maxStop` | at least one and at most this many |
| Hard-coded addresses | `noHardcodedAddresses` | a number as a direct or extended operand (`LDAA $B000`), or a number of $0100 or more loaded into X or Y |
| Required lines | `requiredLines` | regular expressions that must match a line (for example a template's data section) |
| Subroutine | `subroutine` | number of RTS in the subroutine section; reads or writes of main-program labels by subroutine instructions; writes outside the stack (`noStaticVariables`); INS and DES outside the subroutine |

A misspelled field name in an exercise file is reported as an error, so a typo does not silently turn a check off.

### Strict Motorola syntax

No single official assembler syntax exists for the 68HC11: Motorola's Reference Manual defines mnemonics and
operand forms, and each assembler chose its own field rules. The **Strict Motorola syntax** switch (and `--strict`
on the command line) adds two checks:

1. Only mnemonics from the Motorola 68HC11 instruction set. The alternate mnemonics (CMPD, CMPX, CMPY, LDA,
   LDB, STA, STB) are errors that name the official mnemonic.
2. No spaces inside an operand field, because the Motorola AS11 assembler separates fields with whitespace.
   `FCB 0, 1, 5` is an error; write `FCB 0,1,5`.

With the switch off, uCSim also accepts those alternate mnemonics and spaces after the commas in FCB and FDB
lists (`FCB 3, 9, 27`). The switch changes only how the assembler reads the source; it does not change how
instructions run. With Wookie behavior it also makes commas between bit-instruction operands (`BSET $10,$80`) an
error rather than Wookie's bytes and a warning; with the Motorola spec they are always an error.

### STOP and the S bit

On a 68HC11, reset sets the S bit of the CCR, and STOP does nothing while S is set; a program clears S (TPA,
ANDA #$7F, TAP) before STOP can stop the clock. The labs end every program with STOP, so uCSim's **STOP ends the
program** setting is on by default: STOP halts the simulation whatever S holds, and reset leaves S clear
(CCR = $50), as Wookie does. With it off, uCSim follows the chip in either behavior: reset gives CCR = $D0, a STOP
with S set does nothing and the program runs on, and the status line names the first STOP that did so. The exercise
checker always runs with STOP ending the program.

### Where the behavior comes from

- **Opcodes, lengths, cycles, and flag effects** are generated (`tools/hc11_opcodes/gen_opcodes.py`) from Table 1 of the
  Freescale *M68HC11E Series Programming Reference Guide* (M68HC11ERG Rev. 2.1).
- **Assembler syntax** follows the *Motorola Freeware 8-Bit Cross Assemblers User's Manual* (AS11): fields
  separated by whitespace, `*` comment lines, case-sensitive labels, `$` `%` `@` `'` constants, space-separated
  bit-instruction operands, and the directives BSZ, EQU, FCB, FCC, FDB, FILL, ORG, RMB, and ZMB, plus END as Wookie accepts it. Where Wookie 2.3.6 behaves differently, uCSim follows Wookie (see "Checked by
  running Wookie" below).
- **Alternate mnemonics**: LDA, LDB, STA, STB, CMPD, CMPX, CMPY, ORA, ORB, LDAD, and STAD, the set Wookie 2.3.6
  accepts.
- **Messages**: messages Wookie shows use Wookie's wording ("Unrecognized Mnemonic", "Symbol undefined",
  "Phasing Error" for a label defined twice, "DID NOT ASSEMBLE!!!", "Errors encountered", and the five run-time
  errors). All other messages are uCSim's own wording.
- **Simulator behavior** (processor modes, run-time errors, Stack window labels, breakpoints, port windows, IRQ)
  follows what Wookie 2.3.6 did with test programs.
- Nothing was taken from the Wookie program file, and no code from Wookie, AS11, or any other simulator is used.
  Wookie was used only as a black box: test programs were assembled and run in it, and its listings, S-records,
  windows, and messages were compared with uCSim's.

### The processor interface

`UBoardSim.Ucsim.Processors.IProcessor` is what the app, the exercise checker, and `ucsim --processor` use of a
processor, so a second processor needs an adapter, not changes to the app:

- assembling (`Assemble` gives an `AssembledProgram` of `ProgramLine`s with their messages, the coloring's fields, and
  what the checker needs: the official mnemonic, a branch's target label, calls, and addresses written as numbers),
  the List View's rows (`Listing`), the listing and object files, and the mode's memory map;
- loading, `Step`, `Run`, `StepBack`, instruction and register or variable breakpoints, and the interrupt lines;
- the registers as `ProcessorRegister`s (name, short name, width, role, and the flags register's named bits), memory
  in one or more `MemorySpace`s (the 68HC11 has one; the AVR will have data and program spaces, the program space
  counting words), Variable Watch, and the stack;
- `SaveState` and `RestoreState`;
- the instruction reference (`IInstructionReference`: the Help tab's entries, the Source editor's tips, and the line
  under the List View) and the explanation of the last step;
- the modes and on or off options Settings shows, and the panels of the processor's peripherals;
- the debug target: `Execution` (`CoreExecutionControl`, halting before an instruction, as GDB's breakpoints do) and
  the core family's `I<Prefix>DebugTarget`.

`ProcessorCatalog` lists the processors in the selector's order and makes the available ones. `Hc11Processor` is the
68HC11's adapter over `Hc11Assembler` and `UBoardSim.Mc68hc11`'s `Simulator`.

### Verification

- `Hc11WookieGoldenTests` and `Hc11WookieQuirkTests` (see [Tests](#tests)), plus `Hc11FeatureTests` and
  `UcsimTests`. The feature tests cover every table entry round-tripped through the assembler, flag effects checked against
  the Freescale table for every opcode from 200 random states each, the example programs, strict mode, each Wookie
  run-time error, and the exercise checker: each example reference program passes every check of its exercise, and
  faulty variants made from them (MUL, a wrong branch label, a changed input, a hard-coded address, two STOPs, a
  missing header field, goto in the pseudocode, a changed data line, a signed compare, a missing CMPA, an assembler
  error, a subroutine reading main-program data, a subroutine writing a variable, an 8-bit index with ABX, a byte
  left on the stack, two RTS, INS and DES in the main program, no JSR) each fail the intended check. Checking many
  programs is tested on a .zip (names, a Latin-1 file, the CSV, and the reports .zip).
- `tools/hc11_opcodes/difftest.py`: runs every opcode from random states through this CPU and through the independent
  Python emulator `m68hc11` (PyPI, Apache-2.0) and compares registers, flags, memory writes, and cycles.
  In 12,200 cases there were 4 kinds of disagreement, and in each the Freescale Reference Manual
  (M68HC11RM Rev. 6.1) supports this implementation:
  LDY/STY extended take 6 cycles; RTI cannot set the X bit; FDIV overflow gives quotient $FFFF.
- `tests/UBoardSim.Ucsim.App.Tests` runs the main window without a screen: it assembles a program, steps it to STOP,
  steps back, shows help and the number converter, and checks a program against an exercise file. The desktop and
  browser builds compile.

### Wookie behavior and Motorola spec

Wookie 2.3.6 disagrees with the Motorola reference manual in a few places: some condition-code results (TAB, TBA,
EOR, the right shifts, BCLR, SBC), DAA on values that are not BCD sums, ASR n,Y, some cycle counts, 16-bit reads of
TCNT, the timer flags after reset, its stack checks, and how it reads two kinds of source lines. uCSim has two
behaviors:

- **Motorola spec** (the default): the results the Motorola manual gives.
- **Wookie behavior**: the same results as Wookie, so a program gives the same answer in uCSim as in Wookie.

The app uses Motorola spec and does not offer the choice: the Behavior setting is hidden, and a Behavior saved by an
earlier version is ignored. To offer it again in Settings, make `BehaviorChoiceVisible` in
`src/UBoardSim.Ucsim.App/ViewModels/MainViewModel.cs` return true. On the command line, `--wookie` selects Wookie behavior.
The quirk tests run each program with both behaviors, and so do the Wookie golden tests: with Wookie behavior every
golden must give Wookie's results, and with Motorola spec it must give them too except where the golden's `.spec` file
gives the Motorola documents' result instead. Each `.spec` file names the quirks that explain it, so a program differs
from Wookie in the default behavior only where a documented quirk says it should.

`tools/measurements/wookie/WookieQuirks.md` lists every difference, and `tests/Hc11Quirks` has a short program with notes for each one that
shows it in Wookie.

### Differences from Wookie

Deliberate:

- Where Wookie disagrees with the Motorola manual, uCSim follows the manual (see "Wookie behavior and Motorola
  spec" and WookieQuirks.md). For example, MUL takes 10 cycles (Wookie: 11), TAB and TBA clear N and Z when the value
  calls for it, and TFLG1 and TFLG2 are $00 after reset.
- Variable Watch shows every element of an FCB or FDB table (up to 8 rows), one byte or one word per row. Wookie
  splits a list only where a comma is followed by a space, so `TABLE FCB 23,7,91,42,64` is one row holding $17, and
  `FCB 23, 7, 91` becomes 2-byte rows that combine separate bytes ($1707, $5B). RMB rows are the same as Wookie's.
- Panels are arranged in columns in one window instead of separate floating windows, so the layout works on a tablet
  and can be rearranged; uCSim saves the layout and the other settings automatically instead of with Wookie's
  Window menu.
- Variable Watch values are edited in place instead of in Wookie's Modify dialog, and each row has its own Delete
  button.
- The Memory panel fades bytes that have never been written, to make "Reading from uninitialized memory" errors
  easier to understand.
- uCSim warns about expressions that Wookie evaluates silently in a surprising way (`3*4` is 3, `(2+3)*4` is 0,
  `0x1F` is 0) and about immediate or direct values that do not fit; in strict mode these are errors. It also warns
  about the other mistakes listed under "Help" above, and adds suggestions to Wookie's error messages.
- Bit-instruction operands separated by commas (`BSET $10,$80`) are an error, with a message that says to use
  spaces. Wookie reads the line as an indexed instruction with a different mask. With Wookie behavior, uCSim
  produces Wookie's bytes and a warning instead, unless strict syntax is on (WookieQuirks.md).
- An illegal opcode takes the illegal opcode trap when the program sets its vector (see "Illegal opcodes"); Wookie
  ignores the vector. Without the vector, PC stays on the opcode; Wookie moves PC past it.
- Messages Wookie does not have use uCSim's own wording.
- The 14-segment characters are uCSim's own drawings. Wookie shows `&` for `@` and `@` for `&`; uCSim shows each
  as itself.
- **Reset** reloads the program into memory (restoring FCB data the program may have changed) and resets the CPU.
- **Where the program starts**: Reset sets PC from the reset vector at $FFFE-$FFFF, as the 68HC11 does at power-on
  or reset, and so does Assemble. After Assemble, Wookie (and uCSim's Wookie behavior) sets PC to the first
  instruction in the source (the first line that is not a directive such as ORG, FCB, or RMB). Loading presets $FFFE
  to the first instruction, so the two agree unless the program sets the reset vector itself (ORG $FFFE / FDB START).
  See WookieQuirks.md. In Rug Warrior Bootstrap mode the program starts at $0000.
- In Briefcase mode, program bytes at unmapped addresses are not loaded, and the status bar says so.

Wookie behavior not reproduced (rare cases):

- Wookie adds an empty listing line when a carriage return and line feed straddle a 4,096-byte block of the source
  file, so its listing line numbers are one higher from there on. The addresses and bytes are the same.
- Wookie does not end a line at a carriage return by itself (some editors leave CR CR LF line ends); it reads the
  next line as part of that one. uCSim ends a line at each carriage return.
- In Rug Warrior Bootstrap mode, Wookie's XIRQ vector ($BFF4) holds $F16C instead of $00F1, and the bytes of
  $BF00-$BFFF it does not set hold leftover text that reads without an error (WookieQuirks.md).

Not implemented: output-compare pin actions (Wookie does not change the pins either), and printing (uCSim saves the
source and the listing, which any editor can print).

### Checked by running Wookie

Wookie 2.3.6 was run under Wine with about 200 test programs (the Wookie golden tests and the probes; `tools/measurements/wookie/goldens/README.md` says how), and uCSim
was changed to match it:

- **Listing and S-records**: the same listing layout (29-column prefix, source kept as typed, symbol table,
  "DID NOT ASSEMBLE!!!" and "N Error(s) encountered"), CRLF line ends, and S1 records of 32 bytes followed by
  `S9030000FC`. On 68 assembler test files, uCSim's addresses, bytes, and S-records agree with Wookie's, and
  uCSim reports a message on every line where Wookie reports one (the Wookie assembler golden tests).
- **Instructions**: about 3,900 one-instruction test cases plus 22 programs that run an instruction on all 256
  operand values give the same registers, flags, memory, and cycles as Wookie (the Wookie instruction golden tests).
- **Comments**: a `*` or `;` where the mnemonic would start (after a tab, spaces, or a label) begins a comment; a label
  before it is defined at the address of the next instruction (golden tests P15 and P16).
- **Expressions**: + - / % & | ^ evaluated left to right, with a leading unary minus. Evaluation stops at `*`, `(`,
  `<`, `>`, or `~`, and a missing operand counts as 0 (`LDAA` assembles as `96 00`).
- **Directives**: END does not stop assembly; NAM, TTL, SPC, and OPT are ignored; an FCB value over 255 is an
  error; an EQU with a forward reference is an error.
- **PAGE** starts a new listing page: the PAGE line is replaced by a form feed, the file name, 35 spaces, and
  `page   2` (3, ...); a label on the PAGE line is defined.
- **Errors in the program**: a branch out of range assembles as `$FE`; an index offset outside 0-255 is an error; a
  label on a line with an unrecognized mnemonic is not defined.
- **Registers at reset**: A, B, X, Y, SP = 0, CCR = $50 (X and I set), PC = the program start (CCR = $D0 with
  **STOP ends the program** off).
- **STOP**: the simulation halts with PC on the STOP instruction (see [STOP and the S bit](#stop-and-the-s-bit)).
- **Run-time errors** read "Instruction at c002: Reading from uninitialized memory at b000." The faulting
  instruction completes (an uninitialized byte reads as 0) and PC moves past it.
- **Keypad**: rows, columns, the DDRC rule, and momentary keys (`tools/measurements/wookie/T16b_keypad_rows.asm`).
- **I/O**: the port, timer, display, and Full Memory behavior described under "I/O behavior" above.
- **Variable Watch** buttons (Add, Modify, Delete, Base), **Register Watch** Modify, the **pulse accumulator** (PA7
  edges counted in PACNT), and the RTI interrupt rate (64 RTI interrupts in 8 timer overflows, as the manual gives).
- **Variable Watch** rows (uCSim keeps Wookie's RMB rows; its FCB and FDB rows differ on purpose), the **Rug Warrior** memory maps and start addresses, the display's character set, and the
  Memory window's Show ASCII column.

## Measured on real boards

Where the datasheet leaves behavior undefined, the sketch `tests/Sketches/HardwareProbe` measured it on one Arduino Uno
and one Arduino Mega 2560 with nothing connected, and the simulator follows the measurement. One chip of each was
measured, so other chips may differ.

| Behavior | Uno (ATmega328P) | Mega (ATmega2560) | The simulator |
|---|---|---|---|
| Changing ACIS1:0 | Sets no ACI | Sets no ACI | Sets no ACI |
| Setting ACD | ACO reads 0; with ACO 1 before, a falling edge (ACI in toggle and falling modes) | The same | The same |
| Clearing ACD | With the inputs giving 1, a rising edge (ACI in toggle and rising modes) | The same | The same |
| LPM from the application section into the locked boot loader section (lock bits 0x0F) | Not measured: this Uno's lock bits were 0xFF | 0x01 for every byte | 0x01, on both chips |
| Lock byte read with BLBSET | 0xFF | 0xCF for lock bits 0x0F: the unused bits 7:6 read 1 | Bits 7:6 read 1 |
| Bandgap conversions after AVCC to 1.1 V | Rise from 210 to 1023 over 5.1 ms | Rise from 208 to 1023 over 4.4 ms | The AREF capacitor discharges toward 0 V with τ = 3.3 ms (Uno) or 2.8 ms (Mega) until it reaches 1.1 V (`ArefCapacitor`), within 25 counts of the boards |
| Bandgap conversions after 1.1 V to AVCC | Settle within 0.7 ms | Settle within 0.6 ms | The capacitor charges toward AVCC with τ = 0.25 ms (Uno) or 0.24 ms (Mega) |
| Differential ADC0 - ADC0 at 10x, from the first conversion after leaving a single-ended input at 1023 | Not on the ATmega328P | -2 to 0 throughout, the same before and after 125 µs | The exact result, 0 |

The Nano and the Fio use an ideal reference: their AREF pins were not measured. The capacitor's charge from below an
internal reference (such as 1.1 V to 2.56 V on the Mega) was not measured; the simulator uses the AVCC time constant.

## Layout

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Avr/` | The AVR core: the CPU (`AvrCpu`), the instruction decoder and executor (`AvrInstruction`), interrupt entry (`AvrInterrupt`), the assembler (`AvrAssembler`) with its expression evaluator and instruction set, the disassembler (`AvrDisassembler`), and the Intel HEX reader and writer (`IntelHex`). It knows no chip and no board |
| `src/UBoardSim.Core/Peripherals/` | The GPIO ports (`AvrIoPort`, with the register addresses of each port in `AvrPortConfigs`), the timer/counters (`AvrTimer`, with Timer0, Timer1, and Timer2 in `AvrTimerConfigs`), SPI (`AvrSpi`), the USART (`AvrUsart`), the ADC (`AvrAdc`), the analog comparator (`AvrAnalogComparator`), the TWI (`AvrTwi`), sleep and PRR (`AvrPowerManagement`), MCUCR
| `src/UBoardSim.Core/Peripherals/Xt/` | The peripherals of the chips with the AVRxt core (megaAVR 0-series), each a class placed at a base address: what they share (`XtSystem`, `XtDataSpace`, `XtProtection`, `XtInterrupts`, `XtClock`, `XtEvents`), pins and their routes (`XtPort`, `XtPin`, `XtSignal`), timers (`XtTca`, `XtTcb`, `XtRtc`, `XtWatchdog`), serial interfaces (`XtUsart`, `XtSpi`, `XtTwi`), analog (`XtAdc`, `XtComparator`, `XtVref`, `XtBod`), logic (`XtCcl`), and memories (`XtNvm`, `XtFuses`, `XtCrc`) |
(`AvrMcuControl`), self-programming (`AvrSelfProgramming`), the fuses (`AvrFuses`), the EEPROM (`AvrEeprom`), the watchdog (`AvrWatchdog`), and the clock prescaler (`AvrClock`) |
| `src/UBoardSim.Core/Devices/` | Each AVR chip's register, bit, and interrupt vector names, from avr-libc's headers (`tools/gen_avr_device_names.py`), which `AvrChipConfig.DeviceNames` reads |
| `src/UBoardSim.Core/Boards/` | The board base class (`AvrBoard`: the chip with its peripherals, reset, the brown-out detector, and the run loop), the chip descriptions (`AvrChipConfig`, with the ATmega328P and ATmega2560 in `AvrChipConfigs`), the Arduino Uno (`ArduinoUno`), Mega 2560 (`ArduinoMega2560`), Nano (`ArduinoNano`), and Fio (`ArduinoFio`) with their pin maps, the bare ATmega328P (`Atmega328pChip`), and the AVR side of the board connections (`AvrDigitalPin`, `AvrSpiBus`, `AvrI2cBus`); the chips with the AVRxt core (`XtChip`, `Atmega4809`), and the Arduino Nano Every (`ArduinoNanoEvery`, with its header pins in `XtBoardPin`) |
| `src/UBoardSim.Components/Wiring/` | The board connections that parts are wired to (`IBoard`, `IDigitalPin`, `ISpiBus`, `II2cBus`) and logic signals between parts (`DigitalSignal`). No dependencies. |
| `src/UBoardSim.Components/Parts/` | The parts: `MatrixKeypad`, `Cd4015`, `Cd4511`, `SevenSegmentDisplay`, `Led`, `St7789Display`, `SerialTerminal` and `ByteSerialConnection` (a USB serial port's whole bytes), both `ISerialConnection` for the Serial Monitor, `SpiMaster`, `I2cMaster`, `Stk500v2Programmer`, `StaticRam`, `Vl53l1x`, `Lsm6dsox`, `Bme280`, `Max17048`, and `Drv2605` |
| `src/UBoardSim.Circuit/Boards/` | The Raspberry Pi Pico and Pico 2 around their chips (`PicoBoard`: the LED, BOOTSEL, USB, UART0's console, the pads' drive and the pins driven from outside), shared by the Pico window and the breadboard, and the part types of the Raspberry Pi and ESP32 boards (`PicoParts`, `EspParts`); the Nano Every's part (`XtParts`) |
| `src/UBoardSim.Circuit/Analog/` | The analog IC catalog (`AnalogCatalog`: timers, comparators, op-amps, Darlington arrays, regulators); `CircuitSimulation.Analog.cs` builds them in the circuit |
| `src/UBoardSim.Circuit/Chips/` | The logic chip catalog (`ChipCatalog`: each chip's pins, family, and behavior) and the behaviors (`LogicChip`, with gates, flip-flops, counters, decoders, selectors, buffers, registers, and switches in `Behaviors.cs`); `ChipBinding` connects a chip's pins to the circuit |
| `src/UBoardSim.Circuit/` | The design side of the app: a project file of parts and wires (`Project`), the kinds of parts with their pins (`PartDefinition`, with the breadboards and the Tic-Tac-Toe build's parts in `PartLibrary`), the nets a design makes (`Netlist`: breadboard strips, legs in holes, and wires), and the boards a design can hold (`BoardKinds`), a design running (`CircuitSimulation`: each net a node of a nodal-analysis network (`ElectricalNetwork`) of board pins, chip outputs, resistors, LEDs, keys, capacitors (stepped through time), and op-amp outputs; each input reads its node through its logic family's thresholds) |
| `src/UBoardSim.App/` | The app's user interface (Avalonia): the main view (`MainView`: menus, parts list, settings, Serial Monitor, messages, and nets), the breadboard view (`BreadboardCanvas`, with each part's drawing in `PartArt` and the running design's LEDs, digits, and screens in `RunState`), the schematic view (`SchematicCanvas`, laid out by `SchematicLayout`), undo (`EditHistory`), and the real-time loop (`SimulationRunner`) |
| `src/UBoardSim.Desktop/` | The desktop app (Windows, macOS, Linux) |
| `src/UBoardSim.Browser/` | The browser app (WebAssembly), and the address options that open a design |
| `src/UBoardSim.Core/Debugging/` | The debugger (`AvrDebugger`): breakpoints, data watches, and stepping; the GDB server (`GdbServer`) and its protocol for every chip (`MultiCoreGdbStub`), with what is particular to the AVR (`AvrGdbStub`), the RP2040 and RP2350 (`ArmGdbStub`), the ESP32, ESP32-S2, and ESP32-S3 (`XtensaGdbStub`, with `XtensaGdbRegisters`), and the ESP32-C3 and ESP32-C6 (`RiscVGdbStub`) |
| `src/UBoardSim.Debug/` | A debugger's control of a multicore chip (`CoreExecutionControl`): breakpoints, watchpoints, single steps of one core, and halts, for the Arm, Xtensa, and RISC-V chips. No dependencies. |
| `tests/UBoardSim.App.Tests/` | Tests of the app's user interface, run without a screen (Avalonia's headless platform) |
| `tests/Projects/` | Project files: the Tic-Tac-Toe build (`tic-tac-toe.ubsim`) and the digital electronics lab builds (`lab1-555-clock.ubsim` to `lab8-h-bridge.ubsim`), also the app's examples |
| `tests/UBoardSim.Tests/` | The test suite (xUnit; Visual Studio Test Explorer), ported from the avr8js tests with the avr8js test names, and the small assembler that the tests use to build test programs (`TestAssembler.cs`) |
| `tests/AssemblerGolden/` | Assembly programs with the bytes GNU as made from them (`.hex`) and the lines on which it warned (`.warnings`) |
| `tests/DisassemblerGolden/` | avr-objdump's text for every 16-bit opcode (`opcodes.txt.gz`) and for each HEX file of the tests (`.lst`) |
| `tools/gen_disassembler_golden.py` | Writes `tests/DisassemblerGolden` with avr-objdump |
| `tools/gen_xtensa_gdb_registers.py` | Writes `src/UBoardSim.Core/Debugging/XtensaGdbRegisters.cs` from Espressif's GDB for each chip |
| `src/UBoardSim.Rp2040/` | The RP2040 chip (`Rp2040Chip`: the two cores, ROM and UF2 loading, and the run loop), its address map (`Rp2040Bus`), and the peripheral models (`Peripherals/`), including those the RP2350 uses too (`PeripheralSet`: `Pwm`, `Adc`, `Spi`, `I2c`, `Dma`, `Pio`, and `Usb.cs` with the USB controller and the computer on the cable) |
| `src/UBoardSim.Rp2350/` | The RP2350 chip (`Rp2350Chip`: the two Arm cores and the two RISC-V cores, ROM and UF2 loading, and the run loop), its address map (`Rp2350Bus`, with `Hazard3Bus` for the RISC-V cores), its coprocessors (`Coprocessors.cs`), and the peripheral models (`Peripherals/`, with `RegisterTables.cs` generated from pico-sdk's register definitions). It uses the RP2040's UART and flash models. |
| `src/UBoardSim.Arm/` | The Arm Cortex-M0+ core (`CortexM0Plus`, with execution in `CortexM0Plus.Execute.cs`), the Cortex-M33 core (`CortexM33`, with the 16-bit, 32-bit, and floating-point instructions in `CortexM33.Thumb16.cs`, `CortexM33.Thumb32.cs`, and `CortexM33.Fpu.cs`), the bus the chip provides (`IArmBus`), the coprocessors it attaches to a Cortex-M33 (`IArmCoprocessor`), and a debugger's view of a chip (`IArmDebugTarget`). Depends on `UBoardSim.Debug`. |
| `src/UBoardSim.Xtensa/` | The Xtensa LX7 core of the ESP32-S3 (`XtensaCpu`, with execution in `XtensaCpu.Execute.cs`, floating point in `XtensaCpu.Float.cs` and `XtensaCpu.FloatSteps.cs`, and the vector extension in `XtensaCpu.Pie.cs` with its encodings in `XtensaPie.cs`), the decoder (`XtensaDecoder`, `XtensaInstruction`), the disassembler (`XtensaDisassembler`), the bus the chip provides (`IXtensaBus`), and a debugger's view of a chip (`IXtensaDebugTarget`, with `XtensaWatchingBus` for watchpoints). Depends on `UBoardSim.Debug`. |
| `src/UBoardSim.Esp32/` | The ESP32-S3 chip (`Esp32S3`: the two cores, ROM loading, and the run loop), its memory map (`Esp32S3Bus`) and DMA data movement (`Esp32S3Dma.cs`), the peripheral table (`Esp32S3Peripherals`), the peripheral models (`Peripherals/`), the ESP32-S2 chip, memory map, and peripheral table (`Esp32S2`, `Esp32S2Bus`, `Esp32S2Peripherals`), the USB cable and host (`Usb/`), the classic ESP32 (`Classic/`), the Feather ESP32-S3 TFT board and its CircuitPython setup, the Arduino Nano ESP32 board (`Boards/ArduinoNanoEsp32`), and the MKS DLC32 V2.1 board (`Boards/`), the firmware download and cache and the program loaders and symbol tables (`Firmware/`), the Wi-Fi bridge between a program and a simulated network (the computer that joins a program's access point, the access point a program joins, and the ports forwarded to the board) (`Network/`), the FAT file system (`Storage/`), the ELF reader for the ROM (`ElfImage`), and the ESP32-C3 (`C3/`: the chip `Esp32C3` with its run loop, its memory map `Esp32C3Bus` and address constants `Esp32C3MemoryMap`, its peripheral table `Esp32C3Peripherals`, and its own blocks in `Esp32C3Blocks.cs`: the interrupt matrix and controller, SYSTEM, the cache controller, SYSCON, and the core's CSRs), with the XIAO ESP32C3 board in `Boards/XiaoEsp32C3`, and the ESP32-C6 (`C6/`: the chip `Esp32C6` with its run loop, its memory map `Esp32C6Bus` and address constants `Esp32C6MemoryMap`, its peripheral table `Esp32C6Peripherals`, the low-power blocks `Esp32C6LowPower`, the LP core and its bus in `Esp32C6LpCore.cs`, and its own blocks in `Esp32C6Blocks.cs`: the interrupt controller, CLINT, INTPRI, PCR, the cache controller, the UART and SPI memory adapters, the analog I2C master, and the core's CSRs), with the XIAO ESP32C6 and ESP32-C6-DevKitC-1 boards in `Boards/Esp32C6Board`, `Boards/XiaoEsp32C6`, and `Boards/Esp32C6DevKitC1` |
| `src/UBoardSim.Bluetooth.Mac/`, `src/UBoardSim.Bluetooth.Windows/` | The computer's own Bluetooth, through which phones reach a board; the desktop app uses the one for its system |
| `firmware/circuitpython/` | The unmodified CircuitPython 10.3.2 image for the Feather ESP32-S3 TFT, which the app ships and runs |
| `tests/CircuitPythonLibraries/` | Unmodified Adafruit CircuitPython libraries for the sensor tests |
| `tests/Esp32Golden/` | The console output of ESP-IDF's hello_world booting on the ESP32-S3, which esp32sim also gives, and on the ESP32-C3 (esp32sim's ESP-IDF 5.5.4 build) |
| `tests/XtensaGolden/` | xtensa-esp32s3-elf-objdump's text for every 16-bit encoding and a sample of the 24-bit encodings (`instructions.txt.gz`) |
| `tests/XtensaPrograms/` | Xtensa test programs: a C program (`core_test.c`) with its start-up code (`start.S`), an assembly program of checks (`system_test.S`), the linker script, the RAM images built from them (`.bin`), and their expected output (`.expected`) |
| `tests/ArmPrograms/` | Cortex-M0+ and Cortex-M33 test programs: C programs (`core_test.c` for both cores, `float_test.c` for the Cortex-M33, `dcp_test.c` with pico-sdk's canned sequences in `dcp_ops.S` for the RP2350's double-precision coprocessor) with their start-up code (`start.S`) and run-time helpers (`aeabi.c`), assembly programs of checks (`system_test.S` for the Cortex-M0+, `system_test_m33.S` for the Cortex-M33), the linker script, the RAM images built from them (`.bin`), and their expected output (`.expected`) |
| `tools/generate_rp2350_registers.py` | Generates `src/UBoardSim.Rp2350/Peripherals/RegisterTables.cs` from pico-sdk's RP2350 register headers |
| `tools/build_arm_programs.sh` | Builds `tests/ArmPrograms` with clang and ld.lld, and the C programs for the build computer to make their expected output |
| `src/UBoardSim.RiscV/` | The RV32 core for the ESP32-C3, ESP32-C6, and the RP2350's Hazard3 cores (`RiscVCpu`, with execution in `RiscVCpu.Execute.cs`), the chip settings it takes (`RiscVCoreConfiguration`, with the extensions in `RiscVExtensions` and the cycle counts in `RiscVTiming`), the 16-bit instruction decoder (`RiscVCompressed`), the disassembler (`RiscVDisassembler`), the bus the chip provides (`IRiscVBus`, with `IRiscVCustomCsrs` for a chip's own CSRs), and a debugger's view of a chip (`IRiscVDebugTarget`, with `RiscVWatchingBus` for watchpoints). Depends on `UBoardSim.Debug`. |
| `src/UBoardSim.Hc11/` | The 68HC11 core (`Hc11Cpu`, with execution in `Hc11Cpu.Execute.cs`), its opcode table (`Hc11OpcodeTable`, with the generated `Hc11OpcodeTable.g.cs`), the choice between Wookie's behavior and Motorola's documents (`Hc11Behavior`), the bus the chip provides (`IHc11Bus`, with `IHc11ExecutionObserver` for the stack checks a teaching tool makes), the disassembler (`Hc11Disassembler`), and the two-pass assembler with its listing and S19 output (`Hc11Assembler`, `Hc11ListingWriter`, `Hc11S19Writer`) and instruction help (`Hc11InstructionHelp`). Depends on nothing. |
| `src/UBoardSim.Mc68hc11/` | The MC68HC11A8 as Wookie 2.3.6 presents it: the processor modes and memory map (`MemoryMap`, `MemoryLayout`), the control registers with parallel I/O (`IoPorts`), the simulator that runs an assembled program with breakpoints, history, and the stack window (`Simulator`), the pin waveforms (`PinScope`), and the explanation of each step in words (`StepExplainer`). Depends on `UBoardSim.Hc11`. |
| `tests/Hc11Golden/` | 68HC11 programs with Wookie's listings, S19 files, and register traces, which the assembler and the core must reproduce |
| `tests/Hc11Programs/` | Example 68HC11 programs that the tests assemble and run |
| `tests/Hc11Quirks/` | Programs that show where Wookie 2.3.6 differs from the Motorola documents, with Wookie's results (`README.md`) |
| `tools/measurements/wookie/` | The programs run in Wookie to find its behavior, the probes of its memory map, the scripts that wrote `tests/Hc11Golden`, and the list of every difference (`WookieQuirks.md`) |
| `tools/hc11_opcodes/` | Writes `src/UBoardSim.Hc11/Hc11OpcodeTable.g.cs` from the instruction table of the M68HC11 Programming Reference Guide (`instruction_set_erg.json`, parsed by `parse_erg.py`); `difftest.py` runs every opcode from random states through the core and through an independent Python emulator |
| `src/UBoardSim.Ucsim/` | uCSim's layer under the app: the processors (`Processors/`, `RiscV/`, `Arm/`, with what the GNU assemblers share in `Gnu/`), the exercise checker (`Checking/`), the guide (`AppGuide`), and the number converter. Depends on `UBoardSim.Mc68hc11`, `UBoardSim.Avr`, `UBoardSim.RiscV`, `UBoardSim.Arm`, `UBoardSim.Rp2040`, and `UBoardSim.Esp32`, among others. |
| `src/UBoardSim.Ucsim.App/` | uCSim's user interface (Avalonia), shared by its desktop and browser heads |
| `src/UBoardSim.Reporting/` | Crash reports for both apps: the session log, the report and recovery files, and the panel that offers to send a report as a GitHub issue; and the work store that keeps the open work in the browser versions (`Browser/BrowserWorkStore.cs`, compiled into the browser hosts) |
| `src/UBoardSim.Ucsim.Desktop/` | uCSim's desktop app (Windows, macOS, Linux) |
| `src/UBoardSim.Ucsim.Browser/` | uCSim's browser app (WebAssembly) |
| `src/UBoardSim.Ucsim.Cli/` | `ucsim`, uCSim's developer command-line tool: assembles and runs programs for the processor `--processor` names (`hc11`, the default), and is the C# side of `tools/hc11_opcodes/difftest.py` |
| `tests/UBoardSim.Ucsim.App.Tests/` | Tests of uCSim's user interface, run without a screen (Avalonia's headless platform) |
| `tests/RiscVGolden/` | llvm-objdump's text for a sample of RV32 encodings (`disassembly.txt`) |
| `tests/RiscVGolden/Assembler/` | RISC-V programs with the bytes the GNU assembler and linker give them (`tools/gen_riscv_assembler_golden.py`) |
| `tests/ArmGolden/` | What objdump makes of every 16-bit Thumb opcode and of 32-bit ones (`disassembly.txt.gz`), and in `Assembler/` Cortex-M0+ programs with the bytes the GNU assembler and linker give them (`tools/gen_arm_assembler_golden.py`) |
| `tools/gen_esp32c3_register_names.py` | Writes `src/UBoardSim.Ucsim/RiscV/esp32c3.names` from ESP-IDF's register headers |
| `tools/gen_rp2040_register_names.py` | Writes `src/UBoardSim.Ucsim/Arm/rp2040.names` from the pico-sdk's register headers |
| `tools/chip_headers.py` | What the register name scripts share: a chip's header macros in the form uCSim reads |
| `tools/gen_riscv_golden.py` | Writes `tests/RiscVGolden` with llvm-objdump |
| `tools/gen_riscv_test_vectors.py` | Writes `tests/UBoardSim.Tests/RiscVTestVectors.cs` from the riscv-tests suite |
| `tools/gen_xtensa_golden.py` | Writes `tests/XtensaGolden` with the Xtensa binutils |
| `tools/build_xtensa_programs.sh` | Builds `tests/XtensaPrograms` with xtensa-esp32s3-elf-gcc, and the C program for the build computer to make its expected output |
| `tools/build_arduino_sketch.sh` | Builds an Arduino Uno or Mega 2560 sketch into a HEX file with avr-gcc, from source checkouts of the Arduino AVR core and the libraries |
| `tools/measurements/` | Sketches that measure on the validation hardware what the datasheets leave open, each named for its entry in `GAPS.md`, with the output the hardware printed (`measured.txt`, or `measured_<chip>.txt` for each chip) |
| `tools/fetch_arduino_sources.sh` | Checks out the Arduino AVR core and the libraries that the test sketches use, from the bfiegelAtMissouri forks at fixed commits |
| `.github/workflows/release.yml` | The Release workflow, started by hand: builds and publishes a GitHub release |
| `tools/make_release.sh` | Publishes the desktop app for Windows, macOS, and Linux as self-contained zip files (macOS as app bundles) |
| `tools/build_esp_idf_programs.sh` | Builds `tests/EspIdfPrograms` (a Wi-Fi station that serves TCP port 7) for the ESP32-S3 with ESP-IDF 6.0 |
| `tools/fetch_fluidnc.sh` | Downloads FluidNC's v4.1.1 release (checking its SHA-256 digest) and checks out bdring/fluidnc-config-files at a fixed commit, for the MKS DLC32 tests |
| `tools/gen_assembler_golden.py` | Writes `tests/AssemblerGolden/instructions.s` and makes the `.hex` and `.warnings` files with avr-as, avr-ld, and avr-objcopy |
| `tests/Programs/` | Example programs used by the tests: C source and the HEX file built from it (the build commands are at the top of each source file) |
| `tests/Sketches/` | Arduino sketches that the tests run once they are built (the HEX files are not in the repository) |

## Boards and parts

Parts are wired to a board's connections, not to the board: header pins by name (`IDigitalPin`, such as "D10"),
the SPI bus (`ISpiBus`), the I2C bus (`II2cBus`), the RESET line, and the simulated time (`TimeSeconds` and
`Schedule`, for parts whose outputs change over time), all reached through `IBoard`. The parts are
in their own project, `UBoardSim.Components`, which does not reference the simulator, so the compiler keeps them
independent of any board or microcontroller. A board for another microcontroller (an Adafruit Feather with an
ESP32-S3 or RP2040, say) implements `IBoard`, and the same parts work on it. Chips are wired to each other with
`DigitalSignal`, a logic level with one source and any number of inputs.

The tic-tac-toe board, for example, is wired like this (from `ArduinoUnoTests.cs`):

```csharp
IBoard board = uno;
var keypad = new MatrixKeypad(
    [board.Pin("D2"), board.Pin("D3"), board.Pin("D4"), board.Pin("D5")],
    [board.Pin("D6"), board.Pin("D7"), board.Pin("D8"), board.Pin("D9")],
    MatrixKeypad.TicTacToeLayout);
var shiftRegister = new Cd4015Section(board.Pin("A4").Signal(), board.Pin("A3").Signal(), DigitalSignal.Low());
var q = shiftRegister.Q;
var decoder = new Cd4511(q[0], q[1], q[2], q[3], board.Pin("A5").Signal(undrivenLevel: true),
    DigitalSignal.High(), DigitalSignal.High());
var moveCounter = new SevenSegmentDisplay(decoder.Segments);
var player1Led = new Led(board.Pin("A1").Signal());
var screen = new St7789Display(board.Spi, board.Pin("D10"), board.Pin("A0"), board.ResetLine);
```

The parts model logic levels and timing as the firmware sees them. Current, voltage drops, propagation delays,
contact bounce, and brightness are not modeled. `St7789Display` shows the frame memory turned 180 degrees, the
orientation in which Adafruit_ST7789 rotation 0 draws upright, and assumes an IPS panel that shows colors as
written when INVON is set, as Adafruit_ST7789 sets it. Raising CS does not end a memory write: pixel data sent
after CS falls again continues it, as drivers that send the command and the pixels in separate transactions expect.
The sensors report the values a program or the user sets (`Distance`; `Acceleration`, `AngularRate`, and
`Temperature`; `Temperature`, `Pressure`, and `Humidity`) through the registers their drivers use, and a new sample is
ready whenever a driver asks: without a clock, measurement times are not modeled, nor is noise. The BME280 gives the raw readings
that its calibration words compensate back to the set values.

## The ESP32-S3 chip

`UBoardSim.Esp32` is the ESP32-S3 around the Xtensa core, a C# port of parts of
[esp32sim](https://github.com/mikroverk/esp32sim) (MIT License), an ESP32 emulator in Rust. `Esp32S3` holds two cores on
one `Esp32S3Bus` and boots from the mask ROM's reset vector: the ROM loads the second-stage bootloader from flash at
0x0, the bootloader reads the partition table at 0x8000 and loads the application. The ROM is Espressif's ROM ELF file
(`esp32s3_rev0_rom.elf` from [espressif/esp-rom-elfs](https://github.com/espressif/esp-rom-elfs)), which is not in this
repository.

- Memory: 512 KB of SRAM seen on the instruction and data buses, the ROM, the RTC fast and slow memories, and the
  flash and PSRAM mapped through the 512-entry cache MMU (8 MB and 2 MB unless a board gives other sizes: 4 MB and 2 MB
  on the Feather, 16 MB and 8 MB on the Nano ESP32). A store to flash (a string constant, for example), an address whose
  MMU entry is invalid, and an access while the caches are off, as during a flash write, raise the cache controller's
  interrupts, which end in ESP-IDF's "Cache error" panic as on the chip.
- Timing: an instruction takes the cycles measured on a Feather ESP32-S3 TFT (`tools/measurements/s3_cycles`): 1, and more
  for a taken branch, a wait for the result of the one before, a division, a peripheral's register, and a miss in the
  instruction or data cache. The CPU clock is the one the program selects (80, 160, or 240 MHz from the
  PLL, or the 40 MHz crystal or the 17.5 MHz RC oscillator over PRE_DIV_CNT + 1; 20 MHz after a reset), in turns of 64
  cycles of a 240 MHz reference clock. The APB clock is 80 MHz on the PLL and the CPU's otherwise. While both cores wait
  in WAITI, time skips to the next device deadline. Peripherals see time at the start of each turn.
- Peripherals: UART0 to UART2 (their FIFOs, breaks, baud rate detection, hardware and software flow control, AT command
  detection, and glitch filter as measured on a Feather, `tools/measurements/s3_uart`), I2C0 and I2C1 as slaves (`tools/measurements/s3_i2c_slave`) and as masters (with stretched and stuck
  lines, time-outs, and arbitration as measured, `tools/measurements/s3_i2c`), USB Serial/JTAG, the system timer, the two timer groups with their watchdogs, the
  interrupt matrix, GPIO, RTC_CNTL with the RTC watchdog and light and deep sleep (waking on the RTC timer, EXT0, EXT1,
  or a GPIO), eFuse, SYSTEM (core 1's control and the CPU-to-CPU interrupts), the cache controller, the SPI memory
  controller (flash and PSRAM commands: the quad PSRAM's ID, and the octal PSRAM's mode registers, whose density in
  MR2 follows the PSRAM's size, so ESP-IDF's octal driver finds 4, 8, 16, or 32 MB), SHA (register and DMA modes; SHA-1, SHA-224, SHA-256, SHA-384, SHA-512,
  SHA-512/224, and SHA-512/256), AES (typical and DMA modes, without GCM), RSA, HMAC with eFuse keys, the digital
  signature block (decrypting its parameters as ESP-IDF's configure_ds.py encrypts them), eFuse programming and
  reading (keys and their purposes kept across resets), the analog I2C master, the RMT transmitters (finished frames
  are reported as WS2812 bits, which is how a NeoPixel reads them) and receivers (recording a pin's levels as
  symbols), SPI2 and SPI3 as masters (each transaction takes its time at SPI_CLOCK's rate, and its chip selects, clock, and one, two, or four data lines are on their pins as measured, `tools/measurements/s3_spi`) and as full-duplex slaves, I2C0 and I2C1 as masters (the command list, the
  FIFOs, and the bus time from the SCL timing registers), I2S0 and I2S1 as masters (standard, TDM, and PDM modes, with
  PCM samples on the memory side, and their lines and master clock on the pins), TWAI (CAN 2.0 at the frame level: bit-rate timing, acknowledgment, error counters,
  bus-off, and the acceptance filter), the LCD and camera controller (i80 transactions, RGB frames, and camera
  frames through DMA), the SD/MMC host with its internal DMA (`SdCard` is the card), the LED PWM controller
  (`Ledc.Output` gives the frequency and duty cycle on a pin), the sigma-delta modulator (bits on its pins, at the chip's density), the two motor control PWM
  units (timers with synchronization, comparators, generators, dead time, the carrier, the fault handler, and
  capture), the SAR ADCs as their RTC controller converts (`SarAdc`: the code that ESP-IDF's curve-fitting
  calibration turns back into the pin's voltage) and as their digital controller streams them to DMA, the
  temperature sensor, the touch pads (`RtcControl.TouchReading`; the scan with its thresholds, its interrupts, and
  wakeup from sleep), the pulse counter (counting edges on input pins), the RTC GPIOs (with their interrupts) and the
  RTC I2C controller, the ULP coprocessors (the ULP-FSM's instruction set and an RV32IMC ULP-RISC-V core, started by
  the ULP timer, waking the chip, and taking interrupts from its exceptions and the RTC peripherals), UHCI0 (frames
  between DMA and a UART: plain, with SLIP separators and escapes, or as packets with a header, sequence and
  acknowledgment numbers, a header checksum, and a CRC; and the quick-send registers), the general DMA controller for
  SPI, I2S, LCD_CAM, UHCI, the ADC, AES, and SHA, and the USB-OTG controller in device mode, with its internal DMA (as CircuitPython uses it) or through its FIFOs (as Arduino does). The RTC
  controller's interrupts reach the CPUs as the RTC_CORE source. Any scanned touch pad wakes the chip while the RTC
  peripheral power domain stays on in sleep (RTC_CNTL_PWC PD_EN clear), and only the sleep pad when it is powered
  down, as Espressif describes it. Espressif does not document UHCI's packet mode or the ULP-RISC-V's interrupt
  details, so they follow measurements on a Feather ESP32-S3 TFT: the packet layout is the Bluetooth three-wire UART
  header with CRC-16/CCITT (polynomial 0x1021, initial value 0xFFFF, input bits reflected); the ULP-RISC-V reaches the
  RTC registers at the addresses ESP-IDF's RISCV_REG_CONV gives (SENS at 0xC800, for example); its peripheral
  interrupt is a level that latches only outside a handler; its core timer counts but raises no interrupt; and its
  instruction times (4 cycles, 10 for loads and stores, 7 for taken branches and jumps) are fitted to two
  measurements, so they are approximate. Not modeled: the Wi-Fi radio (the MAC answers only what
  ESP-IDF waits for during start-up; see Wi-Fi and Bluetooth below); UHCI's FIFO timeouts (HUNG_CONF), beyond
  the RX_HUNG an incomplete packet raises; and the STATE0 values the chip showed for packet headers giving lengths
  near 3000 bytes. Blocks not listed from 0x60000000 to 0x600CFFFF are register memory; an address with
  nothing there, the World Controller's at 0x600D0000 among them, reads 0 and ignores writes, as on a Feather
  (`tools/measurements/s3_faults`).
  `Esp32S3.ScheduleIn` runs an action at a time in emulated time, as a part driving a waveform on a pin does.
- Reset: a software or watchdog reset the program requests, a wake from deep sleep, or `Esp32S3.Reset` (a board's reset
  button) resets the cores and all peripherals and boots the ROM again. A CPU reset (`esp_restart`,
  or a watchdog's CPU reset stage) leaves the peripherals as they are. Memory keeps its contents in all but a power-on
  and a deep sleep, which lose the internal SRAM. Resets other than power-on and the RTC watchdog's RTC reset keep the RTC domain (its registers, memory, and time). The USB-OTG
  controller is reset in place, so that the host on its cable sees the device disconnect and enumerates it again. While
  the chip sleeps, its cores stop and only the RTC slow clock runs; it wakes after the waits that RTC_CNTL's TIMER
  registers set, and light sleep, deep sleep, and a restart take the times measured on a Feather
  (`tools/measurements/s3_sleep`).
- USB: `UsbLink` is the cable, splitting transfers into transactions in 1 ms frames and retrying NAKed ones in the
  next frame. `UsbComputer` is a computer with a terminal open and the device's drive mounted: it enumerates the
  device, finds its CDC-ACM serial interface, raises DTR, polls for output, and sends typed input; and it reads and
  writes the mass storage drive with SCSI commands (bulk-only transport). `EditDrive` reads the whole drive, lets the
  caller change its files, and writes back the blocks that changed, as saving a file in an editor does: CircuitPython
  then reloads. Moving data takes no time on either side.
- Board: `FeatherEsp32S3Tft` is the Adafruit Feather ESP32-S3 TFT: the chip with 4 MB of flash and 2 MB of PSRAM, the
  `St7789Display` part on the SPI controllers with CS on GPIO7, DC on GPIO39, and RST on GPIO40, the 240 x 135 window of
  the display's frame memory that the panel shows (`GetScreenPixel`), the TFT backlight's brightness from GPIO45
  (`Backlight`), the NeoPixel's color from the RMT frames sent to GPIO33 while NEOPIXEL_POWER (GPIO34) drives high
  (`NeoPixel`), the red LED on GPIO13 and any other pin's drive (`DutyCycle`, `PwmOutput`, `OutputLevel`), the BOOT
  button on GPIO0 (`SetBootButton`), the RESET button (`PressReset`), serial bytes on the pins a UART is routed to, TX
  on GPIO1 and RX on GPIO2 (`SerialTransmitted`, `SendSerial`; what the board sends takes its time at the baud
  rate, and what it is sent arrives at once), I2S frames on the pin an I2S
  controller's data output is routed to and samples for a microphone on its data input (`AudioFrameSent`,
  `AudioInput`), a transaction from an external SPI master (`SpiSlaveExchange`), CAN frames (`CanFrameSent`,
  `SendCanFrame`, `CanNodes`), the LCD controller's output and a camera's frames (`LcdTransaction`, `LcdFrameSent`,
  `SendCameraFrame`), microSD cards on the SD/MMC host (`InsertSdCard`) or on the SPI bus (`AttachSpiSdCard`), the
  MAX17048 fuel gauge
  (`Battery`), the USB port, and the CIRCUITPY drive in flash (`OpenFatPartition`), which can be prepared before
  running, so that a course starts every student from the same files. `AddI2cDevice` connects a part to the STEMMA QT
  connector; both I2C controllers reach it, whatever pins the program routes them to. `SetVoltage` applies a voltage to
  a pin for the ADC, `SetTouch` touches a touch pad, and `DieTemperature` sets what the temperature sensor measures.
- Layouts: `FeatherLayout` gives a Feather's board pins: the TFT's (`FeatherLayout.Tft`, the default) and the Reverse
  TFT's (`FeatherLayout.ReverseTft`), each with its TFT, NeoPixel power, TFT_I2C_POWER, serial, and I2C pins, its
  header pins (`HeaderPins`), and its buttons (`Buttons`: BOOT on the TFT; D0, D1, and D2 on the Reverse TFT).
  `FeatherEsp32S3Tft`, `FeatherSession`, `CircuitPythonFeather`, and `FirmwareFeather` take one, and `SetButton`
  presses and releases a button (`SetBootButton` presses the first). The board's 10 kΩ pull-ups hold SCL and SDA high
  while TFT_I2C_POWER drives high (`Gpio.SetBoardPullUp`), as CircuitPython's check for pull-ups expects.
- Board: `ArduinoNanoEsp32` is the Arduino Nano ESP32 (ABX00083): the chip as the u-blox NORA-W106-10B module carries
  it (the ESP32-S3R8, with 8 MB of octal PSRAM inside) with 16 MB of flash, the Nano's headers (`AnalogHeader` and
  `DigitalHeader`, with Arduino's labels and their GPIOs), the core's Arduino pin numbers (`ArduinoPins`, `GpioOf`, and
  `ArduinoPinOf`, as the core's io_pin_remap.cpp gives them), LED_BUILTIN on GPIO48 (`BuiltinLed`), the common-anode RGB
  LED on GPIO46, GPIO0, and GPIO45 (`RgbLed`, lit while a pin drives low), the B1 pin on GPIO0 (`SetB1Grounded`), the
  RESET button (`PressReset`), the USB-C port to the USB-OTG controller (`PlugIn`), I2C and SPI devices
  (`AddI2cDevice`, `SpiDevice`), and voltages for the ADC (`SetVoltage`). The app opens it in a window (Boards >
  Arduino Nano ESP32), and a design has it on the breadboard: `ConnectComputer`, `UsbWritten`, and `Type` are a computer's
  serial monitor on the USB-C port, and `Radio` is the board's Wi-Fi and Bluetooth.
- Programs: `FlashLoader` plans what to write into flash from the files a build makes (see the Feather window's Load
  program), `AppImage` reads program images and makes one from an ELF file as esptool's elf2image does, and
  `FirmwareFeather` runs the plan on the Feather with the STEMMA QT sensors and the USB port, as `CircuitPythonFeather`
  runs CircuitPython (both are `FeatherSession`s).
- Wi-Fi: `WifiBridge` puts a program on a simulated network at the edge of Espressif's Wi-Fi driver, by hooking the
  driver's functions through the program's symbol table (`FirmwareHooks`), on the ESP32-S3, the classic ESP32, and the ESP32-C3. The
  frames the program's network stack hands the driver go to a `NetworkHost`, and the host's frames go in as the driver
  would deliver them, into memory from the program's own `malloc`. Each of the program's two interfaces has a host
  (`BoardRadio.EnableWifi`, which a Feather's session, `XiaoEsp32C3`, and `ArduinoNanoEsp32` have as `Radio`, and `MksDlc32.EnableWifi`). A `VirtualStation` joins the program's own access point once
  the driver has started it. The program's station joins a `VirtualAccessPoint`: `esp_wifi_connect`,
  `esp_wifi_disconnect`, and `esp_wifi_stop` post the events the driver would (`WIFI_EVENT_STA_CONNECTED` and
  `WIFI_EVENT_STA_DISCONNECTED`, with reason 202 for a password the access point refuses and 201 for a network name it
  does not have) through `esp_event_post`; `esp_wifi_sta_get_ap_info` describes the access point (channel 6, RSSI
  -45 dBm, WPA2-PSK with a password); and `esp_wifi_scan_start` finds it when the scan's channel and name allow,
  reported by `esp_wifi_scan_get_ap_num` and `esp_wifi_scan_get_ap_records`. Events go to the `WIFI_EVENT` base, read
  from its variable or, without that symbol (FluidNC's table), learned when the program registers a handler for it.
  Functions a program's build left out (`esp_wifi_disconnect`, when nothing calls it) are not needed. `HookedCore`
  knows how each kind of core calls: on an Xtensa core a hook returns through the closing RETW.N of a small function in
  the table, in internal RAM if there is one (an ELF file's table gives each function's size); on a RISC-V core, through
  the return address in ra. The access point's DHCP server, name service (its `Names`, then this computer's), and
  address translation to this computer's sockets are described under the Feather window; `ConnectToBoard` (through
  the access point the board joined, if it has, else through its own) and `PortForwarder` open connections to the
  board. CircuitPython publishes no
  symbol table, so the app keeps one (`Firmware/CircuitPython-10.3.2-feather_esp32s3_tft.addrinfo`) for the image it
  ships, taken from a build of the same source whose code lies at the same addresses as the release's: each function
  in the table begins with the same bytes in both images (compared up to 24 bytes; `tools/gen_circuitpython_symbols.py`
  writes the table from such a build). `CircuitPythonFeather.EnableWifi`
  uses it only for that image, which it recognizes by its SHA-256, and for the Reverse TFT's image a table made from
  this one by finding each function's bytes in that image (`tools/match_circuitpython_symbols.py`).
- Pins inside the chip: a pin that carries a peripheral's output (LEDC, a UART's TX, I2C, SPI, or the RMT's transmitters) feeds
  the chip's own inputs, as a pad's input does whether its output is on or not. While something listens to such a pin (its
  interrupt, or a PCNT, RMT receive, or MCPWM capture input routed to it) or a design's net follows it, the peripheral
  reports every edge with its age, and `Gpio` hands the edges on in order once all devices have counted the same time, so
  none is lost between the cores' rounds and each is timed to the tick. Otherwise it reports none, and costs nothing. The
  ESP32-C3's works the same way.
- Bluetooth LE: `BluetoothBridge` gives a program on the ESP32-S3 or ESP32-C3 a controller in place of Espressif's, at the functions of
  esp_bt.h through which every host stack talks to it (`esp_vhci_host_send_packet` and the rest), by hooking them as the
  Wi-Fi bridge does. `BleController` is that controller: it takes the commands of the Host Controller Interface and answers
  as the Feather's did, command by command (`tools/measurements/ble_hci`), advertises and scans with the legacy and the extended
  commands, and holds up to nine connections (`BleLink`), whose events, packet lengths, and order of packets follow
  measurements between a Feather and an ESP32-C6. Controllers on one `BleAir` hear one another; `CircuitSimulation.BluetoothAir`
  is a design's. Its packets reach the program on a task of the controller's, as Espressif's do.
  `tools/find_bluetooth_in_image.py` found the functions in CircuitPython's images. `tools/bluetooth_radio` is a sketch that makes an
  ESP32-S3 or ESP32-C3 board a controller on USB, with which the measurements were made.
- Bluetooth through a real radio: `RadioBoard` passes the Host Controller Interface's packets between a program and an ESP32 board on
  a serial port that runs `tools/bluetooth_radio`; `CircuitSimulation` gives it to the first board with Bluetooth.
- Bluetooth to phones: `BluetoothGateway` offers a board through an `IComputerBluetooth`, the computer's own: `MacBluetooth`
  (`src/UBoardSim.Bluetooth.Mac`, Core Bluetooth through the Objective-C runtime) or `WindowsBluetooth`
  (`src/UBoardSim.Bluetooth.Windows`, Windows's GATT server). On the air it is a client of its own, `BleHost` and `BleConnection`, which
  finds a board's services, reads, writes, subscribes, and pairs. `CircuitSimulation.OfferBluetooth` starts one for a design.
- Wi-Fi between boards: `WirelessNetwork` is the room several boards share, with a router (`VirtualAccessPoint`) or
  none; `BoardRadio.EnableWifi` puts a board on one, and each needs a MAC address of its own (`mac` in the
  boards' constructors). `WifiBridge.Log` tells what a board's Wi-Fi did. Joining, a refusal, a scan, and noticing a
  lost access point take the time they took on three boards (`WifiBridge.JoinSeconds` and the others).
  `CircuitSimulation.WifiNetwork` is a design's. `tools/find_function_in_image.py` found three functions of the Wi-Fi
  driver that CircuitPython's symbol tables lacked, by their likeness to an Arduino build's.
- Storage: `FatVolume` formats, lists, reads, writes, and deletes files on a FAT12, FAT16, or FAT32 file system in
  memory, with long file names, at the start of a disk or in the first partition of its master boot record. It formats
  FAT12 and FAT16 with the layout FatFs gives CircuitPython's drive, and FAT32 (`FormatFat32`) with 32 reserved
  sectors, two FATs, and the root directory in cluster 2. A FAT32 volume it wrote passed `fsck.fat`, and it read a
  file that mtools had copied onto a volume `mkfs.fat` made.

## The classic ESP32 chip

`UBoardSim.Esp32.Classic` is the ESP32 (ESP32-D0WD-V3, chip revision 3.0) as the MKS DLC32 V2.1 carries it in an
ESP32-WROOM-32E module, also ported from parts of esp32sim. `Esp32` holds two LX6 cores on one `Esp32Bus` and boots from
the mask ROM (`esp32_rev300_rom.elf` from espressif/esp-rom-elfs, not in this repository): the ROM loads the
second-stage bootloader from flash at 0x1000, which reads the partition table at 0x8000 and loads the application.

- Memory: the internal SRAM (SRAM1 on both buses, its words reversed on the instruction bus), the ROM, the RTC fast and
  slow memories, and 4 MB of flash mapped through each CPU's own cache MMU (64 KB pages) at 0x3F400000 on the data bus
  and 0x400D0000 on the instruction bus. The peripherals are also reached through their AHB addresses at 0x60000000.
- Timing: each core runs one instruction per cycle of the CPU clock the program selects (80, 160, or 240 MHz from the
  PLL, or the 40 MHz crystal or the 8 MHz RC clock divided by SYSCON's divider), in turns of 64 instructions. Time is
  kept in ticks of a 240 MHz reference clock, and the APB clock is 80 MHz on the PLL. While both cores wait in WAITI,
  time skips to the next device deadline.
- Peripherals: DPORT (the interrupt matrix, the APP CPU's reset, clock, and stall, and the cache controls), UART0 to
  UART2 (`ClassicUart`, the S3's `Uart` with the classic registers, sending and receiving bit by bit), the GPIO matrix
  and IO_MUX (pull resistors, pin interrupts on what a part or the chip itself drives, the routing of peripheral
  signals, the RTC GPIOs, and pad hold), RTC_CNTL (reset causes, the RTC timer, the RTC watchdog, and light and deep
  sleep waking on the RTC timer, EXT0, EXT1, a GPIO (light sleep), or the touch sensor), the RTC controller's one-shot
  ADC conversions (`ClassicAdc`: the voltages `Esp32.SetVoltage` puts on the pins, as codes ESP-IDF's calibration reads
  back), the two DACs with their cosine generator (`ClassicDac`), the touch sensor (counts for the pads
  `Esp32.SetTouched` puts a finger on), the two timer groups (two timers, the watchdog, and the slow clock calibration
  each), eFuse (the MAC address and chip revision), SHA (SHA-1, SHA-256, SHA-384, and SHA-512 in its register mode), AES
  and RSA (`ClassicAes`, `ClassicRsa`, finishing at once), the SPI0 and SPI1 flash controllers, I2S0 and I2S1 as
  transmitters and receivers, masters or slaves, fed by the CPU through their FIFOs, as FluidNC's I2S stepping does, or
  by their DMA descriptor chains, as ESP-IDF's I2S drivers do, and I2S0's PDM, ADC, and DAC modes (`ClassicI2s`; see
  below), the ADCs' digital controller (`ClassicSyscon`), the LED PWM controller with its fades and interrupts
  (`ClassicLedc`), SPI2 and SPI3 as masters and slaves with their DMA descriptors, bit by bit on their lines
  (`ClassicSpi`), I2C0 and I2C1 as masters and slaves (the S3's `I2c` in the classic layout, `I2c.ForEsp32`), the RMT's
  eight channels, sending with a carrier or receiving (`OlderRmt.ForEsp32`, which reports each frame sent as WS2812
  bits), the pulse counter's eight units (`ClassicPcnt`), the two motor control PWM units (`Mcpwm.ForEsp32`), and TWAI
  (`Twai`, in whole frames). Pads carry, through the GPIO matrix or their IO_MUX functions, the UARTs', I2C's, SPI2's
  and SPI3's, and I2S's lines, the RMT's symbols, carrier, and idle level, and LEDC's and MCPWM's PWM waves, each edge
  at its own time, and the UARTs, I2C, SPI, I2S, and the RMT read their inputs from the pads, and GPIO_PINn's PAD_DRIVER
  makes a pad open drain. The flash is busy for a data sheet's typical erase and program times. The Wi-Fi MAC, the radio
  front end, SLC, and the analog I2C master answer only what ESP-IDF waits for during start-up, so Wi-Fi starts without
  sending or receiving. Blocks not listed are register memory.
- I2S0: each frame is two channel slots of TX_BITS_MOD BCK periods, sent as `I2sFrame` (the data and WS levels in each
  period), so a receiver such as the DLC32's 74HC595 sees the bits the pins would carry, with the Philips format's
  one-period delay (TX_MSB_SHIFT) and PCM short frames (TX_SHORT_SYNC). The same bits are on the pads that carry BCK,
  WS, and DATA_OUT23. TX_FIFO_MOD sets how FIFO words become samples (16-bit pairs in one word, 16-bit single, 32-bit
  pairs in two words, 32-bit single), and TX_CHAN_MOD the modes that send one channel on both. The ESP32 Technical
  Reference Manual leaves the order of the 16-bit halves and the meaning of TX_MSB_RIGHT unclear, and ESP-IDF notes that
  the hardware differs from the manual there, so the model follows what ESP-IDF's drivers and FluidNC configure (with
  TX_MSB_RIGHT set, the left sample is a word's low half); `tests/Sketches/Dlc32I2s` is the sketch to check it on a real
  board. With DMA, descriptors (lldesc_t) are read in order into the 64-word FIFO, with OUT_DONE, OUT_EOF (when an EOF
  descriptor's last word is sent, or when it enters the FIFO), OUT_TOTAL_EOF at the end of a chain, the owner check and
  write-back, and rings read round and round. BCK comes from the 160 MHz PLL clock or the audio PLL and the CLKM and BCK
  dividers. The receiver takes the same formats from DATA_IN15 into its own FIFO and descriptors.
  `tests/Sketches/ClassicSlaves` runs ESP-IDF's drivers on both sides.
- Reset: a software or watchdog reset of the chip, or `Esp32.Reset` (the board's reset button), resets the cores and
  peripherals and boots the ROM again; a CPU reset restarts one core alone, and DPORT's reset bits one peripheral. A
  power-on loses every memory and a deep sleep the SRAM; the other resets keep them. Resets other than power-on,
  brown-out, and the RTC watchdog's keep the RTC domain and the strapping pins' sample. At a flash boot timer group 0's
  watchdog and the RTC watchdog run until the program turns their flash boot mode off.
- Board: `MksDlc32` is the MKS DLC32 V2.1: UART0 through the CH340 to the USB port (`Type`, `SerialReceived`), the
  74HC595 on GPIO16 (shift clock), GPIO21 (data), and GPIO17 (latch), clocked by the levels the program drives on
  those pins as GPIO or by whichever I2S0 signals the GPIO matrix routes to them, one BCK period at a time
  (`Outputs`), the three A4988 drivers counting steps while enabled
  (`Position`, `Stepped`), the limit switches on GPIO36, GPIO35, and GPIO34 and the probe on GPIO22 with pull-up
  resistors (`SetLimit`, `Probe`), the machine whose carriages the drivers move and which close the limit switches
  (`Machine`, `MachineAxis`, `MachineAttached`), the laser output on GPIO32 (`Laser`), the flash as the program left
  it (`Flash`), the microSD socket on SPI2 with its chip
  select on GPIO15 (`InsertCard`, `RemoveCard`; the card is the `SdCard` part in SPI mode), and FluidNC's XMODEM upload
  (`Upload`).
- Programs: `FlashLoader` and `AppImage` take `EspChip.Esp32` for the classic chip: its flash address ranges, its
  bootloader offset of 0x1000, and the chip revisions its builds accept.

## The ESP32-S2 chip

`Esp32S2` in `UBoardSim.Esp32` is the ESP32-S2. It holds one LX7 core on an `Esp32S2Bus` and boots from the mask ROM
(`esp32s2_rev0_rom.elf` from espressif/esp-rom-elfs, not in this repository): the ROM loads the second-stage bootloader
from flash at 0x1000, which reads the partition table at 0x8000 and loads the application. Most of its peripherals
are the ESP32-S3's models; where the S2's register layout differs, `OffsetMappedDevice` moves the registers to the
S2's offsets.

- Memory: 320 KB of SRAM seen on the instruction bus (0x40020000) and the data bus (0x3FFB0000), the 128 KB ROM (its
  upper half also on the data bus at 0x3FFA0000), the RTC fast and slow memories, and 4 MB of flash and 2 MB of PSRAM
  mapped through the 384-entry cache MMU (six regions of 64 pages of 64 KB). Cache timing is not modeled.
- Timing: the core runs one instruction per cycle of the CPU clock the program selects (80, 160, or 240 MHz from the
  PLL, or the 40 MHz crystal divided by SYSCLK_CONF's divider), in turns of 64 instructions. Time is kept in ticks of
  a 240 MHz reference clock, and the APB clock is 80 MHz on the PLL. While the core waits in WAITI, time skips to the
  next device deadline.
- Peripherals: UART0 and UART1, the two timer groups with their watchdogs (the S2's LACT timer is register memory),
  RTC_CNTL with its sensors block (`RtcControl`), the GPIO matrix and IO_MUX, eFuse, SPI0 and SPI1, AES, SHA, and RSA,
  all as on the ESP32-S3; the S2's own system timer (`Esp32S2Systimer`: one 64-bit counter that gains the PLL or
  crystal step each APB clock, and three comparators), SYSTEM registers with the CPU-to-CPU software interrupts
  (`Esp32S2SystemRegisters`), interrupt matrix (95 sources, one core), and cache controller (`Esp32S2Extmem`, whose
  operations finish at once); the analog I2C master, with the bandgap offset calibration reading as done; and the
  ESP32-S3's USB-OTG controller, which `Esp32S2.PlugIn` connects to a USB host such as `UsbComputer`; and the S2's
  RMT as a transmitter (`OlderRmt.ForEsp32S2`, which reports each frame as WS2812 bits); I2C0 and I2C1 (the S3's `I2c` in the
  S2's layout, `I2c.ForEsp32S2`) and SPI2 and SPI3 with their own DMA (the classic ESP32's `ClassicSpi` with
  `SpiLayout.Esp32S2`), as masters; LEDC (`LedcLayout.Esp32S2`); and I2S0 as a transmitter (`ClassicI2s.ForEsp32S2`).
  Blocks not listed, among them the Wi-Fi MAC, PCNT, TWAI, and the ADCs' digital controller, are register memory (the
  RTC ADC controllers are `RtcControl`'s, with the ESP32-S3's 12-bit codes).
- Reset: a software or watchdog reset, or `Esp32S2.Reset`, resets the core and peripherals and boots the ROM again;
  memory keeps its contents, and resets other than power-on keep the RTC domain.
- CircuitPython for the LOLIN S2 Mini and the ESP32-S2-DevKitC-1 boots and answers at its REPL over USB, and the
  DevKitC's status NeoPixel shows through the RMT.
- Core: the ESP32-S3's LX7 without the options the S2's core-isa.h leaves out (zero-overhead loops, MAC16, booleans,
  floating point, and S32C1I), whose instructions take IllegalInstruction as on the chip.
- Not modeled: a board.

## The ESP32-C3 chip

`Esp32C3` in `UBoardSim.Esp32.C3` is the ESP32-C3. It holds one RV32IMC core (`RiscVCpu` with
`RiscVCoreConfiguration.Esp32C3`) on an `Esp32C3Bus` and boots from the mask ROM (`esp32c3_rev3_rom.elf` from
espressif/esp-rom-elfs, for chip revisions v0.3 and later; not in this repository, and `FirmwareStore.Esp32C3Rom`
downloads it): the ROM loads the second-stage bootloader from flash at 0x0, which reads the partition table at 0x8000
and loads the application. The blocks whose registers match the ESP32-S3's are the S3's models; RTC_CNTL, whose
registers from 0x70 on sit elsewhere on the C3, is reached through `OffsetMappedDevice`. The references are the
ESP32-C3 Technical Reference Manual (version 1.4) and ESP-IDF's register headers for the chip.

- Memory: 400 KB of SRAM (SRAM0's 16 KB on the instruction bus only at 0x4037C000, SRAM1's 384 KB on the instruction
  bus at 0x40380000 and the data bus at 0x3FC80000), the 384 KB ROM (its upper 128 KB also on the data bus at
  0x3FF00000), the 8 KB RTC FAST memory, and 4 MB of flash through the cache: 8 MB windows on the data bus (0x3C000000,
  read-only) and the instruction bus (0x42000000), both mapped by one 128-entry MMU table of 64 KB pages. The chip has
  no PSRAM. The peripherals take 32-bit writes; an 8 or 16-bit write is ignored except at a UART FIFO, as on the XIAO
  ESP32C3, and reads of any width return the register's bytes. The Permission Control module is not modeled.
- Timing: instructions, cache misses, and accesses to peripherals take the cycles measured on a XIAO ESP32C3
  (`RiscVTiming.Esp32C3`, `Esp32C3Timing`, tools/measurements/c3_cycles). The 16 KB cache reads a line from the flash over the
  clocks that SPI0's settings give, and the core goes on when the word it needs has come. The CPU clock is the one
  the program selects (80 or 160 MHz from the PLL, or the 40 MHz crystal or 17.5 MHz fast RC oscillator divided by
  SYSCLK_CONF's divider), in turns of 64 steps. Time is kept in ticks of a 160 MHz reference clock; the APB clock is 80
  MHz on the PLL, the system timer counts at 16 MHz, and the RTC slow clock runs at 136 kHz. While the core waits in
  WFI with no interrupt offered, time skips to the next device deadline.
- Interrupts: the interrupt matrix routes the 62 sources (numbered by its map registers) to CPU interrupts 1 to 31,
  and the CPU's interrupt controller (`Esp32C3InterruptController`) gives each an enable, a type (level, or edge
  latched until CPU_INT_CLEAR), and a priority; it offers the core the enabled interrupts at or above the threshold,
  and the core takes the highest priority, the lowest number among equals, at mtvec + 4 x n (TRM section 1.5).
- CSRs (`Esp32C3CoreCsrs`): the performance counter (mpcer, mpcmr, and mpccr, counting the cycles outside WFI; the
  mask ROM's 0x800 to 0x802 are the same registers, which the manual does not say but the XIAO shows), the GPIO CSRs and
  the trigger CSRs (they hold what is written: the dedicated GPIO signals are not modeled and the triggers never
  fire), and ustatus (0x000), which the ROM writes and which reads 0.
- Peripherals: UART0 and UART1, the USB Serial/JTAG controller (ESP-IDF's secondary console, also the ROM's), the
  system timer, the two timer groups (one timer each) with their watchdogs, RTC_CNTL with the RTC watchdog and the
  reset cause, the GPIO matrix (the first 22 of the S3 model's pins) and IO_MUX's pulls, eFuse at 0x60008800 (where
  the ROM and ESP-IDF reach it; the manual's Table 3.3-3 gives 0x6001A000) with a MAC address, chip revision v0.4,
  and eFuse block revision v1.3, SPI0 and SPI1 against the flash, the analog I2C master, and SHA, all as on the
  ESP32-S3; and the C3's own SYSTEM registers with the CPU's software interrupts and clock selection
  (`Esp32C3SystemRegisters`), cache controller (`Esp32C3Extmem`, whose operations finish at once), and SYSCON with the
  random number generator (`Esp32C3Syscon`). AES, SHA, RSA, HMAC, and the digital
  signature work, the first three in the times measured on a XIAO ESP32C3 (`Esp32C3EngineTimes`,
  tools/measurements/c3_c6_engine_times). A peripheral whose clock is off or whose reset is held in SYSTEM's registers
  acts as the XIAO's (`ModuleGates`, tools/measurements/c3_c6_clock_gates). Blocks not listed, among them I2S, TWAI,
  UHCI, and Assist Debug, are register memory. The Wi-Fi MAC and the radio front end answer only what ESP-IDF waits for
  during start-up, as the ESP32-S3's do; `WifiBridge` and `BluetoothBridge` stand in for the radio.
- Student peripherals: the GPIO matrix with the C3's fields (`GpioMatrixLayout.Esp32C3`: a 5-bit pin field, constants
  0x1E and 0x1F, and an 8-bit output signal with SIG_GPIO_OUT_IDX 128; TRM chapter 5), so peripherals read pins
  through it; LEDC (TRM chapter 32), the S3's model with six channels (`LedcLayout.Esp32C3`), whose wave a pin shows
  through `Ledc.Output` and a read of GPIO_IN shows on the pins the matrix routes it to; I2C0 (chapter 28), the S3's model, against the parts on the board's bus and, bit by bit, on its SCL and SDA
  signals; SPI2 (chapter 27),
  the S3's model, whose INT_RAW also takes writes on the C3 (ESP-IDF sets TRANS_DONE through it); the GDMA (chapter
  2), the S3's model with three channels, one interrupt per channel, and its registers from 0x70
  (`GdmaLayout.Esp32C3`), moving SPI2's, AES's, and SHA's data and copying memory (`GdmaTransfers`); the RMT (chapter 33), two transmit and two receive
  channels mapped onto the S3's model (`CompactRmt`); and the ADC controller's one-time sampling (chapter 34,
  `SarAdcController`), with codes linear from 0 V to the top of ESP-IDF's documented range for the attenuation (not
  checked against the chip's transfer curve), in the time measured (tools/measurements/c3_c6_analog_times), and the
  temperature sensor. ESP-IDF's GPIO, LEDC, I2C master, SPI master (with and without DMA), RMT
  TX, and ADC one-shot drivers run on them. The LEDC and RMT models count the APB clock as 80 MHz, which it is only
  on the PLL. UART0 and UART1 send and receive bit by bit at their baud rate on their TX and RX signals.
- Reset: a software or watchdog reset, or `Esp32C3.Reset`, resets the core, its CSRs, and the peripherals and boots
  the ROM again; memory keeps its contents, and resets other than power-on keep the RTC domain and the eFuses. The
  strapping register samples GPIO9 and GPIO8 at a power-on reset: with GPIO9 (BOOT, or D9 on the XIAO) low, the ROM waits for a
  download, and the program does not start. Sleep and its wakeup sources
  are the ESP32-S3's model; a light sleep on the RTC timer wakes with the timer's cause, as on the XIAO, but ends about
  0.5 % early (see GAPS.md E1).
- Debugging: `Esp32C3` is an `IRiscVDebugTarget`, with breakpoints, watchpoints, and steps through
  `CoreExecutionControl`, and its watchdogs disabled at a halt with the writes of Espressif's OpenOCD; `RiscVGdbStub`
  serves it to GDB (see [Disassembler and debugger](#disassembler-and-debugger)).

`XiaoEsp32C3` in `UBoardSim.Esp32.Boards` is the Seeed Studio XIAO ESP32C3: the chip with 4 MB of flash, its header
pins D0 to D10 (GPIO2, 3, 4, 5, 6, 7, 21, 20, 8, 9, and 10, from Seeed's pin map), the BOOT button on GPIO9, the RESET
button, and USB serial input to the USB Serial/JTAG controller. The board has no LED a program drives. Parts reach
the chip through `AddI2cDevice` (I2C0), `SpiDevice` (SPI2 as a master), `SetVoltage` (the ADC), `PwmOutput` (LEDC),
and `RmtFrameSent`; the pins those peripherals are routed to are not checked. The app opens it in a window (Boards >
Seeed Studio XIAO ESP32C3).

## The ESP32-C6 chip

`Esp32C6` in `UBoardSim.Esp32.C6` is the ESP32-C6. It holds the HP core, an RV32IMAC core (`RiscVCpu` with
`RiscVCoreConfiguration.Esp32C6`), on an `Esp32C6Bus`, and the LP core (`Esp32C6LpCore`), and boots from the mask ROM
(`esp32c6_rev0_rom.elf` from espressif/esp-rom-elfs; not in this repository): the ROM loads the second-stage
bootloader from flash at 0x0, which reads the partition table at 0x8000 and loads the application. The blocks whose
registers match the ESP32-S3's or ESP32-C3's are their models; the C6's PCR, low-power blocks, interrupt controller,
CLINT, cache controller, and analog I2C master are its own (`Esp32C6Blocks.cs`, `Esp32C6LowPower`). The references are
the ESP32-C6 Technical Reference Manual (version 1.2) and ESP-IDF's register headers for the chip.

- Memory: the 512 KB HP SRAM (0x40800000), the 320 KB ROM (0x40000000), the 16 KB LP SRAM (0x50000000), and 4 MB of
  flash through the cache at 0x42000000 (a 16 MB window, read-only), mapped by 256 MMU entries that the program
  reaches through SPI0's SPI_MEM_MMU_ITEM_INDEX and SPI_MEM_MMU_ITEM_CONTENT, with pages of 64, 32, 16, or 8 KB
  (SPI_MEM_MMU_PAGE_SIZE). The instruction and data buses see the same addresses. The chip has no PSRAM. The
  peripherals take 8, 16, and 32-bit accesses; a narrow write merges into the register. The Permission
  Control module is not modeled.
- Timing: the high-performance core's instructions, cache misses, and accesses to peripherals take the cycles measured on
  an ESP32-C6 board (`RiscVTiming.Esp32C6`, `Esp32C6Timing`, tools/measurements/c6_cycles), at the CPU clock the PCR selects (the 40 MHz crystal or
  17.5 MHz fast RC oscillator with its dividers, or the 480 MHz PLL divided to 160, 120, or 80 MHz), in turns of 64
  steps. Time is kept in ticks of a 160 MHz reference clock; each timer group and its watchdog count the clocks that the
  PCR selects for them,
  the system timer counts at 16 MHz, and the RTC slow clock runs at 136 kHz. While the core waits in WFI with no
  interrupt offered, time skips to the next device deadline.
- Interrupts: the interrupt matrix (INTMTX) routes the 77 sources (numbered by its map registers) to CPU interrupts,
  and the interrupt controller (`Esp32C6InterruptController`, at 0x20001000 where the ROM and ESP-IDF reach it) gives
  the 28 external interrupts an enable, a type (level, or edge latched until CPU_INT_CLEAR), and a priority; it offers
  the core the enabled interrupts at or above the threshold, mie must also enable them, and the core takes the highest
  priority, the lowest number among equals, at mtvec + 4 x n (TRM section 1.6). The CLINT (`Esp32C6Clint`) raises
  the machine software interrupt (3) and timer interrupt (7), which come after any external interrupt (section 1.7).
  INTPRI holds the CPU-to-CPU software interrupts and reaches the controller's registers through its own offsets
  (taken to be the same registers, which the manual does not say).
- CSRs (`Esp32C6CoreCsrs`): the ESP32-C3's performance counter, GPIO, and trigger CSRs (4 triggers), mideleg, the
  user trap CSRs, the debug CSRs, and the PMA checker's CSRs, which hold what is written; the core has mie and mip and
  no standard counters.
- Peripherals: UART0 and UART1, the USB Serial/JTAG controller (ESP-IDF's secondary console, also the ROM's), the
  system timer, the two timer groups (one timer each) with their watchdogs, the GPIO matrix and IO_MUX's pulls, eFuse
  at 0x600B0800 with a MAC address, chip revision v0.1, and eFuse block revision v0.3, SPI0 and SPI1 against the flash,
  and SHA, as on the ESP32-S3; the PCR with the clock selection (`Esp32C6PowerClockReset`), the cache controller
  (`Esp32C6CacheController`, whose operations finish at once), the analog I2C master (`Esp32C6AnalogMaster`), and the
  low-power blocks (`Esp32C6LowPower`: the reset cause in LP_CLKRST, software resets through LP_AON, the RTC timer, the
  RTC watchdog, the random number generator, and the PMU's signals between the cores). AES, SHA, RSA, ECC,
  HMAC, and the digital signature work, the first four in the times measured on an ESP32-C6 (`Esp32C6EngineTimes`), and
  the PCR's clocks and resets act on the peripherals as on the board (`ModuleGates`). Blocks not listed, among them I2S,
  TWAI, PARL_IO, the LP UART and LP I2C, the radios, and Assist Debug, are register memory.
- Student peripherals: the GPIO matrix with the C6's fields (`GpioMatrixLayout.Esp32C6`: the S3's 6-bit pin field and
  constants, an 8-bit output signal with SIG_GPIO_OUT_IDX 128; TRM chapter 7); LEDC (chapter 35, `LedcLayout.Esp32C6`:
  six channels, 20-bit resolution, LEDC_CONF at 0x1F0, the clock selected in PCR_LEDC_SCLK_CONF, and fades through
  the ranges of each channel's gamma RAM); I2C0 (chapter 29), the S3's model with its clock in PCR_I2C_SCLK_CONF; SPI2
  (chapter 28), the S3's model; the GDMA (chapter 4, `GdmaLayout.Esp32C6`: three channels from 0x70, separate IN and
  OUT interrupts, links into HP SRAM), moving SPI2's, AES's, and SHA's data and copying memory; the RMT (chapter 37,
  `CompactRmt`); the ADC controller's one-time sampling (chapter 39, `SarAdcController`, as on the C3); the pulse counter
  (`Pcnt`, at the C6's 40 MHz APB clock) and the motor control PWM (`Mcpwm`), the S3's models; and the temperature
  sensor. LEDC, I2C0, SPI2, the RMT, PCNT, and MCPWM count a fixed 80 MHz clock (`ClockDomain.Pll80`), divided as the
  PCR's registers say, and their lines are on the pins. ESP-IDF's GPIO, LEDC, I2C
  master, SPI master (with and without DMA), RMT TX, and ADC one-shot drivers run on them.
- LP core (`Esp32C6LpCore`): RV32IMAC at LP_FAST_CLK (20 MHz at reset) on a bus of LP SRAM, HP SRAM, and the
  peripherals (`Esp32C6LpBus`), asleep until the HP core wakes it through the PMU; it starts at 0x50000080, sleeps
  when it asks to, and restarts at the next wakeup when PMU_LP_CPU_SLP_RESET_EN is set. Its one interrupt is the PMU's;
  its other wakeup and interrupt sources are not modeled.
- Reset: a software or watchdog reset, or `Esp32C6.Reset`, resets the HP core, its CSRs, and the HP peripherals and
  boots the ROM again; memory keeps its contents, and resets other than power-on keep the low-power blocks, the LP
  core, and the eFuses. The strapping register samples GPIO9 (BOOT) and GPIO8 at a power-on
  reset, as the ESP32-C3's does. Sleep is not
  modeled.
- Debugging: `Esp32C6` is an `IRiscVDebugTarget` for the HP core, with breakpoints, watchpoints, and steps through
  `CoreExecutionControl`, and its watchdogs disabled at a halt; `RiscVGdbStub` serves it to GDB with the C6's CSR
  names (`RiscVGdbStub.Esp32C6CsrNames`).

`XiaoEsp32C6` and `Esp32C6DevKitC1` in `UBoardSim.Esp32.Boards`, on `Esp32C6Board`, are the Seeed Studio XIAO ESP32C6
(4 MB of flash, header pins D0 to D10 on GPIO0, 1, 2, 21, 22, 23, 16, 17, 19, 20, and 18, and the user LED on GPIO15,
from Seeed's pin map) and Espressif's ESP32-C6-DevKitC-1 with an ESP32-C6-WROOM-1-N8 module (8 MB of flash, the GPIOs
of headers J1 and J3, and the RGB LED on GPIO8, from Espressif's user guide); both have the BOOT button on GPIO9, the
RESET button, and USB serial input to the USB Serial/JTAG controller. `Esp32C6Board` connects parts as the XIAO
ESP32C3 does (`AddI2cDevice`, `SpiDevice`, `SetVoltage`, `PwmOutput`, and `RmtFrameSent`), and the DevKitC-1's
`RgbLedColor` is the color of the last WS2812 frame an RMT channel sent while the GPIO matrix routed it to GPIO8.

## The Xtensa core

`UBoardSim.Xtensa` is the processor core of the ESP32-S3: Xtensa LX7 in Espressif's configuration (LX7.0.12, from
the ESP-IDF file `components/xtensa/esp32s3/include/xtensa/config/core-isa.h`). It depends only on `UBoardSim.Debug`
(for a debugger's control of the chip); the chip around it reaches the core through `IXtensaBus` (memory reads, writes, and instruction fetches) and
`XtensaCpu.SetInterruptLine`. The classic ESP32's LX6 cores run on the same core with `XtensaCpu.Lx6` set, which gives
CONFIGID0 and CONFIGID1 the ESP32's values and lets RUR and WUR reach its user registers 234 to 236 (F64R_LO,
F64R_HI, and F64S); other instructions that the LX6 does not have are not refused. A host can hook an address
(`XtensaCpu.SetHook`): its function runs before the instruction there and may send the core elsewhere, which is how
the Wi-Fi bridge (`FirmwareHooks`) runs host code in place of a program's functions and calls the program's own.

- Instructions: the core instruction set; the code density (16-bit) instructions; 64 physical address registers in
  windows of 16, with the window overflow check, the overflow and underflow exceptions, ENTRY, RETW, MOVSP and its
  Alloca exception, and ROTW; zero-overhead loops; MUL16, MULL, MULUH, MULSH, and the 32-bit divides with their
  divide-by-zero exception; MIN and MAX, NSA, SEXT, CLAMPS, SALT; the boolean registers; MAC16 with its 40-bit
  accumulator; S32C1I; L32R with LITBASE; the region protection option, whose closed regions refuse a
  core's accesses; the debug option's two breakpoints and two watchpoints, among them ESP-IDF's at the end of each stack; and single precision floating point with its coprocessor enable (CPENABLE bit 0).
- Exceptions and interrupts: exception architecture 2 (the user, kernel, and double exception vectors, EPC1, DEPC,
  EXCCAUSE, and EXCVADDR); 32 interrupts at the ESP32-S3's levels and types (level, edge, software, timer, and the
  NMI) with PS.INTLEVEL, PS.EXCM, and INTENABLE; the high-priority interrupt levels 2 to 7 with EPCn and EPSn and
  RFI; the CCOMPARE0 to CCOMPARE2 timers; WAITI; and the debug exception for BREAK.
- Timing: CCOUNT counts one cycle per instruction. Instruction timing (load delays, branch penalties, the loop
  buffer) is not modeled.
- Floating point: IEEE 754 single precision in all four FCR rounding modes, with subnormals and FSR's exception flags. A NaN
  result is an operand made quiet (the addend of a multiply-add first, then ft, then fs), or 0x7FC00000. The library's
  sequences for division and square root run step by step (`XtensaCpu.FloatSteps.cs`): DIV0.S and SQRT0.S look up a first
  approximation of 7 bits, MADDN.S refines it, and MKDADJ.S, ADDEXPM.S, ADDEXP.S, and DIVN.S scale and round the result. All
  of these, and RECIP0.S and RSQRT0.S, give what a Feather ESP32-S3 TFT gave (`tools/measurements/s3_float`).
- Vector extension (the ESP32-S3's cores only): all 217 EE instructions of the Technical Reference Manual's
  chapter 1 (Processor Instruction Extensions, PIE) and the compiler's LD.QR, ST.QR, and MV.QR, on the eight 128-bit
  QR registers, the 40-bit ACCX, the 320-bit QACC (QACC_H and QACC_L), SAR_BYTE, FFT_BIT_WIDTH, UA_STATE, and the
  8-bit GPIO_OUT and GPIO_IN ports (`XtensaCpu.Pie.cs`). The encodings (`XtensaPie.cs`) come from Espressif's
  toolchain (`tools/gen_xtensa_pie.py`). Using the PIE state with CPENABLE bit 3 clear takes the Coprocessor 3
  Disabled exception (cause 35), and EE.LDF and EE.STF with bit 0 clear take Coprocessor 0 Disabled, as FreeRTOS's
  lazy context switch expects. Each takes one cycle, and gives the results a Feather ESP32-S3 TFT gave for 4526 cases
  of random operands, shift amounts, addresses, and coinciding registers (`tools/measurements/s3_pie`). ESP-DSP's ESP32-S3 kernels (FFT, FIR, dot products, add and
  multiply) give the results of its ANSI C versions (`tests/XtensaPrograms/esp_dsp`; `tools/build_esp_dsp_program.sh` builds the program, which is not kept in the repository). GAPS.md S3-2 lists what is
  estimated or unverified.
- Not emulated: the debug option's on-chip debug mode (LDDR32.P, SDDR32.P, RFDO, RFDD, breakpoint registers); and the
  performance monitor.

The decoder accepts exactly the encodings that the GNU disassembler for this configuration
(`xtensa-esp32s3-elf-objdump`, binutils from Espressif's toolchain) accepts, and `XtensaDisassembler` gives the same
text. This was compared over every 24-bit and 16-bit encoding when the decoder was written, and for the vector
extension over every 24-bit word of op0 0 and 4 and a million random 32-bit words; the test suite keeps a sample of
them (see `XtensaTests` and `XtensaPieTests`).

## The RP2040 chip

`Rp2040Chip` in `UBoardSim.Rp2040` is the RP2040. It holds two `CortexM0Plus` cores and boots from the 16 KB boot ROM
(not in this repository: build it from raspberrypi/pico-bootrom-rp2040, or read it from a board). Core 0 reads the
second-stage bootloader from flash through the SSI, checks its CRC, and runs it; boot2 sets the flash up for quad
reads and starts the program. Core 1 waits in the ROM until core 0 launches it through the FIFO. `LoadUf2` writes a UF2
file's RP2040 blocks into the flash.

- Memory: the ROM, 2 MB of flash (a Winbond W25Q16JV, as on the Raspberry Pi Pico) read through the XIP window at
  0x10000000 and its aliases, the XIP cache as SRAM at 0x15000000, the 264 KB of SRAM striped at 0x20000000 and bank by
  bank at 0x21000000, and the USB RAM. The XIP cache's hits, misses, flushes, and counters are modeled (`XipCache`), and
  a read that reaches the flash stalls the core 73 cycles, as on a Pico.
- Timing: each core takes the Cortex-M0+'s cycle counts (see the core) at clk_sys, in turns of 64 cycles; a read of an
  APB register takes 3 cycles and a write 4. Time is kept in picoseconds, and clk_sys and clk_ref follow the clock
  registers: the ring oscillator (taken as its nominal 6.5 MHz), the 12 MHz crystal, and the two PLLs. While both cores
  sleep, time skips to the next timer alarm.
- Peripherals: the clock generators with the frequency counter, the crystal and ring oscillators, the PLLs, the reset
  controller and power-on state machine (blocks come out of reset at once; PWM, the ADC, SPI, I2C, DMA, PIO, and USB put
  into reset start again in their reset state, the timer only stops counting, and the other blocks keep their
  registers), the watchdog with its tick generator, scratch registers, and reset, the microsecond timer with its four
  alarms, both UARTs (each byte goes out at once, and the TX pin carries it bit by bit), the SSI with the flash's
  commands, the GPIO pins (SIO and peripheral outputs, function select, overrides, pad pulls, outside drive, and edge
  and level interrupts to each core), SIO (CPUID, the GPIO registers, the inter-core FIFOs, the spinlocks, and the
  dividers, whose results are ready at once), and PWM, the ADC, SPI, I2C, DMA, both PIO blocks, and USB (see [The RP2040
  and RP2350 peripherals](#the-rp2040-and-rp2350-peripherals)), and the RTC (`Rtc`: the date and time on clk_rtc with
  leap years and the alarm, and the synchronization delays a Pico showed). SIO's interpolators (`Interpolator`) have
  their blend and clamp modes, and SYSCFG selects the interrupts that are each core's NMI.
- Bus: writes to the ROM are ignored, as the hardware ignores them (TinyUSB writes through a null pointer for
  endpoint 0).
- Reset: a watchdog reset restarts the cores and peripherals from the boot ROM; SRAM, the flash, and the watchdog's
  scratch registers and REASON keep their contents. A core's SYSRESETREQ restarts that core alone from the boot ROM,
  and every other block keeps its state, as on a Pico (tools/measurements/rp_reset): the other core runs on, and the
  boot ROM resets the timer through RESETS. PSM FRCE_OFF's PROC1 bit holds core 1 in reset, as pico-sdk's
  `multicore_reset_core1` uses it.

## The RP2350 chip

`Rp2350Chip` in `UBoardSim.Rp2350` is the RP2350. It holds two `CortexM33` cores and two Hazard3 cores (`RiscVCpu`), of which each core slot runs one, and boots from the
32 KB boot ROM (not in this repository: `bootrom-combined.bin` from the A4 release of raspberrypi/pico-bootrom-rp2350).
Core 0 runs the ROM's boot path: its self-checks through the redundancy coprocessor, the SAU and MPU checks, the
random seeds from the TRNG through SHA-256, the OTP flags, and the flash scan, which finds the program's IMAGE_DEF
block and enters it. Core 1 waits in the ROM until core 0 launches it through the FIFO. `LoadUf2` writes a UF2
file's RP2350 Arm or RISC-V blocks into the flash. For a RISC-V program the ROM sets OTP's ARCHSEL and resets the cores,
which start again as Hazard3 cores and enter it.

- Memory: the ROM (writes are ignored, as the boot ROM expects), 4 MB of flash (as on the Raspberry Pi Pico 2) read
  through the QMI's XIP windows with their address translation, the XIP cache as SRAM at 0x13FFC000, the 520 KB of SRAM,
  the 1 KB boot RAM with its atomic aliases and boot locks, and the USB RAM. The XIP cache (`Xip`) holds lines of the
  flash, with pinning, maintenance, and its counters, and each miss takes the time the QMI's registers give it.
- OTP: 4096 rows, blank but for a Pico 2 W's factory rows (its chip ID, random ID, oscillator calibrations, and GPIO
  count, so pico-sdk's unique board ID is 452ED68DA86C4FB4) unless a test or a program writes them, read through the ECC
  and raw windows; ECC reads correct one wrong bit (two wrong bits read uncorrected, or fault through the guarded
  window) and undo the bit-repair inversion, and the critical flags take a 3-of-8 vote. Programming goes through the
  SBPI bridge as the boot ROM's `otp_access` drives it, and takes effect at once; the programming voltages and timings
  it sets have no effect. Each page's Secure and Non-secure locks, its access keys, and SW_LOCK refuse reads and
  programming.
- Security: the IDAU (the ROM exempt except its secure gateway region, which is Non-secure callable), which the cores
  check accesses against with their SAU and MPU, and ACCESSCTRL (`Accessctrl`), which refuses an access that a block's
  permissions do not allow, by security state, privilege, and bus manager, with a bus fault. A RISC-V core's User mode
  is Non-secure. The Non-secure state has its own SIO FIFOs, doorbells, and spinlocks, reaches the GPIOs that
  GPIO_NSMASK gives it (whose interrupts go to IO_IRQ_BANK0_NS), and has the interpolators and the TMDS encoder that
  PERI_NONSEC assigns to it. Each DMA channel, interrupt line, and pacing timer has its own security level, which the
  DMA's MPU checks too; PIO blocks open to the Non-secure state are separated from the others and from Secure GPIOs.
- Coprocessors: the GPIO coprocessor (the SIO output, output enable, and input registers, which pico-sdk uses for
  `gpio_put`), the redundancy coprocessor (salts, canaries, boolean and integer checks, and the step counter; a failed
  check is a fault), and the double-precision coprocessor (DCP), which pico-sdk uses for `double` arithmetic and
  conversions. The DCP's results are correctly rounded to nearest even with subnormals flushed to zero, as the
  hardware's; products that software writes back (dmul, pico-sdk's fma) are rounded from what it wrote, but the
  refined quotients and roots that division and square root write back are replaced by the correctly rounded result,
  so the fast variants (ddiv_fast, sqrt_fast) can differ from the hardware in the last bit. The datasheet does not
  give the bit layouts of the status reads (RCMP, RXVD, REFD); the model's follow how pico-sdk tests them.
- Timing: each core takes the Cortex-M33's cycle counts (see the core) at clk_sys, with the bus's wait states and the
  fetches of code in flash as measured on a Pico 2 W, in turns of 64 cycles. Time is kept in picoseconds, and clk_sys
  and clk_ref follow the clock registers: the ring oscillator (taken as a nominal 96 MHz before its divider), the 12 MHz
  crystal, and the two PLLs. The tick generators divide clk_ref into the timers', the watchdog's, SysTick's, and the
  RISC-V platform timer's ticks. While both cores sleep, time skips to the next timer alarm.
- Peripherals: the clock generators with the frequency counter, the oscillators and PLLs, the reset controller and
  power-on state machine (blocks come out of reset at once), the power manager (password-protected writes, power state
  requests that take effect at once, the scratch and boot registers, which a reset keeps, and the always-on timer, which
  runs on through a reset, from the crystal or the low-power oscillator with its alarm), the watchdog, the two timers,
  both UARTs (each byte goes out at once), the QMI's direct mode with the flash's commands, the TRNG (seeded, so runs
  repeat), the SHA-256 accelerator (word, halfword, and byte writes, its 57-cycle digest, and its DREQ), HSTX on GPIO 12
  to 19 with its command expander, TMDS, generated clock, and coupled mode (`Hstx`), the XIP streaming FIFO and XIP_AUX,
  SYSINFO (an RP2350A in the QFN60 package), the GPIO pins (SIO, coprocessor, and peripheral outputs, function select,
  overrides, pads with their isolation latch, outside drive, and edge and level interrupts to each core), SIO (CPUID,
  the GPIO registers, the 4-deep inter-core FIFOs, the spinlocks, the doorbells, MTIME, the interpolators, and the TMDS
  encoder), and PWM (12 slices), the ADC, SPI, I2C, DMA (16 channels), the three PIO blocks, and USB (see [The RP2040
  and RP2350 peripherals](#the-rp2040-and-rp2350-peripherals)). The other registers come from pico-sdk's register
  definitions with their reset values. The glitch detector fires only by TRIG_FORCE.
- Reset: a watchdog reset or the cores' SYSRESETREQ restarts the cores and peripherals from the boot ROM; SRAM, the
  flash, the OTP, and the watchdog's and power manager's scratch registers keep their contents. A reset by the glitch
  detector clears the watchdog's scratch registers. PSM FRCE_OFF's PROC1 bit resets core 1 alone, as pico-sdk's
  `multicore_reset_core1` does.

## The RP2040 and RP2350 peripherals

`PeripheralSet` in `UBoardSim.Rp2040.Peripherals` holds the peripherals the two chips share in design, each with the
RP2350's additions where it has them. They advance with the cores' turns of 64 cycles of clk_sys (clk_peri for SPI
and the UARTs' pins, clk_adc for the ADC); while a DMA channel moves data to or from a peripheral's FIFO they take
turns 16 cycles at a time, and while an SPI controller shifts with a PIO block running, 1 cycle at a time. While the
cores sleep, time skips ahead at most 10 µs at a time while a peripheral is busy, so its interrupts wake the cores
promptly. What is connected from outside (`PeripheralConnections`: the devices on each SPI and I2C bus, the ADC's
input voltages and the die temperature, and the computer on the USB cable) lasts through resets. A peripheral that
drives a pin shows its level there, so a pin driven from outside with another pin's level (as a jumper wire does)
carries signals from one peripheral to another; the GPIO change handler receives the clk_sys cycle of each change.

- PWM (`Pwm`): 8 slices (12 on the RP2350), each a 16-bit counter with its fractional divider, free-running or
  phase-correct, channels A and B with inversion, double-buffered CC and TOP (taken at the wrap, or at once while the
  slice is stopped), the wrap interrupt (two on the RP2350) and DREQ, and the B pin as a level gate or rising or falling
  edge input to the divider (every edge counts, from either of the slice's B pins). A stopped slice's pins hold their
  levels. A PIO block reading a PWM pin sees the counter at its own cycle.
- ADC (`Adc`): one-shot and free-running conversion (96 cycles of clk_adc each; free-running conversions start at the
  divider's ticks, fraction included, and a tick during a conversion is lost), round robin, the 8-sample FIFO with its
  shift, threshold, interrupt, and DREQ, and the temperature sensor (0.706 V at 27 °C, falling 1.721 mV per degree). An
  input reads the voltage set for it, else 3.3 V or 0 V for its pin's digital level. Conversions are exact: no noise,
  offset, or nonlinearity, and ERR is never set.
- SPI (`Spi`, a PL022): both FIFOs, frames that take their data size times the bit period, the interrupts and DREQs,
  loopback, devices on the bus (`ISpiDevice`, selected by their chip select; another SPI controller in device mode is
  one), and SCK, TX, and CSn carrying each frame bit by bit in the Motorola, TI, and Microwire formats, as a Pico 2 W's
  pins do. With no device selected and no loopback, the answer is read from the RX pin. The receive timeout comes 32 bit
  periods after the last frame.
- I2C (`I2c`, a DW_apb_i2c): controller and target modes, IC_DATA_CMD with its restart and stop bits, the bus timing
  of 9 SCL periods a byte, the abort on an address or byte nobody acknowledges, the FIFOs with their thresholds,
  interrupts, and DREQs, and clock stretching while a target's FIFO is empty or full. The bus is transaction-level
  (`I2cBus`, `II2cTarget`): devices answer each byte, and two controllers on one bus object reach each other. The
  SDA and SCL pins are not driven, so a PIO program that drives I2C on pins finds no devices.
- DMA (`Dma`): 12 channels (16 on the RP2350), the four register aliases with their triggers and null triggers, transfer
  sizes, increments (the RP2350's decrement and double step), byte swap, the read or write ring, chaining, IRQ_QUIET,
  the interrupts (two lines, four on the RP2350), MULTI_CHAN_TRIGGER, abort, the four fractional timers, the sniffer
  (CRC-32, CRC-16-CCITT, either bit-reversed, XOR parity, and the sum, with OUT_REV and OUT_INV), and the RP2350's
  TRANS_COUNT modes (TRIGGER_SELF and ENDLESS). A channel waits for its DREQ: a FIFO with room or data, or a counted
  pulse (a PWM wrap, a timer), which it counts while it is idle or paused by EN too. Transfers take one cycle each; a
  bus error stops the channel with READ_ERROR or WRITE_ERROR. The RP2350's security levels and MPU are enforced, and a
  channel started with no transfers, or aborted, chains only if it was the last to write (errata RP2350-E5 and E8).
- PIO (`Pio`): 2 blocks (3 on the RP2350) of 32 instructions and four state machines each, with their clock
  dividers, FIFOs (joined or not), shift registers with autopush and autopull, side-set (optional, or on pin
  directions), delays, wrap, the 8 IRQ flags (with relative indexes, and the RP2350's PREV and NEXT), every
  instruction (and the RP2350's MOV to PINDIRS, WAIT JMPPIN, MOV to and from the RX FIFO's storage, the IRQ status
  source, IN_COUNT, GPIOBASE, and RXF_PUTGET), instructions executed through SMx_INSTR, OUT EXEC, and MOV EXEC, the
  FIFO debug flags, the interrupts, and the DREQs. The state machines step together one cycle at a time; a delay, a
  JMP X-- or Y-- loop to itself, or a stall that only another block could end is skipped rather than stepped. Inputs
  are read without the 2-cycle synchronizer, side-set wins over OUT and SET on the same pin, and higher-numbered
  state machines win when two write the same pin.
- USB (`UsbController` and `UsbHost`): the device controller's registers and DPRAM (the setup packet, the endpoint
  and buffer control words, and the buffers, single or double), BUFF_STATUS per buffer or per double buffer, NAK and
  STALL, bus reset, SETUP_REC, start of frame each millisecond, and the interrupts, as TinyUSB drives them. The
  computer on the cable resets the bus and enumerates the device as an operating system does, reads its product and
  manufacturer strings, configures it, and opens each CDC ACM serial port (115200 baud, DTR and RTS raised), reading
  what the device sends and sending what it is given; it reads HID interfaces' reports too. It polls every 20 µs
  while it has work and every 250 µs otherwise, without the bus's bit timing. Host mode is not modeled.
- UART pins: each byte written still goes out at once, but the TX pin carries it at the baud rate with its start,
  data, parity, and stop bits, after the bytes before it. The RX pin is not read: the UART receives the bytes given
  to `Uart.Receive`, as the Pico window's console does. `UartPinDecoder` reads 8N1 serial back from a pin's changes.

## The Cortex-M0+ core

`UBoardSim.Arm` is an Arm Cortex-M0+ core (ARMv6-M), the core of the RP2040. It depends only on `UBoardSim.Debug`
(for a debugger's control of the chip); the chip around it
reaches the core through `IArmBus` (memory reads and writes; a refused access is a HardFault) and
`CortexM0Plus.SetInterruptLines`. The core handles its own System Control Space (0xE000E000 to 0xE000EFFF), as each
RP2040 core has its own.

- Instructions: the ARMv6-M Thumb instruction set, with BL, MSR, MRS, DMB, DSB, and ISB as its 32-bit instructions.
  An undefined instruction, BKPT (with no debugger), and a BX, BLX, or POP to an address with bit 0 clear raise a
  HardFault.
- Stacks and modes: thread and handler mode, the main and process stack pointers (CONTROL.SPSEL), and nPRIV, which
  limits MSR; the MPU's registers are memory, and accesses are not checked.
- Exceptions: reset, NMI, HardFault, SVCall, PendSV, SysTick, and 32 external interrupts with 2-bit priorities,
  preemption, PRIMASK, the 8-word stack frame with its alignment bit, and EXC_RETURN. Interrupt lines are level
  sensitive: a line still asserted when its handler returns makes the interrupt pending again. A fault in the
  HardFault or NMI handler stops the core (lockup).
- NVIC, SysTick, and system control block: ISER, ICER, ISPR, ICPR, the priority registers, CPUID, ICSR, VTOR, AIRCR
  (SYSRESETREQ calls `SystemResetRequested`), SCR (SLEEPONEXIT), SHPR2, SHPR3, and SysTick counting the processor
  clock or a reference clock the chip drives (`CountSysTickReference`).
- Sleep: WFI waits for an interrupt that could preempt (or would, but for PRIMASK); WFE also wakes on an event (SEV on
  the other core, `SignalEvent`) and returns at once if the event register is set.
- Timing: the Cortex-M0+ Technical Reference Manual's cycle counts for zero-wait-state memory and the single-cycle
  multiplier the RP2040 has; exception entry takes 15 cycles, and a return adds 10 to its instruction's, an estimate.

## The Cortex-M33 core

`UBoardSim.Arm` also has an Arm Cortex-M33 core (`CortexM33`: Armv8-M Mainline with the DSP extension and the
single-precision floating-point unit), the Arm core of the RP2350. Like the Cortex-M0+, it reaches the chip through
`IArmBus` and `SetInterruptLines` and handles its own System Control Space. It starts in the Secure state, where the
RP2350's boot ROM and pico-sdk programs stay by default, and has the Security Extension's Non-secure state.

- Instructions: the Thumb instruction set with its 32-bit encodings: IT blocks, the modified immediates, bit-field
  operations, hardware division, the DSP instructions (saturation, the parallel additions and subtractions with the
  GE flags, SEL, the halfword and dual multiplies), exclusive loads and stores, load-acquire and store-release, TBB
  and TBH, and TT. Unaligned loads and stores work except where the architecture forbids them.
- Floating point: S0 to S31 and FPSCR; arithmetic, fused multiply-add, square root, comparisons, conversions to and
  from integers, fixed point, and half precision; and the Armv8 additions (VSEL, VMAXNM, VMINNM, VRINT, and VCVTA,
  VCVTN, VCVTP, VCVTM). Results are rounded once by FPSCR.RMode, with the default-NaN and flush-to-zero modes and the
  cumulative exception flags.
- Coprocessors: MCR, MRC, MCRR, MRRC, and CDP to coprocessors 0 to 7 go to the chip's `IArmCoprocessor`s (the RP2350's
  GPIO, double-precision, and redundancy coprocessors). CPACR grants access to each coprocessor and to the
  floating-point unit; an instruction without access faults (NOCP).
- Stacks and modes: thread and handler mode, the main and process stack pointers, and nPRIV. MSPLIM and PSPLIM are
  checked (STKOF). Fetches, loads, stores, and exception frames are checked against the MPU.
- Security: each state's own stack pointers, CONTROL, PRIMASK, BASEPRI, FAULTMASK, VTOR, MPU, SysTick, and fault
  registers, with the Non-secure ones at 0xE002E000 for the Secure state; memory attributed by the SAU and the chip's
  IDAU; BLXNS, BXNS, SG, and the function return; VLSTM and VLLDM; exceptions between the states, which hide the Secure
  registers from a Non-secure handler; SecureFault; and AIRCR's PRIS and BFHFNMINS, NVIC_ITNS, and NSACR.
- Exceptions: 52 external interrupts with 4-bit priorities by default, priority grouping (AIRCR.PRIGROUP), PRIMASK,
  BASEPRI, and FAULTMASK; MemManage, BusFault, and UsageFault with their enables and status registers (CFSR, HFSR,
  BFAR), escalating to HardFault when disabled; CCR's traps for division by zero and unaligned accesses; the 8-word
  stack frame, or the 26-word frame with S0 to S15 and FPSCR when CONTROL.FPCA is set, stored when the handler first
  uses the floating-point unit (FPCCR.LSPEN) or at once; faults that arise while an exception is entered or left;
  tail-chaining; and lockup on a fault in the HardFault or NMI handler. Exception entry and return clear the exclusive
  monitor.
- NVIC, SysTick, and system control block: as on the Cortex-M0+, plus STIR, SHPR1, SHCSR, CPACR, FPCCR, and the
  feature registers MVFR0 to MVFR2.
- Timing: the Cortex-M33 Technical Reference Manual does not list instruction timing, so cycles follow 266 loops and 968
  divisions measured on a Pico 2 W running from SRAM (`tools/measurements/rp2350_timing` and `rp2350_timing2`; GAPS.md
  RP2350-5). An instruction takes 1 cycle, loads and stores included; a taken branch 2; a load to PC 3 more than its
  load; LDRD and STRD 2; LDM, STM, PUSH, and POP 1 per register; 16-bit MULS 2; UDIV and SDIV 1 to 11 by the difference
  in the operands' significant bits; APB reads and writes 1 and 2 more. A load's or a division's result read early (as
  an operand or address) in the next cycle waits 1. VDIV and VSQRT issue in 1 cycle, with their result 15 cycles later
  and the divider busy for the first 14 of them. Two 16-bit instructions issue together when the second is NOP, IT, B,
  or `B<c>` (a taken `B<c>` only when the first did not write the flags). Exception entry and return take an estimated
  12 cycles each.

## The RISC-V core

`UBoardSim.RiscV` is an RV32I core in machine mode, with user mode, for the ESP32-C3 (RV32IMC), the ESP32-C6
(RV32IMAC), and the RP2350's Hazard3 cores (RV32IMAC with Zba, Zbb, Zbs, Zbkb, Zcb, and Zcmp). It depends only
on `UBoardSim.Debug`; the chip around it reaches the core through `IRiscVBus` (memory reads, writes, and instruction
fetches; a refused access is an access fault), `RiscVCpu.SetInterruptLines` (the bits of mip), and
`IRiscVCustomCsrs` (the chip's own CSRs). A `RiscVCoreConfiguration` gives each chip's differences; the
ESP32-C3's and the ESP32-C6's HP and LP cores' are taken from their Technical Reference Manuals (the reset vectors
the manuals do not give from the entry points of Espressif's ROM ELF files, 0x40000000), and Hazard3's from its
documentation. The ESP32-C3, ESP32-C6, and RP2350 chips use the core (see [The ESP32-C3 chip](#the-esp32-c3-chip),
[The ESP32-C6 chip](#the-esp32-c6-chip), and [The RP2350 chip](#the-rp2350-chip)).

- Instructions: RV32I, M, A, C, Zicsr, Zifencei, Zba, Zbb, Zbs, Zbkb, Zcb, and Zcmp, each selectable
  (`RiscVExtensions`); an instruction of an extension the chip lacks raises the illegal instruction exception. FENCE
  and FENCE.I do nothing, since the core completes each access before the next and fetches each instruction as it
  runs it.
- Privileged architecture: machine and user mode; mstatus (MIE, MPIE, MPP, MPRV, TW), misa, mtvec in direct and
  vectored mode (or vectored only, with its base aligned as the chip requires), mscratch, mepc, mcause, mtval, mie,
  mip, mvendorid, marchid, mimpid, mhartid, mconfigptr, mcycle, minstret, mcountinhibit, mcounteren, the unprivileged
  cycle and instret, and PMP registers (Hazard3's are enforced, `Hazard3Pmp`; the Espressif chips' keep what is written). CSR access
  follows the privileged specification: a missing CSR, one above the current privilege level, a write to a read-only
  CSR, or a counter that mcounteren keeps from user mode raises the illegal instruction exception.
- Traps: the instruction address misaligned (without C), access fault, illegal instruction, breakpoint, load and
  store/AMO address misaligned, and environment call exceptions; ECALL, EBREAK, MRET, and WFI. Interrupts are level
  sensitive and taken in the specification's order (external, software, timer, then the lowest numbered), or in an
  order the chip chooses (`RiscVCpu.SelectInterrupt`), as the ESP32-C3's interrupt controller does. A chip either
  performs misaligned loads and stores or traps them.
- Timing: Hazard3's cycle counts from its documentation, with its load-use stall, its backward branch predictor, and
  the extra cycle for a jump to a 32-bit instruction that is not 4-byte aligned. The ESP32-C3's and
  ESP32-C6's manuals give no instruction timing, so theirs was measured on real ones; the ESP32-C6's low-power core uses
  estimates: one cycle per instruction, two for loads, taken branches, and jumps, 18 for division, and 3 for trap entry.
- Debugging: EBREAK and C.EBREAK are break instructions to `CoreExecutionControl`, `RiscVWatchingBus` reports data
  accesses to its watchpoints, and `RiscVCpu.ReadGdbRegister` numbers the registers as GDB does for RISC-V (x0 to
  x31, the PC, then the CSRs from 65), as `RiscVGdbStub` gives them to GDB.
- Not emulated: the debug mode and trigger CSRs (dcsr, dpc, tselect, tdata1, tdata2), which a chip can add through
  `IRiscVCustomCsrs` (the ESP32-C3 adds its trigger CSRs as registers that hold their values); and the
  time CSR. Hazard3 has its triggers, its interrupt controller (Xh3irq), Xh3pmpm, Xh3power, and Xh3bextm.

`RiscVDisassembler` gives the text of llvm-objdump with its no-aliases option, and the disassembler and the core agree
on which encodings each chip's extensions allow. Where llvm-objdump decodes encodings that the specification
reserves on RV32 (shift amounts of 32 or more, C.LUI with an immediate of 0, CM.MVSA01 naming one register twice), the
core raises the illegal instruction exception.

## Processor cores

Each instruction-set family is a core project that a chip project builds on, and every core follows the same
pattern, so that the chips, the debugger, and uCSim (see [uCSim](#ucsim)) reach any
core the same way:

- One project per family (`UBoardSim.Arm`, `UBoardSim.RiscV`, `UBoardSim.Xtensa`, `UBoardSim.Hc11`), depending on
  nothing but `UBoardSim.Debug`. Its public types carry the family's prefix (`RiscVCpu`, `Hc11Opcode`).
- The CPU is a partial class, with instruction execution in a separate `<Prefix>Cpu.Execute.cs`. `Reset()` starts it
  from the reset vector, `Step()` runs one instruction (or takes one interrupt) and returns its cycles, and `Cycles`
  counts them since reset.
- The chip gives the core its memory through `I<Prefix>Bus`: reads and writes at each of the bus's widths and an
  instruction fetch. A bus that refuses an access throws `<Prefix>BusException`, and the core turns it into the
  family's fault.
- A static `<Prefix>Disassembler` in the same project gives the text of the family's reference tool, with a golden
  test against that tool's output.
- A core that a debugger attaches to has `I<Prefix>DebugTarget` over `CoreExecutionControl` and a watching bus for
  watchpoints.
- The chip (`UBoardSim.Rp2040`, `UBoardSim.Esp32`, `UBoardSim.Mc68hc11`) is a separate project with plain type names
  in its own namespace: the memory map, the peripherals, and the bus that connects them to the core.

The AVR's core, `UBoardSim.Avr`, keeps R0 to R31, the stack pointer, SREG, and, where the chip has them, RAMPZ and EIND,
which are also data addresses, and reaches the rest of the data space through `IAvrBus`. `AvrDataSpace`, in
`UBoardSim.Core` with the AVR's chips and boards, is that bus: each I/O register is an `AvrRegister`, which holds what is
written unless the peripheral it belongs to gives it a read or a write of its own. A second one is an error; bits that
writing 1 clears are declared as flags, by each peripheral that has some in the register; and any other peripheral that
depends on a register watches it. `AvrRegisterBitsConfigs` has, for each chip, the bits that an instruction can write where a
register lacks some: measured on an ATmega328P and an ATtiny2313A, and from avr-libc's headers for the others. A peripheral does not use the whole data space (`AvrRegisterTests` checks), which is for
tools and tests (`AvrCpu.Data`). An interrupt waits while its flag and enable bits are set in their registers,
and there is no other record of it (`AvrInterrupts`). What the chip's clock has yet to do is in `AvrClockEvents`, by clock domain, since the
sleep modes and the Power Reduction Register stop clocks. The instruction set is one
table, `AvrInstructionSet`, which the CPU decodes with, the assembler encodes with, and the disassembler names with; no
opcode may have two rows. The debug targets are `IAvrDebugTarget`, and for the 68HC11
`IHc11DebugTarget`, which `UBoardSim.Mc68hc11`'s simulator implements; uCSim's processor interface (`IProcessor`, in
`UBoardSim.Ucsim`) gives each processor's.

## The 68HC11 core

`UBoardSim.Hc11` is the Motorola 68HC11 core with its assembler, for teaching assembly language. It runs every
opcode of the M68HC11 Programming Reference Guide (M68HC11ERG Rev. 2.1) with the cycle counts the guide gives, the
condition codes of the M68HC11 Reference Manual (M68HC11RM Rev. 6.1), and the IRQ, XIRQ, SWI, illegal opcode,
and WAI behavior of the manual. STOP ends the program unless `StopEndsProgram` is false, which gives the manual's
STOP and S bit at reset ([STOP and the S bit](#stop-and-the-s-bit)). Wookie 2.3.6, a 68HC11 simulator, differs from the
Motorola documents in a number of places; `Hc11Behavior.Wookie` reproduces each difference, so a program gives
Wookie's results, and `Hc11Behavior.Specification` (the default) follows the documents.
`tools/measurements/wookie/WookieQuirks.md` lists every difference with the program that shows it.

- Assembler: `Hc11Assembler` takes Wookie's syntax in two passes (ORG, EQU, FCB, FDB, FCC, RMB, expressions,
  forward references, `<` and `>` to force direct or extended addressing) and writes Wookie's listing and an S19
  file. `tests/Hc11Golden` holds Wookie's own listings and S19 files for programs that use every opcode, and the
  assembler reproduces them byte for byte.
- Disassembler: `Hc11Disassembler` gives the assembler's syntax back, so its text assembles to the same bytes.
- Teaching support: `IHc11ExecutionObserver` tells the chip about each push, pull, and stack pointer load, so it can
  label the stack and catch an underflow; `Hc11InstructionHelp` describes each instruction.

`UBoardSim.Mc68hc11` is the MC68HC11A8 as Wookie presents it: Wookie's processor modes (full memory, Briefcase, and
the Rug Warrior bootstrap and expanded modes) with their memory maps, the parallel ports with PIOC's handshakes and
STRA, the main timer (TCNT with its prescaler, TOF, RTI, the output compares, and input capture on PA2-PA0) with
its interrupts, and a simulator with breakpoints, register and variable breakpoints, step back, the stack window,
the pin waveforms, and an explanation of each step in words. The SCI, SPI, and A/D registers keep what is written.

## Tests

The test suite (`tests/UBoardSim.Tests`) is a standard xUnit project, so Visual Studio shows it in **Test Explorer**
(Test > Test Explorer, then Run All Tests). From a command prompt in the repository folder:

```
dotnet test --project tests/UBoardSim.Tests
```

The tests in `TicTacToeSketchTests` run the tic-tac-toe reference sketch, built with the Arduino core and its libraries.
Its HEX file contains Arduino core code (LGPL), so it is not in this repository: build it with
`tools/build_arduino_sketch.sh` from the sources that `tools/fetch_arduino_sources.sh` checks out, and set the
environment variable `UBOARDSIM_TICTACTOE_HEX` to its path. Without it, those tests are skipped. The tests in
`MegaSketchTests` run `tests/Sketches/MegaCheck` on the Mega in the same way: build it with `BOARD=mega
tools/build_arduino_sketch.sh` (the command is in `MegaSketchTests.cs`) and set `UBOARDSIM_MEGA_SKETCH_HEX`. The sketch
tests in `ArduinoNanoEveryTests` and `NanoEveryCircuitTests` run `tests/Sketches/NanoEveryCheck`, built with
`BOARD=nano-every tools/build_arduino_sketch.sh ArduinoCore-megaavr` (with the `api` folder of ArduinoCore-API copied
into its `cores/arduino`), from `UBOARDSIM_NANO_EVERY_SKETCH_HEX`. The test `I2cModuleTests.Drv2605AdafruitSketch` runs
`tests/Sketches/HapticCheck` (an Uno with Adafruit_DRV2605 1.2.4 and Adafruit BusIO) the same way: build it with
`tools/build_arduino_sketch.sh ArduinoCore-avr ../tests/Sketches/HapticCheck/HapticCheck.ino build
Adafruit_DRV2605_Library Adafruit_BusIO` (with a checkout of github.com/adafruit/Adafruit_DRV2605_Library) and set
`UBOARDSIM_HAPTIC_HEX`. The same sketch runs on the bench board, so its Serial Monitor output can be compared. The tests
in `MegaBootloaderTests` that need the Mega's boot loader (GPL) load the Arduino AVR core's
`bootloaders/stk500v2/stk500boot_v2_mega2560.hex` from `UBOARDSIM_MEGA_BOOTLOADER_HEX` if it is set. Otherwise they
download it on first use from the bfiegelAtMissouri fork of the core at the commit of release 1.8.6, check its SHA-256
digest, and keep it in a `uBoardSim/test-files` folder in the local application data. If neither works, those tests are
skipped. The sketch tests in `NanoAndFioTests` run `tests/Sketches/AnalogAndTimeCheck`, built with `BOARD=nano` and
`BOARD=fio`, from `UBOARDSIM_NANO_SKETCH_HEX` and `UBOARDSIM_FIO_SKETCH_HEX`. `tests/Sketches/Dlc32I2s` drives the MKS
DLC32's 74HC595 through ESP-IDF's I2S driver (Arduino-ESP32 2.x or 3.x, board ESP32 Dev Module) in the Philips and
MSB-aligned formats; its serial output says what the model predicts in each phase, for comparison with a real board.
Built with Arduino-ESP32 3.3.12 (ESP-IDF 5.5.5), a DLC32 beeped in phases 2 and 3 only, as predicted.
`Esp32ClassicTests` runs that build's `Dlc32I2s.ino.merged.bin` (from Export Compiled Binary) when
`UBOARDSIM_DLC32_I2S_SKETCH` names it.

| Tests | What they check |
|:--|:--|
| `InstructionTests` | Each instruction's result, SREG flags, program counter, and cycle count (the avr8js instruction tests) |
| `InstructionSetTests` | Each chip running the multiply, JMP and CALL, and ELPM, EIJMP, and EICALL instructions it has and stopping at the rest (as avr-as allows them for its -mmcu); a stopped ATtiny85 taking no interrupt while its timer runs, and a reset starting it again; the debugger's stop; the 8-bit stack pointer of the ATtiny2313A, ATtiny25, and ATtiny24; the assembler's errors per chip and the ATmega2560's ELPM, EIJMP, and EICALL encodings; the disassembler's `IsOn`; the reserved opcodes of the ATmega328P, ATmega2560, ATtiny84, ATtiny24, and ATtiny2313A running as their measured neighbors and the unmeasured chips' as NOP; the ATtiny24/44/84's and ATtiny2313A/4313's multiply instructions running as NOP, their JMP and CALL running (past the end of the flash, wrapping), and their ELPM forms running as LPM, each reported; and every opcode the disassembler calls an instruction running as one, with the rest reported as reserved once per address |
| `ManualFlagTests` | The SREG results where uBoardSim follows the instruction set manual instead of avr8js |
| `GpioTests` | Port output and direction, listeners, PIN-register toggling, pin states, input pins, INT0, and pin change interrupts (the avr8js GPIO tests), a pin change listener that changes another pin, and a low level INT0 request ending when its sense control or enable changes |
| `PrescalerTests` | The free-running prescalers shared by Timer/Counter0 and Timer/Counter1 and Timer/Counter2's own: the first count at the prescaler's tick, PSRSYNC, TSM holding and releasing the timers, PSRASY in asynchronous mode, the prescaler's phase across PRR and power-down, and GTCCR on the ATtiny85 (TSM and PSR0 beside Timer/Counter1's bits) and the ATtiny2313A/4313 (no TSM) |
| `CompareMatchTests` | The compare match at the timer clock after TCNT0 equals OCR0A, a TCNT0 write blocking it (running, stopped, and the CTC clear) while an OCR0A write does not, and the fast PWM duty for OCR0A of 0, 0x7F, and 0xFF |
| `TimerInputSyncTests` | T0's synchronizer: the 3-cycle edge delay, a pulse within one cycle not counted, an external clock at half the system clock counted, and the edge detector following T0 while the timer uses its prescaled clock |
| `AttinyClockSourceTests` | The ATtiny chips' clock fuses. The ATtiny85's: each CKSEL and SUT setting's source, frequency, and start-up times (14 CK and the reset delay; the power-down start-up, with the PLL's lock delay), RSTDISBL lengthening the internal oscillators' shortest start-up, the RC oscillator and CKDIV8, a design's clock picking its fuses, the PLL as system clock (PLLE and PLOCK set, LSM not settable), the ATtiny15 compatibility mode (1.6 MHz whatever CKDIV8 and CLKPR, PLLE and PCKE set, Timer/Counter1 at 25.6 MHz), XTAL1 and XTAL2 on PB3 and PB4, and CKOUT on PB4 (not during reset, not with a crystal). The ATtiny84's and ATtiny2313A's: each source and its start-up times (the ATtiny2313A's RC oscillator at 4 or 8 MHz), the crystal taking PB0 and PB1 or PA0 and PA1, CKOUT on PB2 or PD2, and a design's clock picking its fuses. RESET (PB5, PB3, or PA2) reading 0 in its DDR, PORT, and PIN bits and resetting the chip, or with RSTDISBL a port pin that external reset leaves alone |
| `GdbServerTests` | The GDB server: attaching halts the board, the registers in avr-gdb's layout, register writes, memory in the flash, data, and EEPROM spaces (with 'X' binary escapes), a continue to a breakpoint and its stop reply, a step past a breakpoint, a write watchpoint, BREAK halting only with a debugger, detaching, "monitor reset", the TCP framing with acknowledgments, checksums, and the interrupt byte, and a halted board's time standing still |
| `DebugSetupTests` (`UBoardSim.App.Tests`) | The menu command that sets up debugging in the editors: `launch.json` and `debug_custom.json` with the newest installed GDB, in the sketch's folder and not the export's; a second use changing only its own entries and keeping comments; an AVR board with and without avr-gdb; and what it says when it cannot |
| `ProgramEditorTests` (`UBoardSim.App.Tests`) | Edit program: the editor it starts on Windows, macOS, and Linux, with and without VS Code; and the button for programs that are text |
| `PythonDebugTests` | Debugging CircuitPython code: the checks put into a program, and its lines kept, for every kind of statement and for a program cut off anywhere; and an editor's session with CircuitPython in a design: breakpoints, steps into, over, and out of a recursive function, variables, a pause, RESET and a saved change while stopped, and disconnecting |
| `SimulationRunnerTests` (`UBoardSim.App.Tests`) | A debugger stepping many times within a tick of the window's loop, and a halted design standing still; a simulation behind real time running nearly all the time, with the window's input between its turns |
| `ArmGdbStubTests` | The GDB server for the RP2040 and RP2350: attaching halting both cores while time goes on, the timers and the watchdog's countdown pausing for debug as their pause bits say, the cores as threads, the target description read in pieces, registers per core, a breakpoint and continuing past it, a step of each core, BKPT halting with the PC at it, write and access watchpoints, memory in SRAM, the flash through its XIP window, and holes, "monitor reset", and detaching |
| `RiscVGdbStubTests` | The GDB server for the ESP32-C3: attaching halting the core, the core as thread 1, the target description with GDB's RISC-V register numbers (the ABI names, the CSRs the core has from 65 with the chip's own CSRs named as OpenOCD names them, and priv at 4161), the 'g' and 'G' packets of x0 to x31 and the PC, CSR and priv reads and writes (read-only and absent registers refused), memory in SRAM1 on both buses with 'X' binary escapes and holes refused, a breakpoint and continuing past it, steps (also through vCont and from an address), C.EBREAK and EBREAK halting with the PC at them, write, read, and access watchpoints and the watching bus coming and going, the watchdogs disabled at a halt, while the core is halted, mpccr going on and a system timer unit standing still if its stall bit is set, and "monitor reset halt" |
| `XtensaGdbStubTests` | The GDB server for the ESP32, ESP32-S2, and ESP32-S3: the 'g' packet in Espressif's GDB's order for each chip, register writes, the cores as threads, a breakpoint at an odd address, steps, BREAK halting with the PC at it, a write watchpoint and its bus coming and going, the watchdogs disabled at a halt, and a halted core's cycle counter standing still while time goes on |
| `SerialProgrammingTests` | Serial programming with RESET low: Programming Enable's echo, the echo of each byte, instructions ignored before it, the signature, calibration, fuse, and lock bytes, a flash page and an EEPROM byte written and read back with RDY/BSY busy for tWD_FLASH, chip erase with and without EESAVE, fuse and lock bit writes, lock bit mode 2 stopping writes and mode 3 reading 0xFF until a chip erase, SCK periods too short to see, RESET high ending programming, the ATtiny85's signature on its pins, the flags for a written flash and fuses, and the flash written back as Intel HEX |
| `Esp32C3TimingTests` | An ESP32-C3's cache misses in QIO and DIO flash modes, as a XIAO took them: each word of a line, a line after another, the eighth and ninth line of a set, code, and loads that nothing waits for; divisions, traps, and peripheral accesses |
| `Esp32C6TimingTests` | An ESP32-C6's instructions, branches, peripheral accesses, and cache misses, line by line against what an ESP32-C6 board printed for the same sketches |
| `Esp32S3RegisterAuditTests` | An ESP32-S3's registers in 28 blocks, as a sketch finds them and after each peripheral's reset, against those a Feather ESP32-S3 TFT printed |
| `Esp32S3SleepTests` | A sketch's light sleeps, deep sleep, and restart on a Feather ESP32-S3 TFT taking the times, and keeping or losing the memory and the pins' outputs, that the real board printed; random numbers that differ at every start |
| `Esp32S3FaultTests` | A sketch's accesses to closed regions, to addresses with nothing there, to the instruction bus, and to parts of registers, and its store and load watchpoints, breakpoint, and stack overflow, each ending on a Feather ESP32-S3 TFT with the exception, value, and panic message that the real board printed |
| `Esp32S3UartTests` | UART1 of an ESP32-S3 printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_uart, with `UBOARDSIM_FEATHER_UART_SKETCH` and `UBOARDSIM_FEATHER_UART_DETAILS_SKETCH`; skipped without them): the FIFOs' sizes and overflow, frames and breaks on the line, baud rate detection, hardware and software flow control, AT command detection, the glitch filter, RXFIFO_FULL's raw bit, and where in a bit the receiver samples |
| `Esp32S3I2cTests` | I2C0 of an ESP32-S3 printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_i2c, with `UBOARDSIM_FEATHER_I2C_BUS_SKETCH` and `UBOARDSIM_FEATHER_I2C_MORE_SKETCH`; skipped without them): its lines' edges and raw interrupts with an idle bus, a stretched clock, and lines held low or high; time-outs, the bus clear, a lost arbitration, the FIFOs' ends, and what Arduino's Wire returns for each; and I2C0 as a slave against tools/measurements/s3_i2c_slave, with `UBOARDSIM_FEATHER_I2C_SLAVE_SKETCH` |
| `Esp32S3SpiTests` | SPI2 of an ESP32-S3 printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_spi, with `UBOARDSIM_FEATHER_SPI_LINES_SKETCH` and `UBOARDSIM_FEATHER_SPI_LENGTHS_SKETCH`; skipped without them): its seven lines in each clock mode, chip select's setup and hold, clock duties, bit orders, dual and quad phases, and what a read leaves in the buffer |
| `Esp32S3FloatTests` | An ESP32-S3's floating point unit printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_float, with `UBOARDSIM_FEATHER_FLOAT_SKETCH` and `UBOARDSIM_FEATHER_FLOAT_MORE_SKETCH`; skipped without them): each instruction's result and flags for pairs of special operands and in each rounding mode, the approximations' tables, the scaling of division and square root, NaN operands, and the library's division and the square root sequence with random operands |
| `Esp32S3PadTests` | An ESP32-S3's dedicated GPIO, GPIO matrix, IO MUX functions, interrupt enables, pulls, holds, and idle signals printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_pad_logic, with `UBOARDSIM_FEATHER_PADS_SKETCH` and `UBOARDSIM_FEATHER_SIGNALS_SKETCH`) |
| `Hazard3Tests` | Hazard3's additions to the RV32 core: its interrupt controller with priorities and preemption, memory protection with PMPCFGM0, triggers, sleep and unblock, custom instructions, and erratum E31 |
| `Rp2350RiscVTests` | The RP2350's RISC-V cores: with the boot ROM and RISC-V builds of pico-examples (UBOARDSIM_RP2350_ROM and UBOARDSIM_RP2350_RISCV_PROGRAMS; skipped without them), programs booting through the ROM's change of architecture; without them, software and timer interrupts, H3.BLOCK and H3.UNBLOCK, the GDB server, and User mode's Non-secure bus accesses |
| `CortexM33SecurityTests` | The Cortex-M33's Security Extension: calls and returns between the states, each SecureFault, exceptions in both directions, banked registers, interrupt targets and priorities, floating-point context, TT, the MPU, stack limits, exception frames, and lazy floating-point stacking |
| `Rp2350SecurityTests` | ACCESSCTRL's permissions, write rules, locks, and forced core; the Non-secure SIO and PERI_NONSEC; GPIO_NSMASK, the null function, and the RESETS filter; and Non-secure code running on the chip |
| `Lsm6dsoxTests` | The LSM6DSOX's data ready at its rate, turn-on, full scales, offsets, self-tests, filters, and BDU; the FIFO's tags, watermark, modes, overrun, timestamps, and compression against AN5272's example; free fall, wake-up, inactivity, 6D, taps, steps, and tilt; and INT1, DO, and the Tap button on a breadboard |
| `Mpu6050Tests` | The MPU-6050's FIFO and its overflow on INT; cycle mode and standby; the low-pass filter; the self-tests against the factory trim; and motion, free fall, and zero motion |
| `Mfrc522Tests` | The MFRC522's frame times and time-out, its timer, IRQ's polarity and drive, automatic CRC_A, a card with a 7-byte UID, the self-test's bytes, the FIFO's levels and overflow, soft power-down, and IRQ on a breadboard |
| `Esp32S3TimerTests` | An ESP32-S3's timer group and system timer printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_timers, with `UBOARDSIM_FEATHER_TIMERS_SKETCH` and `UBOARDSIM_FEATHER_TIMERS_MORE_SKETCH`) |
| `Esp32S3RmtPcntTests` | The RMT's group clock, dividers, receive filter, and carrier and the pulse counter's glitch filter of an ESP32-S3 printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_rmt_pcnt, with `UBOARDSIM_FEATHER_RMT_PCNT_SKETCH` and `UBOARDSIM_FEATHER_RMT_MORE_SKETCH`; skipped without them) |
| `Esp32S3PwmFaultTests` | An ESP32-S3's MCPWM carrier and fault handler printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_pwm_faults, with `UBOARDSIM_FEATHER_PWM_FAULTS_SKETCH`; skipped without it) |
| `Esp32S3PdmTests` | An ESP32-S3's I2S master clock, PDM clock, density of ones by sample, high-pass filter, slots on one line and two, and received samples by density, against what a real Feather printed (skipped unless `UBOARDSIM_ESP32S3_ROM_ELF` names the ROM and `UBOARDSIM_FEATHER_PDM_SKETCHES` the folder with the built sketches of tools/measurements/s3_pdm) |
| `Esp32S3TouchTests` | An ESP32-S3's touch scan times by pads, charge cycles, and sleep, and its benchmark, smoothed reading, and active state scan by scan after a step, against what a real Feather printed (skipped unless `UBOARDSIM_ESP32S3_ROM_ELF` names the ROM and `UBOARDSIM_FEATHER_TOUCH_SKETCHES` the folder with the built sketches of tools/measurements/s3_touch) |
| `Esp32S3EngineTimeTests` | An ESP32-S3's SHA, AES, RSA, and memory-to-memory DMA taking the times a Feather ESP32-S3 TFT printed (tools/measurements/s3_engine_times, with `UBOARDSIM_FEATHER_ENGINES_SKETCH`), and `analogRead` its time (s3_analog_times, with `UBOARDSIM_FEATHER_ANALOG_SKETCH`); and a copy of a list of buffers with its interrupts |
| `Esp32S3ClockGateTests` | An ESP32-S3's registers and timers without their clocks, and its timers while a core is stalled, printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_clock_gates, with `UBOARDSIM_FEATHER_CLOCK_SKETCHES`) |
| `Esp32S3UsbTests` | An ESP32-S3's USB Serial/JTAG controller printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_usb, with `UBOARDSIM_FEATHER_USB_SKETCH`): packet times, lost bytes, a closed port, and received packets |
| `Esp32S3PieTests` | An ESP32-S3's vector instructions printing what a Feather ESP32-S3 TFT printed (tools/measurements/s3_pie, with `UBOARDSIM_FEATHER_PIE_SKETCH` and `UBOARDSIM_FEATHER_PIE_MORE_SKETCH`; skipped without them): the registers and memory each instruction changes for random operands, every shift amount, the rounding of ACCX and QACC, bit reversal of every width, and instructions whose operands name one register |
| `EspFlashTimeTests` | The flash of an ESP32-C3, C6, and S3: erases, writes, and reads against the times real boards printed; the write-enable latch, WIP, and a busy flash; and the time of SPI1's transactions |
| `ClockSourceTests` | The ATmega328P family's clock fuses: each CKSEL and SUT setting's source, frequency, and start-up times (19 CK and the reset delay; the power-down start-up), RSTDISBL lengthening the internal oscillators' shortest start-up, the internal oscillator at 8 MHz and CKDIV8 starting CLKPR at 8, the 128 kHz oscillator, XTAL1 and XTAL2 as port pins or the oscillator's, PC6 as RESET (PINC6 reading 0) or, with RSTDISBL, a port pin that external reset leaves alone, a reserved setting holding the chip in reset, and CKOUT's clock on CLKO following CLKPR and stopping in power-down, the EEPROM's programming time, the baud, SPI, and SCL rates, and the wake-up from power-down following CLKPR; and the ATmega2560's clock fuses (14 CK, the 128 kHz oscillator's 4 ms and 64 ms, and the Mega's crystal leaving Timer2's TOSC pins alone); OSCCAL loading the calibration byte at reset and moving the internal oscillator along the measured curve; DWEN making RESET the debugWIRE line; and OCDR's IDRD on the ATmega2560 |
| `TimerTests` | Prescalers, overflow and compare match flags and interrupts, CTC, fast PWM, and phase correct modes, output compare pins, force output compare, 16-bit register access, and the external clock (the avr8js timer tests, with each compare match at the timer clock after the match, as the datasheet says) |
| `SpiTests` | Clock rates, data order, modes, master mode, transfers from a program, write collisions, the transfer complete interrupt, and the datasheet rules for SPIF and WCOL (the avr8js SPI tests, and tests of the differences below) |
| `UsartTests` | Baud rates, frame format, configuration-change calls, transmitting bytes and lines, receiving, the interrupts, character timing, a program that sends text, the datasheet rules for UCSRA, and the receive buffer: two characters, the third in the shift register, DOR, and flushing (the avr8js USART tests, and tests of the differences below) |
| `AdcTests` | Conversions from a program, reading 0 with the ADC disabled, ADIF and ADSC writes, conversion clocks, left adjust, the ADCL lock and ADLAR changes, the temperature sensor, and the bandgap against AREF (the avr8js ADC tests, and tests of the differences below) |
| `TwiTests` | The SCL frequency, the interrupt, master transmit and receive programs, and the datasheet rules for TWINT, TWSR, TWWC, and STOP (the avr8js TWI tests, and tests of the differences below) |
| `EepromTests` | Reading, writing, erasing, the master write enable sequence, writes during a write, the ready interrupt, and the datasheet programming times and locks (the avr8js EEPROM tests, and tests of the differences below) |
| `WatchdogTests` | The prescaler, the timed sequence, reset and interrupt on timeout, WDR, the WDTON fuse, and the datasheet rules for WDRF, WDIF, and MCUSR (the avr8js watchdog tests, and tests of the differences below) |
| `ClockTests` | The CLKPR change sequence and the elapsed time across prescaler changes (the avr8js clock tests) |
| `InterruptTimingTests` | The interrupt response time, the instruction that runs after RETI and after SEI, and SLEEP |
| `ArduinoUnoTests` | `board_test.hex` and `tft_test.hex` on the Uno with the tic-tac-toe parts wired to it; an I2C device; the reset button and the RESET line, sleep, the pin names and map, the power-on state, phase correct PWM on D9 after a reset, an unconnected input reading its pull-up, and the I2C lines without pull-up resistors |
| `PartsTests` | Each part wired to test pins and a test SPI bus that belong to no microcontroller: the CD4015, the CD4511 truth table, the 7-segment display, LEDs, the keypad (including pull-down scanning and ghosting), and the ST7789 commands, rotations, and colors |
| `IntelHexTests` | Data, extended address, and start address records from files written by avr-objcopy, loading into program memory, and the error for each kind of malformed record |
| `BlinkProgramTests` | `blink.hex` runs from reset, and PB5 changes on the cycles worked out from its disassembly; `timer0_blink.hex` takes a Timer0 overflow interrupt every 16,384 cycles, counts them in SRAM, and toggles PB5 after every 100 |
| `AssemblerGoldenTests` | Each program in `tests/AssemblerGolden` gives the same bytes and Intel HEX text as GNU as and avr-objcopy, and warnings on the same lines; `instructions.s` uses every ATmega328P instruction in every operand form; `names.S` and `sfr_offset.S` use `<avr/io.h>` and the preprocessor's directives, against avr-gcc; the programs in `linked` give the bytes avr-gcc links for each of the 14 AVR chips |
| `AssemblerNamesTests` | The message for a register's name without `<avr/io.h>`, errors about the preprocessor's directives on their lines, comments that start with `#`, and every AVR chip's registers with their addresses, sizes, and bits; variables' addresses and sizes, the warnings about `.data` and interrupt routines, and a program with a variable and a timer interrupt running |
| `AssemblerTests` | The assembler's error for each kind of mistake, the listing, the symbols, and `blink.s` assembled by uBoardSim running in the simulator |
| `DisassemblerTests` | Every 16-bit opcode and every test HEX file against avr-objdump, and assembling the disassembly back to the same bytes |
| `PinSignalTests` | The USART frame on TxD (8N1 and 7E2) and the TxD and RxD pin overrides; the SPI clock and data on SCK and MOSI in each mode and bit order, MISO as an input, and SS; the VCD file |
| `SerialAndI2cPinTests` | Characters arriving on RxD (echo through the serial terminal, FE, UPE, a false start bit, FE and RXB8 for each buffered character, DOR, and MPCM with 8 and 9 data bits), the terminal with parity, the I2C transfer decoded from SDA and SCL at the TWBR rate, and clock stretching after an address, before a repeated START and a STOP, after every byte, and between the bits of data bytes |
| `AnalogComparatorTests` | The comparator on D6 and D7: the output and its 2-cycle synchronizer, the bandgap, the ADC multiplexer as the negative input, each interrupt mode, ACI and ACO writes, ACD, input capture, DIDR0 and DIDR1, the state after reset, and a program's interrupt handler |
| `AdcAutoTriggerTests` | Free running mode (timing, following the input, stopping, needing ADSC and ADEN), each trigger source, a trigger needing its flag cleared, the 13.5-clock auto-triggered conversion, triggers during a conversion, another flag of the same register, and clearing ADEN during a conversion |
| `SleepModeTests` | Each sleep mode's wake-up time from the watchdog, Timer0 stopping and resuming, INT0 at a low level and not at an edge, pin change, a level that ends during the start-up time, ADC noise reduction and idle conversions, the ADC and USART stopped in power-down, the comparator in power-down, PRR (each bit, register access, the comparator multiplexer, SPI, T0, and input capture), the BODS timed sequence, the clock domains' parked events, and the reserved modes |
| `BrownOutTests` | The fuse defaults, BODLEVEL and BOOTSZ coding, a brown-out reset and its time-out, a dip shorter than tBOD, the hysteresis, a dip during the time-out, each BOD level and the disabled BOD, the power-on reset and its flags, and the BOD off during a sleep with BODS |
| `DrivenAnalogInputTests` | An analog input pin made an output: the ADC converts its output level, which follows the supply, and the comparator compares it on AIN1 and through the ADC multiplexer |
| `ResetTimeoutTests` | The reset time-out's length on the Uno, Mega, and Fio; a new board starting at cycle 0; the time-out after `PowerOn`, the reset button, a second press during the time-out, and a watchdog reset, with the watchdog counting from the release |
| `SelfProgrammingTests` | Page erase, buffer load, and page write with RWWSB and RWWSRE, LPM reading the RWW section as 0xFF while RWWSB is set, writing without an erase, SPM in the application section, the NRWW halt, loading a buffer word once, the 4-cycle window, the EEPROM block, reading the fuses and signature, the boot and application lock bits, BOOTRST, IVSEL and its sequence, the SPM ready interrupt, PUD, and the interrupt restrictions of boot lock modes 3 and 4; and on the ATtiny85 and the ATmega48PA, which have no boot loader section, SPM from address 0 with the CPU halted, and the fuses and signature read with RFLB (BLBSET) and RSIG (SIGRD); and on the ATtiny25, 45, and 85, SPM with RFLB writing the lock bits as the ATtiny85 measured; on the ATtiny2313A and 4313 the same, as an ATtiny2313A measured; and on the ATtiny2313A, SPM ignored with SELFPRGEN unprogrammed, and a page erase and write halting the CPU for 34168 cycles at 8 MHz with it programmed |
| `TicTacToeSketchTests` | The tic-tac-toe reference sketch (Arduino core 1.8.6, Adafruit ST7735 and ST7789 1.11.0, Adafruit GFX 2.0.0, Adafruit BusIO 1.17.4, Keypad 3.1.1, Blinkenlight 2.3.0) with the keypad, the CD4015 and CD4511 move counter, the LEDs, the screen, and the serial terminal: start-up, a win, a draw, a key after the game, and START from the Serial Monitor; each test runs with the parts wired in code and again from the build's project file (`tests/Projects/tic-tac-toe.ubsim`) through `CircuitSimulation`; skipped unless `UBOARDSIM_TICTACTOE_HEX` names the built HEX file |
| `UsartSynchronousTests` | Master SPI mode with an SPI slave on the pins (each data mode and bit order, the clock rate, double buffering, transmit only), and synchronous mode (the master clock and the UCPOL edges, receiving, parity and frame errors, the slave and its 2-cycle XCK synchronizer, and stopping the clock) |
| `UsiTests` | The ATtiny85's USI: the datasheet's three-wire master sending and receiving a byte; a three-wire slave counting both edges, shifting on the rising edge, and changing DO on the falling edge; USICLK strobes, the negative-edge clock, and Timer/Counter0 compare match clocking; two-wire open drain without pull-ups, the start detector's flag and SCL hold, the stop flag, USIDC, and the overflow hold of mode 11; the start and overflow interrupts and PRUSI; the ATtiny84's and ATtiny2313A's pins, USIBR, and vectors; and an ATtiny85 running AVR310's two-wire master to wake an MPU-6050 on the breadboard and read its WHO_AM_I |
| `PackageTests` | A packaged divider running as its resistors; a packaged part placed twice inside another packaged part, each copy on its own; a packaged ATmega328P running the firmware the package carries, and a warning without it; and a part's title, pins, front panel, and files checked and kept through JSON |
| `TimedPartTests` | On a bench supply with switches as the host: the HC-SR04's echo; the DHT22's 40 bits; the DS18B20's reset, Read ROM, Search ROM, Match ROM, Convert T, and scratchpad with CRCs; WS2812 colors passed down a chain; the TM1637's commands, acknowledges, and key scan; a 74LS90 cleared at 7 by a gate, a pulse made by three inverters' delay, and a NAND latch's race; the HX711's reading; an infrared remote's NEC frame; a servo's angles; and an A4988 stepping a stepper motor in full and half steps both ways. With an Uno, alone and with a second Uno running in the design: timing the HC-SR04's echo in one long run, and setting a NeoPixel with 5 and 13 cycle pulses; the DS18B20's conversion time at each resolution, its Alarm Search, and its power from DQ with and without a strong pull-up; the HX711's rate, settling, gains, and power-down; the servo's speed |
| `PartLimitTests` | Where a data sheet's values set how a circuit behaves: Schmitt-trigger oscillators' periods and the 74LS14's thresholds; the CD4511B's segment voltage and the CD4015B's chain at 3.3 V; the 555s' output voltages under load; analog switches' resistance by supply, with VEE; and the 2N7000's body diode and level shifter |
| `TinySketchTests` | Sketches built with ATTinyCore 1.5.2 (`tools/build_attinycore_sketch.sh`, from `tests/Sketches/TinyCheck`, `TinySlave`, and `TinySlaveMaster`) on the bare ATtiny85, ATtiny84, and ATtiny4313: Wire (the USI as a master) waking an MPU-6050 and reading WHO_AM_I, the result and millis() on each chip's Serial Monitor (SoftwareSerial on the ATtiny85, the built-in serial on the ATtiny84, the USART on the ATtiny4313), and a byte sent back; and an ATtiny85's Wire slave answering an Uno's Wire master. Skipped unless `UBOARDSIM_TINY_SKETCH_HEX` names a folder with the HEX files |
| `SpiModuleTests` | Through an Uno's SPI peripheral: a chain of two MAX7219 matrices (the last word to matrix 0), the Nokia 5110 in both addressing modes, the ILI9341 drawing at the top left at rotation 0 with its touch controller present, the ILI9341's reads, the microSD card answering CMD0, and the MFRC522 naming its version (in SPI modes 0 and 3 but not 1, to a program that drives the pins itself, and not with MISO unwired); an Uno reading another Uno's SPI as slave; a MAX7219 matrix taking bits a program clocks out itself; CRC_A and the MFRC522 library's REQA, anticollision, SELECT, and HLTA; and a MIFARE Classic card's authentication, reads, writes, value blocks, new keys, and access bits; the ILI9341's vertical scrolling with the data sheet's examples, its identification and status after the dummy clock and by index, what a software reset keeps, and its partial and idle modes |
| `Ssd1680Tests` | The e-paper controller and glass by themselves: windows, counters, and entry modes; full, fast, four-gray, and partial updates with their times and pictures; the alternating banks; resets, deep sleep, and commands lost while busy; reads on the data line; and pattern fills |
| `EpaperModuleTests` | Waveshare's 2.9 in e-paper module on the breadboard, driven by an Uno: full and partial updates by their BUSY times and pictures, reads on DIN, RST switching the panel's supply, and the picture kept with the power off and into the next run |
| `I2cModuleTests` | An Uno's TWI on the wires: the LCD backpack taking LiquidCrystal_I2C's 4-bit initialization and text; the SSD1306 drawing in horizontal addressing, and another address not acknowledged; the MPU-6050 waking, naming itself, and reading the acceleration set, and moving to 0x69 with AD0 high; the BMP180 against the datasheet's example and measuring the readings set; the DS1307 keeping time across a new year; the BME280 and VL53L1X naming themselves, and an unpowered module not answering; the DRV2605L playing a strong click across its motor leads with GO clearing after it, and the HapticCheck sketch with Adafruit_DRV2605 (skipped unless `UBOARDSIM_HAPTIC_HEX` names the built HEX file); a 20x4 parallel LCD on a 4-bit bus from switches; an Uno polling a parallel LCD's busy flag on a 4-bit bus and reading its text back; HD44780 user characters, display shift, font, execution times, and reads; and the MPU-6050's INT at its sample rate, pulsed and latched; the DS1307's SQW with a pull-up; the warning for an LCD without V0 |
| `SwitchBounceTests` | A pushbutton whose contacts bounce as it is pressed and let go, for 6 ms at most, and one without the setting that changes once; and the setting on every other part with contacts |
| `ModuleTests` | Each module on a bench supply: the slide and DIP switches, the slide potentiometer and the joystick, the photoresistor, NTC, and gas sensor dividers and comparator outputs, the PIR sensor's delay and supply limit, the rotary encoder's phases, the RGB LED's currents, a bar graph segment, the clock generator sounding the buzzer at its frequency, the relay module (active high and low) and the DPDT relay, the logic parts' truth tables, the 74HC595 and NLSF595 shifting and latching, the 74HC165 loading and shifting, and a 74HC chip on 9 V reported |
| `AttinyX5Tests` | The ATtiny85's, ATtiny45's, and ATtiny25's memory sizes, signatures, reset time-out, and pins; port B and MCUCR PUD; Timer/Counter0's overflow interrupt at its vector and fast PWM on PB0 and PB1; Timer/Counter1 counting through its prescaler, CTC with OCR1C toggling OC1A, PWM on OC1B and /OC1B with TOV1 at OCR1C, buffered OCR1B, and OCR1B of 0 and of OCR1C; Timer/Counter1's dead time generator, including a pulse shorter than its dead time; its TCNT1 write delay, start delay, and flag
timing as measured; DWDR; the PLL locking and clocking Timer/Counter1 at 64 and 32 MHz; INT0 and the pin change interrupt, and GIFR clearing each flag alone; power-down stopping Timer/Counter0 and a pin change waking it, and the reserved sleep mode stopping nothing; the ADC's references, temperature sensor, bandgap, and differential inputs (unipolar, bipolar, and reversed), a driven pin, and DIDR0; the analog comparator with AIN1 and with ADC3; the watchdog, the EEPROM, and CLKPR; and the chip on the breadboard, toggling PB0 at 4 kHz, reading 3.3 V on PB2 and RESET's pull-up on A0, and held in reset by RESET wired to GND |
| `AttinyX4Tests` | The ATtiny84's, ATtiny44's, and ATtiny24's memory sizes, signatures, reset time-out, and clockwise pins; ports A and B; Timer/Counter0's overflow and Timer/Counter1's compare interrupts at their vectors; fast PWM on OC0A (PB2) and OC1A (PA6); input capture from ICP1 and from the analog comparator; the two pin change interrupts with their own flags and vectors; the ADC's ADLAR in ADCSRB, 0 V, 1.1 V, temperature sensor, and differential pairs (reversed, bipolar, and with gain 20), and AIN0 read as ADC1 too; standby stopping Timer/Counter0, and PRTIM0 leaving SPL writable; DWDR reading 0xFF on the ATtiny84 and ATtiny24; and the chip on the breadboard driving PB2 and reading 3.3 V on PA0 |
| `AtmegaX8Tests` | The original ATmega48's signature and its brown-out detector staying on in sleep; the ATmega168PA's, ATmega88PA's, and ATmega48PA's memory sizes, signatures, BODLEVEL in the high fuse, boot section sizes and BOOTRST from the extended fuse, and page sizes; an interrupt reaching its vector, two words apart on the ATmega168PA and one word apart on the ATmega88PA and ATmega48PA; IVSEL moving the vectors on the ATmega88PA and staying clear on the ATmega48PA; and the ATmega168PA's DIP running on the breadboard |
| `AttinyX313Tests` | The ATtiny4313's and ATtiny2313A's memory sizes, signatures, reset time-out, pins, missing ADC, BODCR turning the brown-out detector off for a sleep, and BODLEVEL in high fuse bits 3:1; ports A, B, and D, and MCUCR PUD set and cleared; Timer/Counter0 and Timer/Counter1 sharing TIMSK and TIFR, with their own vectors and flags; the USART sending and receiving, and PRUSART stopping it; INT0, INT1, and the three pin change interrupts with their own vectors, and GIFR clearing one flag; the sleep modes from SM1 and SM0; the analog comparator with DIDR; the EEPROM addressed by EEAR alone; DWDR (I/O 0x27) reading 0xFF and ignoring writes; OSCCAL loaded from the 8 MHz calibration byte at reset with either oscillator, bit 7 reading 0, and the measured curves; the ATtiny2313A's data space repeating past its end; the EEPROM's measured times, unchanged in CPU cycles by OSCCAL; and the chip on the breadboard driving PB0 |
| `MicrocontrollerChipTests` | The ATmega328P's 28 pins with the datasheet's names; its fuses making XTAL1 and RESET port pins on the breadboard, and CKOUT's clock on CLKO in a logic analyzer and a voltmeter; the chip without VCC doing nothing; at 8 MHz, its program toggling PB5 at 4 kHz beside an Uno; RESET wired to GND holding it in reset; and as an I2C slave at 0x42, wired to an Uno's A4 and A5 with 4.7 kΩ pull-up resistors, receiving a byte and answering a read with a repeated START (each side's TWI statuses) |
| `XiaoCircuitTests` | The XIAO ESP32C3's 14 legs; a board without the mask ROM doing nothing while the design runs; and, with `UBOARDSIM_ESP32C3_ROM_ELF` and `UBOARDSIM_XIAO_SKETCH` naming tests/Sketches/XiaoCheck's `.ino.merged.bin` built with the Arduino-ESP32 core, the sketch on the breadboard: an LED behind 330 Ω on D10 changing every 50 ms, INPUT_PULLUP on D6 reading a pushbutton to GND and D7 following it, analogWrite's 1 kHz PWM on D5 high a quarter of the time, analogRead reading 1.00 V on A0 from a bench supply, and Serial answering the Serial Monitor with millis() keeping time; and, with `UBOARDSIM_XIAO_BUS_SKETCH` naming tests/Sketches/XiaoBus's, Serial0 and Serial1 receiving what they send over a wire from TX to RX, Wire reading a BME280's chip ID on D4 and D5, and, with nothing wired, the line a XIAO printed (tools/measurements/xiao_bus) |
| `FeatherCircuitTests`, `FeatherTftCircuitTests`, `FeatherReverseTftCircuitTests` | The Feather ESP32-S3 parts' 28 legs in their two headers; a board without the mask ROM doing nothing while the design runs; and, with the ROM (`UBOARDSIM_ESP32S3_ROM_ELF`, or the app's firmware cache), CircuitPython's code.py on the breadboard: D5 blinking every 50 ms, D9 following a pushbutton on D6 read with the pull-up, and A0 reading 1.00 V from a bench supply; on the Reverse TFT (with `UBOARDSIM_ESP32S3_REVERSE_CIRCUITPYTHON` naming its CircuitPython image, or the cache holding it), also its D0 button reading low and its D1 and D2 buttons high while pressed |
| `FeatherBusTests` | Two Feathers wired by SDA, SCL, and GND, one Arduino's Wire master and one its slave, at 100 and 400 kHz, with tests/Sketches/WireSlave's `.ino.merged.bin` (`UBOARDSIM_FEATHER_WIRE_SLAVE_SKETCH`; skipped without it). With the ESP32-S3 mask ROM and tests/Sketches/FeatherBus's `.ino.merged.bin` built with the Arduino-ESP32 core for each Feather (`UBOARDSIM_FEATHER_BUS_SKETCH` and `UBOARDSIM_FEATHER_REVERSE_BUS_SKETCH`): on both boards, Serial1 from TX to RX and Serial2 from D6 to D5 receiving what they send over wires, and Wire reading a BME280's chip ID on SCL and SDA; and, with nothing wired, the pins, registers, and data a Feather ESP32-S3 TFT printed for UART1 and I2C0 (tools/measurements/feather_bus), with the times within 45 us of the board's |
| `EspSpiAndPulsesTests` | SPI and the RMT on the header pins of a Feather ESP32-S3 TFT and a XIAO ESP32C3, with tests/Sketches/SpiAndPulses built for each (`UBOARDSIM_FEATHER_SPI_SKETCH` and `UBOARDSIM_XIAO_SPI_SKETCH`): an MFRC522's version over its wires, bytes looped back in every mode and bit order, transfer times against a real Feather's (tools/measurements/spi_and_pulses), a NeoPixel ring's colors, and an infrared code's marks, spaces, and 38 kHz carrier; and CircuitPython with the reader and the ring beside the board's own display |
| `EspMotorAndSoundTests` | tests/Sketches/MotorAndSound on a Feather ESP32-S3 TFT: MCPWM's waves, shadow updates, forces, dead time, and synchronized timers, and I2S's lines and loopback in the Philips, MSB, and PCM formats, against what a real one printed (skipped unless `UBOARDSIM_ESP32S3_ROM_ELF` and `UBOARDSIM_FEATHER_MOTOR_SKETCH` are set) |
| `Esp32SignalEdgeTests` | A peripheral's output reaching what listens to its pin inside the chip: PCNT counting an LEDC wave of up to 40 MHz, UART1's bits, and the RMT's pulses; the pin's edge and level interrupts; the RMT receiver's and MCPWM capture's times to the tick; an outside level keeping the pin; and tests/Sketches/SignalLoop built for a Feather ESP32-S3 TFT and a XIAO ESP32C3 (`UBOARDSIM_FEATHER_LOOP_SKETCH` and `UBOARDSIM_XIAO_LOOP_SKETCH`) counting and timing its own waves, on one pin and over a wire on another |
| `FeatherWifiCircuitTests` | On the breadboard with a pushbutton on D6: CircuitPython on both Feathers joining Wi-Fi from settings.toml, and an Arduino sketch (tests/Sketches/FeatherWifi's `.ino.merged.bin` with its `.elf` beside it, named by `UBOARDSIM_FEATHER_WIFI_SKETCH`) by its symbols, each telling a server on this computer the button's level and driving D5 as it answers; and two Feathers in one design running tests/Sketches/WifiBoards, one not finding a name that is not the design's, then both on the design's network, reaching each other by TCP |
| `BleControllerTests` | The simulated Bluetooth LE controller answering every command a Feather's controller was given as it did (tools/measurements/ble_hci) |
| `BleBoardsTests` | With the ESP32-S3 mask ROM and tests/Sketches/BleBoards built with the Arduino-ESP32 core for the Feather with its default settings (`.ino.merged.bin` with its `.elf` beside it, named by `UBOARDSIM_BLE_BOARDS_SKETCH`): two boards finding each other, connecting, reading (300 bytes too), writing with and without a response, notifying, reading what needs encryption, leaving, and connecting again; and, in a design, CircuitPython on a Reverse TFT finding the sketch on a TFT and connecting, and a stand-in for a phone using the sketch through `BluetoothGateway`. Its serial port is the USB-OTG controller through its FIFOs |
| `RadioBoardTests` | An ESP32 board as the Bluetooth radio, with a stand-in for the board: the greeting, the reset, commands, events, and data whole however they are split, a board that runs something else, and one that is unplugged |
| `WifiBoardsTests` | Three Feathers running tests/Sketches/WifiBoards (`UBOARDSIM_WIFI_BOARDS_SKETCH` names its `.ino.merged.bin`, with its `.elf` beside it), given the commands a Feather ESP32-S3 TFT, a XIAO ESP32C3, and an ESP32-C6 were given (tools/measurements/wifi_boards): an unknown name, a scan, joining a board's access point, TCP, UDP, and broadcasts between boards, a wrong password, losing the access point, and finding it again, with the same events and reasons at about the same times; and, on the router, boards under one name reaching one another, a board under another name not, and boards moving to an access point started later under their name |
| `BoardMemoryTests` | An Uno's EEPROM and a Pico's flash staying from one run of a design to the next, but for the sectors a UF2 file writes, and not going to another part or kind of board |
| `XiaoRadioTests` | A XIAO ESP32C3 and a Feather ESP32-S3 TFT in a design, with the sketches of `BleBoardsTests` and `WifiBoardsTests` built for each (`UBOARDSIM_XIAO_BLE_SKETCH` and `UBOARDSIM_XIAO_WIFI_SKETCH` for the XIAO): over Bluetooth, each as the server and as the client; over Wi-Fi, through the router and on the XIAO's access point; and bonds staying from one run to the next |
| `PicoCircuitTests` | The Pico's and Pico 2's 40 legs and joined grounds; a board without its boot ROM doing nothing while the design runs; and, with the boot ROMs as for `Rp2040Tests` and `Rp2350Tests` and `UBOARDSIM_PICO_SKETCH_UF2` and `UBOARDSIM_PICO2_SKETCH_UF2` naming tests/Sketches/PicoCheck built with the Arduino-Pico core, the sketch on each board on the breadboard: an LED behind 330 Ω on GP15 changing every 50 ms, INPUT_PULLUP on GP14 reading a pushbutton to GND and GP16 following it, analogRead reading 1.00 V on A0 from a bench supply, and Serial answering the Serial Monitor with millis() keeping time |
| `TwiSlaveTests` | With the I2C master part: the slave receiver (ACK, NOT ACK, another address, TWAMR, TWEA, the general call), the slave transmitter (each status, the last byte), clock stretching, waking from power-down, the interrupt keeping TWINT, the bus error, arbitration lost (0x38, 0x68, 0xB0), and a START waiting for the bus |
| `TwiClockSynchronizationTests` | Another master sharing SCL with the TWI master: the longer low period and the shorter high period set the combined clock, the TWI's low period starts at the other master's fall, its high period counts from a late rise, and the transfer completes |
| `InputCaptureTests` | Timer1 input capture: each edge, ICF1 and the interrupt, the noise canceler, no capture when ICR1 is TOP, a capture by the program writing PORTB0, the 16-bit read of ICR1, and the analog comparator as the source |
| `SpiSlaveTests` | The SPI in slave mode with the SPI master part: bytes exchanged in each mode and bit order, the received byte sent back, SS high discarding a partial byte and making MISO an input, SCK ignored while SS is high, WCOL, the interrupt, the 2-cycle SCK limit, and a glitch on SCK |
| `DebuggerTests` | Breakpoints, BREAK, step, step over (including a recursive call), step out, data watches, the cycle limit, and pause |
| `CpuTests` | The initial stack pointer, clock-event ordering, rescheduling, and removal, an event that resets the CPU, and interrupt entry with 2-byte and 3-byte return addresses |
| `TestAssemblerTests` | The test assembler's encoding of each instruction, labels, and error reporting |
| `ArefCapacitorTests` | The AREF capacitor of the Uno and the Mega against the boards' readings after changing between AVCC and the 1.1 V reference, an ideal reference without it, and an external reference |
| `ArduinoMega2560Tests` | The Mega's memory sizes, pin map, and port G; the 3-byte return address; INT6, INT0 waking from power-down at an edge and INT4 only at a low level, and the pin change group across ports E and J; Timer/Counter5 and PRR1; USART1 and USART3; the ADC's MUX5, differential inputs, and DIDR2; the comparator multiplexer with MUX5; the signature and fuses; SPM above 128 KB with RAMPZ; MCUCR JTD; the power-on reset thresholds; OC1C in fast PWM and the OCF1C interrupt; the output compare modulator; the I2C pull-up resistors; the ADC's settling reports, differential free running timing, and auto-triggered differential report; the JTAG pins; and the TOSC pins |
| `ExternalMemoryTests` | The Mega's external memory interface with a static RAM: off by default, reads and writes above 0x21FF and the RAM's address wrap, the extra cycles with each wait state, the sectors, a stack in external memory (PUSH, POP, CALL, RET, an interrupt), the pins it takes over, the ALE, WR, and RD pulses, a port C pin released by XMM2:0, reads with nothing on the bus, reset, and XMCRB's reserved bits |
| `Timer2AsynchronousTests` | Timer/Counter2 on a 32.768 kHz crystal: an overflow each second, counting in power-save, extended standby, and ADC noise reduction, stopping in power-down and standby (and the synchronous timer stopping in power-save), the update busy flags, no clock on TOSC1, CLKPR before and during counting, TCNT2 after a wake-up, and the TOSC pins |
| `MegaBootloaderTests` | The Mega's boot loader: the time-out that starts the program, an upload (sign-on, signature, write, verify, start), an upload above 64 KB, verification failing with the application section locked, the watchdog reset path; and the programmer without a boot loader and with an answer whose checksum is wrong |
| `LogicAnalyzerTests` | A recording keeping each channel's changes in time order, ignoring repeats, and writing a VCD file; and the UART (with a framing error), SPI (modes 0 and 3, MOSI and MISO), I2C, and I2S (Philips and MSB-aligned) decoders |
| `CircuitSimulationTests` | An LED and its resistor on a pin, at (5 V - Vf) / R; a key joining a driven-low row to a pulled-up column; a pin whose net is low from the start (wired to GND, or a button held through reset) reading 0 when its pull-up turns on; a CMOS chip's input pulled up through 10 kΩ and pulled low by a pin; a chip without power reported; a Mega lighting an LED from D13 (PB7), with its GND and 5 V pins joined; a Nano across the gap running from its own legs; the Nano's A6 reading a divider; a 74LS00 with an open input, its output levels, and an LED; a 74LS05 output with and without its pull-up; CD4066B and CD4016B switches; a catalog chip without power; a logic probe recording D13's changes at the board's time, with the LED's anode below half the supply; and a voltmeter and an ammeter averaging a pin toggled at 50% to half its high level and half the resistor's current |
| `AnalogTests` | A potentiometer dividing its supply as it turns; a pushbutton's joined legs and its press; a capacitor charging through a resistor, and one that settled long ago discharging from its full voltage when a button connects a resistor; an NE555 astable's high and low times; an LM358 amplifier and its saturation; an op-amp and transistor loop the solver cannot settle, named once in the run's warnings; an LM393 output; a 7805 from 12 V and from too low an input; a ULN2003A channel driving a 12 V LED; a bench supply left floating; a 1N4148's forward drop and its blocking; a 1N4733A zener's voltage at its test current; a 2N3904 and a 2N3906 active at beta 200, saturated, and off; a TIP120 active and saturated; a 2N7000 open, on, in saturation, and as a source follower; a KBP02M with either polarity; the KYX-3101B lighting a segment pulled LOW from its common anode; a C106B1 firing, holding, and turning off; the 1N4150, 1N5404, and 1N5408 forward voltages against the datasheets; a 1N751A at its test current; an LM317T, LM317LZ, and LM337T set by 240 Ω and 720 Ω, and an LM317T asked for more than its input allows, their current limits and minimum load currents, and an LM317T charging an output capacitor; an LM336-2.5 at 1 mA and trimmed by ADJ; an LM386's gain of 20 and 200; an MC1488's outputs and an MC1489's thresholds; a MAX232's driver looped back to its receiver; each monostable's pulse width and retriggering; a CD4046B's VCO at 10 kHz and a second CD4046B locking to it, its source follower, and its zener; an LM3900 inverting amplifier; and the RF-300FA motor's stall current at the start (V / R, the datasheet's 0.39 A), its no-load speed and current at 3 V (the datasheet's 3500 RPM and 22 mA), its reversal with the polarity, and its back EMF across its leads as it coasts |
| `ChipCatalogTests` | Each catalog chip's package (pin count, unique names, supply pins where the datasheet puts them, every pin an input, output, switch, or unconnected); gate truth tables; the flip-flops' edges, set, and reset; the 74LS75 latches; the 74LS90, CD4017B, CD4020B, and CD4040B counts; the CD4543B's digits, latch, blanking, and phase; the CD4029B's binary and decade counts up and down, preset, and CARRY OUT; the decoders, the 74LS47's patterns, ~LT, ~BI, and ~RBI; the selectors; the 74LS85 with its cascade inputs; the 3-state buffers and the 74LS245; the registers; the analog switches and multiplexers; a propagation delay for every output; and the CD4029B's delays at 5, 10, and 15 V |
| `NetlistTests` | Breadboard strips and rails, the 830- and 400-point boards, legs in holes, a DIP across the gap and turned, wires to board pins, unconnected legs, a bad wire, the project file's save and load, version notes with their times, and the KYX-3102AS's and KYX-3101B's pins |
| `NanoAndFioTests` | The Nano's pins, A6 and A7 as analog-only inputs, its fuses, and `blink.hex`; the Fio's 3.3 V supply and AVCC, its 8 MHz clock, and its BOD; and the sketch on each (analogRead of A0 to A7, Serial at 9600 baud, and millis) |
| `Rp2040Tests` | The RP2040's striped SRAM and its bank-by-bank alias, the atomic register aliases, 8-bit peripheral writes reaching every lane, and each core's CPUID; the reset values of SYSCFG, PADS_QSPI, and IO_QSPI's CTRL registers; the flash's JEDEC ID, read, write enable, program, erase, and status through the SSI with the chip select forced; SIO's signed divider, spinlocks, and FIFOs with their flags and interrupt; a watchdog reset keeping SRAM, SCRATCH4, and REASON; and, with `UBOARDSIM_RP2040_ROM` naming the boot ROM image and `UBOARDSIM_RP2040_PROGRAMS` a folder of pico-examples UF2 files, hello_serial booting through the ROM and boot2 at 125 MHz and printing a line a second, hello_multicore and multicore_fifo_irqs passing words between the cores, hello_timer's alarm at 2 s and its repeating timers (500 ms from each callback's end, then exactly 500 ms apart), hello_divider's results, hello_48MHz's frequency counts, hello_gpio_irq's edges on a pin driven from outside, blink's 250 ms LED toggles, hello_rtc's time and rtc_alarm's alarm 4 s after it is set, and tools/measurements/rp_rtc's printout matching a Pico's (the RTC's synchronization delays, its first second at once, leap years, and its latched alarm interrupt) |
| `RpPeripheralTests` | The shared peripheral models through their registers: a PWM slice wrapping at TOP with its interrupt, DREQ pulses, and CC taken at the wrap, phase-correct counting with a fractional divider, and a slice gated by its B pin; an ADC conversion taking 96 cycles, free-running round robin into the FIFO with its shift, threshold interrupt, and DREQ, and the temperature sensor; SPI frames taking their bit time, going to the selected device, read from the RX pin when none is selected, looped back, and clocking SCK 16 times a byte; an I2C write, a read with a repeated start, an unacknowledged address aborting with a STOP, and one controller reaching another as a target that answers from its FIFO after RD_REQ; a DMA copy with byte swapping and chaining, a write ring, IRQ_QUIET with a null trigger, a timer pacing transfers, the sniffer's CRC-32 check value of "123456789", and the RP2350's ENDLESS and TRIGGER_SELF modes; PIO side-set, delays, and JMP X-- loops toggling pins on the right cycles, OUT with autopull driving pins, a state machine waiting on an IRQ flag and sampling pins with autopush, SM_RESTART clearing the input shift register, and the RP2350's RX FIFO storage moves and RXF_PUTGET registers; the UART's TX pin decoding back to the bytes written; and the USB controller's IN and OUT buffers, NAK, STALL, and setup packet |
| `RpSioTests`, `RpBusTests`, `Rp2350BusTests`, `Rp2350XipTests`, `Rp2350HstxTests`, `RpCoreTimingTests`, `RpWaitForEventTests` | The interpolators and TMDS encoder, the bus's wait states and counters, the XIP caches and streaming, HSTX's waveforms, the Cortex-M33's cycles, and WFE, mostly against a Pico 2 W's printouts in tools/measurements |
| `RpGpioInterruptTests`, `RpDmaPauseTests`, `RpAdcPacingTests`, `RpPwmInputTests`, `RpSpiFormatTests`, `RpPioStickyTests` | The shared peripherals against tools/measurements/rp2350_shared: IRQOVER and the bus keeper, a paused DMA channel, the ADC's pacing, PWM's B input, the SPI formats' waveforms and receive timeout, and OUT_STICKY |
| `Rp2040SystemTests` | SYSCFG's NMI masks and VREG's ROK |
| `Rp2040MeasurementTests` | The RP2040 behavior measured on a Pico by tools/measurements/rp_audit2 and rp_reset: the divider's partial results, SYSRESETREQ restarting only the core that asks, PSM FRCE_OFF holding core 1, the timer's reset through RESETS, the ring oscillator, SYSINFO, the XIP cache's counters, and I2C timing; and, with the boot ROM and `rp_reset.uf2` in `UBOARDSIM_RP2040_PROGRAMS`, rp_reset reading back every block's mark after SYSRESETREQ as the Pico did |
| `RpBusMeasurementTests` | The bus, XIP cache, and DMA times that a Pico and a Pico 2 W printed for tools/measurements/rp_bus and rp_dma_bus (skipped without the programs in `UBOARDSIM_RP2040_PROGRAMS` and `UBOARDSIM_RP2350_PROGRAMS`) |
| `RpPeripheralProgramTests` | On both chips, with the boot ROMs and pico-examples programs as for `Rp2040Tests` and `Rp2350Tests` (skipped without them): hello_dma and dma_control_blocks, sniff_crc, pio_addition's sums, pio_spi_loopback and spi_dma, pwm_measure_duty_cycle with GPIO 2 wired to GPIO 5 measuring each duty cycle within 0.5%, hello_adc reading 1.65 V and onboard_temperature reading 40 °C, i2c_bus_scan finding targets at 0x3C and 0x76, slave_mem_i2c with both controllers on one bus, pio_uart_rx reading UART1's TX pin wired to GPIO 3, pio_uart_tx's serial on GPIO 0, pio_clocked_input reading SPI0's pins, pio_logic_analyser capturing PWM at 25% and 75%, pio_differential_manchester over a wire, and hello_usb enumerating as a USB serial port and printing to the computer |
| `Rp2350Tests` | With the boot ROM and pico-examples programs (UBOARDSIM_RP2350_ROM and UBOARDSIM_RP2350_PROGRAMS; skipped without them): hello_serial booting through the ROM's checks to 150 MHz and printing once a second with core 1 waiting in the ROM, hello_multicore, hello_timer's alarm after 2 s and repeating timer every 500 ms, blink toggling GPIO 25 every 250 ms through the GPIO coprocessor, hello_gpio_irq's rising and falling edges, hello_watchdog's reset, hello_dcp's dot products, IIR filter, and FFT butterflies through the double-precision coprocessor, hello_otp programming ECC and raw rows through the boot ROM, ECC correcting one flipped bit but not two, a refused overwrite, and a software-locked page, and tools/measurements/rp2350_audit3 printing what a Pico 2 W printed (the factory board ID, pico_sha256's digests by words, bytes, and DMA, HSTX's FIFO, the XIP stream, and the always-on timer from the crystal and the low-power oscillator with its alarm). Without them: the double-precision coprocessor's engaged flag and its state through a save and restore in mid-sequence, the SHA-256 accelerator's hash of "abc", OTP reads through the ECC and raw windows (one wrong data or parity bit corrected, two detected, a bit-repaired row) and the critical-flag vote, the power manager's password, ROM writes ignored, the boot RAM's atomic aliases, XIP address translation, the GPIO coprocessor, the redundancy coprocessor's checks, TIMER0 counting 1 µs ticks to an alarm, ACCESSCTRL's GPIO_NSMASK registers written without the password, the SWD pads' reset value, the APB wait states a core's accesses take, and core 1's reset through PSM and the glitch detector |
| `Rp2350DmaSecurityTests` | The DMA's security levels, locks, and MPU, chains and requests between levels, the PIO blocks' separation, and errata E5 and E8 |
| `Rp2350QspiPinTests` | The QSPI and USB pins as GPIOs: SIO's GPIO_HI bits, pads, interrupts, and the Non-secure state's mask |
| `Rp2350OtpLockTests` | The OTP's page locks, access keys, SW_LOCK, guarded reads, and interrupts |
| `Rp2350PrivateBusTests` | The EPPB registers and an interrupt line raising NMI |
| `CortexM0PlusTests` | `tests/ArmPrograms/core_test.bin` (integer and 64-bit arithmetic, recursion, loops, switch tables, SysTick interrupts while sleeping in WFI, SVC, and PendSV, with the program on the process stack and the handlers on the main stack) printing what the same C program prints on the build computer; `system_test.bin` logging the expected flags, shifts by a register past 31, byte reversals and extensions, sign-extending loads, an IRQ preempting a lower-priority one with EXC_RETURN 0xFFFFFFF1, PRIMASK holding an IRQ off with ICSR showing it pending, HardFaults from UDF and from a BX to an even address with the stacked PC, SVC, WFE returning after SEV, and SysTick's COUNTFLAG clearing when read; and WFI sleeping until an enabled interrupt line rises, the stacked return address, and lockup on a fault in the HardFault handler |
| `CortexM33Tests` | `tests/ArmPrograms/core_test_m33.bin` (the Cortex-M0+'s C program built for the Cortex-M33) and `float_test_m33.bin` (single-precision arithmetic, fused operations, square roots, conversions, rounding, and comparisons, with NaNs, infinities, and subnormals) printing what the same C programs print on the build computer; `dcp_test_m33.bin` (pico-sdk's double-precision coprocessor sequences for add, subtract, multiply, divide, square root, compare, and the conversions, on random values and on zeros, infinities, NaNs, subnormals, overflow, and underflow) with the RP2350's DCP attached, printing what the build computer's doubles give with subnormals flushed to zero; `system_test_m33.bin` logging the expected CPUID, division by zero and unaligned accesses with and without CCR's traps, UsageFaults from UDF, a BX to an even address, and coprocessor instructions without CPACR access, escalation to HardFault with UsageFault disabled, BASEPRI and BASEPRI_MAX, FAULTMASK, preemption by group priority under two PRIGROUP settings, an IT block interrupted and resumed with its conditions, the 26-word floating-point frame with EXC_RETURN 0xFFFFFFE9 and the thread's S0 and FPSCR restored, the 8-word frame with and without the alignment padding, STREX after LDREX, CLREX, and an exception, PendSV tail-chaining from SVC, and STIR; WFI sleeping until an interrupt line rises and lockup on a fault in the HardFault handler; MCR, MRC, MCRR, MRRC, and CDP reaching a coprocessor once CPACR grants access; and the cycles of each instruction class as measured on the RP2350: dual-issued NOP, IT, and branches, taken and not-taken branches, loads and the wait for a result read in the next cycle, LDM, STM, LDRD, STRD, PUSH, and POP, MULS and the 32-bit multiplies, UDIV and SDIV by operand size, VDIV and VSQRT with their latency and divider, and bus wait states |
| `RiscVTests` | The RV32 core: the riscv-tests cases of RV32I, M, Zba, Zbb, Zbs, and Zbkb (`RiscVTestVectors`); the disassembler against llvm-objdump (`tests/RiscVGolden`); the core and the disassembler agreeing, for the ESP32-C3's, ESP32-C6's, and Hazard3's extensions and for RV32I alone, on which encodings are illegal (every 16-bit encoding and 100,000 32-bit ones); each extension's instructions refused without it; the compressed instructions, Zcb, Zcmp's pushes, pops, and moves, LR.W and SC.W, the AMOs, exceptions and MRET, user mode, misaligned and refused accesses, interrupts in direct and vectored mode, WFI, the CSR access rules and fields, the counters, a chip's CSRs, Hazard3's cycle counts, and the debugger's support |
| `Hc11FeatureTests` | The 68HC11 core, assembler, and chip: the opcode table, every opcode assembled, listing rows and S19 output, aliases, forward references and forced addressing, expressions, bit operations, data directives, strict syntax and the assembler's messages, STOP with and without the S bit, the disassembler giving text that assembles to the same bytes for every opcode, flag masks and arithmetic spot checks, two example programs (`tests/Hc11Programs`), step back, step explanations, breakpoints and data breakpoints, stack labels, underflow, and uninitialized reads, illegal opcodes, unmapped addresses in each processor mode, interrupts, the ports and STAF in polling and interrupt use, the keypad and display, and the timer |
| `Hc11WookieGoldenTests` | The assembler against Wookie's listings and S19 files, and the core against Wookie's register traces, for every instruction, the memory map probes, and whole programs (`tests/Hc11Golden`), with `Hc11Behavior.Wookie`; and the same programs with `Hc11Behavior.Specification`, giving Wookie's results except where each golden's `.spec` file gives the Motorola documents' (worked out from Wookie's results, the program's inputs, and the manual's rules by `tools/measurements/wookie/goldens/gen_spec.py` for the instructions and interrupt timing) |
| `CrashLogTests` | Crash reports: the build with its commit, the platform, the exception with its source lines, the recent actions with the home folder written as ~, and the recovery file; a crash that ended the app shown once at the next start, and in the browser kept by the work store instead of files; and the GitHub issue address naming the exception and cut to a length a browser opens |
| `UcsimTests` | uCSim's layer under the app: the example exercise file's reference programs passing every check, and faulty variants of them (MUL, a wrong branch label, a changed input, a hard-coded address, two STOPs, a missing header field, goto in the pseudocode, a subroutine reading main-program data or writing a variable, a byte left on the stack, two RTS, and others) each failing the check meant to catch it; an exercise in a file of its own; test-case patching; checking many programs from a .zip; misspelled fields refused and the starter exercise; the guide's topics, the Licenses topic, and the number converter |
| `UcsimArmAssemblerTests` | uCSim's Cortex-M0+ assembler: every byte of `tests/ArmGolden/Assembler`'s programs as the GNU assembler and linker give it, the messages and warnings, and the disassembler against objdump |
| `UcsimArmExerciseTests` | The exercise checker with RP2040 programs: a correct program passing, each mistake failing its check, constants set by a test case, and the starter exercise |
| `UcsimArmPinsTests` | The RP2040's serial port and Pin Scope in uCSim: text sent and received, the frames on GPIO0 and GPIO1, both taken back by Step Back, PWM waves measured after `main` returns, a loop's wave to the cycle, GPIO15's interrupt, and a program ending once its last byte is out |
| `UcsimArmTests` | The RP2040 in uCSim: how a program starts and ends, Step Back through interrupts, saved states, run-time messages, HardFaults, WFI, SysTick, resets, breakpoints, GDB, step explanations, coloring, the help against the assembler and the simulator, and the I/O registers |
| `UcsimAvrExerciseTests` | The exercise checker with ATmega328P programs: a correct program passing, with a label beside its data or on the line above, and words low byte first; main ending in a loop; nine mistakes each failing its check; `.equ`, `=`, and `#define` constants set by a test case; the starter exercise; and an unknown processor or a 68HC11 rule for another processor refused |
| `AvrRegisterBitsTests` | Every I/O register of the ATmega328P, the ATtiny2313A, the ATtiny84A, the ATtiny85, and the ATmega2560 written with 1s and with 0 and reading back what a chip did (tools/measurements/m328_audit, t2313_audit, t84_audit, t85_audit, and m2560_audit); the data space of the ATtiny24/44/84 and the ATtiny85 repeating past its end; the bits that depend on others: RXB8 with 9-bit characters, ASSR, BODS, GTCCR, TWWC and TWDR, SPMCSR, WDTCR without WDCE, and USICLK; OCR1AH read before OCR1AL is written; DDC6 and PORTC6 while PC6 is RESET; and CLKO in each sleep mode |
| `AvrRegisterTests` | The AVR's I/O registers: a second owner refused, flags cleared by writing 1, watchers told of each write; what the core keeps to itself; an interrupt waiting exactly while its flag and enable bits are set; and no peripheral using the whole data space |
| `UcsimAvrPinsTests` | The ATmega328P's serial port and Pin Scope in uCSim: text sent and received at the program's baud rate, the frames on PD0 and PD1, both taken back by Step Back, a timer's PWM measured while the CPU stays in its last loop (where the exercise checker ends the program), and a program ending once its last byte is out |
| `UcsimAvrTests` | The ATmega328P in uCSim: a program starting at main with its variables; 60 steps back through timer interrupts giving each earlier state, timers and cycles included; saved states; the message at each run-time error; how a program ends; breakpoints, a register breakpoint, a debugger's halt, and INT0; the explanation of a step; the source's parts for coloring; the help's example, flags, and cycles for each instruction against the assembler and the simulator; and a guide of its own; and the I/O registers: each listed once, written as the program would, a pin driven from outside, and none changed by being looked at |
| `UcsimRiscVAssemblerTests` | uCSim's RISC-V assembler: every byte of `tests/RiscVGolden/Assembler`'s programs as the GNU assembler and linker give it, the messages, and the Intel HEX file |
| `UcsimRiscVExerciseTests` | The exercise checker with ESP32-C3 programs: a correct program passing, each mistake failing its check, constants set by a test case, and the starter exercise |
| `UcsimRiscVPinsTests` | The ESP32-C3's serial port and Pin Scope in uCSim: text sent and received, the frames on GPIO21 and GPIO20, both taken back by Step Back, an LED PWM wave measured after `main` returns, and a program ending once its last byte is out |
| `UcsimRiscVTests` | The ESP32-C3 in uCSim: how a program starts and ends, Step Back through timer interrupts, saved states, run-time messages, traps, WFI, a watchdog's reset, breakpoints, GDB, step explanations, coloring, the help against the assembler and the simulator, and the I/O registers |
| `Hc11WookieQuirkTests` | Each program in `tests/Hc11Quirks` giving Wookie's results with `Hc11Behavior.Wookie` and the Motorola documents' with `Hc11Behavior.Specification` |
| `XtensaTests` | The Xtensa decoder and disassembler against xtensa-esp32s3-elf-objdump (every 16-bit encoding, and four words for each combination of the op0, op1, op2, and r fields of the 24-bit encodings); `core_test.c` built for the core and for the build computer, giving the same output (32-bit and 64-bit integer arithmetic, single precision and double arithmetic, recursion that spills and reloads register windows, variable-length arrays, loops, a switch table, and timer interrupts); and `system_test.S`: a divide by zero resumed by its handler, the floating point coprocessor disabled and then enabled, CALL4 and CALL12 windows, LOOP and LOOPNEZ, S32C1I, a level 3 software interrupt, WAITI woken by the timer, MAC16, and the four rounding modes |
| `FirmwareLoadingTests` | An ELF file made into an application image whose flash segments line up with their addresses, with its checksum and digest; the plans for Arduino's merged image, sketch.ino.bin, and sketch.ino.elf, PlatformIO's firmware.bin, ESP-IDF's build folder and flasher_args.json, and an application with the board's bootloader and partition table; files refused for another chip, as a bootloader, as not a program, with a partition past the flash, and too large for their partition; and, with `UBOARDSIM_ESP32S3_HELLO` (and `UBOARDSIM_ESP32S3_ROM_ELF` for booting), ESP-IDF's hello_world image made again from its ELF byte for byte, and booting on the Feather from separate files, a merged image, and its ELF |
| `Esp32ClassicTests` | The classic ESP32's I2S0 frames from its FIFO as FluidNC sets it up (two 16-bit slots per word, the low half first, WS high in the right slot), their timing, repeats, and TX_PUT_DATA level; the Philips format's one-period delay and its carry into the next frame; I2S0 DMA reading a descriptor ring, OUT_EOF with the descriptor's and buffer's addresses when its last word is sent, owner write-back, OUT_TOTAL_EOF at the end of a chain, and OUT_DSCR_ERR on a descriptor the CPU owns; the DLC32's 74HC595 latching the left word's bits 8 to 1 in Philips 32-bit stereo and bits 7 to 0 MSB-aligned, and something else with BCK and WS swapped; a LEDC channel's frequency and duty, with DUTY_START applying the duty at the timer's overflow and clearing; FluidNC's files and an Arduino merged image planned for the ESP32 and an ESP32-S3 image refused; the DLC32's shift register loaded by GPIO and by I2S0, with the drivers counting steps only while enabled; the limit switches and probe pulling their inputs low; with `UBOARDSIM_ESP32_ROM_ELF` and `UBOARDSIM_ESP32_HELLO` (esp32sim's `web/wasm/fw/public`), ESP-IDF's hello_world booting with one-second delays taking one second; and with `UBOARDSIM_FLUIDNC` and `UBOARDSIM_FLUIDNC_CONFIGS` (see `tools/fetch_fluidnc.sh`), FluidNC booting, taking the DLC32 laser configuration over XMODEM, moving X 10 mm as 1000 steps, running the laser at 50% at 5000 Hz during a G1 move after M3 S500 (drawn by the logic probe as 200 µs periods high for about 100 µs), listing and running a G-code file from a FAT32 SD card and writing an uploaded one to it, homing X against the machine's switch to 2 mm from it, and reporting a pressed Y limit; a computer joining FluidNC's access point through firmware.addrinfo, leasing 192.168.0.2 from its DHCP server, loading its web page directly and through a forwarded port, reading [ESP800], and opening its WebSocket; FluidNC set to station mode joining the simulated access point as 192.168.50.2 and serving its web page through it; the machine's carriages following steps, closing their switches, and losing steps at the hard stops; SPI2 transactions through DMA descriptors and through W0 to W15, taking their bits' time, phases of any length in either bit order with the dummy and chip select times, and the DMA interrupts at sources 53 and 54; SPI0's and SPI1's reset values, the flash's erase and program times, and SPI1's clocks; and an SD card block's CRC-16; a software touch measurement's time, counts, and active pads; GPIO and touch wakeups; pads carrying a UART's idle TXD, an RMT channel's idle level and symbols, a LEDC channel's PWM wave, and open-drain I2C and GPIO levels; an RMT channel playing its RAM at +0x800 with its threshold and end interrupts, I2C0 counting SCL periods in APB cycles and raising source 49, and the reset values of I2C0, I2C1, and the RMT; with `UBOARDSIM_ESP32_PERIPHERALS`, ESP-IDF's classic_peripherals program reading a BME280's chip ID over I2C0 in 360 to 1000 us and sending 30 WS2812 pixels through the RMT in 864 to 1000 us, and the touch driver reading 10 on a touched pad and 70 on an untouched one; the DLC32's logic probe drawing UART0's bytes at the baud rate and SPI2's bytes at its clock; and, with `UBOARDSIM_DLC32_I2S_SKETCH`, `tests/Sketches/Dlc32I2s` built with Arduino-ESP32 latching 0x40, 0x80, and 0x80 in its three format phases and stepping X 400 steps out and back, with the logic probe's I2S frames decoding as left 0x80 |
| `Esp32ClassicResetTests` | The classic ESP32's CPU resets by software and by each watchdog restarting one core, with their causes; software stalls; DPORT's peripheral resets and holds; the flash boot protection of both watchdogs, and none in the download mode; GPIO_STRAP's sample; and which memories a power-on and a deep sleep lose |
| `Esp32ClassicPadTests` | Edge interrupts on what the chip itself drives, through GPIO_OUT and the RMT; IO_MUX's reset states; pulls from RTC_IO or IO_MUX; and the RTC GPIOs and pad hold through a deep sleep and a reset |
| `Esp32ClassicLedcTests` | LEDC outputs by HPOINT and DUTY, the timers' RST, PAUSE, and clocks, a new divider taken at the overflow, a fade and its end interrupt, and the overflow interrupt at source 43 |
| `Esp32ClassicMemoryTests` | Each CPU reading flash through its own MMU table, SRAM1's reversed words on the instruction bus, and the APP CPU's ROM data apart from the PRO CPU's |
| `Esp32ClassicClockTests` | The RTC timer on each slow clock, the CPU, APB, and REF_TICK clocks by source and divider, the slow clock calibration's time and count, the LACT timer's two clocks, reset values of SYSCON, eFuse, UHCI, and the SDIO slave, and I2S1's frames and interrupt |
| `Esp32ClassicDacTests` | The DACs' voltages, read back by ADC2, and their cosine generator's frequency, scale, offset, limits, and phase |
| `Esp32ClassicUartTests` | The classic ESP32's UARTs on their pads: frames bit by bit at their baud rate through the GPIO matrix and IO_MUX, received frames with their errors, the FIFOs in the memory the three share, flow control, REF_TICK, AT and baud rate detection, and the interrupts |
| `Esp32ClassicI2cTests` | I2C0's SCL and SDA on their pads by the timing registers and the filter; a part on the pads written and read with a repeated START; SCL held low until TIME_OUT; a lost arbitration; devices connected directly; and I2C1 as a slave on the same bus, with its FIFOs and interrupts, its memory by address, and a 10-bit address |
| `Esp32ClassicSpiTests` | SPI2's chip select, clock, and data on its pads in the four modes, every edge at its time; D looped back to Q, Q from a pad driven outside, and a connected device in its place; a quad transfer's released lines; and the chip select low when a device is asked; WR_BYTE_ORDER and RD_BYTE_ORDER; and CTRL2's delays |
| `Esp32ClassicSpiSlaveTests` | SPI2 and SPI3 as slaves on their pads in the four modes, by the buffer and by DMA, with their registers and interrupts |
| `Esp32ClassicRmtTests` | An RMT channel receiving another's frame from its pad; the filter and REF_TICK; the errors of a full memory and of its owner; the carrier on either level; and the idle levels, with continuous mode's gap |
| `Esp32ClassicSlaveSketchTests` | With `UBOARDSIM_ESP32_ROM_ELF` and tests/Sketches/ClassicSlaves built for esp32:esp32:esp32 (`UBOARDSIM_ESP32_SLAVES_SKETCH` names its `.ino.merged.bin`): ESP-IDF's spi_slave, i2s_std, and dac_continuous drivers and Arduino's RMT, Wire slave, and analogContinuous, each with its other side on the same chip |
| `Esp32ClassicI2sTests` | I2S0's and I2S1's BCK, WS, and data on their pads, every edge at its time, decoded back into the words; the Philips format's delay; BCK waiting for a word with TX_STOP_EN; the receivers as masters, slaves, and in loopback, by the FIFO and by DMA; the audio PLL; and I2S0's PDM, DAC, and ADC modes |
| `Esp32ClassicCounterTests` | Every PCNT unit's edges and control signals, a quadrature encoder, the glitch filter, the limits, thresholds, and zero with their interrupt, and counting the chip's own outputs |
| `Esp32ClassicMotorAndCanTests` | Both MCPWM units' PWM on a pin timed by their own capture channels, a sync from a pin, and a TWAI frame sent to itself at the bit rate of the 6-bit prescaler and BRP_DIV |
| `Esp32S3Tests` | The cache MMU mapping flash pages into both buses and refusing writes; SHA-256 through the registers; a system timer alarm armed behind its counter and a timer group alarm; SPI1 flash read and JEDEC ID commands; ESP-IDF's hello_world booting from the mask ROM for 3 s of emulated time, whose console output must equal `tests/Esp32Golden/hello-s3.console.txt`, log times aside (skipped unless `UBOARDSIM_ESP32S3_ROM_ELF` names `esp32s3_rev0_rom.elf` and `UBOARDSIM_ESP32S3_HELLO` names a folder with `hello-bootloader.bin`, `hello-ptable.bin`, and `hello_world.bin`, as in esp32sim's `web/wasm/fw/public`); an RMT channel playing WS2812 symbols; the I2C controller reading a register from its command list, and a NACK from a missing device; an LEDC channel's wave on its pin, its duty changing at the timer overflow; a timer group watchdog's interrupt, reset, feeding, and write protection; the slow clock and its calibration following their selections; RTC light and deep sleep waking on the timer and an EXT1 pin; the pulse counter counting a pin's edges, reversed by its control signal, up to its high limit; an RMT receive channel recording a pin's levels and ending the frame at the idle threshold; an I2S transmitter's frames at the rate of its clock dividers and its TX_DONE; an MCPWM generator's PWM from its actions, a timer's TEZ interrupt, and a capture channel latching an edge; AES-128 against FIPS-197 and CBC and CTR in DMA mode; RSA modular exponentiation, modular multiplication, and multiplication; a SPI controller answering as a slave; and ADC codes reading back through ESP-IDF's calibration |
| `EspStrapTests` | A software reset keeping the strapping register; and, with the ESP32-S3's, C3's, and C6's mask ROMs, the boot mode each prints for its strapping pins' levels, and a XIAO in a design whose D9 is wired to ground waiting for a download |
| `EspCacheErrorTests` | The cache controller's access interrupts, bus switches, and reject registers; and, with `UBOARDSIM_ESP32S3_ROM_ELF` and tests/Sketches/CacheErrors built for esp32:esp32:adafruit_feather_esp32s3_tft (`UBOARDSIM_S3_CACHE_ERRORS_SKETCH`), a store to flash, a load without an MMU page, and a call into flash with the caches off ending in ESP-IDF's cache error panics |
| `NanoEsp32CircuitTests` | The Arduino Nano ESP32's 30 legs against Arduino's pinout; a board without the mask ROM doing nothing; and, with `UBOARDSIM_ESP32S3_ROM_ELF` and tests/Sketches/NanoEsp32Check built for esp32:esp32:nano_nora (`UBOARDSIM_NANO_ESP32_SKETCH`), digital, PWM, and analog pins, Wire, SPI, Serial0, the LEDs, a button on B0, RST held low, and a debugger; with BleBoards and WifiBoards built for it (`UBOARDSIM_NANO_ESP32_BLE_SKETCH`, `UBOARDSIM_NANO_ESP32_WIFI_SKETCH`), Bluetooth and Wi-Fi with a Feather |
| `NanoEsp32Tests` | The Arduino Nano ESP32's Arduino pin numbers against the core's io_pin_remap.cpp; its two 15-pin headers against Arduino's datasheet, with the core's GPIO for each label and no header pin on the module's flash and PSRAM pins (GPIO26 to GPIO37) or the USB pins; the octal PSRAM's MR2 density for 4, 8, 16, and 32 MB, also read through SPI1's 0x4040 command; and, with `UBOARDSIM_ESP32S3_ROM_ELF`, LED_BUILTIN lit by a high GPIO48, the RGB LED's colors lit by low pins and dark when undriven, and B1 grounded; with `UBOARDSIM_ESP32S3_HELLO` too (esp32sim's `web/wasm/fw/public`), hello_world booting from 16 MB of flash, and esp32sim's pocket-tank (an ESP-IDF v5.4.1 program built for an ESP32-S3R8 board) finding 8 MB of octal PSRAM and adding it to the heap |
| `Esp32S2Tests` | The ESP32-S2's cache MMU mapping flash pages into the instruction and data buses above the internal memories, and its peripherals refusing byte accesses; the CPU clock following SOC_CLK_SEL and CPUPERIOD_SEL, with a turn of 64 instructions at 160 MHz taking 96 reference ticks; the system timer counting 80 a microsecond on the PLL, the crystal step off it, and an alarm set behind the counter; the UART's and timer group's registers at the S2's offsets on both peripheral buses and a timer alarm reaching its CPU interrupt line through the interrupt matrix; the RTC ADCs' 13-bit codes, saturating at 8191, reading back through ESP-IDF's line-fitting calibration; and, with `UBOARDSIM_ESP32S2_ROM_ELF` naming `esp32s2_rev0_rom.elf` and `UBOARDSIM_ESP32S2_HELLO` a folder with `bootloader.bin`, `partition-table.bin`, and `hello_world.bin` (ESP-IDF's hello_world built for the esp32s2 target), hello_world booting at 160 MHz, its countdown lines one second apart, and its restart through RTC_SW_CPU_RST to a second boot |
| `Esp32C6PeripheralTests` | The ESP32-C6's GPIO matrix fields (6-bit pin field, constants 0x38 and 0x3C, 8-bit output signal); LEDC clocked from PCR_LEDC_SCLK_CONF with a 5-bit DUTY_RES making a 5 kHz wave, a two-range gamma RAM fade from 100 to 120 raising its end interrupt, and the gamma RAM read back; I2C0 at 0x60004000 reading an MPU-6050's WHO_AM_I and raising TRANS_COMPLETE on source 50; the GDMA's IN interrupts at 0x10 x n and OUT interrupts at 0x30 + 0x10 x n on their own sources, and a link into HP SRAM; and, with `UBOARDSIM_ESP32C6_ROM_ELF` and `UBOARDSIM_ESP32C6_PERIPHERALS` a folder with `bootloader.bin`, `partition-table.bin`, and `periph.bin` (the program of `Esp32C3PeripheralTests` built for the esp32c6 target, with LEDC on GPIO1, I2C on GPIO6 and GPIO7, SPI2 on GPIO18 to GPIO20, the RMT on GPIO8, and ADC1 channel 0), on the ESP32-C6-DevKitC-1: the same results, the RGB LED showing 0x201030 |
| `Esp32C6Tests` | The ESP32-C6's MMU mapping flash pages of 64 and 32 KB at 0x42000000 (read-only, refused without the valid bit), HP SRAM, LP SRAM, and the read-only ROM at their addresses, and peripheral registers ignoring byte writes and taking byte reads; the interrupt controller at 0x20001000 offering enabled interrupts at or above the threshold (also through INTPRI's copy), the matrix's status, the core taking nothing while mie is clear and then the highest priority (the lower number of equal ones, an external interrupt before the CLINT's) at mtvec + 4 x n with its mcause, an edge interrupt pending until CPU_INT_CLEAR and a level one following its source; the CLINT's software interrupt and its timer counting to MTIMECMP; mvendorid, marchid, mimpid, misa, and mideleg as the TRM gives them, mtvec and utvec vectored only, no mcycle, the PMA CSRs, and mpccr counting through 0x800; the CPU clock following the PCR's SOC_CLK_SEL and dividers (40, 160, 80, 120, and 8.75 MHz), with 64 NOPs at 40 MHz taking 256 reference ticks; the MAC address and wafer version in eFuse at 0x600B0800, a timer group's alarm reaching source 51, the RTC watchdog resetting the HP system with cause 0x09 and LP_AON's software reset with cause 0x03 while the low-power blocks keep their state, and the RTC timer's latch; the HP core waking the LP core through the PMU, the LP core starting at 0x50000080, sleeping on SLEEP_REQ, restarting at the next wakeup, and raising the HP core's PMU interrupt, and its bus refusing the ROM and INTPRI; the GDB stub's target description with the C6's CSRs, a breakpoint, and the watchdogs disabled at the halt; the DevKitC-1's and XIAO ESP32C6's header pins and the BOOT button on GPIO9; and, with `UBOARDSIM_ESP32C6_ROM_ELF` naming `esp32c6_rev0_rom.elf` and `UBOARDSIM_ESP32C6_HELLO` a folder with `bootloader.bin`, `partition-table.bin`, and `hello_world.bin` (ESP-IDF's hello_world built for the esp32c6 target), hello_world booting at 160 MHz on UART0 and USB Serial/JTAG, its countdown lines one second apart, and its restart through SW_CPU to a second boot, and the XIAO ESP32C6 printing it on its USB console; with `UBOARDSIM_ESP32C6_LP_CORE` a folder with `bootloader.bin`, `partition-table.bin`, and `lp_core_build_system_example.bin` (ESP-IDF's examples/system/ulp/lp_core/build_system), the LP core computing the sum the HP core prints |
| `Esp32C3C6MeasurementTests` | The printouts of a XIAO ESP32C3 and an ESP32-C6 for tools/measurements/c3_c6_engine_times, c3_c6_clock_gates, c3_c6_analog_times, and c3_c6_rmt_pcnt, repeated by the simulator within the tolerances written in the test (skipped without the sketches in `UBOARDSIM_C3_C6_SKETCHES`) |
| `Esp32C3PeripheralTests` | The ESP32-C3's pads starting as a XIAO ESP32C3's did (GPIO9, 12 to 17, 20, and 21 pulled up; drive strengths 2 and 3), a free pin floating low, and IO_MUX's pull-up and pull-down reaching the pin; the GPIO matrix reading a pin through the 5-bit field with its inversion and the constants 0x1E and 0x1F, the 8-bit output signal and its inversion, and GPIO_OUT read back in GPIO_IN; LEDC channel 5 making a 5 kHz, 25 percent wave on its pin and channel 6 not existing; the GDMA's channel registers from 0x70 and its one interrupt per channel combining the halves' bits on source 45; RMT transmit channel 1 playing its RAM block and raising TX_END (bit 1), and receive channel 3's MEM_SIZE in bits 23 to 25; one-time ADC samples of ADC1 and ADC2; and, with `UBOARDSIM_ESP32C3_ROM_ELF` and `UBOARDSIM_ESP32C3_PERIPHERALS` a folder with `bootloader.bin`, `partition-table.bin`, and `periph.bin` (an ESP-IDF v6.0 app_main, built for the esp32c3 target, that copies GPIO5 to GPIO4 for 2 s, sets LEDC to 5 kHz at 256 of 1024 on GPIO3, reads an MPU-6050's WHO_AM_I and probes 0x50 over I2C, exchanges 4 bytes on SPI2 without DMA and 16 with it, sends one WS2812 pixel through the RMT, and reads ADC1 channel 2 three times at 12 dB), on the XIAO ESP32C3: D2 following D3, the wave on D1, the MPU-6050's answer and the NACK, the bytes on SPI2 and the complements read back, the RMT frame 0x10 0x20 0x30, and 2048 for 1.25 V on A0 |
| `Esp32C3Tests` | The ESP32-C3's one MMU table mapping flash pages into both cache buses (read-only on the data bus, refused when its entry is invalid), SRAM1 and ROM1 seen on both buses, and peripheral registers ignoring byte writes and taking byte reads; the interrupt controller offering enabled interrupts at or above the threshold, the core taking the highest priority (the lower number of equal ones) at mtvec + 4 x n with its mcause, an edge interrupt pending until CPU_INT_CLEAR and a level one following its source; mpccr counting cycles once enabled through 0x800, not counting in WFI, and stopping without COUNT_EN, tdata1's type, and the GPIO output CSR; the CPU clock following SOC_CLK_SEL, PRE_DIV_CNT, and CPUPERIOD_SEL, with 64 NOPs at 40 MHz taking 256 reference ticks; the MAC address and wafer version in eFuse at 0x60008800, a timer group's one timer and its watchdog interrupt reaching sources 32 and 33, and the RTC watchdog at the C3's offsets resetting the chip; and, with `UBOARDSIM_ESP32C3_ROM_ELF` naming `esp32c3_rev3_rom.elf` and `UBOARDSIM_ESP32C3_HELLO` a folder with `bootloader.bin`, `partition-table.bin`, and `hello_world.bin` (ESP-IDF's hello_world built for the esp32c3 target), hello_world booting at 160 MHz on UART0 and USB Serial/JTAG, its countdown lines one second apart, and its restart through RTC_SW_CPU_RST to a second boot; with `UBOARDSIM_ESP32S3_HELLO` (esp32sim's `web/wasm/fw/public`, which also holds its C3 build), esp32sim's hello_world printing `tests/Esp32Golden/hello-c3.console.txt` in 3 s; and the XIAO ESP32C3's header pins, its BOOT button on GPIO9, and hello_world on its USB console |
| `CircuitPythonReplTests`, `CircuitPythonPreloadedDriveTests`, `CircuitPythonDriveEditTests`, `CircuitPythonResetTests` | CircuitPython booting on the Feather ESP32-S3 TFT, enumerating over USB as a CDC-ACM serial device, answering `print(6*7)` at its REPL, and drawing the console on the TFT; running a code.py put on a freshly formatted CIRCUITPY drive that sets the NeoPixel; reloading after code.py is changed over USB mass storage; and rebooting on `microcontroller.reset()` (skipped without the ROM ELF file: `UBOARDSIM_ESP32S3_ROM_ELF` names it, or the app's firmware cache holds it; the CircuitPython image is `firmware/circuitpython`'s unless `UBOARDSIM_ESP32S3_CIRCUITPYTHON` names another) |
| `CircuitPythonIoTests` | CircuitPython's `pwmio` on D13, `analogio` on A0 (ADC2) and A5 (ADC1), and `microcontroller.cpu.temperature` reading the set voltages and die temperature, and the backlight at full brightness |
| `CircuitPythonBoardIoTests` | CircuitPython's `busio.UART` sending on TX and receiving on RX, the BOOT button and the red LED through `digitalio`, and the NeoPixel dark until its power pin drives high |
| `CircuitPythonCounterTests` | CircuitPython's `countio` counting pulses on D5 and `rotaryio` following a quadrature encoder on D9 and D10 |
| `CircuitPythonPulseInTests` | CircuitPython's `pulseio.PulseIn` measuring the pulse widths of a waveform scheduled on D5 |
| `CircuitPythonAudioTests` | CircuitPython's `audiobusio.I2SOut` playing a `RawSample` on D11 at its sample rate, and `audiobusio.PDMIn` recording a microphone's samples on D10 |
| `CircuitPythonTouchTests` | CircuitPython's `touchio` on D6: the first `TouchIn` after power-on sets its threshold before the pad's first measurement and always reads True, as on a Feather ESP32-S3 TFT, and a second one reads a touch and its release |
| `CircuitPythonSleepTests` | CircuitPython without a USB host deep sleeping until a `TimeAlarm` and waking through a DSLEEP reset |
| `CircuitPythonProgramFileTests` | CircuitPython running code.txt when code.py and main.py are also on the drive, and `CircuitPythonFeather.FindPrograms` listing the program files in CircuitPython's order, before the run and over USB; and a drive image carried to a new board, with code.py importing a library from lib, after a file larger than the drive was refused without changing it |
| `CircuitPythonTouchAlarmTests` | CircuitPython without a USB host deep sleeping until a `TouchAlarm` on D6, waking when D6 is touched, and reporting that alarm as the wake alarm |
| `CircuitPythonSensorTests` | Adafruit's CircuitPython libraries (`tests/CircuitPythonLibraries`, or the folder `UBOARDSIM_CIRCUITPYTHON_LIBS` names) reading the VL53L1X, LSM6DSOX, and BME280, and the PMSA003I and LTR-390UV, on the STEMMA QT bus |
| `FeatherI2cLabTests` | The first Feather labs on the breadboard, with both Feathers: CircuitPython with Adafruit's own libraries (tests/CircuitPythonLibraries) finding a BME280, LSM6DSOX, VL53L1X, PMSA003I, LTR-390UV, and DRV2605L on one I2C bus, reading each, following a changed value, and running the vibration motor; the example design's program over STEMMA QT cables; and what a cable joins |
| `AirQualityUvTests` | The PMSA003I's frame and checksum, its start after power-up, and its failed messages when they are chosen; and the LTR-390UV's identification, conversion timing in each mode, status clearing, software reset, and interrupt: thresholds, persistence, source, and the INT pin in a design |
| `CircuitPythonWifiTests` | CircuitPython refused a wrong password, then joining the access point, leasing 192.168.50.2, describing the network, looking up a name the router answers, pinging the router, and exchanging a UDP datagram and a TCP connection with servers on this computer through the router's address; with settings.toml, joining at startup and its web workflow answering `/cp/version.json` over a connection from the access point; and scanning and finding the access point on channel 6, starting its own access point, which a computer joins as 192.168.4.2, and serving TCP to that computer |
| `EspIdfWifiTests` | With `UBOARDSIM_ESP32S3_WIFI_STATION` (`tests/EspIdfPrograms/wifi_station`'s build/flasher_args.json) and the ROM, an ESP-IDF program joining the access point through its .elf file's symbols, leasing 192.168.50.2, describing the network, and answering a TCP connection from the access point |
| `CircuitPythonSdCardTests` | CircuitPython's `sdcardio` reading and writing files on a microSD card in SPI mode with CS on D10 |
| `FirmwareStoreTests` | The firmware store taking a file from a .tar.gz download, checking its digest, caching it, and reading it again without the network; and refusing a download whose digest does not match |
| `Esp32S3BlockTests`, `Esp32S3MoreBlockTests` | eFuse programming and reading; HMAC with an HMAC_UP key and a refused key; a digital signature from parameters encrypted as configure_ds.py does, and a corrupted digest flagged; SHA DMA mode across calls and SHA-512/256 against FIPS 180-4; TWAI bit timing, a retry without acknowledgment, and the acceptance filter; the SD host enumerating a card and reading and writing blocks through DMA descriptors; an SD card in SPI mode; a ULP-FSM program (stage loop, stores, loads, branches, an RTC GPIO, WAKE, HALT, and the timer); an RV32IMC ULP-RISC-V program built with llvm-mc; an RTC I2C read; an LCD i80 transaction; the digital ADC's DMA stream; and a sigma-delta channel |
| `Esp32S3InterruptAndBridgeTests` | ULP-RISC-V interrupts (a compressed EBREAK, the software interrupt, an RTC GPIO edge, each taken once; the core timer counting without an interrupt; `waitirq`; and a masked EBREAK that traps) in a program built with llvm-mc; UHCI sending a DMA frame through UART0 with SLIP separators and escapes, writing separated frames from UART0 into DMA, and a module reset through SYSTEM; UHCI's end of frame by length, idle, and break; UHCI's packet encoder, packet decoder, and quick-send registers against what a Feather ESP32-S3 TFT sent, wrote, and reported for the same input; and the touch scan's interrupts and its wakeup from deep sleep |
| `FatVolumeTests` | Formatting a 960 KB FAT12 drive with CircuitPython's layout; writing, listing, reading, replacing, and deleting files and directories with long and short names, across directory clusters; finding the file system behind a master boot record; a 64 MB FAT32 card's layout, files starting past cluster 65535 read back, a file too large refused without changing the card, the FSInfo counts marked unknown, a deleted file's space returned, and a FAT entry for every cluster, as FatFs requires to mount the card |
| `SensorPartsTests` | The VL53L1X, LSM6DSOX, and BME280 through their registers: identification, reset, full-scale ranges, ranging with data ready and interrupt clear, BME280 readings checked against the datasheet's compensation formulas; the BME280's filter and resolution; the DS1307's square waves; the SSD1306's scrolling and display offset; and the MAX17048's readings and its reset command's NACK |
| `Drv2605Tests` | The DRV2605L through its registers with a hand-set clock: reset values, DEVICE_ID, and DEV_RESET; the writes of Adafruit_DRV2605's begin(), selectLibrary(1), setMode(INTTRIG), setWaveform(0, 1), setWaveform(1, 0), and go(), with the motor driven during the click and GO cleared after it; a sequence of effects and a wait at their strengths, and the empty library; real-time playback, signed and unsigned; standby stopping the drive and ignoring GO; the edge and level triggers on IN/TRIG; auto-calibration clearing GO; the effects' strengths, and their times in each library against a real breakout's |
| `MegaSketchTests` | `tests/Sketches/MegaCheck` built with the Arduino core for the Mega: Serial to Serial3 on their pins, analogRead on A0 to A15, attachInterrupt on D2 and D3, a pin change interrupt on A8, the EEPROM at address 4000, millis, digitalWrite on D22 to D37, and analogWrite on Timer/Counter0, 3, 4, and 5; skipped unless `UBOARDSIM_MEGA_SKETCH_HEX` names the built HEX file |
| `AvrxtCoreTests` | The AVRxt core: cycle times, the data space with the flash and EEPROM in it, CCP protection, interrupt levels, round robin, and compact vectors, reset causes, clock, ports, sleep, and NVM commands |
| `XtTimerTests`, `XtSerialTests`, `XtAnalogLogicTests` | The ATmega4809's timers, RTC, PIT, and watchdog; its USART, SPI, and TWI on their pins; and its ADC, comparator, brown-out detector, CCL, event system, and CRC |
| `ArduinoNanoEveryTests` | The Nano Every's header against Arduino's schematic, its fuses, joined pins, and RESET; and, with `UBOARDSIM_NANO_EVERY_SKETCH_HEX`, a sketch built with Arduino's core: Serial, Serial1, millis, micros, delay, analogRead, analogWrite, attachInterrupt, EEPROM, tone, and SPI |
| `NanoEveryCircuitTests` | The Nano Every in a design: a pushbutton and an LED, its LED's load on D13, RESET, EEPROM between runs, an Uno beside it, a breakpoint, an ST7789 screen on its SPI wires, and, with the sketch, the Serial Monitor, a potentiometer, and a BME280 |

The app's tests (`tests/UBoardSim.App.Tests`) run its user interface without a screen and click and drag with a
simulated mouse:

```
dotnet test --project tests/UBoardSim.App.Tests
```

| Tests | What they check |
|:--|:--|
| `MainViewTests` | A new project; placing a part from the list, undo, and redo; a wire dragged from a hole to a board socket, a leg moved alone, and a part deleted; a part deleted with the mouse over its pin, the canvas still drawing; a resistor copied and pasted with its resistance by Ctrl+C and Ctrl+V, cut by Ctrl+X, restored by undo, and pasted into a new design, and a paste canceled by Esc; the Tic-Tac-Toe example's nets; an assembly program with an error and one that lights an LED; a bare ATmega328P powered by the Uno, refused a run until it has a program, then lighting its LED at 8 MHz; a bare ATtiny85 lighting its LED; a Raspberry Pi Pico on the breadboard running its UF2 program (skipped without the RP2040 boot ROM and `UBOARDSIM_PICO_SKETCH_UF2`) and lighting an LED on GP15; a XIAO ESP32C3 on the breadboard running its sketch (skipped without the ESP32-C3 mask ROM and `UBOARDSIM_XIAO_SKETCH`) and lighting an LED on D10; the Tic-Tac-Toe sketch in the example, started, with two keys clicked (skipped unless `UBOARDSIM_TICTACTOE_HEX` names the built HEX file); the example's schematic (a symbol per part, net names, the board's connected pins, an unconnected pin) and moving a symbol with undo; the Mega and a Nano placed across the gap; a wire's bend added, moved, undone, and removed; the parts list's groups (diodes and transistors among them) and search, with catalog chips, diodes, and transistors placed and shown in the schematic; a 555 blinker on a bench supply with no board, running; the haptic motor driver drawn and driven in real-time playback; modules wired to an Uno, with every part in the library in the parts list, each module's settings shown, a click on a PIR sensor energizing a relay module and a click on a slide switch turning off an RGB LED; a design made a part (refused without pins), added to My parts with an attached file, placed in a new design and run, its design opened in a window, and its file imported again; a packaged part's front panel showing its pushbutton and LED, a click on the button lighting the LED; an Uno writing text to an I2C LCD and a pattern to an SSD1306 OLED, both shown; an Uno filling a block on an ILI9341 and lighting a MAX7219 matrix over SPI, the touch screen touched and the RFID reader's card held by clicks; an Uno drawing a checkerboard on an e-paper display, its grays during the update, and the picture kept into the next run; an Uno driving a servo and a NeoPixel among the timed parts, and a click on the infrared remote sending a frame; the logic analyzer recording D13, with the meter reading its average voltage and the resistor's current, then armed while stopped and recording the next run from its start (the board's start-up delay, then D13's first rise), and an arming taken back; version notes added on save, kept through undo, listed, and the note bar's Enter and Escape; and the messages for reserved opcodes; and, with a work store as in the browser, the design kept from the last visit opened again and the open design kept |
| `LabExampleTests` | Each digital electronics lab example opened from File > Examples with every leg in a hole and no message, then run: Lab 1's 555 near 583 Hz; Lab 2's and Lab 6's clocks near 1.9 Hz (their CD4029 count and CD4015 shift are skipped, GAPS.md C32); Lab 3's encoder through all 16 inputs, with the NAND-only A0 agreeing; Lab 4's latch following D only while enabled and the 74LS112 toggling at falling edges, holding, presetting, and clearing; Lab 5's digit counting 0 to 9 with the LEDs; Lab 7's one-shot giving one count per bouncing press through the MOD-7 sequence, and the cascade counting past 10 after RESET; Lab 8's bus reading its resistors until the buffer drives it, and the register loading only with LOAD held; Lab 8's H-bridge drawing near the motor's stall current at a press, turning it one way with PB1 and the other with PB2 at about 5000 RPM with 4.2 to 4.9 V across it, and braking it to a stop with neither or both |
| `Dlc32ViewTests` | The DLC32 window refusing a file that is not an ESP32 program; and, with the ROM and FluidNC as for `Esp32ClassicTests`, FluidNC started from its release folder and its web server forwarded once the computer joins its access point, its configuration uploaded, a laser cut and a travel move shown in the drivers' positions and the path, a file added to the FAT32 SD card listed by FluidNC, a file too large for the card refused without changing it, and a second window starting FluidNC from the flash the first saved, with its configuration, loading FluidNC again without writing over its file system, and erasing the flash (each test keeps the flash and card in a temporary folder); and, with `UBOARDSIM_DLC32_I2S_SKETCH` as for `Esp32ClassicTests`, the logic analyzer recording I2S0's pads and the beeper output with its I2S decoder reading the left word 0x80 |
| `NanoEsp32ViewTests` | The Arduino Nano ESP32 window without its ROM not loading a program; and, with the ROM and hello_world as for `Esp32S3Tests`, a file that is not a program refused, and hello_world run from Arduino-named files (`.ino.bin` with `.ino.bootloader.bin` and `.ino.partitions.bin`) at 0x0, 0x8000, and 0x10000 with its UART0 output shown and 16 MB of flash |
| `XiaoViewTests` | The XIAO ESP32C3 window without its ROM not loading a program; and, with the ROM and hello_world as for `Esp32C3Tests` (laid out as ESP-IDF's build folder), a file that is not a program refused, hello_world placed at 0x0, 0x8000, and 0x10000 and printing on the USB Serial/JTAG and UART0 consoles, and the window's GDB server answering '?' with the halted core |
| `PicoViewTests` | The Pico window refusing a file that is not a boot ROM or a UF2 file, and not running without them; with the boot ROMs and pico-examples programs as for `Rp2040Tests` and `Rp2350Tests`, hello_serial printing in each board's serial console, an RP2040 UF2 file refused by the Pico 2, blink toggling the LED, a GPIO driven high and low from outside and kept through a reset, hello_usb printing over the USB serial port, pwm_led_fade dimming the LED, and the ROM kept for the next window |
| `FeatherViewTests` | The drive store saving, replacing, and deleting a drive image, and a sparse store keeping only the chunks that are not zeros; the Feather window without its firmware asking to download it; the Reverse TFT's window with its D0, D1, and D2 buttons, no BOOT button, and its own CircuitPython image to download; the compiled-program window with only the ROM, its tabs, an application refused without its bootloader and run with it, and the next window loading it again; and with it, CircuitPython running, its console and screen shown, and code.py saved and run again; a library added to lib and imported by code.py, the drive and program restored in a second window, and the drive erased; and a text file refused, ESP-IDF's hello_world run from Arduino-named files with its UART0 output shown, and CircuitPython run again (each window keeps its drive in a temporary folder; skipped without the ROM ELF file: `UBOARDSIM_ESP32S3_ROM_ELF` names it, or the app's firmware cache holds it) |

uCSim's tests (`tests/UBoardSim.Ucsim.App.Tests`, `dotnet test --project tests/UBoardSim.Ucsim.App.Tests`) run its
main window the same way: `MainViewTests` assembles `tests/Hc11Programs/largest.asm`, steps it to STOP with BIGGEST
holding $5B, and steps back; reports an assembly error in the status bar; shows the guide, an instruction's help, and
the number converter's forms; checks `largest.asm` against the example exercise file with every check passing; with the ATmega328P chosen,
converts 0x7F and checks the starter exercise, which the 68HC11 then refuses; sends text to a program
through the Serial Port panel and shows its answer and the frames in the Pin Scope; changes the 68HC11's port C
from its LEDs and its register's bits, and strobes it; and
shows a crash report's panel over the window and closes it; and with a work store, as in the browser, opens the
program kept from the last visit and keeps an edit.

Set `UBOARDSIM_SCREENSHOTS` to a folder to save a picture of each view the tests show.

## Assembler

`AvrAssembler.Assemble` assembles one source file in GNU as syntax, for the ATmega328P or for a chip given as an
`AvrChipConfig` (its flash size and its instructions), and returns the bytes, an
Intel HEX file, a listing (each line's address and bytes), the symbols, and the errors and warnings with their line
numbers. Labels are flash byte addresses starting at 0, as avr-ld places `.text`.

What it accepts, as GNU as does:

- Comments: `;` to the end of the line, `#` at the start of a line that is not one of the directives below, `/* ... */`,
  and `//`, as in a `.S` file.
- The C preprocessor's directives, as avr-gcc runs them on a `.S` file: `#include <avr/io.h>` for the names of the chip's
  registers, bits, interrupt vectors, and memory sizes (`out _SFR_IO_ADDR(PORTB), r16`, `sbi _SFR_IO_ADDR(DDRB), DDB5`,
  `sts TCCR1B, r16`, `ldi r16, hi8(RAMEND)`), `_BV`, and `__SFR_OFFSET` (defined as 0 before the include, `out PORTB,
  r16`); `#define`, with parameters too, and `#undef`; `#if`, `#ifdef`, `#ifndef`, `#elif`, `#else`, and `#endif`; and
  `#error`. A name used without the include is reported with the line to add.
- `$` separates two statements on one line.
- Numbers: decimal, `0x` hexadecimal, `0b` binary, `0` octal, and character constants such as `'A'` and `'\n'`.
- Labels (case-sensitive) and numeric local labels (`1:` with `1b` and `1f`).
- Expressions with GNU as precedence, which differs from C (`1<<3+1` is 9), and `lo8`, `hi8`, `hh8` (`hlo8`),
  `hhi8`, `pm`, `pm_lo8`, `pm_hi8`, and `pm_hh8`. A comparison gives -1 for true.
- `.` is the address of the next instruction in an instruction's operands (so `rjmp .-2` jumps to itself), and the
  current address in a data directive.
- Directives: `.org` (forward only; pads with 0 or the fill value), `.byte`, `.word`/`.short`/`.2byte`,
  `.long`/`.int`/`.4byte`, `.ascii`, `.asciz`/`.string`, `.space`/`.skip`, `.align`/`.p2align`, `.balign`,
  `.equ`/`.set`/`=`, `.equiv`, `.text`, `.data`, `.section` (`.text`, `.data`, `.bss`, and `.noinit`), `.comm`, `.lcomm`,
  `.global`, `.end`, and, with no effect, `.extern`, `.type`, `.size`, `.func`, `.endfunc`, `.file`, and `.ident`.
- Variables in SRAM: `.data` (with values), `.section .bss`, `.section .noinit`, `.comm`, and `.lcomm`, at the addresses
  avr-ld gives them. `AssemblyResult.Variables` lists them.
- A program with `.global main` gets what avr-gcc links around it, byte for byte (`AvrStartup`): the interrupt vectors,
  which run a `.global` routine such as `TIMER0_OVF_vect`; the code that sets the stack pointer and calls `main`; and an
  endless loop after `main` returns. A program without a global `main` stays as it is, from address 0, as with
  `-nostartfiles`.
- As with avr-gcc, the values of `.data` are copied from flash only when the program has `.global __do_copy_data` (the C
  compiler adds it to its own output), and `.bss` is cleared only with `.global __do_clear_bss`. The assembler warns, as
  avr-gcc does not, when nothing copies `.data`, and when an interrupt routine is not `.global` and so never runs.

Where it differs from avr-as 2.26:

- It reports as errors some values that avr-as accepts or only warns about: an 8-bit constant outside -128 to 255
  (such as `ldi r16, 256`), and a data address above 0xFFFF for LDS or STS.
- It rejects the instructions the chip does not have, as avr-as does for the chip's `-mmcu`: no simulated ATtiny has
  MUL, MULS, MULSU, FMUL, FMULS, FMULSU, JMP, or CALL; the ATmega48PA and ATmega88PA have no JMP or CALL; only the
  ATmega2560 has ELPM, EIJMP, and EICALL; and no simulated chip has DES, XCH, LAC, LAS, or LAT. The app assembles for
  the board's or bare chip's microcontroller.
- It accepts the byte-select functions in data directives (`.byte lo8(x)`), which avr-as 2.26 does not.
- One file only: no other `#include` and no `.include`, and no `.macro` or `.if`; no sections of other
  names, among them `.eeprom` and `.progmem.data`. An `#if`'s
  expression has GNU as's operator precedence, not C's, and `#` before a macro's parameter does not make a string.

It warns, as avr-as does, when LD, ST, or LPM uses half of the pointer register pair as the data register with
post-increment or pre-decrement, which the AVR Instruction Set Manual says is undefined.

## Disassembler and debugger

`AvrDisassembler.Disassemble` turns one instruction into its mnemonic, operands, and comment, and `Text` gives the
line as avr-objdump prints it (for example `breq	.-2      	;  0x39c`). Where an opcode has two names (BRCS and
BRLO, ADD and LSL), it uses avr-objdump's. `IsOn(instructions)` says whether a chip with those instruction groups
(`AvrChipConfig.Instructions`) has the instruction; it is false for words that are not instructions (`.word`).
`OnAtmega328P` is `IsOn` for the ATmega328P.
`DisassembleRange` disassembles flash from start to end, as avr-objdump -d does.

`AvrDebugger` runs a board one step at a time (`new AvrDebugger(uno.Cpu, uno.Step)`):

- Breakpoints on instruction addresses (flash byte addresses, as in a listing). A run stops before the instruction
  at a breakpoint, and the next run starts by running it.
- The BREAK instruction stops a run; continuing runs it as NOP, as the ATmega328P does with on-chip debugging off.
- Data watches stop a run when a register, I/O register, or SRAM byte changes value.
- Step runs one instruction, into calls and into an interrupt routine if one is taken. Step over runs a CALL,
  RCALL, or ICALL until it returns to the next instruction at the same stack depth. Step out runs until a RET or
  RETI leaves the current routine.
- A run stops at an instruction the chip does not have (see "Instructions" under "Differences from avr8js").
- A run stops at a cycle limit, or when `Pause` is called from another thread.

While a design runs on the desktop, each microcontroller, an AVR, a Pico, a XIAO, or a Feather, has a GDB server: the first (in the order of the parts'
names) on localhost port 3333, the next on 3334, and so on, as the status line lists. avr-gdb, or a debugger in VS
Code that runs it, connects with `target remote localhost:3333` and debugs the program from its ELF file, with the
sketch's source, breakpoints, `next` and `step`, variables, and watchpoints. Connecting halts the microcontroller, and
while it is halted the whole design waits, its time standing still. `load` writes the ELF file's program into the
flash, and `monitor reset` resets the microcontroller and leaves it halted at its reset address. With a debugger
connected, BREAK halts the microcontroller, as it does with on-chip debugging; disconnecting lets it run again. The
server (`GdbServer` with `AvrGdbStub`) speaks GDB's remote serial protocol: registers r0 to r31, SREG, SP, and PC (a
byte address), memory as avr-gdb addresses it (the flash from 0, the data space from 0x800000, the EEPROM from
0x810000), software and hardware breakpoints, and write, read, and access watchpoints on data addresses, which an
instruction's load or store sets off (a PUSH, a POP, or a CALL's return address does not). The browser version has
no GDB server.

**Program > Set up debugging in VS Code and the Arduino IDE** (`DebugSetup`) writes what the editors need to debug the selected
board, into the folder of its sketch: a configuration "uBoardSim: NAME" in `.vscode/launch.json` and, for a Pico, a XIAO,
or a Feather, the board's entries in `debug_custom.json`, which the Arduino IDE 2 reads. Whatever else is in the two files
stays. To debug a sketch:

1. In the Arduino IDE, turn on **Sketch > Optimize for Debugging** and choose **Sketch > Export Compiled Binary**. The
   sketch's `build` folder then has the program and, beside it, the ELF file that names its lines and variables.
2. Load that program into the board in uBoardSim, choose the menu command, and run the design.
3. In VS Code, with Microsoft's C/C++ extension, open the sketch's folder and start "uBoardSim: NAME" in Run and Debug. In
   the Arduino IDE, press Start Debugging. While `debug_custom.json` is in the folder, that debugs the board in uBoardSim,
   not a real one; delete the file to debug a real one.

The debugger does not load the program: after changing the sketch, export it and load it again. The command uses the
newest GDB of the board's Arduino platform. Arduino's AVR platform has none for Windows or the Mac, so an Uno, a Mega, or a bare AVR
needs avr-gdb installed, and is debugged in VS Code only: the Arduino IDE does not debug AVR boards. The debug adapters of VS Code's
C/C++ extension (1.36.0) and of the Arduino IDE 2.3.11 (cortex-debug 1.5.1, started by the IDE's own extension) were each
run, with the files the command wrote, against a Pico, a XIAO ESP32C3, and a Feather in a design, and VS Code's against an
Uno with avr-gdb 16.2: a breakpoint in a function of the sketch, its variables, a step, a step out, the breakpoint again, a
pause, and disconnecting. The editors' windows were not clicked through. A step out of `loop()` on an Uno can take minutes:
the compiler puts `loop()` and `delay()` into `main()`, and GDB leaves such a function one instruction at a time, the delay
included. A breakpoint is quicker.

A Feather's CircuitPython program is debugged in VS Code with Microsoft's Python extension, line by line in the student's own
code:

1. Select the Feather and choose the same menu command. It writes `.vscode/launch.json` beside `code.py` and turns on
   **Program > Pause CircuitPython code at breakpoints**.
2. Run the design (stop it first if it is running).
3. In VS Code, open the folder that holds `code.py`, click left of a line's number to set a breakpoint (a red dot; without the
   Python extension VS Code sets none in a .py file), and start "uBoardSim: NAME (CircuitPython)" in Run and Debug. Continue, Step Over, Step Into, Step Out, Pause, the Variables
   panel, and a variable's value under the pointer work. To stop at a line that runs once at the start, press the board's
   RESET after VS Code connects.

While the program is stopped, the whole design waits. Saving `code.py` runs it anew, with the breakpoints where they were. The
file is never changed: the board runs a copy of it with a check before each statement (`PythonInstrumenter`), and a small module on the
CIRCUITPY drive that holds a flag for each line and reports the variables (`PythonMailbox`). It is all ordinary Python, so
nothing depends on the CircuitPython release. A check takes about 2 µs, measured on a real Feather too: a loop of arithmetic takes 2.7
times as long, which matters little to a program that mostly waits. With the menu item off, the program runs as it is.
`PythonDebugServer` speaks the Debug Adapter Protocol, on port 3433 for the first program and the next ports for others. VS Code
1.149.1 with the Python Debugger extension 2026.6.0 was run against the six-board example: a breakpoint, steps, the variables, and
disconnecting. Limits:

- Adafruit's libraries, and modules of the student's own beside `code.py`, run without stopping.
- The call stack shows the function that is stopped, not its callers: Python on the board has no way to ask for them.
- In a function, a variable that first gets its value in an `if`, a loop, or another block is listed only within that
  block, and one that a `del` or an `except ... as` names is not listed. Values cannot be changed, and Watch takes a
  variable's name, not an expression.
- The board's own window has no debugger; a design does.

The Pico window has a GDB server too while its board runs: on port 3333, or the next free port when a running design has
that one, as its status line shows. arm-none-eabi-gdb (or gdb-multiarch) connects with `target remote localhost:3333`
(or `target extended-remote`) and debugs the program from its ELF file. Each core is a thread (thread 1 is core 0). A
halt stops both cores together, as OpenOCD's SMP configuration of the two chips does, while the rest of the chip goes on
as it does on the board: time passes, and the clocks, PWM, PIO, DMA, the UARTs, and the other peripherals run. The
timers (DBGPAUSE), the watchdog's countdown (CTRL.PAUSE_DBG0 and PAUSE_DBG1), and on the RP2350 the RISC-V platform
timer (MTIME_CTRL.DBGPAUSE_CORE0 and DBGPAUSE_CORE1) pause while the cores are halted, as their reset values choose,
unless the program clears those bits; SysTick does not count. A RISC-V program on a Pico 2 is debugged with riscv32-unknown-elf-gdb instead: once the ROM has changed the architecture,
the server describes the Hazard3 cores. The server (`GdbServer` with `ArmGdbStub`) gives GDB a
target description with the M-profile registers (r0 to r12, sp, lr, pc, and xpsr), the chip's address map (writes into
the flash's XIP window at 0x10000000 program the flash, so `load` works), software and hardware breakpoints, and write,
read, and access watchpoints, which a core's loads and stores set off, its exception stacking included (its instruction
fetches and DMA do not). With a debugger connected, BKPT halts the chip with the PC at the BKPT, as halting debug does,
and continuing there halts again until the debugger moves the PC past it. `monitor reset` (also `monitor reset halt` and
`monitor reset init`, as OpenOCD has them) resets the chip and leaves it halted in the boot ROM; `monitor halt` and
`monitor gdb_sync`, which the ESP32 platform's settings send, work as OpenOCD's. The cores take turns of
64 cycles, so a halt in core 0's turn leaves core 1 that turn behind, and a single step of one core lets the other run
until the step is done. Pausing the window stops the server answering until Run.

The Feather and DLC32 windows have a GDB server too while their boards run, on port 3333 or the next free port, for
Espressif's GDB (xtensa-esp32s3-elf-gdb for the Feather's ESP32-S3, xtensa-esp32-elf-gdb for the DLC32's ESP32, from
ESP-IDF's tools or the Arduino ESP32 platform), which connects with `target remote localhost:3333` and debugs the
program from its ELF file. The server (`GdbServer` with `XtensaGdbStub`) gives GDB its 'g' packet in the order
Espressif's GDB has for each chip (`XtensaGdbRegisters`, which `tools/gen_xtensa_gdb_registers.py` writes from that
GDB): the PC, the 64 physical address registers, the special and user registers, and the floating-point registers;
the debug, trace, and performance-monitor registers and the ESP32-S3's 128-bit Q registers read 0. Each core is a
thread; breakpoints, BREAK and BREAK.N, steps, and watchpoints work as on the Pico. A halt stops both cores and their
cycle counters (CCOUNT) while time and the peripherals go on, and it disables the timer group and RTC watchdogs, as
Espressif's OpenOCD does at each halt, so a long halt does not reset the chip; they stay disabled after the debugger
continues, as with OpenOCD. A step can enter an interrupt handler. GDB's `load` does not program the flash: the window
loads the program.

The XIAO ESP32C3 window has a GDB server too while its board runs, on port 3333 or the next free port, for
Espressif's riscv32-esp-elf-gdb (from ESP-IDF's tools or the Arduino ESP32 platform) or a GDB built for RISC-V, which
connects with `target remote localhost:3333` and debugs the program from its ELF file. The server (`GdbServer` with
`RiscVGdbStub`) gives GDB a target description with GDB's RISC-V register numbers: x0 to x31 (by their ABI names)
and the PC as 0 to 32, each CSR the core has, n, as 65 + n, named as RISC-V names it or, for the chip's own CSRs, as
Espressif's OpenOCD names them (mpcer, mpcmr, mpccr, and cpu_gpio_oen, cpu_gpio_in, and cpu_gpio_out), and priv, the
privilege level, as 4161. The 'g' packet holds x0 to x31 and the PC, as OpenOCD's does, and GDB reads the CSRs one at a
time. The core is thread 1; breakpoints, EBREAK and C.EBREAK, steps, and watchpoints work as on the Pico. A halt stops
the core and its cycle counter (mpccr) while time and the peripherals go on, and it disables the timer group and RTC
watchdogs, as Espressif's OpenOCD does at each halt; the super watchdog, whose auto-feed OpenOCD also turns on, is not
modeled. `monitor reset halt` leaves the chip halted at the ROM's reset vector; GDB keeps the registers it read before,
so `maintenance flush register-cache` (or the older `flushregs`) shows the new PC. gdb-multiarch 15.1 was tried
against the server with a short program in SRAM (registers, CSRs, priv, memory, a breakpoint, a step, a watchpoint,
`monitor reset halt`, and detaching); Espressif's GDB with a sketch's ELF file was tried with the board in a design (above).

`ArduinoUno.RecordPins("D11", "D13")` starts a `PinRecorder` on those pins (all pins when none are named);
`WriteVcd` writes the recording, with times in picoseconds from its start.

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

## License

uBoardSim is released under the MIT License; see [LICENSE](LICENSE). The simulator core is a port of avr8js
(Copyright (c) 2019-2025 Uri Shaked, MIT License), and each ported file names the avr8js file it comes from.
Under current U.S. Copyright Office guidance, material generated by AI without sufficient human authorship may not be
protected by copyright; the MIT License grants permission under whatever rights exist. uBoardSim is not affiliated
with or endorsed by the authors of avr8js, or by Microchip Technology or Atmel.

## Third-party components

[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) has the full license texts.

- avr8js (MIT): the simulator core is ported from it.
- esp32sim (MIT): the ESP32-S3 and classic ESP32 chip models are ported from parts of it.
- Avrian-Jump assembler, as adapted in avr8js (MIT): the test assembler is ported from it; it is part of the tests
  only.
- avr-libc (BSD 3-clause license): the HEX files in `tests/Programs` contain its startup code and library functions;
  it is part of the tests only.
- libgcc (GPL version 3 with the GCC Runtime Library Exception): `tests/XtensaPrograms/core_test.bin` contains its
  integer, double, and floating point division and square root functions, which the exception lets a compiled
  program carry under the program's own license; it is part of the tests only.
- Avalonia UI (MIT), SkiaSharp and HarfBuzzSharp (MIT), and the Inter font (SIL Open Font License 1.1): the apps'
  user interface.
- AvaloniaEdit (MIT; uCSim's Source editor), CommunityToolkit.Mvvm (MIT), and the DejaVu fonts (Bitstream Vera
  license; `src/UBoardSim.Ucsim.App/Assets/Fonts/DejaVu-LICENSE.txt`; uCSim's code font): uCSim only.
- ESP-IDF's register headers (Apache License 2.0): the ESP32-C3's register names in uCSim.
- The pico-sdk's register headers (BSD 3-clause license): the RP2040's register names in uCSim.
- .NET runtime (MIT).
