// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Microchip document DS40002198B), AVRxt cycles; ATmega4808/4809 data sheet (Microchip
// document DS40002173C).

using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Tests;

/// <summary>The AVRxt core as the ATmega4809 has it: cycles, the data space, CPUINT, CPU.CCP, RSTCTRL, NVMCTRL, and SLPCTRL.
/// </summary>
public class AvrxtCoreTests
{
    private readonly XtTestChip test = new();

    private Atmega4809 Chip => test.Chip;

    private AvrCpu Cpu => test.Chip.Cpu;

    [Theory]
    [InlineData("ldi r16, 1", 1)]
    [InlineData("lds r16, 0x2800", 3)]
    [InlineData("ld r16, X", 2)]
    [InlineData("ld r16, X+", 2)]
    [InlineData("ld r16, -X", 2)]
    [InlineData("ldd r16, Y+3", 2)]
    [InlineData("sts 0x2800, r16", 2)]
    [InlineData("st X, r16", 1)]
    [InlineData("st X+, r16", 1)]
    [InlineData("st -X, r16", 1)]
    [InlineData("std Y+3, r16", 1)]
    [InlineData("push r16", 1)]
    [InlineData("pop r16", 2)]
    [InlineData("call 0x20", 3)]
    [InlineData("rcall .+4", 2)]
    [InlineData("icall", 2)]
    [InlineData("jmp 0x20", 3)]
    [InlineData("rjmp .+4", 2)]
    [InlineData("ijmp", 2)]
    [InlineData("ret", 4)]
    [InlineData("reti", 4)]
    [InlineData("sbi 0x1C, 1", 1)]
    [InlineData("cbi 0x1C, 1", 1)]
    [InlineData("in r16, 0x1C", 1)]
    [InlineData("out 0x1C, r16", 1)]
    [InlineData("lpm r16, Z", 3)]
    [InlineData("mul r16, r17", 2)]
    [InlineData("adiw r24, 1", 2)]
    [InlineData("sbis 0x1C, 0\nlds r16, 0x2800", 1 + 3)]
    [InlineData("sbic 0x1C, 0\nlds r16, 0x2800", 3)]
    [InlineData("out 0x3F, r18", 2)] // changes I
    [InlineData("out 0x3F, r19", 1)] // does not
    [InlineData("sei", 1)]
    public void Cycles(string instruction, long cycles)
    {
        test.Load(instruction);
        Cpu.X = Cpu.Y = 0x2900;
        Cpu.Z = 0x10;
        Cpu.SP = 0x3F00;
        Cpu.GeneralRegisters[18] = 0x80;
        long start = Cpu.Cycles;
        int words = instruction.Split('\n').Length;
        test.Chip.Step();
        if (2 == words && 2 > Cpu.PC)
        {
            test.Chip.Step();
        }
        Assert.Equal(cycles, Cpu.Cycles - start);
    }

    [Fact]
    public void RegistersAreNotInTheDataSpace()
    {
        test.Run("ldi r16, 0x5A\nsts 0x001C, r16\nldi r28, 0x1C\nldi r29, 0\nld r17, Y\nin r18, 0x1C");
        Assert.Equal(0x5A, Cpu.GeneralRegisters[17]);
        Assert.Equal(0x5A, Cpu.GeneralRegisters[18]);
        Assert.Equal(0x5A, Cpu.Data[0x1C]);
    }

    [Fact]
    public void StackPointerAndStatusAreAt3DTo3F()
    {
        test.Run("in r16, 0x3D\nin r17, 0x3E\nldi r18, 0xFF\nout 0x3D, r18\nldi r18, 0x3E\nout 0x3E, r18\npush r18\nsec\nlds r19, 0x3F");
        Assert.Equal((0xFF, 0x3F), (Cpu.GeneralRegisters[16], Cpu.GeneralRegisters[17]));
        Assert.Equal(0x3EFE, Cpu.SP);
        Assert.Equal(0x3E, Cpu.Data[0x3EFF]);
        Assert.Equal(1, Cpu.GeneralRegisters[19]);
    }

