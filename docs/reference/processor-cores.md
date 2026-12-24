# Processor cores

The interface that every core has, the RISC-V core, and the 68HC11.

## Processor cores

Each instruction-set family is a core project that a chip project builds on, and every core follows the same
pattern, so that the chips, the debugger, and uCSim (see [uCSim](ucsim.md#ucsim)) reach any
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

## The RISC-V core

`UBoardSim.RiscV` is an RV32I core in machine mode, with user mode, for the ESP32-C3 (RV32IMC), the ESP32-C6
(RV32IMAC), and the RP2350's Hazard3 cores (RV32IMAC with Zba, Zbb, Zbs, Zbkb, Zcb, and Zcmp). It depends only
on `UBoardSim.Debug`; the chip around it reaches the core through `IRiscVBus` (memory reads, writes, and instruction
fetches; a refused access is an access fault), `RiscVCpu.SetInterruptLines` (the bits of mip), and
`IRiscVCustomCsrs` (the chip's own CSRs). A `RiscVCoreConfiguration` gives each chip's differences; the
ESP32-C3's and the ESP32-C6's HP and LP cores' are taken from their Technical Reference Manuals (the reset vectors
the manuals do not give from the entry points of Espressif's ROM ELF files, 0x40000000), and Hazard3's from its
documentation. The ESP32-C3, ESP32-C6, and RP2350 chips use the core (see [The ESP32-C3 chip](esp32.md#the-esp32-c3-chip),
[The ESP32-C6 chip](esp32.md#the-esp32-c6-chip), and [The RP2350 chip](rp2040-rp2350.md#the-rp2350-chip)).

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

## The 68HC11 core

`UBoardSim.Hc11` is the Motorola 68HC11 core with its assembler, for teaching assembly language. It runs every
opcode of the M68HC11 Programming Reference Guide (M68HC11ERG Rev. 2.1) with the cycle counts the guide gives, the
condition codes of the M68HC11 Reference Manual (M68HC11RM Rev. 6.1), and the IRQ, XIRQ, SWI, illegal opcode,
and WAI behavior of the manual. STOP ends the program unless `StopEndsProgram` is false, which gives the manual's
STOP and S bit at reset ([STOP and the S bit](ucsim.md#stop-and-the-s-bit)). Wookie 2.3.6, a 68HC11 simulator, differs from the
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
