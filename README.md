# ATMegaSim

A cross-platform simulator for the ATmega328P, the microcontroller on the Arduino Uno. Written in C# (.NET 10).
The simulator core is a C# port of [avr8js](https://github.com/wokwi/avr8js), the AVR simulator library behind
Wokwi.

ATMegaSim was written in collaboration with the generative AI model Claude Opus 5.5 (Anthropic).

## Status

Ported from avr8js, with its tests: the CPU core (program memory, data space with registers, I/O registers, and
SRAM, every instruction that avr8js implements, interrupts, and clock events), the GPIO ports (PINx, DDRx, and
PORTx, external interrupts INT0 and INT1, and pin change interrupts), and the timer/counters Timer0, Timer1, and
Timer2 (normal, CTC, fast PWM, phase correct, and phase and frequency correct modes, output compare pins, external
clock input, and the overflow and compare match interrupts), the SPI peripheral (transfers, clock rates, modes, data
order, and the transfer complete interrupt), the USART (asynchronous transmit and receive, baud rate, frame format,
and the receive complete, data register empty, and transmit complete interrupts), and the ADC (single conversions on
the analog inputs, the temperature sensor, and the 1.1 V bandgap, the voltage references, the prescaler, left adjust,
and the conversion complete interrupt; auto triggering and free running mode are not modeled yet).

ATMegaSim also reads Intel HEX files, the program files that avr-gcc, the Arduino IDE, and Microchip Studio write,
so it runs compiled C programs. The tests run two programs built with avr-gcc: a blink program with a busy-wait
delay, checked to the exact cycle on which the LED pin changes, and a blink program timed by Timer0 overflow
interrupts set up as the Arduino core sets them for `millis()`.

