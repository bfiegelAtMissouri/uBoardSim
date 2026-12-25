# What each chip has, and what is simulated

Every block that each chip's manual lists, and what a program that uses it finds here. "Yes" means that a program sees the block work,
on the chip's pins where it has any; what remains different from the chip is in [GAPS.md](../../GAPS.md) under the entry named. "In
part" says what is missing. "No" means that the registers hold what a program writes and nothing happens, so a program that waits for
the block waits on. The last column names tests in `tests/UBoardSim.Tests` that run it.

## AVR

The ATmega328P stands for the ATmega48, 88, and 168 here, and the ATtiny85 and ATtiny84 for their families.

| Block | ATmega328P | ATmega2560 | ATtiny85 | ATtiny84 | ATtiny2313A | Tests |
|:--|:--|:--|:--|:--|:--|:--|
| CPU, interrupts, sleep | Yes | Yes | Yes | Yes | Yes | `InstructionTests`, `InterruptTimingTests`, `SleepModeTests` |
| Clock sources, prescaler, OSCCAL | Yes | Yes | Yes | Yes | Yes | `ClockSourceTests`, `AttinyClockSourceTests` |
| Reset, brown-out, watchdog | Yes | Yes | Yes | Yes | Yes | `BrownOutTests`, `WatchdogTests`, `ResetTimeoutTests` |
| EEPROM, self-programming, lock bits, fuses | Yes | Yes | Yes | Yes | Yes | `EepromTests`, `SelfProgrammingTests` |
| Pins, external and pin-change interrupts | Yes | Yes | Yes | Yes | Yes | `GpioTests` |
| Timers, PWM, input capture | Yes | Yes | Yes, with Timer1's PLL and dead time | Yes | Yes | `TimerTests`, `CompareMatchTests`, `InputCaptureTests` |
| Timer2 from a 32 kHz crystal | Yes | Yes | - | - | - | `Timer2AsynchronousTests` |
| USART, also as an SPI controller | Yes | Yes | - | - | Yes | `UsartTests`, `UsartSynchronousTests` |
| SPI, both roles | Yes | Yes | - | - | - | `SpiTests`, `SpiSlaveTests` |
| TWI (I2C), both roles | Yes | Yes | - | - | - | `TwiTests`, `TwiSlaveTests` |
| USI | - | - | Yes | Yes | Yes | `UsiTests` |
| ADC, analog comparator | Yes | Yes | Yes | Yes | Comparator only | `AdcTests`, `AnalogComparatorTests` |
| External memory interface | - | Yes | - | - | - | `ExternalMemoryTests` |
| Serial programming (ISP) | Yes | Yes | Yes | Yes | Yes | `SerialProgrammingTests` |
| JTAG, debugWIRE, high-voltage programming | No | No | No | No | No | |

The ATmega4809 has its CPU, clocks, sleep, resets, NVM, event system, port multiplexer, timers (TCA, TCB, RTC, and PIT), USARTs, SPI,
TWI, configurable custom logic, comparator, ADC, references, watchdog, and CRC scan (M4809-1 to 9; `AvrxtCoreTests`,
`Atmega4809CircuitTests`, `XtTimerTests`, `XtSerialTests`, `XtAnalogLogicTests`). UPDI, its programming interface, is not simulated.

## RP2040 and RP2350

| Block | RP2040 | RP2350 | Tests |
|:--|:--|:--|:--|
| Cores | Two Cortex-M0+ | Two Cortex-M33 or two Hazard3 | `CortexM0PlusTests`, `CortexM33Tests`, `Hazard3Tests`, `RpContentionTests` |
| Floating point, DSP, and the other coprocessors | - | Yes | `CortexM33Tests`, `Rp2350Tests` |
| MPU; TrustZone; ACCESSCTRL | MPU | Yes | `CortexM33SecurityTests`, `Rp2350SecurityTests` |
| SIO: FIFOs, spinlocks, dividers, interpolators | Yes | Yes, with doorbells, MTIME, and the TMDS encoder | `RpSioTests` |
| PIO | Yes, 2 blocks | Yes, 3 blocks | `RpPeripheralProgramTests`, `RpPeripheralTests`, `RpPioStickyTests` |
| DMA | Yes | Yes | `RpPeripheralTests`, `RpDmaPauseTests`, `Rp2350DmaSecurityTests` |
| UART, I2C, SPI, both roles | Yes | Yes | `RpI2cLineTests`, `RpSpiFormatTests`, `PicoCircuitTests` |
| PWM, ADC | Yes | Yes | `RpPwmInputTests`, `RpAdcPacingTests` |
| USB | As a device; not as a host | As a device; not as a host | `RpPeripheralTests` |
| Timers, watchdog | Yes | Yes | `Rp2040SystemTests` |
| Date and time | RTC | Always-on timer | `Rp2040SystemTests`, `RpMeasurementTests` |
| Clocks, PLLs, oscillators | Yes | Yes | `Rp2040SystemTests` |
| Flash and its cache | Yes | Yes, with address translation | `Rp2040Tests`, `Rp2350XipTests` |
| PSRAM on the second chip select | - | No | |
| HSTX, SHA-256, TRNG, OTP | - | Yes | `Rp2350HstxTests`, `Rp2350OtpLockTests`, `Rp2350Tests` |
| Power states that switch the core off | - | No (RP2350-9) | |
| Voltage regulator, brown-out | Registers only | Registers only | |
| Debug port (SWD) and trace | No; `gdb` connects to the simulator instead | No; as the RP2040 | `ArmGdbStubTests` |
| The Pico W's radio (a chip of its own) | No | No | |

## ESP32 family

