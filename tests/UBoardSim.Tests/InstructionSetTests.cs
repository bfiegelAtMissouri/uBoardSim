// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Debugging;

namespace UBoardSim.Tests;

/// <summary>
/// The instructions each chip has. Reference: AVR Instruction Set Manual (Atmel document 0856) and each datasheet's
/// Instruction Set Summary; the expected sets are avr-as's for each -mmcu (avr25 for the ATtiny parts, avr4 for the
/// ATmega48PA and ATmega88PA, avr5 for the ATmega168PA and ATmega328P, avr6 for the ATmega2560).
/// </summary>
public class InstructionSetTests
{
    // Data-space addresses on the ATtiny25/45/85 (I/O address + 0x20)
    private const int TCCR0B = 0x53, TIMSK = 0x59, TIFR = 0x58;

    // The board or chip part type, and whether it has MUL, JMP, and ELPM, as avr-as accepts them for its -mmcu.
    public static TheoryData<string, bool, bool, bool> Chips => new()
    {
        { BoardKinds.Attiny25, false, false, false },
        { BoardKinds.Attiny85, false, false, false },
        { BoardKinds.Attiny24, false, false, false },
        { BoardKinds.Attiny84, false, false, false },
        { BoardKinds.Attiny2313, false, false, false },
        { BoardKinds.Attiny4313, false, false, false },
        { BoardKinds.Atmega48, true, false, false },
        { BoardKinds.Atmega88, true, false, false },
        { BoardKinds.Atmega168, true, true, false },
        { BoardKinds.Atmega328p, true, true, false },
        { "arduino-mega-2560", true, true, true },
    };

    private static ushort[] Words(string source)
    {
        var result = AvrAssembler.Assemble(source, AvrAssembler.FlashBytes);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        byte[] bytes = result.ToBinary();
        return Enumerable.Range(0, bytes.Length / 2).Select(i => (ushort)(bytes[2 * i] | (bytes[2 * i + 1] << 8))).ToArray();
    }

    /// <summary>Runs <paramref name="opcode"/> (with a second word of 0 for a two-word instruction) on a fresh chip and
    /// returns the chip.</summary>
    private static AvrBoard RunOne(string type, ushort[] opcode)
    {
        var board = BoardKinds.Create(type);
        var image = new byte[2 * opcode.Length + 4];
        for (int i = 0; i < opcode.Length; ++i)
        {
            image[2 * i] = (byte)opcode[i];
            image[2 * i + 1] = (byte)(opcode[i] >> 8);
        }
        board.LoadProgram(image);
        board.Cpu.PC = 0;
        board.Cpu.Data[30] = 0x10; // Z = 0x0010, a word past the program, for EIJMP and EICALL
        board.Step();
        return board;
    }

    [Theory(DisplayName = "Each chip runs the multiply, long jump, and extended program memory instructions it has and stops at the rest, unless it was measured to run them")]
    [MemberData(nameof(Chips))]
    public void Availability(string type, bool multiply, bool longJump, bool extended)
    {
        var undefinedOpcodes = BoardKinds.Create(type).Chip.UndefinedOpcodes;
        bool measured = AvrUndefinedOpcodes.Unmeasured != undefinedOpcodes;
        bool attiny = AvrUndefinedOpcodes.AsAttiny == undefinedOpcodes;
        (string Source, string Mnemonic, bool Has)[] cases =
        [
            ("mul r0, r1", "MUL", multiply || attiny),
            ("muls r16, r17", "MULS", multiply || attiny),
            ("mulsu r16, r17", "MULSU", multiply || attiny),
            ("fmul r16, r17", "FMUL", multiply || attiny),
            ("fmuls r16, r17", "FMULS", multiply || attiny),
            ("fmulsu r16, r17", "FMULSU", multiply || attiny),
            ("jmp 0x100", "JMP", longJump || attiny),
            ("call 0x100", "CALL", longJump || attiny),
        ];
        foreach (var (source, mnemonic, has) in cases)
        {
            var board = RunOne(type, Words(source));
            if (has)
            {
                Assert.Null(board.Cpu.Unsupported);
            }
            else
            {
                Assert.Equal(new AvrUnsupportedInstruction(0, Words(source)[0], mnemonic), board.Cpu.Unsupported);
                Assert.Equal(0, board.Cpu.PC);
            }
        }
        // A measured chip runs ELPM (r0), EIJMP, and EICALL as LPM (r0), IJMP, and ICALL; ELPM Rd, Z was measured on
        // the ATtiny84A only.
        foreach (var (opcode, mnemonic, ranMeasured) in new (ushort, string, bool)[]
                 { (0x95D8, "ELPM", true), (0x9056, "ELPM", false), (0x9057, "ELPM", false), (0x9419, "EIJMP", true),
                   (0x9519, "EICALL", true) })
        {
            var board = RunOne(type, [opcode]);
            bool runs = extended || attiny || (measured && ranMeasured);
            Assert.Equal(runs ? null : new AvrUnsupportedInstruction(0, opcode, mnemonic), board.Cpu.Unsupported);
        }
        // XCH, LAS, LAC, LAT, and SPM Z+ are on no simulated chip; a measured chip runs them.
        foreach (var (opcode, mnemonic) in new (ushort, string)[]
                 { (0x9214, "XCH"), (0x9215, "LAS"), (0x9216, "LAC"), (0x9217, "LAT"), (0x95F8, "SPM Z+") })
        {
            Assert.Equal(measured ? null : new AvrUnsupportedInstruction(0, opcode, mnemonic),
                RunOne(type, [opcode]).Cpu.Unsupported);
        }
    }