    [Fact]
    public void FlashIsMappedFrom4000()
    {
        test.Load("ldi r30, 0x00\nldi r31, 0x40\nld r16, Z\nldd r17, Z+1\nlds r18, 0x1100\nlds r19, 0x1101\nlds r20, 0x1282");
        test.Steps(2);
        long start = Cpu.Cycles;
        test.Steps(1);
        Assert.Equal(3, Cpu.Cycles - start); // one more than from SRAM
        test.Steps(4);
        Assert.Equal(Cpu.ProgramMemory[0], Cpu.GeneralRegisters[16] | Cpu.GeneralRegisters[17] << 8);
        Assert.Equal((0x1E, 0x96, 0x02), (Cpu.GeneralRegisters[18], Cpu.GeneralRegisters[19], Cpu.GeneralRegisters[20]));
    }

    /// <summary>RTC, USART, and other peripherals raise interrupts; here PORTA's flag (vector 6) and PORTC's (24) do, by a pin
    /// that senses its low level.</summary>
    private const string TwoPortInterrupts = """
        jmp start
        .org 24
        jmp portA
        .org 96
        jmp portC
        .org 0x100
        start:
        ldi r16, 5
        sts 0x0412, r16
        sts 0x0452, r16
        """;

    [Fact]
    public void InterruptKeepsIAndRetiEndsTheLevel()
    {
        test.Load(TwoPortInterrupts + """

            sei
            loop: rjmp loop
            portA:
            in r20, 0x3F
            lds r21, 0x0111
            ldi r16, 0
            sts 0x0412, r16
            ldi r16, 0xFF
            sts 0x0409, r16
            reti
            portC: reti
            """);
        Chip.Pin("PC2").SetExternal(true);
        test.Until(() => Cpu.PC == 24 / 2);
        Assert.True(Cpu.InterruptsEnabled);
        test.Until(() => 0 != Cpu.GeneralRegisters[21]);
        Assert.Equal(0x80, Cpu.GeneralRegisters[20] & 0x80);
        Assert.Equal(0x01, Cpu.GeneralRegisters[21]);
        test.Until(() => 0 == Cpu.Data[0x111]);
        Assert.True(Cpu.InterruptsEnabled);
    }

    [Fact]
    public void InterruptEntryTakesTwoCyclesBeforeTheVector()
    {
        test.Load(TwoPortInterrupts + "\nsei\nloop: rjmp loop\nportA: reti\nportC: reti");
        Chip.Pin("PC2").SetExternal(true);
        Chip.Pin("PA2").SetExternal(true);
        test.Steps(60);
        Chip.Pin("PA2").SetExternal(false);
        long before = 0;
        test.Until(() =>
        {
            bool entered = Cpu.PC == 12;
            before = entered ? before : Cpu.Cycles;
            return entered;
        });
        Assert.Equal(2 + 2, Cpu.Cycles - before); // the RJMP that ran, and the push
        test.Steps(1);
        Assert.Equal(4 + 3, Cpu.Cycles - before); // the vector's JMP
    }

    [Theory]
    [InlineData(0, 12)] // PORTA first: the lower vector
    [InlineData(6, 48)] // PORTA's has the lowest priority: PORTC first
    public void Level0PriorityStartsAfterLvl0Pri(byte lowest, int firstVectorWord)
    {
        test.Load(TwoPortInterrupts + $"\nldi r16, {lowest}\nsts 0x0112, r16\nsei\nloop: rjmp loop\nportA: rjmp portA\nportC: rjmp portC");
        Chip.Pin("PA2").SetExternal(false);
        Chip.Pin("PC2").SetExternal(false);
        test.Until(() => 0 != (Cpu.Data[0x111] & 1));
        Assert.Equal(firstVectorWord, Cpu.PC);
    }

    [Fact]
    public void RoundRobinServesEachInTurn()
    {
        test.Load(TwoPortInterrupts + """

            ldi r16, 1
            sts 0x0110, r16
            sei
            loop: rjmp loop
            portA: inc r24
            reti
            portC: inc r25
            reti
            """);
        test.Steps(400);
        Assert.True(20 < Cpu.GeneralRegisters[24]);
        Assert.InRange(Cpu.GeneralRegisters[25] - Cpu.GeneralRegisters[24], -1, 1);
    }

