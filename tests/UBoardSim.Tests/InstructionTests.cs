// SPDX-License-Identifier: MIT
// Ported from avr8js, src/cpu/instruction.spec.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals;
using UBoardSim.Avr;

namespace UBoardSim.Tests;

public class InstructionTests
{
    private const int r0 = 0, r1 = 1, r2 = 2, r3 = 3, r4 = 4, r5 = 5, r6 = 6, r7 = 7, r8 = 8;
    private const int r16 = 16, r17 = 17, r18 = 18, r19 = 19, r20 = 20, r21 = 21, r22 = 22, r23 = 23, r24 = 24;
    private const int r26 = 26, r27 = 27, r31 = 31;
    private const int X = 26, Y = 28, Z = 30;
    private const int RAMPZ = 0x5B, EIND = 0x5C, SP = 93, SPH = 94, SREG = 95;

    // SREG bits: I-HSVNZC
    private const int SREG_C = 0b00000001, SREG_Z = 0b00000010, SREG_N = 0b00000100, SREG_V = 0b00001000;
    private const int SREG_S = 0b00010000, SREG_H = 0b00100000, SREG_I = 0b10000000;

    /// <summary>A new CPU for each test (xUnit creates a new instance of this class for each test).</summary>
    private AvrCpu cpu = new(new ushort[0x8000], new AvrDataSpace());

    private void LoadProgram(params string[] instructions)
    {
        var result = TestAssembler.Assemble(string.Join("\n", instructions));
        if (result.Errors.Count > 0)
        {
            throw new InvalidOperationException("Assembly failed: " + string.Join(",", result.Errors));
        }
        cpu.LoadProgramBytes(result.Bytes);
    }

    /// <summary>Stores the low 8 bits of <paramref name="value"/> (so -5 stores 0xFB, as a JavaScript Uint8Array does).</summary>
    private void SetData(int address, int value) => cpu.Data[address] = unchecked((byte)value);