    [Theory(DisplayName = "ATmega328P, ATmega2560, ATtiny84, ATtiny24, ATtiny2313A, and ATtiny4313: the instructions of other cores run as an Arduino Uno and Mega, an ATtiny84A, and an ATtiny2313A measured them, each reported: XCH, LAS, LAC, LAT, and DES as NOP, SPM Z+ as SPM, and without ELPM, ELPM, EIJMP, and EICALL as LPM, IJMP, and ICALL")]
    [InlineData(BoardKinds.Atmega328p)]
    [InlineData("arduino-mega-2560")]
    [InlineData(BoardKinds.Attiny84)]
    [InlineData(BoardKinds.Attiny24)]
    [InlineData(BoardKinds.Attiny2313)]
    [InlineData(BoardKinds.Attiny4313)]
    public void MissingInstructionsAsMeasured(string type)
    {
        bool mega = "arduino-mega-2560" == type;
        (ushort Opcode, ushort RanAs, int Cycles)[] cases =
        [
            (0x9344, 0x0000, 1), // XCH Z, r20
            (0x9345, 0x0000, 1), // LAS Z, r20
            (0x9346, 0x0000, 1), // LAC Z, r20
            (0x9347, 0x0000, 1), // LAT Z, r20
            (0x940B, 0x0000, 1), // DES 0
            (0x94FB, 0x0000, 1), // DES 15
            (0x95F8, 0x95E8, 4), // SPM Z+
        ];
        foreach (var (opcode, ranAs, cycles) in cases)
        {
            var reports = new List<AvrReservedOpcode>();
            var board = BoardKinds.Create(type);
            board.Cpu.ReservedOpcodeRun += reports.Add;
            board.LoadProgram([(byte)opcode, (byte)(opcode >> 8), 0, 0]);
            board.Cpu.PC = 0;
            board.Cpu.Data[20] = 0x14;
            long start = board.Cpu.Cycles;
            board.Step();
            Assert.Null(board.Cpu.Unsupported);
            Assert.Equal(1, board.Cpu.PC);
            Assert.Equal(0x14, board.Cpu.Data[20]);
            Assert.Equal(cycles, board.Cpu.Cycles - start);
            Assert.Equal([new AvrReservedOpcode(0, opcode, ranAs)], reports);
        }
        if (mega)
        {
            return;
        }
        int sp = BoardKinds.Create(type).Cpu.SP;
        Assert.Equal(0x40, RunReserved(type, 0x9419).Cpu.PC); // EIJMP as IJMP
        var call = RunReserved(type, 0x9519); // EICALL as ICALL
        Assert.Equal(0x40, call.Cpu.PC);
        Assert.Equal(sp - 4, call.Cpu.SP); // RunReserved's return address and ICALL's
        var elpm = BoardKinds.Create(type); // ELPM as LPM: Z = 0 reads the opcode's own low byte
        elpm.LoadProgram([0xD8, 0x95, 0, 0]);
        elpm.Cpu.PC = 0;
        long elpmStart = elpm.Cpu.Cycles;
        elpm.Step();
        Assert.Equal(0xD8, elpm.Cpu.Data[0]);
        Assert.Equal(3, elpm.Cpu.Cycles - elpmStart);
    }

