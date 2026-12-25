# Source layout

Where things are in this repository. [Tests](tests.md) says how to run the tests, and what each one checks.

## On this page

- [The app, the circuit, and the parts](#the-app-the-circuit-and-the-parts)
- [The AVR chips and boards](#the-avr-chips-and-boards)
- [The 32-bit chips](#the-32-bit-chips)
- [uCSim and the 68HC11](#ucsim-and-the-68hc11)
- [Test programs and expected results](#test-programs-and-expected-results)
- [Tools and builds](#tools-and-builds)

## The app, the circuit, and the parts

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Components/Wiring/` | The board connections that parts are wired to (`IBoard`, `IDigitalPin`, `ISpiBus`, `II2cBus`) and logic signals between parts (`DigitalSignal`). No dependencies. |
| `src/UBoardSim.Components/Parts/` | The parts: `MatrixKeypad`, `Cd4015`, `Cd4511`, `SevenSegmentDisplay`, `Led`, `St7789Display`, `SerialTerminal` and `ByteSerialConnection` (a USB serial port's whole bytes), both `ISerialConnection` for the Serial Monitor, `SpiMaster`, `I2cMaster`, `Stk500v2Programmer`, `StaticRam`, `Vl53l1x`, `Lsm6dsox`, `Bme280`, `Max17048`, and `Drv2605` |
| `src/UBoardSim.Circuit/Boards/` | The Raspberry Pi Pico and Pico 2 around their chips (`PicoBoard`: the LED, BOOTSEL, USB, UART0's console, the pads' drive and the pins driven from outside), shared by the Pico window and the breadboard, and the part types of the Raspberry Pi and ESP32 boards (`PicoParts`, `EspParts`); the Nano Every's part (`XtParts`) |
| `src/UBoardSim.Circuit/Analog/` | The analog IC catalog (`AnalogCatalog`: timers, comparators, op-amps, Darlington arrays, regulators); `CircuitSimulation.Analog.cs` builds them in the circuit |
| `src/UBoardSim.Circuit/Chips/` | The logic chip catalog (`ChipCatalog`: each chip's pins, family, and behavior) and the behaviors (`LogicChip`, with gates, flip-flops, counters, decoders, selectors, buffers, registers, and switches in `Behaviors.cs`); `ChipBinding` connects a chip's pins to the circuit |
| `src/UBoardSim.Circuit/` | The design side of the app: a project file of parts and wires (`Project`), the kinds of parts with their pins (`PartDefinition`, with the breadboards and the Tic-Tac-Toe build's parts in `PartLibrary`), the nets a design makes (`Netlist`: breadboard strips, legs in holes, and wires), and the boards a design can hold (`BoardKinds`), a design running (`CircuitSimulation`: each net a node of a nodal-analysis network (`ElectricalNetwork`) of board pins, chip outputs, resistors, LEDs, keys, capacitors (stepped through time), and op-amp outputs; each input reads its node through its logic family's thresholds) |
| `src/UBoardSim.App/` | The app's user interface (Avalonia): the main view (`MainView`: menus, parts list, settings, Serial Monitor, messages, and nets), the breadboard view (`BreadboardCanvas`, with each part's drawing in `PartArt` and the running design's LEDs, digits, and screens in `RunState`), the schematic view (`SchematicCanvas`, laid out by `SchematicLayout`), undo (`EditHistory`), and the real-time loop (`SimulationRunner`) |
| `src/UBoardSim.Desktop/` | The desktop app (Windows, macOS, Linux) |
| `src/UBoardSim.Browser/` | The browser app (WebAssembly), and the address options that open a design |
| `src/UBoardSim.Debug/` | A debugger's control of a multicore chip (`CoreExecutionControl`): breakpoints, watchpoints, single steps of one core, and halts, for the Arm, Xtensa, and RISC-V chips. No dependencies. |
| `src/UBoardSim.ComputerDevices/` | The computer's own speakers, microphone, and camera, on Windows and macOS |
| `src/UBoardSim.Bluetooth.Mac/`, `src/UBoardSim.Bluetooth.Windows/` | The computer's own Bluetooth, through which phones reach a board; the desktop app uses the one for its system |
| `src/UBoardSim.Reporting/` | Crash reports for both apps: the session log, the report and recovery files, and the panel that offers to send a report as a GitHub issue; and the work store that keeps the open work in the browser versions (`Browser/BrowserWorkStore.cs`, compiled into the browser hosts) |

## The AVR chips and boards

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Avr/` | The AVR core: the CPU (`AvrCpu`), the instruction decoder and executor (`AvrInstruction`), interrupt entry (`AvrInterrupt`), the assembler (`AvrAssembler`) with its expression evaluator and instruction set, the disassembler (`AvrDisassembler`), and the Intel HEX reader and writer (`IntelHex`). It knows no chip and no board |
| `src/UBoardSim.Core/Peripherals/` | The GPIO ports (`AvrIoPort`, with the register addresses of each port in `AvrPortConfigs`), the timer/counters (`AvrTimer`, with Timer0, Timer1, and Timer2 in `AvrTimerConfigs`), SPI (`AvrSpi`), the USART (`AvrUsart`), the ADC (`AvrAdc`), the analog comparator (`AvrAnalogComparator`), the TWI (`AvrTwi`), sleep and PRR (`AvrPowerManagement`), MCUCR (`AvrMcuControl`), self-programming (`AvrSelfProgramming`), the fuses (`AvrFuses`), the EEPROM (`AvrEeprom`), the watchdog (`AvrWatchdog`), and the clock prescaler (`AvrClock`) |
| `src/UBoardSim.Core/Peripherals/Xt/` | The peripherals of the chips with the AVRxt core (megaAVR 0-series), each a class placed at a base address: what they share (`XtSystem`, `XtDataSpace`, `XtProtection`, `XtInterrupts`, `XtClock`, `XtEvents`), pins and their routes (`XtPort`, `XtPin`, `XtSignal`), timers (`XtTca`, `XtTcb`, `XtRtc`, `XtWatchdog`), serial interfaces (`XtUsart`, `XtSpi`, `XtTwi`), analog (`XtAdc`, `XtComparator`, `XtVref`, `XtBod`), logic (`XtCcl`), and memories (`XtNvm`, `XtFuses`, `XtCrc`) |
| `src/UBoardSim.Core/Devices/` | Each AVR chip's register, bit, and interrupt vector names, from avr-libc's headers (`tools/gen_avr_device_names.py`), which `AvrChipConfig.DeviceNames` reads |
| `src/UBoardSim.Core/Boards/` | The board base class (`AvrBoard`: the chip with its peripherals, reset, the brown-out detector, and the run loop), the chip descriptions (`AvrChipConfig`, with the ATmega328P and ATmega2560 in `AvrChipConfigs`), the Arduino Uno (`ArduinoUno`), Mega 2560 (`ArduinoMega2560`), Nano (`ArduinoNano`), and Fio (`ArduinoFio`) with their pin maps, the bare ATmega328P (`Atmega328pChip`), and the AVR side of the board connections (`AvrDigitalPin`, `AvrSpiBus`, `AvrI2cBus`); the chips with the AVRxt core (`XtChip`, `Atmega4809`), and the Arduino Nano Every (`ArduinoNanoEvery`, with its header pins in `XtBoardPin`) |
| `src/UBoardSim.Core/Debugging/` | The debugger (`AvrDebugger`): breakpoints, data watches, and stepping; the GDB server (`GdbServer`) and its protocol for every chip (`MultiCoreGdbStub`), with what is particular to the AVR (`AvrGdbStub`), the RP2040 and RP2350 (`ArmGdbStub`), the ESP32, ESP32-S2, and ESP32-S3 (`XtensaGdbStub`, with `XtensaGdbRegisters`), and the ESP32-C3 and ESP32-C6 (`RiscVGdbStub`) |

## The 32-bit chips

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Rp2040/` | The RP2040 chip (`Rp2040Chip`: the two cores, ROM and UF2 loading, and the run loop), its address map (`Rp2040Bus`), and the peripheral models (`Peripherals/`), including those the RP2350 uses too (`PeripheralSet`: `Pwm`, `Adc`, `Spi`, `I2c`, `Dma`, `Pio`, and `Usb.cs` with the USB controller and the computer on the cable) |
| `src/UBoardSim.Rp2350/` | The RP2350 chip (`Rp2350Chip`: the two Arm cores and the two RISC-V cores, ROM and UF2 loading, and the run loop), its address map (`Rp2350Bus`, with `Hazard3Bus` for the RISC-V cores), its coprocessors (`Coprocessors.cs`), and the peripheral models (`Peripherals/`, with `RegisterTables.cs` generated from pico-sdk's register definitions). It uses the RP2040's UART and flash models. |
| `src/UBoardSim.Arm/` | The Arm Cortex-M0+ core (`CortexM0Plus`, with execution in `CortexM0Plus.Execute.cs`), the Cortex-M33 core (`CortexM33`, with the 16-bit, 32-bit, and floating-point instructions in `CortexM33.Thumb16.cs`, `CortexM33.Thumb32.cs`, and `CortexM33.Fpu.cs`), the bus the chip provides (`IArmBus`), the coprocessors it attaches to a Cortex-M33 (`IArmCoprocessor`), and a debugger's view of a chip (`IArmDebugTarget`). Depends on `UBoardSim.Debug`. |
| `src/UBoardSim.Xtensa/` | The Xtensa LX7 core of the ESP32-S3 (`XtensaCpu`, with execution in `XtensaCpu.Execute.cs`, floating point in `XtensaCpu.Float.cs` and `XtensaCpu.FloatSteps.cs`, and the vector extension in `XtensaCpu.Pie.cs` with its encodings in `XtensaPie.cs`), the decoder (`XtensaDecoder`, `XtensaInstruction`), the disassembler (`XtensaDisassembler`), the bus the chip provides (`IXtensaBus`), and a debugger's view of a chip (`IXtensaDebugTarget`, with `XtensaWatchingBus` for watchpoints). Depends on `UBoardSim.Debug`. |
| `src/UBoardSim.Esp32/` | The ESP32-S3 chip (`Esp32S3`: the two cores, ROM loading, and the run loop), its memory map (`Esp32S3Bus`) and DMA data movement (`Esp32S3Dma.cs`), the peripheral table (`Esp32S3Peripherals`), the peripheral models (`Peripherals/`), the ESP32-S2 chip, memory map, and peripheral table (`Esp32S2`, `Esp32S2Bus`, `Esp32S2Peripherals`), the USB cable and host (`Usb/`), the classic ESP32 (`Classic/`), the Feather ESP32-S3 TFT board and its CircuitPython setup, the Arduino Nano ESP32 board (`Boards/ArduinoNanoEsp32`), and the MKS DLC32 V2.1 board (`Boards/`), the firmware download and cache and the program loaders and symbol tables (`Firmware/`), the Wi-Fi bridge between a program and a simulated network (the computer that joins a program's access point, the access point a program joins, and the ports forwarded to the board) (`Network/`), the FAT file system (`Storage/`), the ELF reader for the ROM (`ElfImage`), and the ESP32-C3 (`C3/`: the chip `Esp32C3` with its run loop, its memory map `Esp32C3Bus` and address constants `Esp32C3MemoryMap`, its peripheral table `Esp32C3Peripherals`, and its own blocks in `Esp32C3Blocks.cs`: the interrupt matrix and controller, SYSTEM, the cache controller, SYSCON, and the core's CSRs), with the XIAO ESP32C3 board in `Boards/XiaoEsp32C3`, and the ESP32-C6 (`C6/`: the chip `Esp32C6` with its run loop, its memory map `Esp32C6Bus` and address constants `Esp32C6MemoryMap`, its peripheral table `Esp32C6Peripherals`, the low-power blocks `Esp32C6LowPower`, the LP core and its bus in `Esp32C6LpCore.cs`, and its own blocks in `Esp32C6Blocks.cs`: the interrupt controller, CLINT, INTPRI, PCR, the cache controller, the UART and SPI memory adapters, the analog I2C master, and the core's CSRs), with the XIAO ESP32C6 and ESP32-C6-DevKitC-1 boards in `Boards/Esp32C6Board`, `Boards/XiaoEsp32C6`, and `Boards/Esp32C6DevKitC1` |
| `firmware/circuitpython/` | The unmodified CircuitPython 10.3.2 image for the Feather ESP32-S3 TFT, which the app ships and runs |
| `src/UBoardSim.RiscV/` | The RV32 core for the ESP32-C3, ESP32-C6, and the RP2350's Hazard3 cores (`RiscVCpu`, with execution in `RiscVCpu.Execute.cs`), the chip settings it takes (`RiscVCoreConfiguration`, with the extensions in `RiscVExtensions` and the cycle counts in `RiscVTiming`), the 16-bit instruction decoder (`RiscVCompressed`), the disassembler (`RiscVDisassembler`), the bus the chip provides (`IRiscVBus`, with `IRiscVCustomCsrs` for a chip's own CSRs), and a debugger's view of a chip (`IRiscVDebugTarget`, with `RiscVWatchingBus` for watchpoints). Depends on `UBoardSim.Debug`. |

## uCSim and the 68HC11

| Path | Contents |
|:--|:--|
| `src/UBoardSim.Hc11/` | The 68HC11 core (`Hc11Cpu`, with execution in `Hc11Cpu.Execute.cs`), its opcode table (`Hc11OpcodeTable`, with the generated `Hc11OpcodeTable.g.cs`), the choice between Wookie's behavior and Motorola's documents (`Hc11Behavior`), the bus the chip provides (`IHc11Bus`, with `IHc11ExecutionObserver` for the stack checks a teaching tool makes), the disassembler (`Hc11Disassembler`), and the two-pass assembler with its listing and S19 output (`Hc11Assembler`, `Hc11ListingWriter`, `Hc11S19Writer`) and instruction help (`Hc11InstructionHelp`). Depends on nothing. |
| `src/UBoardSim.Mc68hc11/` | The MC68HC11A8 as Wookie 2.3.6 presents it: the processor modes and memory map (`MemoryMap`, `MemoryLayout`), the control registers with parallel I/O (`IoPorts`), the simulator that runs an assembled program with breakpoints, history, and the stack window (`Simulator`), the pin waveforms (`PinScope`), and the explanation of each step in words (`StepExplainer`). Depends on `UBoardSim.Hc11`. |
| `src/UBoardSim.Ucsim/` | uCSim's layer under the app: the processors (`Processors/`, `RiscV/`, `Arm/`, with what the GNU assemblers share in `Gnu/`), the exercise checker (`Checking/`), the guide (`AppGuide`), and the number converter. Depends on `UBoardSim.Mc68hc11`, `UBoardSim.Avr`, `UBoardSim.RiscV`, `UBoardSim.Arm`, `UBoardSim.Rp2040`, and `UBoardSim.Esp32`, among others. |
| `src/UBoardSim.Ucsim.App/` | uCSim's user interface (Avalonia), shared by its desktop and browser heads |
| `src/UBoardSim.Ucsim.Desktop/` | uCSim's desktop app (Windows, macOS, Linux) |
| `src/UBoardSim.Ucsim.Browser/` | uCSim's browser app (WebAssembly) |
| `src/UBoardSim.Ucsim.Cli/` | `ucsim`, uCSim's developer command-line tool: assembles and runs programs for the processor `--processor` names (`hc11`, the default), and is the C# side of `tools/hc11_opcodes/difftest.py` |

## Test programs and expected results

| Path | Contents |
|:--|:--|
| `tests/UBoardSim.App.Tests/` | Tests of the app's user interface, run without a screen (Avalonia's headless platform) |
| `tests/Projects/` | Project files: the Tic-Tac-Toe build (`tic-tac-toe.ubsim`) and the digital electronics lab builds (`lab1-555-clock.ubsim` to `lab8-h-bridge.ubsim`), also the app's examples |
| `tests/UBoardSim.Tests/` | The test suite (xUnit; Visual Studio Test Explorer), ported from the avr8js tests with the avr8js test names, and the small assembler that the tests use to build test programs (`TestAssembler.cs`) |
| `tests/AssemblerGolden/` | Assembly programs with the bytes GNU as made from them (`.hex`) and the lines on which it warned (`.warnings`) |
| `tests/DisassemblerGolden/` | avr-objdump's text for every 16-bit opcode (`opcodes.txt.gz`) and for each HEX file of the tests (`.lst`) |
| `tests/CircuitPythonLibraries/` | Unmodified Adafruit CircuitPython libraries for the sensor tests |
| `tests/Esp32Golden/` | The console output of ESP-IDF's hello_world booting on the ESP32-S3, which esp32sim also gives, and on the ESP32-C3 (esp32sim's ESP-IDF 5.5.4 build) |
| `tests/XtensaGolden/` | xtensa-esp32s3-elf-objdump's text for every 16-bit encoding and a sample of the 24-bit encodings (`instructions.txt.gz`) |
| `tests/XtensaPrograms/` | Xtensa test programs: a C program (`core_test.c`) with its start-up code (`start.S`), an assembly program of checks (`system_test.S`), the linker script, the RAM images built from them (`.bin`), and their expected output (`.expected`) |
| `tests/ArmPrograms/` | Cortex-M0+ and Cortex-M33 test programs: C programs (`core_test.c` for both cores, `float_test.c` for the Cortex-M33, `dcp_test.c` with pico-sdk's canned sequences in `dcp_ops.S` for the RP2350's double-precision coprocessor) with their start-up code (`start.S`) and run-time helpers (`aeabi.c`), assembly programs of checks (`system_test.S` for the Cortex-M0+, `system_test_m33.S` for the Cortex-M33), the linker script, the RAM images built from them (`.bin`), and their expected output (`.expected`) |
| `tests/Hc11Golden/` | 68HC11 programs with Wookie's listings, S19 files, and register traces, which the assembler and the core must reproduce |
| `tests/Hc11Programs/` | Example 68HC11 programs that the tests assemble and run |
| `tests/Hc11Quirks/` | Programs that show where Wookie 2.3.6 differs from the Motorola documents, with Wookie's results (`README.md`) |
| `tests/UBoardSim.Ucsim.App.Tests/` | Tests of uCSim's user interface, run without a screen (Avalonia's headless platform) |
| `tests/RiscVGolden/` | llvm-objdump's text for a sample of RV32 encodings (`disassembly.txt`) |
| `tests/RiscVGolden/Assembler/` | RISC-V programs with the bytes the GNU assembler and linker give them (`tools/gen_riscv_assembler_golden.py`) |
| `tests/ArmGolden/` | What objdump makes of every 16-bit Thumb opcode and of 32-bit ones (`disassembly.txt.gz`), and in `Assembler/` Cortex-M0+ programs with the bytes the GNU assembler and linker give them (`tools/gen_arm_assembler_golden.py`) |
| `tests/Programs/` | Example programs used by the tests: C source and the HEX file built from it (the build commands are at the top of each source file) |
| `tests/Sketches/` | Arduino sketches that the tests run once they are built (the HEX files are not in the repository) |

## Tools and builds

| Path | Contents |
|:--|:--|
| `tools/gen_disassembler_golden.py` | Writes `tests/DisassemblerGolden` with avr-objdump |
| `tools/gen_xtensa_gdb_registers.py` | Writes `src/UBoardSim.Core/Debugging/XtensaGdbRegisters.cs` from Espressif's GDB for each chip |
| `tools/generate_rp2350_registers.py` | Generates `src/UBoardSim.Rp2350/Peripherals/RegisterTables.cs` from pico-sdk's RP2350 register headers |
| `tools/build_arm_programs.sh` | Builds `tests/ArmPrograms` with clang and ld.lld, and the C programs for the build computer to make their expected output |
| `tools/measurements/wookie/` | The programs run in Wookie to find its behavior, the probes of its memory map, the scripts that wrote `tests/Hc11Golden`, and the list of every difference (`WookieQuirks.md`) |
| `tools/hc11_opcodes/` | Writes `src/UBoardSim.Hc11/Hc11OpcodeTable.g.cs` from the instruction table of the M68HC11 Programming Reference Guide (`instruction_set_erg.json`, parsed by `parse_erg.py`); `difftest.py` runs every opcode from random states through the core and through an independent Python emulator |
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
| `.github/workflows/tests.yml` | The Tests workflow: runs every test on Linux and Windows after a push to main and for a pull request |
| `tools/make_release.sh` | Publishes the desktop app for Windows, macOS, and Linux as self-contained zip files (macOS as app bundles) |
| `tools/make_pages.sh`, `render_docs.cs`, `site.css` | Build the website: the browser versions of both apps, and the manual and the reference as web pages from their Markdown (Markdig, used only here) |
| `tools/build_esp_idf_programs.sh` | Builds `tests/EspIdfPrograms` (a Wi-Fi station that serves TCP port 7) for the ESP32-S3 with ESP-IDF 6.0 |
| `tools/fetch_fluidnc.sh` | Downloads FluidNC's v4.1.1 release (checking its SHA-256 digest) and checks out bdring/fluidnc-config-files at a fixed commit, for the MKS DLC32 tests |
| `tools/gen_assembler_golden.py` | Writes `tests/AssemblerGolden/instructions.s` and makes the `.hex` and `.warnings` files with avr-as, avr-ld, and avr-objcopy |