    [Fact(DisplayName = "avrInstruction: should execute `ADC r0, r1` instruction when carry is on")]
    public void ShouldExecuteAdcR0R1InstructionWhenCarryIsOn()
    {
        LoadProgram("ADC r0, r1");
        SetData(r0, 10);
        SetData(r1, 20);
        SetData(SREG, SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(31, cpu.Data[r0]);
        Assert.Equal(0, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ADC r0, r1` instruction when carry is on and the result overflows")]
    public void ShouldExecuteAdcR0R1InstructionWhenCarryIsOnAndTheResultOverflows()
    {
        LoadProgram("ADC r0, r1");
        SetData(r0, 10);
        SetData(r1, 245);
        SetData(SREG, SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0, cpu.Data[r0]);
        Assert.Equal(SREG_H | SREG_Z | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ADD r0, r1` instruction when result overflows")]
    public void ShouldExecuteAddR0R1InstructionWhenResultOverflows()
    {
        LoadProgram("ADD r0, r1");
        SetData(r0, 11);
        SetData(r1, 245);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0, cpu.Data[r0]);
        Assert.Equal(SREG_H | SREG_Z | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ADD r0, r1` instruction when carry is on")]
    public void ShouldExecuteAddR0R1InstructionWhenCarryIsOn()
    {
        LoadProgram("ADD r0, r1");
        SetData(r0, 11);
        SetData(r1, 244);
        SetData(SREG, SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(255, cpu.Data[r0]);
        Assert.Equal(SREG_S | SREG_N, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ADD r0, r1` instruction when carry is on and the result overflows")]
    public void ShouldExecuteAddR0R1InstructionWhenCarryIsOnAndTheResultOverflows()
    {
        LoadProgram("ADD r0, r1");
        SetData(r0, 11);
        SetData(r1, 245);
        SetData(SREG, SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0, cpu.Data[r0]);
        Assert.Equal(SREG_H | SREG_Z | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `BCLR 2` instruction")]
    public void ShouldExecuteBclr2Instruction()
    {
        LoadProgram("BCLR 2");
        SetData(SREG, 0xff);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0xfb, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `BLD r4, 7` instruction")]
    public void ShouldExecuteBldR47Instruction()
    {
        LoadProgram("BLD r4, 7");
        SetData(r4, 0x15);
        SetData(SREG, 0x40);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x95, cpu.Data[r4]);
        Assert.Equal(0x40, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `BRBC 0, +8` instruction when SREG.C is clear")]
    public void ShouldExecuteBrbc08InstructionWhenSregCIsClear()
    {
        LoadProgram("BRBC 0, +8");
        SetData(SREG, SREG_V);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1 + 8 / 2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `BRBC 0, +8` instruction when SREG.C is set")]
    public void ShouldExecuteBrbc08InstructionWhenSregCIsSet()
    {
        LoadProgram("BRBC 0, +8");
        SetData(SREG, SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `BRBS 3, 92` instruction when SREG.V is set")]
    public void ShouldExecuteBrbs392InstructionWhenSregVIsSet()
    {
        LoadProgram("BRBS 3, 92");
        SetData(SREG, SREG_V);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1 + 92 / 2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `BRBS 3, -4` instruction when SREG.V is set")]
    public void ShouldExecuteBrbs34InstructionWhenSregVIsSet()
    {
        LoadProgram("BRBS 3, -4");
        SetData(SREG, SREG_V);
        AvrInstruction.Execute(cpu);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(3, cpu.Cycles); // 1 for NOP, 2 for BRBS
    }

    [Fact(DisplayName = "avrInstruction: should execute `BRBS 3, -4` instruction when SREG.V is clear")]
    public void ShouldExecuteBrbs34InstructionWhenSregVIsClear()
    {
        LoadProgram("BRBS 3, -4");
        SetData(SREG, 0x0);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CALL` instruction")]
    public void ShouldExecuteCallInstruction()
    {
        LoadProgram("CALL 0xb8");
        SetData(SPH, 0);
        SetData(SP, 150);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x5c, cpu.PC);
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(2, cpu.Data[150]); // return addr
        Assert.Equal(148, cpu.Data[SP]); // SP should be decremented
    }

    [Fact(DisplayName = "avrInstruction: should push 3-byte return address when executing `CALL` instruction on device with >128k flash")]
    public void ShouldPush3ByteReturnAddressWhenExecutingCallInstructionOnDeviceWith128KFlash()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("CALL 0xb8");
        SetData(SPH, 0);
        SetData(SP, 150);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x5c, cpu.PC);
        Assert.Equal(5, cpu.Cycles);
        Assert.Equal(2, cpu.Data[150]); // return addr
        Assert.Equal(147, cpu.Data[SP]); // SP should be decremented by 3
    }

    [Fact(DisplayName = "avrInstruction: should execute `CBI 0x0c, 5`")]
    public void ShouldExecuteCbi0X0C5()
    {
        LoadProgram("CBI 0x0c, 5");
        SetData(0x2c, 0b11111111);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0b11011111, cpu.Data[0x2c]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CPC r27, r18` instruction")]
    public void ShouldExecuteCpcR27R18Instruction()
    {
        LoadProgram("CPC r27, r18");
        SetData(r18, 0x1);
        SetData(r27, 0x1);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CPC r24, r1` instruction and set")]
    public void ShouldExecuteCpcR24R1InstructionAndSet()
    {
        LoadProgram("CPC r24, r1");
        SetData(r1, 0);
        SetData(r24, 0);
        SetData(SREG, SREG_I | SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(SREG_I | SREG_H | SREG_S | SREG_N | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CPI r26, 0x9` instruction")]
    public void ShouldExecuteCpiR260X9Instruction()
    {
        LoadProgram("CPI r26, 0x9");
        SetData(r26, 0x8);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(SREG_H | SREG_S | SREG_N | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CPSE r2, r3` when r2 != r3")]
    public void ShouldExecuteCpseR2R3WhenR2R3()
    {
        LoadProgram("CPSE r2, r3");
        SetData(r2, 10);
        SetData(r3, 11);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CPSE r2, r3` when r2 == r3")]
    public void ShouldExecuteCpseR2R3WhenR2R32()
    {
        LoadProgram("CPSE r2, r3");
        SetData(r2, 10);
        SetData(r3, 10);
        AvrInstruction.Execute(cpu);
        Assert.Equal(2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `CPSE r2, r3` when r2 == r3 and followed by 2-word instruction")]
    public void ShouldExecuteCpseR2R3WhenR2R3AndFollowedBy2WordInstruction()
    {
        LoadProgram("CPSE r2, r3", "CALL 8");
        SetData(r2, 10);
        SetData(r3, 10);
        AvrInstruction.Execute(cpu);
        Assert.Equal(3, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `EICALL` instruction")]
    public void ShouldExecuteEicallInstruction()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("EICALL");
        SetData(SPH, 0);
        SetData(SP, 0x80);
        SetData(EIND, 1);
        cpu.PokeWord(Z, 0x1234);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x11234, cpu.PC);
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(0x80 - 3, cpu.Data[SP]); // according to datasheet: SP ← SP - 3
        Assert.Equal(1, cpu.Data[0x80]); // Return address
    }

    [Fact(DisplayName = "avrInstruction: should execute `EIJMP` instruction")]
    public void ShouldExecuteEijmpInstruction()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("EIJMP");
        SetData(EIND, 1);
        cpu.PokeWord(Z, 0x1040);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x11040, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ELPM` instruction")]
    public void ShouldExecuteElpmInstruction()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("ELPM");
        SetData(Z, 0x50);
        SetData(RAMPZ, 0x2);
        cpu.WriteProgramByte(0x20050, 0x62); // value to be loaded
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x62, cpu.Data[r0]); // check that value was loaded to r0
        Assert.Equal(1, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ELPM r5, Z` instruction")]
    public void ShouldExecuteElpmR5ZInstruction()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("ELPM r5, Z");
        SetData(Z, 0x11);
        SetData(RAMPZ, 0x1);
        cpu.WriteProgramByte(0x10011, 0x99); // value to be loaded
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x99, cpu.Data[r5]); // check that value was loaded to r5
        Assert.Equal(1, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ELPM r6, Z+` instruction")]
    public void ShouldExecuteElpmR6ZInstruction()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("ELPM r6, Z+");
        cpu.PokeWord(Z, 0xffff);
        SetData(RAMPZ, 0x2);
        cpu.WriteProgramByte(0x2ffff, 0x22); // value to be loaded
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
        Assert.Equal(0x22, cpu.Data[r6]); // check that value was loaded to r6
        Assert.Equal(0x0, cpu.PeekWord(Z)); // verify that Z was incremented
        Assert.Equal(3, cpu.Data[RAMPZ]); // verify that RAMPZ was incremented
    }

    [Fact(DisplayName = "avrInstruction: should clamp RAMPZ when executing `ELPM r6, Z+` instruction")]
    public void ShouldClampRampzWhenExecutingElpmR6ZInstruction()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("ELPM r6, Z+");
        cpu.PokeWord(Z, 0xffff);
        SetData(RAMPZ, 0x3);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x0, cpu.Data[RAMPZ]); // verify that RAMPZ was reset to zero
    }

    [Fact(DisplayName = "avrInstruction: should execute `ICALL` instruction")]
    public void ShouldExecuteIcallInstruction()
    {
        LoadProgram("ICALL");
        SetData(SPH, 0);
        SetData(SP, 0x80);
        cpu.PokeWord(Z, 0x2020);
        AvrInstruction.Execute(cpu);
        Assert.Equal(3, cpu.Cycles);
        Assert.Equal(0x2020, cpu.PC);
        Assert.Equal(1, cpu.Data[0x80]); // Return address
        Assert.Equal(0x7e, cpu.Data[SP]); // SP Should decrement by 2
    }

    [Fact(DisplayName = "avrInstruction: should push 3-byte return address when executing `ICALL` instruction on device with >128k flash")]
    public void ShouldPush3ByteReturnAddressWhenExecutingIcallInstructionOnDeviceWith128KFlash()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("ICALL");
        SetData(SPH, 0);
        SetData(SP, 0x80);
        cpu.PokeWord(Z, 0x2020);
        AvrInstruction.Execute(cpu);
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(0x2020, cpu.PC);
        Assert.Equal(1, cpu.Data[0x80]); // Return address
        Assert.Equal(0x7d, cpu.Data[SP]); // SP Should decrement by 3
    }

    [Fact(DisplayName = "avrInstruction: should execute `IJMP` instruction")]
    public void ShouldExecuteIjmpInstruction()
    {
        LoadProgram("IJMP");
        cpu.PokeWord(Z, 0x1040);
        AvrInstruction.Execute(cpu);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x1040, cpu.PC);
    }

    [Fact(DisplayName = "avrInstruction: should execute `IN r5, 0xb` instruction")]
    public void ShouldExecuteInR50XbInstruction()
    {
        LoadProgram("IN r5, 0xb");
        SetData(0x2b, 0xaf);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(0xaf, cpu.Data[r5]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `INC r5` instruction")]
    public void ShouldExecuteIncR5Instruction()
    {
        LoadProgram("INC r5");
        SetData(r5, 0x7f);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x80, cpu.Data[r5]);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(SREG_N | SREG_V, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `INC r5` instruction when r5 == 0xff")]
    public void ShouldExecuteIncR5InstructionWhenR50Xff()
    {
        LoadProgram("INC r5");
        SetData(r5, 0xff);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0, cpu.Data[r5]);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(SREG_Z, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `JMP 0xb8` instruction")]
    public void ShouldExecuteJmp0Xb8Instruction()
    {
        LoadProgram("JMP 0xb8");
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x5c, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `LAC Z, r19` instruction")]
    public void ShouldExecuteLacZR19Instruction()
    {
        LoadProgram("LAC Z, r19");
        SetData(r19, 0x02);
        cpu.PokeWord(Z, 0x100);
        SetData(0x100, 0x96);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x96, cpu.Data[r19]);
        Assert.Equal(0x100, cpu.PeekWord(Z));
        Assert.Equal(0x94, cpu.Data[0x100]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `LAS Z, r17` instruction")]
    public void ShouldExecuteLasZR17Instruction()
    {
        LoadProgram("LAS Z, r17");
        SetData(r17, 0x11);
        SetData(Z, 0x80);
        SetData(0x80, 0x44);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x44, cpu.Data[r17]);
        Assert.Equal(0x80, cpu.Data[Z]);
        Assert.Equal(0x55, cpu.Data[0x80]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `LAT Z, r0` instruction")]
    public void ShouldExecuteLatZR0Instruction()
    {
        LoadProgram("LAT Z, r0");
        SetData(r0, 0x33);
        SetData(Z, 0x80);
        SetData(0x80, 0x66);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x66, cpu.Data[r0]);
        Assert.Equal(0x80, cpu.Data[Z]);
        Assert.Equal(0x55, cpu.Data[0x80]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r1, X` instruction")]
    public void ShouldExecuteLdR1XInstruction()
    {
        LoadProgram("LD r1, X");
        SetData(0xc0, 0x15);
        SetData(X, 0xc0);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x15, cpu.Data[r1]);
        Assert.Equal(0xc0, cpu.Data[X]); // verify that X was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r17, X+` instruction")]
    public void ShouldExecuteLdR17XInstruction()
    {
        LoadProgram("LD r17, X+");
        SetData(0xc0, 0x15);
        SetData(X, 0xc0);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x15, cpu.Data[r17]);
        Assert.Equal(0xc1, cpu.Data[X]); // verify that X was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r1, -X` instruction")]
    public void ShouldExecuteLdR1XInstruction2()
    {
        LoadProgram("LD r1, -X");
        SetData(0x98, 0x22);
        SetData(X, 0x99);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x22, cpu.Data[r1]);
        Assert.Equal(0x98, cpu.Data[X]); // verify that X was decremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r8, Y` instruction")]
    public void ShouldExecuteLdR8YInstruction()
    {
        LoadProgram("LD r8, Y");
        SetData(0xc0, 0x15);
        SetData(Y, 0xc0);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x15, cpu.Data[8]);
        Assert.Equal(0xc0, cpu.Data[Y]); // verify that Y was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r3, Y+` instruction")]
    public void ShouldExecuteLdR3YInstruction()
    {
        LoadProgram("LD r3, Y+");
        SetData(0xc0, 0x15);
        SetData(Y, 0xc0);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x15, cpu.Data[r3]);
        Assert.Equal(0xc1, cpu.Data[Y]); // verify that Y was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r0, -Y` instruction")]
    public void ShouldExecuteLdR0YInstruction()
    {
        LoadProgram("LD r0, -Y");
        SetData(0x98, 0x22);
        SetData(Y, 0x99);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x22, cpu.Data[r0]);
        Assert.Equal(0x98, cpu.Data[Y]); // verify that Y was decremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LDD r4, Y+2` instruction")]
    public void ShouldExecuteLddR4Y2Instruction()
    {
        LoadProgram("LDD r4, Y+2");
        SetData(0x82, 0x33);
        SetData(Y, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x33, cpu.Data[r4]);
        Assert.Equal(0x80, cpu.Data[Y]); // verify that Y was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r5, Z` instruction")]
    public void ShouldExecuteLdR5ZInstruction()
    {
        LoadProgram("LD r5, Z");
        SetData(0xcc, 0xf5);
        SetData(Z, 0xcc);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0xf5, cpu.Data[r5]);
        Assert.Equal(0xcc, cpu.Data[Z]); // verify that Z was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r7, Z+` instruction")]
    public void ShouldExecuteLdR7ZInstruction()
    {
        LoadProgram("LD r7, Z+");
        SetData(0xc0, 0x25);
        SetData(Z, 0xc0);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x25, cpu.Data[r7]);
        Assert.Equal(0xc1, cpu.Data[Z]); // verify that Y was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LD r0, -Z` instruction")]
    public void ShouldExecuteLdR0ZInstruction()
    {
        LoadProgram("LD r0, -Z");
        SetData(0x9e, 0x66);
        SetData(Z, 0x9f);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x66, cpu.Data[r0]);
        Assert.Equal(0x9e, cpu.Data[Z]); // verify that Y was decremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LDD r15, Z+31` instruction")]
    public void ShouldExecuteLddR15Z31Instruction()
    {
        LoadProgram("LDD r15, Z+31");
        SetData(0x9f, 0x33);
        SetData(Z, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x33, cpu.Data[15]);
        Assert.Equal(0x80, cpu.Data[Z]); // verify that Z was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LDI r28, 0xff` instruction")]
    public void ShouldExecuteLdiR280XffInstruction()
    {
        LoadProgram("LDI r28, 0xff");
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0xff, cpu.Data[Y]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `LDS r5, 0x150` instruction")]
    public void ShouldExecuteLdsR50X150Instruction()
    {
        LoadProgram("LDS r5, 0x150");
        SetData(0x150, 0x7a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x7a, cpu.Data[r5]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `LPM` instruction")]
    public void ShouldExecuteLpmInstruction()
    {
        LoadProgram("LPM");
        cpu.ProgramMemory[0x40] = 0xa0;
        SetData(Z, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
        Assert.Equal(0xa0, cpu.Data[r0]);
        Assert.Equal(0x80, cpu.Data[Z]); // verify that Z was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LPM r2, Z` instruction")]
    public void ShouldExecuteLpmR2ZInstruction()
    {
        LoadProgram("LPM r2, Z");
        cpu.ProgramMemory[0x40] = 0xa0;
        SetData(Z, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
        Assert.Equal(0xa0, cpu.Data[r2]);
        Assert.Equal(0x80, cpu.Data[Z]); // verify that Z was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `LPM r1, Z+` instruction")]
    public void ShouldExecuteLpmR1ZInstruction()
    {
        LoadProgram("LPM r1, Z+");
        cpu.ProgramMemory[0x40] = 0xa0;
        SetData(Z, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
        Assert.Equal(0xa0, cpu.Data[r1]);
        Assert.Equal(0x81, cpu.Data[Z]); // verify that Z was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `LSR r7` instruction")]
    public void ShouldExecuteLsrR7Instruction()
    {
        LoadProgram("LSR r7");
        SetData(r7, 0x45);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x22, cpu.Data[r7]);
        Assert.Equal(SREG_S | SREG_V | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MOV r7, r8` instruction")]
    public void ShouldExecuteMovR7R8Instruction()
    {
        LoadProgram("MOV r7, r8");
        SetData(r8, 0x45);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x45, cpu.Data[r7]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MOVW r26, r22` instruction")]
    public void ShouldExecuteMovwR26R22Instruction()
    {
        LoadProgram("MOVW r26, r22");
        SetData(r22, 0x45);
        SetData(r23, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x45, cpu.Data[X]);
        Assert.Equal(0x9a, cpu.Data[r27]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MUL r5, r6` instruction")]
    public void ShouldExecuteMulR5R6Instruction()
    {
        LoadProgram("MUL r5, r6");
        SetData(r5, 100);
        SetData(r6, 5);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(500, cpu.PeekWord(0));
        Assert.Equal(0, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MUL r5, r6` instruction and update carry flag when numbers are big")]
    public void ShouldExecuteMulR5R6InstructionAndUpdateCarryFlagWhenNumbersAreBig()
    {
        LoadProgram("MUL r5, r6");
        SetData(r5, 200);
        SetData(r6, 200);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(40000, cpu.PeekWord(0));
        Assert.Equal(SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MUL r0, r1` and update the zero flag")]
    public void ShouldExecuteMulR0R1AndUpdateTheZeroFlag()
    {
        LoadProgram("MUL r0, r1");
        SetData(r0, 0);
        SetData(r1, 9);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0, cpu.PeekWord(0));
        Assert.Equal(SREG_Z, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MULS r18, r19` instruction")]
    public void ShouldExecuteMulsR18R19Instruction()
    {
        LoadProgram("MULS r18, r19");
        SetData(r18, -5);
        SetData(r19, 100);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(-500, (short)cpu.PeekWord(0));
        Assert.Equal(SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `MULSU r16, r17` instruction")]
    public void ShouldExecuteMulsuR16R17Instruction()
    {
        LoadProgram("MULSU r16, r17");
        SetData(r16, -5);
        SetData(r17, 200);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(-1000, (short)cpu.PeekWord(0));
        Assert.Equal(SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `NEG r20` instruction")]
    public void ShouldExecuteNegR20Instruction()
    {
        LoadProgram("NEG r20");
        SetData(r20, 0x56);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0xaa, cpu.Data[20]);
        // avr8js expects S, N, and C only. The manual sets H = R3 + Rd3, and bit 3 of the result 0xAA is 1.
        Assert.Equal(SREG_H | SREG_S | SREG_N | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `NOP` instruction")]
    public void ShouldExecuteNopInstruction()
    {
        LoadProgram("NOP");
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `OUT 0x3f, r1` instruction")]
    public void ShouldExecuteOut0X3FR1Instruction()
    {
        LoadProgram("OUT 0x3f, r1");
        SetData(r1, 0x5a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[0x5f]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `POP r26` instruction")]
    public void ShouldExecutePopR26Instruction()
    {
        LoadProgram("POP r26");
        SetData(SPH, 0);
        SetData(SP, 0xff);
        SetData(0x100, 0x1a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x1a, cpu.Data[X]);
        Assert.Equal(0x100, cpu.PeekWord(SP));
    }

    [Fact(DisplayName = "avrInstruction: should execute `PUSH r11` instruction")]
    public void ShouldExecutePushR11Instruction()
    {
        LoadProgram("PUSH r11");
        SetData(11, 0x2a);
        SetData(SPH, 0);
        SetData(SP, 0xff);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x2a, cpu.Data[0xff]);
        Assert.Equal(0xfe, cpu.PeekWord(SP));
    }

    [Fact(DisplayName = "avrInstruction: should execute `RCALL .+6` instruction")]
    public void ShouldExecuteRcall6Instruction()
    {
        LoadProgram("RCALL 6");
        SetData(SPH, 0);
        SetData(SP, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(4, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
        Assert.Equal(1, cpu.PeekWord(0x80)); // RET address
        Assert.Equal(0x7e, cpu.Data[SP]); // SP should decrement by 2
    }

    [Fact(DisplayName = "avrInstruction: should execute `RCALL .-4` instruction")]
    public void ShouldExecuteRcall4Instruction()
    {
        LoadProgram("NOP", "RCALL -4");
        SetData(SPH, 0);
        SetData(SP, 0x80);
        AvrInstruction.Execute(cpu);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0, cpu.PC);
        Assert.Equal(4, cpu.Cycles); // 1 for NOP, 3 for RCALL
        Assert.Equal(2, cpu.PeekWord(0x80)); // RET address
        Assert.Equal(0x7e, cpu.Data[SP]); // SP should decrement by 2
    }

    [Fact(DisplayName = "avrInstruction: should push 3-byte return address when executing `RCALL` instruction on device with >128k flash")]
    public void ShouldPush3ByteReturnAddressWhenExecutingRcallInstructionOnDeviceWith128KFlash()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("RCALL 6");
        SetData(SPH, 0);
        SetData(SP, 0x80);
        cpu.PokeWord(Z, 0x2020);
        AvrInstruction.Execute(cpu);
        Assert.Equal(4, cpu.PC);
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(1, cpu.PeekWord(0x80)); // RET address
        Assert.Equal(0x7d, cpu.Data[SP]); // SP Should decrement by 3
    }

    [Fact(DisplayName = "avrInstruction: should execute `RET` instruction")]
    public void ShouldExecuteRetInstruction()
    {
        LoadProgram("RET");
        SetData(SPH, 0);
        SetData(SP, 0x90);
        SetData(0x92, 16);
        AvrInstruction.Execute(cpu);
        Assert.Equal(16, cpu.PC);
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(0x92, cpu.Data[SP]); // SP should increment by 2
    }

    [Fact(DisplayName = "avrInstruction: should execute `RET` instruction on device with >128k flash")]
    public void ShouldExecuteRetInstructionOnDeviceWith128KFlash()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("RET");
        SetData(SPH, 0);
        SetData(SP, 0x90);
        SetData(0x91, 0x1);
        SetData(0x93, 0x16);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x10016, cpu.PC);
        Assert.Equal(5, cpu.Cycles);
        Assert.Equal(0x93, cpu.Data[SP]); // SP should increment by 3
    }

    [Fact(DisplayName = "avrInstruction: should execute `RETI` instruction")]
    public void ShouldExecuteRetiInstruction()
    {
        LoadProgram("RETI");
        SetData(SPH, 0);
        SetData(SP, 0xc0);
        SetData(0xc2, 200);
        AvrInstruction.Execute(cpu);
        Assert.Equal(200, cpu.PC);
        Assert.Equal(4, cpu.Cycles);
        Assert.Equal(0xc2, cpu.Data[SP]); // SP should increment by 2
        Assert.Equal(SREG_I, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `RETI` instruction on device with >128k flash")]
    public void ShouldExecuteRetiInstructionOnDeviceWith128KFlash()
    {
        cpu = new AvrCpu(new ushort[0x20000], new AvrDataSpace());
        LoadProgram("RETI");
        SetData(SPH, 0);
        SetData(SP, 0xc0);
        SetData(0xc1, 0x1);
        SetData(0xc3, 0x30);
        AvrInstruction.Execute(cpu);
        Assert.Equal(0x10030, cpu.PC);
        Assert.Equal(5, cpu.Cycles);
        Assert.Equal(0xc3, cpu.Data[SP]); // SP should increment by 3
        Assert.Equal(SREG_I, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `RJMP 2` instruction")]
    public void ShouldExecuteRjmp2Instruction()
    {
        LoadProgram("RJMP 2");
        AvrInstruction.Execute(cpu);
        Assert.Equal(2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ROR r0` instruction")]
    public void ShouldExecuteRorR0Instruction()
    {
        LoadProgram("ROR r0");
        SetData(r0, 0x11);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x08, cpu.Data[r0]); // r0 should be right-shifted
        Assert.Equal(SREG_S | SREG_V | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SBC r0, r1` instruction when carry is on and result overflows")]
    public void ShouldExecuteSbcR0R1InstructionWhenCarryIsOnAndResultOverflows()
    {
        LoadProgram("SBC r0, r1");
        SetData(r0, 0);
        SetData(r1, 10);
        SetData(95, SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(245, cpu.Data[r0]);
        Assert.Equal(SREG_H | SREG_S | SREG_N | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SBCI r23, 3`")]
    public void ShouldExecuteSbciR233()
    {
        LoadProgram("SBCI r23, 3");
        SetData(r23, 3);
        SetData(SREG, SREG_I | SREG_C);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(SREG_I | SREG_H | SREG_S | SREG_N | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SBI 0x0c, 5`")]
    public void ShouldExecuteSbi0X0C5()
    {
        LoadProgram("SBI 0x0c, 5");
        SetData(0x2c, 0b00001111);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0b00101111, cpu.Data[0x2c]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SBIS 0x0c, 5` when bit is clear")]
    public void ShouldExecuteSbis0X0C5WhenBitIsClear()
    {
        LoadProgram("SBIS 0x0c, 5");
        SetData(0x2c, 0b00001111);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SBIS 0x0c, 5` when bit is set")]
    public void ShouldExecuteSbis0X0C5WhenBitIsSet()
    {
        LoadProgram("SBIS 0x0c, 5");
        SetData(0x2c, 0b00101111);
        AvrInstruction.Execute(cpu);
        Assert.Equal(2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SBIS 0x0c, 5` when bit is set and followed by 2-word instruction")]
    public void ShouldExecuteSbis0X0C5WhenBitIsSetAndFollowedBy2WordInstruction()
    {
        LoadProgram("SBIS 0x0c, 5", "CALL 0xb8");
        SetData(0x2c, 0b00101111);
        AvrInstruction.Execute(cpu);
        Assert.Equal(3, cpu.PC);
        Assert.Equal(3, cpu.Cycles);
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST X, r1` instruction")]
    public void ShouldExecuteStXR1Instruction()
    {
        LoadProgram("ST X, r1");
        SetData(r1, 0x5a);
        SetData(X, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[0x9a]);
        Assert.Equal(0x9a, cpu.Data[X]); // verify that X was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST X+, r1` instruction")]
    public void ShouldExecuteStXR1Instruction2()
    {
        LoadProgram("ST X+, r1");
        SetData(r1, 0x5a);
        SetData(X, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[0x9a]);
        Assert.Equal(0x9b, cpu.Data[X]); // verify that X was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST -X, r17` instruction")]
    public void ShouldExecuteStXR17Instruction()
    {
        LoadProgram("ST -X, r17");
        SetData(r17, 0x88);
        SetData(X, 0x99);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x88, cpu.Data[0x98]);
        Assert.Equal(0x98, cpu.Data[X]); // verify that X was decremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST Y, r2` instruction")]
    public void ShouldExecuteStYR2Instruction()
    {
        LoadProgram("ST Y, r2");
        SetData(r2, 0x5b);
        SetData(Y, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x5b, cpu.Data[0x9a]);
        Assert.Equal(0x9a, cpu.Data[Y]); // verify that Y was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST Y+, r1` instruction")]
    public void ShouldExecuteStYR1Instruction()
    {
        LoadProgram("ST Y+, r1");
        SetData(r1, 0x5a);
        SetData(Y, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[0x9a]);
        Assert.Equal(0x9b, cpu.Data[Y]); // verify that Y was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST -Y, r1` instruction")]
    public void ShouldExecuteStYR1Instruction2()
    {
        LoadProgram("ST -Y, r1");
        SetData(r1, 0x5a);
        SetData(Y, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[0x99]);
        Assert.Equal(0x99, cpu.Data[Y]); // verify that Y was decremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `STD Y+17, r0` instruction")]
    public void ShouldExecuteStdY17R0Instruction()
    {
        LoadProgram("STD Y+17, r0");
        SetData(r0, 0xba);
        SetData(Y, 0x9a);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0xba, cpu.Data[0x9a + 17]);
        Assert.Equal(0x9a, cpu.Data[Y]); // verify that Y was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST Z, r16` instruction")]
    public void ShouldExecuteStZR16Instruction()
    {
        LoadProgram("ST Z, r16");
        SetData(r16, 0xdf);
        SetData(Z, 0x40);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0xdf, cpu.Data[0x40]);
        Assert.Equal(0x40, cpu.Data[Z]); // verify that Z was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST Z+, r0` instruction")]
    public void ShouldExecuteStZR0Instruction()
    {
        LoadProgram("ST Z+, r0");
        SetData(r0, 0x55);
        cpu.PokeWord(Z, 0x155);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x55, cpu.Data[0x155]);
        Assert.Equal(0x156, cpu.PeekWord(Z)); // verify that Z was incremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `ST -Z, r16` instruction")]
    public void ShouldExecuteStZR16Instruction2()
    {
        LoadProgram("ST -Z, r16");
        SetData(r16, 0x5a);
        SetData(Z, 0xff);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[0xfe]);
        Assert.Equal(0xfe, cpu.Data[Z]); // verify that Z was decremented
    }

    [Fact(DisplayName = "avrInstruction: should execute `STD Z+1, r0` instruction")]
    public void ShouldExecuteStdZ1R0Instruction()
    {
        LoadProgram("STD Z+1, r0");
        SetData(r0, 0xcc);
        SetData(Z, 0x50);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0xcc, cpu.Data[0x51]);
        Assert.Equal(0x50, cpu.Data[Z]); // verify that Z was unchanged
    }

    [Fact(DisplayName = "avrInstruction: should execute `STS 0x151, r31` instruction")]
    public void ShouldExecuteSts0X151R31Instruction()
    {
        LoadProgram("STS 0x151, r31");
        SetData(r31, 0x80);
        AvrInstruction.Execute(cpu);
        Assert.Equal(2, cpu.PC);
        Assert.Equal(2, cpu.Cycles);
        Assert.Equal(0x80, cpu.Data[0x151]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SUB r0, r1` instruction when result overflows")]
    public void ShouldExecuteSubR0R1InstructionWhenResultOverflows()
    {
        LoadProgram("SUB r0, r1");
        SetData(r0, 0);
        SetData(r1, 10);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(246, cpu.Data[r0]);
        // avr8js expects S, N, and C only. 0x00 - 0x0A borrows from bit 3, so the manual also sets H.
        Assert.Equal(SREG_H | SREG_S | SREG_N | SREG_C, cpu.Data[SREG]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `SWAP r1` instruction")]
    public void ShouldExecuteSwapR1Instruction()
    {
        LoadProgram("SWAP r1");
        SetData(r1, 0xa5);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0x5a, cpu.Data[r1]);
    }

    [Fact(DisplayName = "avrInstruction: should execute `WDR` instruction and call `cpu.onWatchdogReset`")]
    public void ShouldExecuteWdrInstructionAndCallCpuOnwatchdogreset()
    {
        LoadProgram("WDR");
        bool called = false;
        cpu.OnWatchdogReset = () => called = true;
        Assert.False(called);
        AvrInstruction.Execute(cpu);
        Assert.True(called);
    }

    [Fact(DisplayName = "avrInstruction: should execute `XCH Z, r21` instruction")]
    public void ShouldExecuteXchZR21Instruction()
    {
        LoadProgram("XCH Z, r21");
        SetData(r21, 0xa1);
        SetData(Z, 0x50);
        SetData(0x50, 0xb9);
        AvrInstruction.Execute(cpu);
        Assert.Equal(1, cpu.PC);
        Assert.Equal(1, cpu.Cycles);
        Assert.Equal(0xb9, cpu.Data[r21]);
        Assert.Equal(0xa1, cpu.Data[0x50]);
    }

}