    [Theory(DisplayName = "SPM takes 4 cycles, as an Arduino Uno and Mega measured it outside the boot section and an ATtiny84A and ATtiny2313A measured it")]
    [InlineData(BoardKinds.Atmega328p)]
    [InlineData("arduino-mega-2560")]
    [InlineData(BoardKinds.Attiny84)]
    [InlineData(BoardKinds.Attiny2313)]
    public void SpmCycles(string type)
    {
        var board = BoardKinds.Create(type);
        board.LoadProgram([0xE8, 0x95, 0, 0]);
        board.Cpu.PC = 0;
        long start = board.Cpu.Cycles;
        board.Step();
        Assert.Equal(4, board.Cpu.Cycles - start);
        Assert.Equal(1, board.Cpu.PC);
    }

    [Theory(DisplayName = "ATtiny84, ATtiny44, ATtiny24, ATtiny4313, and ATtiny2313A: as an ATtiny84A and an ATtiny2313A measured them, MUL, MULS, MULSU, FMUL, FMULS, and FMULSU run as NOP, JMP and CALL run (past the end of the flash, wrapping), and ELPM Rd, Z and ELPM Rd, Z+ run as LPM Rd, Z and LPM Rd, Z+, each reported")]
    [InlineData(BoardKinds.Attiny84)]
    [InlineData(BoardKinds.Attiny44)]
    [InlineData(BoardKinds.Attiny24)]
    [InlineData(BoardKinds.Attiny4313)]
    [InlineData(BoardKinds.Attiny2313)]
    public void AttinyMissingInstructions(string type)
    {
        foreach (string source in new[] { "mul r20, r21", "muls r20, r21", "mulsu r20, r21", "fmul r20, r21", "fmuls r20, r21", "fmulsu r20, r21" })
        {
            ushort opcode = Words(source)[0];
            var (board, reports, cycles) = RunReported(type, Words(source));
            Assert.Equal(1, board.Cpu.PC);
            Assert.Equal(1, cycles);
            Assert.Equal(0, board.Cpu.Data[0]);
            Assert.Equal(0, board.Cpu.Data[1]);
            Assert.Equal([new AvrReservedOpcode(0, opcode, 0x0000)], reports);
        }
        int sp = BoardKinds.Create(type).Cpu.SP;
        var (jmp, jmpReports, jmpCycles) = RunReported(type, Words("jmp 0x100"));
        Assert.Equal(0x80, jmp.Cpu.PC);
        Assert.Equal(3, jmpCycles);
        Assert.Equal([new AvrReservedOpcode(0, 0x940C, 0x940C)], jmpReports);
        var (call, callReports, callCycles) = RunReported(type, Words("call 0x100"));
        Assert.Equal(0x80, call.Cpu.PC);
        Assert.Equal(4, callCycles);
        Assert.Equal(sp - 2, call.Cpu.SP);
        Assert.Equal([new AvrReservedOpcode(0, 0x940E, 0x940E)], callReports);
        // Past the end of the flash, the PC wraps, as the ATtiny2313A's JMP and CALL to 0x0FFE landed at 0x3FE.
        int flashWords = jmp.Cpu.ProgramMemory.Length;
        Assert.Equal(0x80, RunReported(type, Words($"jmp 0x{2 * flashWords + 0x100:X}")).Board.Cpu.PC);
        Assert.Equal(0x80, RunReported(type, Words($"call 0x{2 * flashWords + 0x100:X}")).Board.Cpu.PC);
        // Z = 0 reads the opcode's own low byte.
        var (elpm, elpmReports, elpmCycles) = RunReported(type, [0x9146]); // ELPM r20, Z
        Assert.Equal(0x46, elpm.Cpu.Data[20]);
        Assert.Equal(0, elpm.Cpu.Data[30]);
        Assert.Equal(3, elpmCycles);
        Assert.Equal([new AvrReservedOpcode(0, 0x9146, 0x9144)], elpmReports);
        var (elpmPlus, _, _) = RunReported(type, [0x9147]); // ELPM r20, Z+
        Assert.Equal(0x47, elpmPlus.Cpu.Data[20]);
        Assert.Equal(1, elpmPlus.Cpu.Data[30]);
    }

