// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Simulation;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Cpu;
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

    [Theory(DisplayName = "Each chip runs the multiply, long jump, and extended program memory instructions it has and stops at the rest")]
    [MemberData(nameof(Chips))]
    public void Availability(string type, bool multiply, bool longJump, bool extended)
    {
        (string Source, string Mnemonic, bool Has)[] cases =
        [
            ("mul r0, r1", "MUL", multiply),
            ("muls r16, r17", "MULS", multiply),
            ("mulsu r16, r17", "MULSU", multiply),
            ("fmul r16, r17", "FMUL", multiply),
            ("fmuls r16, r17", "FMULS", multiply),
            ("fmulsu r16, r17", "FMULSU", multiply),
            ("jmp 0x100", "JMP", longJump),
            ("call 0x100", "CALL", longJump),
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
        foreach (var (opcode, mnemonic) in new (ushort, string)[]
                 { (0x95D8, "ELPM"), (0x9056, "ELPM"), (0x9057, "ELPM"), (0x9419, "EIJMP"), (0x9519, "EICALL") })
        {
            var board = RunOne(type, [opcode]);
            Assert.Equal(extended ? null : new AvrUnsupportedInstruction(0, opcode, mnemonic), board.Cpu.Unsupported);
        }
        // XCH, LAS, LAC, LAT, and SPM Z+ are on no simulated chip.
        foreach (var (opcode, mnemonic) in new (ushort, string)[]
                 { (0x9214, "XCH"), (0x9215, "LAS"), (0x9216, "LAC"), (0x9217, "LAT"), (0x95F8, "SPM Z+") })
        {
            Assert.Equal(new AvrUnsupportedInstruction(0, opcode, mnemonic), RunOne(type, [opcode]).Cpu.Unsupported);
        }
    }

    [Fact(DisplayName = "A CPU with no chip runs every instruction it knows, as the instruction tests expect")]
    public void NoChip()
    {
        var cpu = new AvrCpu(new ushort[0x100]);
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
            var result = AvrAssembler.Assemble(source, chip);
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
        var result = AvrAssembler.Assemble("elpm\nelpm r5, Z\nelpm r5, Z+\neijmp\neicall\n", AvrChipConfigs.Atmega2560);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        Assert.Equal([0xD8, 0x95, 0x56, 0x90, 0x57, 0x90, 0x19, 0x94, 0x19, 0x95], result.ToBinary());
        Assert.Equal("Line 1: elpm reads through Z or Z+, not \"X\"",
            Assert.Single(AvrAssembler.Assemble("elpm r5, X", AvrChipConfigs.Atmega2560).Errors).ToString());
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
}