    [Fact]
    public void Level1InterruptsALevel0Handler()
    {
        test.Load(TwoPortInterrupts + """

            ldi r16, 24
            sts 0x0113, r16
            sei
            loop: rjmp loop
            portA: rjmp portA
            portC: lds r20, 0x0111
            ldi r16, 0
            sts 0x0452, r16
            ldi r16, 0xFF
            sts 0x0449, r16
            reti
            """);
        Chip.Pin("PC2").SetExternal(true);
        test.Until(() => 1 == Cpu.Data[0x111]);
        test.Steps(10);
        Chip.Pin("PC2").SetExternal(false);
        test.Until(() => 0 != Cpu.GeneralRegisters[20]);
        Assert.Equal(0x03, Cpu.GeneralRegisters[20]);
        test.Until(() => 1 == Cpu.Data[0x111]); // back in the level 0 handler
    }

    [Fact]
    public void CompactVectorTableSharesVectors()
    {
        test.Load("""
            jmp start
            .org 8
            jmp level1
            .org 12
            jmp level0
            .org 0x100
            start:
            ldi r17, 0xD8
            ldi r16, 0x20
            out 0x34, r17
            sts 0x0110, r16
            ldi r16, 5
            sts 0x0412, r16
            sts 0x0452, r16
            ldi r16, 24
            sts 0x0113, r16
            sei
            loop: rjmp loop
            level1: rjmp level1
            level0: rjmp level0
            """);
        Chip.Pin("PC2").SetExternal(true);
        test.Until(() => 0 != Cpu.Data[0x111]);
        Assert.Equal(6, Cpu.PC);
        Chip.Pin("PC2").SetExternal(false);
        test.Until(() => 3 == Cpu.Data[0x111]);
        Assert.Equal(4, Cpu.PC);
    }

    [Theory]
    [InlineData(0, 0x81)]
    [InlineData(3, 0x81)] // the write is the fourth instruction
    [InlineData(4, 0)]
    public void ProtectionStaysOpenForFourInstructions(int between, byte expected)
    {
        test.Run("ldi r17, 0xD8\nldi r16, 0x81\nout 0x34, r17\n" + string.Concat(Enumerable.Repeat("nop\n", between)) + "sts 0x0060, r16");
        Assert.Equal(expected, Cpu.Data[0x60]);
    }

    [Theory]
    [InlineData("sts 0x2800, r16")]
    [InlineData("out 0x1C, r16")]
    [InlineData("lds r18, 0x4000")]
    public void AStoreOrAFlashLoadClosesTheProtection(string between)
    {
        test.Run($"ldi r17, 0xD8\nldi r16, 0x81\nout 0x34, r17\n{between}\nsts 0x0060, r16");
        Assert.Equal(0, Cpu.Data[0x60]);
    }

    [Fact]
    public void ProtectionShowsItsKeyAndHoldsInterrupts()
    {
        test.Load(TwoPortInterrupts + "\nldi r17, 0x9D\nsei\nout 0x34, r17\nin r20, 0x34\nnop\nnop\nnop\nnop\nportA: rjmp portA\nportC: rjmp portC");
        Chip.Pin("PC2").SetExternal(true);
        Chip.Pin("PA2").SetExternal(true);
        test.Until(() => 0x200 / 4 < Cpu.PC && 0 != (Cpu.SREG & 0x80));
        Chip.Pin("PA2").SetExternal(false);
        test.Until(() => 0 != Cpu.Data[0x111]);
        Assert.Equal(2, Cpu.GeneralRegisters[20]);
        // The key, IN, and three NOPs ran first; the return address is that of the fourth NOP.
        int returnWord = Cpu.Data[Cpu.SP + 2] | Cpu.Data[Cpu.SP + 1] << 8;
        Assert.Equal(0x0000, Cpu.ProgramWord(returnWord)); // a NOP
        Assert.Equal(0xCFFF, Cpu.ProgramWord(returnWord + 1)); // PORTA's handler follows it
    }

    [Fact]
    public void ResetFlagsKeepTheCausesUntilCleared()
    {
        test.Load("ldi r17, 0xD8\nldi r16, 1\nlds r20, 0x0040\nout 0x34, r17\nsts 0x0041, r16\nloop: rjmp loop");
        test.Steps(3);
        Assert.Equal(0x01, Cpu.GeneralRegisters[20]); // power-on
        Cpu.Data[0x2900] = 0x77;
        test.Steps(2);
        Assert.Equal((0, 0x11), (Cpu.PC, Cpu.Data[0x40])); // and software
        Assert.Equal(0x77, Cpu.Data[0x2900]);
        Assert.Equal(0x11, Cpu.Data[0x61]); // MCLKCTRLB is 6 again
        long start = Cpu.Cycles;
        test.Until(() => 0 != Cpu.PC);
        Assert.InRange((Cpu.Cycles - start) / Chip.Clock.Frequency, 200e-6, 202e-6);
        test.Load("ldi r16, 0x11\nsts 0x0040, r16", powerOn: false);
        test.Steps(2);
        Assert.Equal(0, Cpu.Data[0x40]);
    }