    /// <summary>Runs <paramref name="words"/> at address 0 of a fresh <paramref name="type"/> with Z = 0 and returns the
    /// chip, the reserved opcodes reported, and the cycles taken.</summary>
    private static (AvrBoard Board, List<AvrReservedOpcode> Reports, long Cycles) RunReported(string type, ushort[] words)
    {
        var board = BoardKinds.Create(type);
        var reports = new List<AvrReservedOpcode>();
        board.Cpu.ReservedOpcodeRun += reports.Add;
        var image = new byte[2 * words.Length + 4];
        for (int i = 0; words.Length > i; ++i)
        {
            image[2 * i] = (byte)words[i];
            image[2 * i + 1] = (byte)(words[i] >> 8);
        }
        board.LoadProgram(image);
        board.Cpu.PC = 0;
        long start = board.Cpu.Cycles;
        board.Step();
        Assert.Null(board.Cpu.Unsupported);
        return (board, reports, board.Cpu.Cycles - start);
    }

    [Fact(DisplayName = "A CPU with no chip runs every instruction it knows, as the instruction tests expect")]
    public void NoChip()
    {
        var cpu = new AvrCpu(new ushort[0x100], new AvrDataSpace());
        Assert.Equal(AvrInstructionGroups.All, cpu.Instructions);
        cpu.ProgramMemory[0] = 0x9C01; // mul r0, r1
        AvrInstruction.Execute(cpu);
        Assert.Null(cpu.Unsupported);
        Assert.Equal(1, cpu.PC);
    }

