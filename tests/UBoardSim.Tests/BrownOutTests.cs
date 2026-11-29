// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The power-on reset and the brown-out detector on the Uno. References: ATmega328P datasheet sections "System Control
/// and Reset" (power-on reset, brown-out detection, MCUSR), "Memory Programming" (the fuse bytes), and "Electrical
/// Characteristics" (BODLEVEL fuse coding, VHYST, tBOD, VPOT).
/// </summary>
public class BrownOutTests
{
    private const int MCUSR = 0x54;
    private const byte PORF = 0x01, EXTRF = 0x02, BORF = 0x04;

    /// <summary>Makes D13 an output and counts in r20 forever.</summary>
    private const string CountingProgram = """
              sbi 0x04, 5         ; DDRB5: D13 an output
              clr r20
        loop:
              inc r20
              rjmp loop
        """;

    private static ArduinoUno Load(string source, AvrFuses? fuses = null)
    {
        var uno = new ArduinoUno(fuses: fuses);
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        return uno;
    }

    [Fact(DisplayName = "Fuses: the defaults are the Uno's, with BOOTRST unprogrammed; the factory fuses differ")]
    public void FuseDefaults()
    {
        var fuses = new AvrFuses();
        Assert.Equal(0xFF, fuses.Low);
        Assert.Equal(0xDF, fuses.High);
        Assert.Equal(0xFD, fuses.Extended);
        Assert.Equal(2.7, fuses.BrownOutVolts);
        Assert.False(fuses.BootReset);
        Assert.Equal(256, fuses.BootSizeWords);
        Assert.Equal(0x3F00, fuses.BootStartWord);
        Assert.Equal([0x1E, 0x95, 0x0F], fuses.Signature);
        var factory = AvrFuses.Factory;
        Assert.Null(factory.BrownOutVolts);
        Assert.Equal(2048, factory.BootSizeWords);
        Assert.Equal(0x3800, factory.BootStartWord);
        Assert.False(factory.BootReset); // BOOTRST is unprogrammed at the factory too
    }

    [Theory(DisplayName = "Fuses: BODLEVEL2:0 selects VBOT, and BOOTSZ1:0 the boot section")]
    [InlineData(0xFF, null)]
    [InlineData(0xFE, 1.8)]
    [InlineData(0xFD, 2.7)]
    [InlineData(0xFC, 4.3)]
    [InlineData(0xFB, null)] // reserved
    public void BodLevels(int extended, double? volts)
    {
        Assert.Equal(volts, new AvrFuses { Extended = (byte)extended }.BrownOutVolts);
    }

    [Theory(DisplayName = "Fuses: BOOTSZ1:0 sizes")]
    [InlineData(0xDE, 256, 0x3F00)]
    [InlineData(0xDC, 512, 0x3E00)]
    [InlineData(0xDA, 1024, 0x3C00)]
    [InlineData(0xD8, 2048, 0x3800)]
    public void BootSizes(int high, int words, int start)
    {
        var fuses = new AvrFuses { High = (byte)high };
        Assert.Equal(words, fuses.BootSizeWords);
        Assert.Equal(start, fuses.BootStartWord);
    }