    [Fact]
    public void ResetPinNeedsItsFuse()
    {
        test.Load("inc r20\nloop: rjmp loop");
        test.Steps(5);
        Chip.HoldResetPin(true);
        Assert.False(Chip.HeldInReset); // an I/O pin, from the factory
        Chip.HoldResetPin(false);
        var enabled = new Atmega4809(new XtFuses { Syscfg0 = 0xCC });
        enabled.PowerOn();
        enabled.HoldResetPin(true);
        Assert.True(enabled.HeldInReset);
        enabled.HoldResetPin(false);
        Assert.Equal(0x05, enabled.Cpu.Data[0x40]);
    }

    [Fact]
    public void EepromChangesOnlyTheLoadedBytes()
    {
        Cpu.Poke(0x1405, 0x11);
        Cpu.Poke(0x1406, 0x22);
        test.Load("""
            ldi r16, 0x5A
            sts 0x1405, r16
            ldi r17, 0x9D
            ldi r18, 3
            out 0x34, r17
            sts 0x1000, r18
            lds r19, 0x1002
            wait: lds r20, 0x1002
            sbrc r20, 1
            rjmp wait
            lds r21, 0x1405
            lds r22, 0x1406
            loop: rjmp loop
            """);
        test.Steps(6);
        double start = Chip.TimeSeconds;
        test.Until(() => 0 != Cpu.GeneralRegisters[22]);
        Assert.Equal(2, Cpu.GeneralRegisters[19]);
        Assert.Equal((0x5A, 0x22), (Cpu.GeneralRegisters[21], Cpu.GeneralRegisters[22]));
        Assert.InRange(Chip.TimeSeconds - start, 0.0040, 0.0041);
    }

    [Fact]
    public void BootCodeWritesTheApplicationSection()
    {
        const string program = """
            ldi r30, 0x00
            ldi r31, 0x42
            ldi r16, 0x34
            st Z+, r16
            ldi r17, 0x9D
            ldi r18, 3
            out 0x34, r17
            sts 0x1000, r18
            lds r19, 0x1002
            loop: rjmp loop
            """;
        var boot = new XtTestChip(new XtFuses { Bootend = 1 });
        boot.Load(program);
        boot.Steps(8);
        double start = boot.Chip.TimeSeconds;
        boot.Steps(3);
        Assert.InRange(boot.Chip.TimeSeconds - start, 0.0040, 0.0041); // the CPU stood still
        Assert.Equal(0x34, boot.Cpu.ReadProgramByte(0x200));
        Assert.Equal(0xFF, boot.Cpu.ReadProgramByte(0x201));

        test.Load(program); // with BOOTEND 0, all of the flash is the boot section
        test.Steps(10);
        Assert.Equal(4, Cpu.GeneralRegisters[19]);
        Assert.Equal(0xFF, Cpu.ReadProgramByte(0x200));
    }

    [Fact]
    public void PowerDownWakesByAPinAfterTheOscillatorStarts()
    {
        test.Load(TwoPortInterrupts + """

            ldi r17, 0xD8
            ldi r16, 0
            out 0x34, r17
            sts 0x0061, r16
            ldi r16, 5
            sts 0x0050, r16
            sei
            sleep
            loop: rjmp loop
            portA: rjmp portA
            portC: rjmp portC
            """);
        Chip.Pin("PC2").SetExternal(true);
        Chip.Pin("PA2").SetExternal(true);
        test.Until(() => Cpu.Sleeping);
        Chip.RunMilliseconds(1);
        Assert.True(Cpu.Sleeping);
        double start = Chip.Clock.TimeNanos;
        Chip.Pin("PA2").SetExternal(false);
        test.Until(() => 12 == Cpu.PC);
        Assert.InRange(Chip.Clock.TimeNanos - start, 12_000, 12_600);
    }
}