ATMegaSim has its own assembler for GNU as (avr-as) syntax, the syntax of avr-gcc, the Arduino toolchain, and
avr-objdump. See [Assembler](#assembler).

Not ported yet: the other peripherals (TWI, EEPROM, watchdog, and clock) and the user interface.

Where avr8js differs from the AVR Instruction Set Manual or the ATmega328P datasheet, ATMegaSim follows the manual
or the datasheet; see [Differences from avr8js](#differences-from-avr8js).

## Layout

| Path | Contents |
|:--|:--|
| `src/ATMegaSim.Core/Cpu/` | The CPU (`AvrCpu`), the instruction decoder and executor (`AvrInstruction`), and interrupt entry (`AvrInterrupt`). No dependencies. |
| `src/ATMegaSim.Core/Peripherals/` | The GPIO ports (`AvrIoPort`, with the register addresses of each port in `AvrPortConfigs`), the timer/counters (`AvrTimer`, with Timer0, Timer1, and Timer2 in `AvrTimerConfigs`), SPI (`AvrSpi`), the USART (`AvrUsart`), and the ADC (`AvrAdc`) |
| `src/ATMegaSim.Core/Loading/` | The Intel HEX reader and writer (`IntelHex`) |
| `src/ATMegaSim.Core/Assembler/` | The assembler (`AvrAssembler`), its expression evaluator, and the ATmega328P instruction set |
| `tests/ATMegaSim.Tests/` | The test suite (xUnit; Visual Studio Test Explorer), ported from the avr8js tests with the avr8js test names, and the small assembler that the tests use to build test programs (`TestAssembler.cs`) |
| `tests/AssemblerGolden/` | Assembly programs with the bytes GNU as made from them (`.hex`) and the lines on which it warned (`.warnings`) |
| `tools/gen_assembler_golden.py` | Writes `tests/AssemblerGolden/instructions.s` and makes the `.hex` and `.warnings` files with avr-as, avr-ld, and avr-objcopy |
| `tests/Programs/` | Example programs used by the tests: C source and the HEX file built from it (the build commands are at the top of each source file) |

## Tests

The test suite (`tests/ATMegaSim.Tests`) is a standard xUnit project, so Visual Studio shows it in **Test Explorer**
(Test > Test Explorer, then Run All Tests). From a command prompt in the repository folder:

```
dotnet test --project tests/ATMegaSim.Tests
```

| Tests | What they check |
|:--|:--|
| `InstructionTests` | Each instruction's result, SREG flags, program counter, and cycle count (the avr8js instruction tests) |
| `ManualFlagTests` | The SREG results where ATMegaSim follows the instruction set manual instead of avr8js |
| `GpioTests` | Port output and direction, listeners, PIN-register toggling, pin states, input pins, INT0, and pin change interrupts (the avr8js GPIO tests) |
| `TimerTests` | Prescalers, overflow and compare match flags and interrupts, CTC, fast PWM, and phase correct modes, output compare pins, force output compare, 16-bit register access, and the external clock (the avr8js timer tests) |
| `SpiTests` | Clock rates, data order, modes, master mode, transfers from a program, write collisions, the transfer complete interrupt, and the datasheet rules for SPIF and WCOL (the avr8js SPI tests, and tests of the differences below) |
| `UsartTests` | Baud rates, frame format, configuration-change calls, transmitting bytes and lines, receiving, the interrupts, character timing, a program that sends text, and the datasheet rules for UCSRA (the avr8js USART tests, and tests of the differences below) |
| `AdcTests` | Conversions from a program, reading 0 with the ADC disabled, ADIF and ADSC writes, conversion clocks, left adjust, the temperature sensor, and the bandgap against AREF (the avr8js ADC tests, and tests of the differences below) |
| `IntelHexTests` | Data, extended address, and start address records from files written by avr-objcopy, loading into program memory, and the error for each kind of malformed record |
| `BlinkProgramTests` | `blink.hex` runs from reset, and PB5 changes on the cycles worked out from its disassembly; `timer0_blink.hex` takes a Timer0 overflow interrupt every 16,384 cycles, counts them in SRAM, and toggles PB5 after every 100 |
| `AssemblerGoldenTests` | Each program in `tests/AssemblerGolden` gives the same bytes and Intel HEX text as GNU as and avr-objcopy, and warnings on the same lines; `instructions.s` uses every ATmega328P instruction in every operand form |
| `AssemblerTests` | The assembler's error for each kind of mistake, the listing, the symbols, and `blink.s` assembled by ATMegaSim running in the simulator |
| `CpuTests` | The initial stack pointer, clock-event ordering, rescheduling, and removal, and interrupt entry with 2-byte and 3-byte return addresses |
| `TestAssemblerTests` | The test assembler's encoding of each instruction, labels, and error reporting |

## Assembler

`AvrAssembler.Assemble` assembles one source file for the ATmega328P in GNU as syntax and returns the bytes, an
Intel HEX file, a listing (each line's address and bytes), the symbols, and the errors and warnings with their line
numbers. Labels are flash byte addresses starting at 0, as avr-ld places `.text`.

What it accepts, as GNU as does:

- Comments: `;` to the end of the line, `#` at the start of a line, and `/* ... */`. `//` is not a comment.
- `$` separates two statements on one line.
- Numbers: decimal, `0x` hexadecimal, `0b` binary, `0` octal, and character constants such as `'A'` and `'\n'`.
- Labels (case-sensitive) and numeric local labels (`1:` with `1b` and `1f`).
- Expressions with GNU as precedence, which differs from C (`1<<3+1` is 9), and `lo8`, `hi8`, `hh8` (`hlo8`),
  `hhi8`, `pm`, `pm_lo8`, `pm_hi8`, and `pm_hh8`. A comparison gives -1 for true.
- `.` is the address of the next instruction in an instruction's operands (so `rjmp .-2` jumps to itself), and the
  current address in a data directive.
- Directives: `.org` (forward only; pads with 0 or the fill value), `.byte`, `.word`/`.short`/`.2byte`,
  `.long`/`.int`/`.4byte`, `.ascii`, `.asciz`/`.string`, `.space`/`.skip`, `.align`/`.p2align`, `.balign`,
  `.equ`/`.set`/`=`, `.equiv`, `.text`, `.end`, and, with no effect, `.global`, `.extern`, `.type`, `.size`, `.func`,
  `.endfunc`, `.file`, and `.ident`.

Where it differs from avr-as 2.26:

- It reports as errors some values that avr-as accepts or only warns about: an 8-bit constant outside -128 to 255
  (such as `ldi r16, 256`), and a data address above 0xFFFF for LDS or STS.
- It rejects the instructions the ATmega328P does not have (ELPM, EIJMP, EICALL, DES, XCH, LAC, LAS, LAT).
- It accepts the byte-select functions in data directives (`.byte lo8(x)`), which avr-as 2.26 does not.
- One file only: no `.include`, macros, conditional assembly, C preprocessor, `.data`, or `.bss` yet.

It warns, as avr-as does, when LD, ST, or LPM uses half of the pointer register pair as the data register with
post-increment or pre-decrement, which the AVR Instruction Set Manual says is undefined.

## Differences from avr8js

### Instructions

Each row follows the "Status Register (SREG) and Boolean Formula" section for that instruction in the AVR Instruction
Set Manual (Atmel document 0856). `tests/ATMegaSim.Tests/ManualFlagTests.cs` tests each row.

| Instructions | Manual | avr8js |
|:--|:--|:--|
| ADD, ADC, SUB, SUBI, SBC, SBCI, CP, CPC, CPI | H is the carry out of, or borrow from, bit 3 | H from bit 0 |
| NEG | H = R3 + Rd3 (bit 3); V is set if and only if the result is 0x80 | H from bit 0; V never set |
| SBIW | H is not affected | H changed (from bit 0) |
| SBC, SBCI, CPC | Z keeps its previous value when the 8-bit result is 0x00, and is cleared otherwise | Z cleared when the 9-bit difference is -256 (for example 0x00 - 0xFF - C), although the 8-bit result is 0x00 |
| FMULSU | Z is set when the result is 0x0000 | Z set when the result is not zero |

Two avr8js instruction tests expected the bit-0 half carry (`SUB r0, r1` when the result overflows, and `NEG r20`).
In `InstructionTests.cs` they expect H as the manual gives it, with a comment at each.

### Peripherals

Each row follows the register description for that peripheral in the ATmega48A/PA/88A/PA/168A/PA/328/P datasheet
(Microchip document DS40002061A). `SpiTests.cs`, `UsartTests.cs`, and `AdcTests.cs` test each row in their tests
marked "(datasheet)".

| Peripheral | Datasheet | avr8js |
|:--|:--|:--|
| SPI mode | Mode 1 is CPOL = 0, CPHA = 1; mode 2 is CPOL = 1, CPHA = 0 | Mode 1 and mode 2 reversed (its test also reverses the CPOL and CPHA bit values, so it passes) |
| SPSR | SPIF and WCOL are read only; writing SPSR changes only SPI2X | Writing SPSR clears SPIF whatever is written, and writing 1 to WCOL sets it |
| SPIF, WCOL | Cleared by reading SPSR with the flag set, then accessing SPDR (or, for SPIF, by taking the interrupt) | Cleared by every SPDR write that starts a transfer; not cleared by reading SPDR |
| UCSR0A | RXC, UDRE, FE, DOR, and UPE are read only; TXC is cleared by writing 1 | Every write clears RXC, TXC, UDRE, FE, DOR, and UPE |
| ADCSRA ADIF | Cleared by writing 1; writing 0 leaves it | Writing 1 sets it; writing 0 clears it |
| ADCSRA ADSC | Writing 0 has no effect during a conversion | Writing 0 clears ADSC during a conversion, so a program polling ADSC stops waiting early |
| Temperature sensor | 314 mV at +25 °C (typical) | 378.125 mV for 25 °C |

## License

ATMegaSim is released under the MIT License; see [LICENSE](LICENSE). The simulator core is a port of avr8js
(Copyright (c) 2019-2025 Uri Shaked, MIT License), and each ported file names the avr8js file it comes from.
Under current U.S. Copyright Office guidance, material generated by AI without sufficient human authorship may not be
protected by copyright; the MIT License grants permission under whatever rights exist. ATMegaSim is not affiliated
with or endorsed by the authors of avr8js, or by Microchip Technology or Atmel.

## Third-party components

[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt) has the full license texts.

- avr8js (MIT): the simulator core is ported from it.
- Avrian-Jump assembler, as adapted in avr8js (MIT): the test assembler is ported from it; it is part of the tests
  only.
- avr-libc (BSD 3-clause license): `tests/Programs/blink.hex` and `timer0_blink.hex` contain its startup code; it is part of the tests
  only.
- .NET runtime (MIT).
