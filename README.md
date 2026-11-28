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
clock input, and the overflow and compare match interrupts).

ATMegaSim also reads Intel HEX files, the program files that avr-gcc, the Arduino IDE, and Microchip Studio write,
so it runs compiled C programs. The tests run two programs built with avr-gcc: a blink program with a busy-wait
delay, checked to the exact cycle on which the LED pin changes, and a blink program timed by Timer0 overflow
interrupts set up as the Arduino core sets them for `millis()`.

Not ported yet: the other peripherals (USART, SPI, TWI, ADC, EEPROM, watchdog, and clock) and the user interface.

Where avr8js differs from the AVR Instruction Set Manual, ATMegaSim follows the manual; see
[Differences from avr8js](#differences-from-avr8js).

## Layout

| Path | Contents |
|:--|:--|
| `src/ATMegaSim.Core/Cpu/` | The CPU (`AvrCpu`), the instruction decoder and executor (`AvrInstruction`), and interrupt entry (`AvrInterrupt`). No dependencies. |
| `src/ATMegaSim.Core/Peripherals/` | The GPIO ports (`AvrIoPort`, with the register addresses of each port in `AvrPortConfigs`) and the timer/counters (`AvrTimer`, with Timer0, Timer1, and Timer2 in `AvrTimerConfigs`) |
| `src/ATMegaSim.Core/Loading/` | The Intel HEX reader (`IntelHex`) |
| `tests/ATMegaSim.Tests/` | The test suite (xUnit; Visual Studio Test Explorer), ported from the avr8js tests with the avr8js test names, and the small assembler that the tests use to build test programs (`TestAssembler.cs`) |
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
| `IntelHexTests` | Data, extended address, and start address records from files written by avr-objcopy, loading into program memory, and the error for each kind of malformed record |
| `BlinkProgramTests` | `blink.hex` runs from reset, and PB5 changes on the cycles worked out from its disassembly; `timer0_blink.hex` takes a Timer0 overflow interrupt every 16,384 cycles, counts them in SRAM, and toggles PB5 after every 100 |
| `CpuTests` | The initial stack pointer, clock-event ordering, rescheduling, and removal, and interrupt entry with 2-byte and 3-byte return addresses |
| `TestAssemblerTests` | The test assembler's encoding of each instruction, labels, and error reporting |

## Differences from avr8js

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