| Block | ESP32-S3 | ESP32-C3 | ESP32-C6 | ESP32 | ESP32-S2 | Tests |
|:--|:--|:--|:--|:--|:--|:--|
| Cores | Two Xtensa LX7, with vector instructions | RISC-V | RISC-V | Two Xtensa LX6 | Xtensa LX7 | `XtensaTests`, `XtensaPieTests`, `RiscVTests` |
| Low-power core | Yes, both ULPs | - | Yes, with the LP timer, UART, and I2C | No | Yes, both ULPs | `Esp32S3BlockTests`, `Esp32C6Tests`, `Esp32C3C6MeasurementTests` |
| GPIO, matrix, IO MUX, pulls | Yes | Yes | Yes | Yes | In part | `Esp32S3PadTests`, `Esp32ClassicPadTests` |
| Dedicated GPIO instructions | Yes | Yes | Yes | - | No | `Esp32S3PadTests`, `Esp32C3C6MeasurementTests` |
| Glitch filters | Yes | Yes | Yes | - | No | `Esp32C3C6MeasurementTests` |
| Sigma-delta modulator | Yes | Yes | Yes | Yes | No | `Esp32C3C6MeasurementTests` |
| Interrupt matrix, timers, watchdogs | Yes | Yes | Yes | Yes | Yes, but the super watchdog | `Esp32S3TimerTests`, `Esp32C6PeripheralTests` |
| Clocks, resets, clock gates | Yes | Yes | Yes | Yes | In part | `Esp32S3ClockGateTests`, `EspCpuSpeedTests` |
| Light and deep sleep | Yes | Yes | Yes, but with the TOP domain on | Yes, but not by a UART | Yes | `Esp32S3SleepTests`, `Esp32C3C6MeasurementTests` |
| UART | Yes | Yes | Yes | Yes | Yes | `Esp32S3UartTests`, `Esp32ClassicUartTests` |
| UHCI (UART by DMA) | Yes | Yes | Yes | No | No | `Esp32S3BlockTests`, `Esp32C3C6MeasurementTests` |
| I2C, both roles | Yes | Yes | Yes | Yes | Controller | `Esp32S3I2cTests`, `EspBusBoardsTests` |
| SPI, both roles | Yes | Yes | Yes | Yes | Controller | `Esp32S3SpiTests`, `EspBusBoardsTests` |
| I2S, PDM | Yes | Yes | Yes | Yes | Sends only | `Esp32S3PdmTests`, `Esp32ClassicI2sTests` |
| LEDC | Yes | Yes | Yes | Yes | Yes | `EspMotorAndSoundTests`, `Esp32ClassicLedcTests` |
| MCPWM | Yes | - | Yes | Yes | - | `Esp32S3PwmFaultTests`, `Esp32ClassicMotorAndCanTests` |
| RMT | Yes | Yes | Yes | Yes | Sends only | `Esp32S3RmtPcntTests`, `Esp32ClassicRmtTests` |
| Pulse counter | Yes | - | Yes | Yes | No | `Esp32S3RmtPcntTests`, `Esp32ClassicCounterTests` |
| CAN (TWAI) | Yes | Yes | Yes, both | Yes | No | `CanTests` |
| ADC | Yes | Yes | Yes | Yes | One-shot only | `Esp32C3C6MeasurementTests` |
| DAC | - | - | - | Yes | No | `Esp32ClassicDacTests` |
| Touch pads | Yes | - | - | Yes | Yes | `Esp32S3TouchTests` |
| Temperature sensor | Yes | Yes | Yes | - | Yes | `Esp32C3C6MeasurementTests` |
| Camera and parallel display port | Yes | - | - | By I2S | - | `Esp32S3LcdCamTests`, `CameraTests` |
| Parallel IO | - | - | Yes | - | - | `Esp32C3C6MeasurementTests` |
| Event matrix (ETM) | - | - | No | - | - | |
| SD card host | Yes | - | - | No | - | `Esp32S3SdHostTests`, `Esp32S3SdMmcSketchTests` |
| SDIO as a card | - | - | No | No | - | |
| USB Serial/JTAG | Serial port | Serial port | Serial port | - | - | `Esp32S3UsbTests` |
| USB-OTG | As a device; not as a host | - | - | - | As a device; not as a host | `CircuitPythonTests` |
| DMA | Yes | Yes | Yes | Yes | In part: no copies | `Esp32S3BlockTests`, `Esp32C3C6MeasurementTests` |
| AES, SHA, RSA | Yes | Yes | Yes, and ECC | Yes | Yes, but not by DMA | `Esp32S3EngineTimeTests`, `Esp32C3C6MeasurementTests` |
| HMAC, digital signature | Yes | Yes | Yes | - | No | `Esp32S3BlockTests` |
| Flash encryption, secure boot | No | No | No | No | No | |
| Memory permissions, worlds, APM | No | No | No | MPU as storage | No | |
| Assist Debug (stack and bus monitors), trace | No | No | No | - | No | |
| Wi-Fi | Yes, with ESP-NOW; no promiscuous mode | The same | The same | Yes, without ESP-NOW | No | `EspIdfWifiTests`, `WifiBoardsTests`, `EspNowTests` |
| Bluetooth LE | Yes | Yes | Yes | No | - | `BleBoardsTests` |
| Bluetooth Classic | - | - | - | No | - | |
| Ethernet MAC | - | - | - | No | - | |
| Zigbee and Thread (802.15.4) | - | - | Yes | - | - | `ThreadRadioTests` |

## The 68HC11

uCSim's 68HC11 has its CPU, the timer system with its captures, compares, real-time interrupt, and pulse accumulator, the SCI, the SPI,
the A/D converter, the ports, the EEPROM with its programming, the watchdog and the clock monitor, and the four operating modes. See
[uCSim](ucsim.md) (`Hc11FeatureTests`).