    [Fact(DisplayName = "ATtiny85: stopped at MUL, the CPU runs no instructions and takes no interrupts, the timer runs on, and a reset starts the program again")]
    public void StoppedCpu()
    {
        var result = AvrAssembler.Assemble("""
            ldi r16, 1
            out 0x33, r16  ; TCCR0B: Timer/Counter0 at clk/1
            ldi r18, 2
            out 0x39, r18  ; TIMSK: TOIE0
            sei
            mul r0, r1     ; the ATtiny85 has no MUL
            ldi r17, 0x55
            loop: rjmp loop
            """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        var chip = BoardKinds.Create(BoardKinds.Attiny85);
        AvrUnsupportedInstruction? raised = null;
        chip.Cpu.UnsupportedInstruction += stop => raised = stop;
        chip.LoadProgram(result.ToBinary());
        chip.RunCycles(2000);

        Assert.Equal(new AvrUnsupportedInstruction(10, 0x9C01, "MUL"), raised);
        Assert.Equal(raised, chip.Cpu.Unsupported);
        Assert.Equal(5, chip.Cpu.PC); // still at the MUL
        Assert.Equal(0, chip.Cpu.Data[17]); // the next instruction never ran
        Assert.Equal(0x02, chip.Cpu.Data[TIFR] & 0x02); // TOV0 is pending, and not taken
        Assert.True(chip.Cpu.Cycles >= 2000);

        chip.PressReset();
        Assert.Null(chip.Cpu.Unsupported);
    }

    [Fact(DisplayName = "The debugger stops at an instruction the chip does not have")]
    public void DebuggerStop()
    {
        var chip = BoardKinds.Create(BoardKinds.Atmega48);
        var result = AvrAssembler.Assemble("nop\njmp 0\n");
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        chip.LoadProgram(result.ToBinary());
        var debugger = new AvrDebugger(chip.Cpu, chip.Step);
        Assert.Equal(new StopInfo(StopReason.UnsupportedInstruction, 2), debugger.Run(1000));
        Assert.Equal(new StopInfo(StopReason.UnsupportedInstruction, 2), debugger.StepInstruction());
    }

    [Fact(DisplayName = "ATtiny2313A, ATtiny25, and ATtiny24: the stack pointer is SPL alone; SPH reads 0 and ignores writes, and the stack wraps within 8 bits")]
    public void EightBitStackPointer()
    {
        foreach (string type in new[] { BoardKinds.Attiny2313, BoardKinds.Attiny25, BoardKinds.Attiny24 })
        {
            var chip = BoardKinds.Create(type);
            Assert.False(chip.Chip.HasSph);
            Assert.Equal(0xDF, chip.Cpu.SP);
            chip.Cpu.WriteData(AvrCpu.StackPointerAddress + 1, 0x01);
            Assert.Equal(0, chip.Cpu.ReadData(AvrCpu.StackPointerAddress + 1));

            var result = AvrAssembler.Assemble("""
                ldi r16, 0
                out 0x3D, r16  ; SPL = 0
                ldi r16, 0x5A
                push r16       ; to address 0x00 (r0), then SP wraps to 0xFF
                loop: rjmp loop
                """);
            Assert.True(result.Succeeded, string.Join('\n', result.Errors));
            chip.LoadProgram(result.ToBinary());
            chip.Cpu.PC = 0;
            for (int i = 0; i < 4; ++i)
            {
                chip.Step();
            }
            Assert.Equal(0x5A, chip.Cpu.Data[0]);
            Assert.Equal(0xFF, chip.Cpu.SP);
            Assert.Equal(0xFF, chip.Cpu.Data[AvrCpu.StackPointerAddress]);
            Assert.Equal(0, chip.Cpu.Data[AvrCpu.StackPointerAddress + 1]);
        }
        Assert.True(BoardKinds.Create(BoardKinds.Attiny4313).Chip.HasSph);
        Assert.True(BoardKinds.Create(BoardKinds.Attiny45).Chip.HasSph);
        Assert.True(BoardKinds.Create(BoardKinds.Attiny44).Chip.HasSph);
    }

    [Theory(DisplayName = "The assembler allows each chip's instructions and refuses the rest, as avr-as does")]
    [MemberData(nameof(Chips))]
    public void Assembler(string type, bool multiply, bool longJump, bool extended)
    {
        var chip = BoardKinds.Chip(type);
        void Check(string source, string mnemonic, bool has)
        {
            var result = chip.Assemble(source);
            if (has)
            {
                Assert.True(result.Succeeded, string.Join('\n', result.Errors));
            }
            else
            {
                Assert.Equal($"Line 1: the {chip.Name} does not have the {mnemonic} instruction",
                    Assert.Single(result.Errors).ToString());
            }
        }
        Check("mul r0, r1", "MUL", multiply);
        Check("fmulsu r16, r17", "FMULSU", multiply);
        Check("jmp 0", "JMP", longJump);
        Check("call 0", "CALL", longJump);
        Check("elpm", "ELPM", extended);
        Check("eijmp", "EIJMP", extended);
        Check("eicall", "EICALL", extended);
        Check("xch Z, r1", "XCH", false);
        Check("movw r0, r2", "", true);
        Check("lpm r0, Z+", "", true);
        Check("spm", "", true);
        Check("break", "", true);
    }

    [Fact(DisplayName = "ATmega2560: ELPM, EIJMP, and EICALL assemble to avr-as's encodings")]
    public void ExtendedEncodings()
    {
        var result = AvrChipConfigs.Atmega2560.Assemble("elpm\nelpm r5, Z\nelpm r5, Z+\neijmp\neicall\n");
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Equal([0xD8, 0x95, 0x56, 0x90, 0x57, 0x90, 0x19, 0x94, 0x19, 0x95], result.ToBinary());
        Assert.Equal("Line 1: elpm reads through Z or Z+, not \"X\"",
            Assert.Single(AvrChipConfigs.Atmega2560.Assemble("elpm r5, X").Errors).ToString());
    }

    /// <summary>Runs <paramref name="opcode"/> at word 0 of a fresh chip, followed by NOPs, with r20 = 0x14, r31:r30 =
    /// 0x0040 (Z, a word address), SREG = <paramref name="sreg"/>, and a return address of word 0x0020 on the stack;
    /// returns the chip after one instruction.</summary>
    private static AvrBoard RunReserved(string type, ushort opcode, byte sreg = 0, byte r31 = 0x00)
    {
        var board = BoardKinds.Create(type);
        board.LoadProgram([(byte)opcode, (byte)(opcode >> 8), 0, 0, 0, 0]);
        var cpu = board.Cpu;
        cpu.PC = 0;
        cpu.Data[20] = 0x14;
        cpu.Data[30] = 0x40;
        cpu.Data[31] = r31;
        cpu.Data[AvrCpu.StatusRegisterAddress] = sreg;
        int bytes = cpu.Pc22Bits ? 3 : 2;
        int sp = cpu.SP;
        cpu.Data[sp] = 0x20; // the low byte, pushed first
        cpu.Data[sp - 1] = 0;
        if (cpu.Pc22Bits)
        {
            cpu.Data[sp - 2] = 0;
        }
        cpu.SP = sp - bytes;
        board.Step();
        return board;
    }

    [Theory(DisplayName = "ATmega328P, ATmega2560, ATtiny84, ATtiny24, ATtiny2313A, and ATtiny4313: reserved opcodes run as the neighbors an Arduino Uno and Mega, an ATtiny84A, and an ATtiny2313A measured: RET and RETI, IJMP and ICALL, BLD, BST, SBRC, and SBRS without bit 3, and erased flash as SBRS r31, 7")]
    [InlineData(BoardKinds.Atmega328p)]
    [InlineData("arduino-mega-2560")]
    [InlineData(BoardKinds.Attiny84)]
    [InlineData(BoardKinds.Attiny24)]
    [InlineData(BoardKinds.Attiny2313)]
    [InlineData(BoardKinds.Attiny4313)]
    public void MeasuredReservedOpcodes(string type)
    {
        int sp = BoardKinds.Create(type).Cpu.SP;
        int bytes = BoardKinds.Create(type).Cpu.Pc22Bits ? 3 : 2;
        var ret = RunReserved(type, 0x9548);
        Assert.Equal(0x20, ret.Cpu.PC);
        Assert.Equal(sp, ret.Cpu.SP);
        var reti = RunReserved(type, 0x9578);
        Assert.Equal(0x20, reti.Cpu.PC);
        Assert.Equal(0x80, reti.Cpu.SREG & 0x80);
        Assert.Equal(0x40, RunReserved(type, 0x9469).Cpu.PC); // as IJMP
        Assert.Equal(0x40, RunReserved(type, 0x9479).Cpu.PC); // as EIJMP, with EIND 0 (on the ATmega328P, as IJMP)
        var call = RunReserved(type, 0x9559); // as EICALL (on the ATmega328P, as ICALL)
        Assert.Equal(0x40, call.Cpu.PC);
        Assert.Equal(sp - 2 * bytes, call.Cpu.SP);
        Assert.Equal(0x10, RunReserved(type, 0xF94A).Cpu.Data[20]); // BLD r20, 2 with T clear
        Assert.Equal(0x15, RunReserved(type, 0xF948, sreg: 0x40).Cpu.Data[20]); // BLD r20, 0 with T set
        Assert.Equal(0x40, RunReserved(type, 0xFB4A).Cpu.SREG & 0x40); // BST r20, 2
        Assert.Equal(2, RunReserved(type, 0xFD48).Cpu.PC); // SBRC r20, 0: bit 0 clear, skips
        Assert.Equal(1, RunReserved(type, 0xFF48).Cpu.PC); // SBRS r20, 0: no skip
        Assert.Equal(2, RunReserved(type, 0xFFFF, r31: 0x80).Cpu.PC);
        Assert.Equal(1, RunReserved(type, 0xFFFF, r31: 0x7F).Cpu.PC);
        foreach (ushort opcode in new ushort[] { 0x0001, 0x00FF, 0x9143, 0x9148, 0x914B, 0x9343, 0x9348, 0x934B, 0x9544, 0x954B, 0x95B8 })
        {
            var board = RunReserved(type, opcode);
            Assert.Equal(1, board.Cpu.PC);
            Assert.Equal(0x14, board.Cpu.Data[20]);
            Assert.Equal(sp - bytes, board.Cpu.SP);
            Assert.Null(board.Cpu.Unsupported);
        }
    }

    [Fact(DisplayName = "Every opcode the disassembler calls an instruction runs as one; every other opcode is reported as a reserved opcode, once per address")]
    public void ReservedOpcodeReports()
    {
        var cpu = new AvrCpu(new ushort[0x10000], new AvrDataSpace());
        var reports = new List<AvrReservedOpcode>();
        cpu.ReservedOpcodeRun += reports.Add;
        for (int opcode = 0; 0x10000 > opcode; ++opcode)
        {
            var instruction = AvrDisassembler.Disassemble([(ushort)opcode, 0], 0);
            bool reserved = ".word" == instruction.Mnemonic;
            if (!reserved && !instruction.IsOn(AvrInstructionGroups.All))
            {
                continue; // DES, which the CPU does not execute
            }
            cpu.ProgramMemory[0x100] = (ushort)opcode;
            cpu.ProgramMemory[0x101] = 0;
            cpu.PC = 0x100;
            cpu.SP = 0x2000;
            cpu.Data[AvrCpu.StatusRegisterAddress] = 0;
            reports.Clear();
            cpu.ResetReservedOpcodeReports();
            AvrInstruction.Execute(cpu);
            if (reserved)
            {
                Assert.Equal([new AvrReservedOpcode(0x200, (ushort)opcode, 0x0000)], reports);
            }
            else
            {
                Assert.True(0 == reports.Count, $"0x{opcode:X4} ({instruction.Text}) was reported as reserved");
            }
        }
        cpu.ProgramMemory[0x100] = 0xFFFF;
        reports.Clear();
        cpu.ResetReservedOpcodeReports();
        for (int run = 0; 2 > run; ++run)
        {
            cpu.PC = 0x100;
            AvrInstruction.Execute(cpu);
        }
        Assert.Single(reports);
    }

    [Fact(DisplayName = "ATmega2560: a reserved opcode is reported with the instruction it runs as")]
    public void Atmega2560ReservedOpcodeReport()
    {
        var board = BoardKinds.Create("arduino-mega-2560");
        var reports = new List<AvrReservedOpcode>();
        board.Cpu.ReservedOpcodeRun += reports.Add;
        board.LoadProgram([0xFF, 0xFF, 0x48, 0x95]);
        board.Cpu.PC = 0;
        board.Step();
        Assert.Equal([new AvrReservedOpcode(0, 0xFFFF, 0xFFF7)], reports); // SBRS r31, 7
    }

    [Fact(DisplayName = "Unmeasured chips run reserved opcodes as NOP, erased flash included")]
    public void ReservedOpcodesAsNop()
    {
        foreach (ushort opcode in new ushort[] { 0xFFFF, 0x9548, 0x9469, 0xF94A })
        {
            var board = RunReserved(BoardKinds.Atmega168, opcode, r31: 0x80);
            Assert.Equal(1, board.Cpu.PC);
            Assert.Equal(0x14, board.Cpu.Data[20]);
        }
    }

    [Fact(DisplayName = "The disassembler says which chips have an instruction")]
    public void Disassembler()
    {
        var mul = AvrDisassembler.Disassemble([0x9C01], 0);
        Assert.True(mul.IsOn(AvrInstructionGroups.Avr4));
        Assert.False(mul.IsOn(AvrInstructionGroups.None));
        var jmp = AvrDisassembler.Disassemble([0x940C, 0x0000], 0);
        Assert.False(jmp.IsOn(AvrInstructionGroups.Avr4));
        Assert.True(jmp.IsOn(AvrInstructionGroups.Avr5));
        Assert.True(AvrDisassembler.Disassemble([0x95D8], 0).IsOn(AvrInstructionGroups.Avr6));
        Assert.False(AvrDisassembler.Disassemble([0x95F8], 0).IsOn(AvrInstructionGroups.Avr6)); // spm Z+
        Assert.True(AvrDisassembler.Disassemble([0x95E8], 0).IsOn(AvrInstructionGroups.None)); // spm
        Assert.False(AvrDisassembler.Disassemble([0xFFFF], 0).IsOn(AvrInstructionGroups.All));
    }

    /// <summary>The CPU, the assembler, and the disassembler use one table, in which no opcode has two encodings.</summary>
    [Fact(DisplayName = "Instruction set: the CPU runs every opcode the disassembler names, except DES, and reports every other as reserved")]
    public void OneInstructionSet()
    {
        int instructions = 0;
        for (int opcode = 0; 0x10000 > opcode; ++opcode)
        {
            var text = AvrDisassembler.Disassemble([(ushort)opcode, 0], 0);
            var cpu = new AvrCpu([(ushort)opcode, 0, 0, 0], new AvrDataSpace());
            bool reserved = false;
            cpu.ReservedOpcodeRun += _ => reserved = true;
            AvrInstruction.Execute(cpu);
            Assert.True(reserved == (text.Mnemonic is ".word" or "des"), $"0x{opcode:X4} {text.Text}");
            Assert.Equal(text.Words.Count, AvrDisassembler.WordCount((ushort)opcode));
            instructions += reserved ? 0 : 1;
        }
        Assert.Equal(63_966, instructions);
    }
}