    [Fact(DisplayName = "BOD: a supply below 2.7 V holds the Uno in reset with BORF set, and the program starts again after the time-out")]
    public void BrownOutReset()
    {
        var uno = Load(CountingProgram);
        IBoard board = uno;
        uno.RunCycles(1000);
        Assert.Equal(PinDrive.Low, board.Pin("D13").Drive);
        uno.Cpu.WriteData(MCUSR, 0);
        uno.SupplyVolts = 2.6;
        uno.RunCycles(100);
        Assert.True(uno.HeldInReset);
        Assert.Equal(BORF, uno.Cpu.Data[MCUSR]);
        Assert.Equal(PinDrive.Input, board.Pin("D13").Drive);
        Assert.False(board.ResetLine.Level);
        long pc = uno.Cpu.PC;
        board.Schedule(1e-3, () => { }); // a clock event during the reset
        uno.RunMilliseconds(100);
        Assert.Equal(pc, uno.Cpu.PC); // no instructions while held
        uno.SupplyVolts = 5.0;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles - 10);
        Assert.True(uno.HeldInReset);
        uno.RunCycles(20);
        Assert.False(uno.HeldInReset);
        Assert.True(board.ResetLine.Level);
        uno.RunCycles(100);
        Assert.Equal(PinDrive.Low, board.Pin("D13").Drive);
        Assert.Equal(BORF, uno.Cpu.Data[MCUSR]);
    }

    [Fact(DisplayName = "BOD: a dip shorter than tBOD (2 µs) does not reset")]
    public void ShortDipIgnored()
    {
        var uno = Load(CountingProgram);
        uno.RunCycles(100);
        uno.SupplyVolts = 2.0;
        uno.RunCycles(20); // 1.25 µs
        uno.SupplyVolts = 5.0;
        uno.RunCycles(100);
        Assert.False(uno.HeldInReset);
        Assert.Equal(0, uno.Cpu.Data[MCUSR] & BORF);
    }

    [Fact(DisplayName = "BOD: the 50 mV hysteresis: reset below 2.675 V, released above 2.725 V")]
    public void Hysteresis()
    {
        var uno = Load(CountingProgram);
        uno.SupplyVolts = 2.68;
        uno.RunCycles(100);
        Assert.False(uno.HeldInReset);
        uno.SupplyVolts = 2.67;
        uno.RunCycles(100);
        Assert.True(uno.HeldInReset);
        uno.SupplyVolts = 2.72;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles + 100);
        Assert.True(uno.HeldInReset);
        uno.SupplyVolts = 2.73;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles + 100);
        Assert.False(uno.HeldInReset);
    }

    [Fact(DisplayName = "BOD: a dip during the time-out restarts it")]
    public void DipDuringTimeout()
    {
        var uno = Load(CountingProgram);
        uno.SupplyVolts = 2.0;
        uno.RunCycles(100);
        uno.SupplyVolts = 5.0;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles / 2);
        uno.SupplyVolts = 2.0;
        uno.RunCycles(100);
        uno.SupplyVolts = 5.0;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles - 200);
        Assert.True(uno.HeldInReset);
        uno.RunCycles(300);
        Assert.False(uno.HeldInReset);
    }

    [Theory(DisplayName = "BOD: the reset level follows BODLEVEL2:0, and BODLEVEL2:0 = 111 disables the BOD")]
    [InlineData(0xFF, 1.2, false)]
    [InlineData(0xFE, 1.7, true)]
    [InlineData(0xFE, 2.0, false)]
    [InlineData(0xFC, 4.2, true)]
    [InlineData(0xFC, 4.4, false)]
    public void LevelFromFuses(int extended, double volts, bool resets)
    {
        var uno = Load(CountingProgram, new AvrFuses { Extended = (byte)extended });
        uno.SupplyVolts = volts;
        uno.RunCycles(100);
        Assert.Equal(resets, uno.HeldInReset);
    }

    [Fact(DisplayName = "Power-on reset: below 1.0 V the chip is off; past 1.5 V PORF is set and the other flags cleared")]
    public void PowerOnReset()
    {
        var uno = Load(CountingProgram, new AvrFuses { Extended = 0xFF }); // no BOD
        uno.PressReset();
        Assert.Equal(PORF | EXTRF, uno.Cpu.Data[MCUSR]);
        uno.SupplyVolts = 0.5;
        Assert.True(uno.HeldInReset);
        uno.SupplyVolts = 1.2; // between the falling and rising thresholds
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles + 100);
        Assert.True(uno.HeldInReset);
        uno.SupplyVolts = 1.6;
        Assert.Equal(PORF, uno.Cpu.Data[MCUSR]);
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles + 100);
        Assert.False(uno.HeldInReset);
        Assert.NotEqual(0, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Power-on reset: with the BOD enabled, rising past 1.5 V sets PORF, and the BOD then holds the reset until VBOT")]
    public void PowerOnThenBrownOut()
    {
        var uno = Load(CountingProgram);
        uno.SupplyVolts = 0;
        uno.SupplyVolts = 2.0;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles + 100);
        Assert.True(uno.HeldInReset);
        Assert.Equal(PORF | BORF, uno.Cpu.Data[MCUSR]);
        uno.SupplyVolts = 5.0;
        uno.RunCycles(ArduinoUno.ResetTimeoutCycles + 100);
        Assert.False(uno.HeldInReset);
    }

    [Fact(DisplayName = "BOD: off during a sleep with BODS; a low supply resets the chip when it wakes")]
    public void BodsSleep()
    {
        var uno = Load("""
              rjmp start
              .org 0x0C           ; PCINT0
              reti
        start:
              ldi r16, 0x01
              sts 0x68, r16       ; PCICR: PCIE0
              sts 0x6B, r16       ; PCMSK0: PCINT0 (D8)
              ldi r16, 0x05
              out 0x33, r16       ; SMCR: power-down, SE
              sei
              ldi r18, 0x60
              ldi r19, 0x40
              out 0x35, r18       ; MCUCR: BODS | BODSE
              out 0x35, r19       ; MCUCR: BODS
              sleep
        idle:
              rjmp idle
        """);
        IBoard board = uno;
        board.Pin("D8").Apply(false);
        uno.RunCycles(100);
        Assert.True(uno.Cpu.Sleeping);
        uno.SupplyVolts = 2.0;
        uno.RunCycles(1000);
        Assert.False(uno.HeldInReset);
        board.Pin("D8").Apply(true); // wakes the CPU after the 60 µs start-up
        uno.RunCycles(20_000);
        Assert.True(uno.HeldInReset);
        Assert.Equal(BORF, uno.Cpu.Data[MCUSR] & BORF);
    }
}
