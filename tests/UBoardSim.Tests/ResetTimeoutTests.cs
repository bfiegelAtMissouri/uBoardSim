// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The reset time-out after a power-on, the reset button, and a watchdog reset. Reference: ATmega328P datasheet section
/// "System Control and Reset" (the reset sources and tTOUT) and "System Clock and Clock Options" (the start-up times
/// for CKSEL3:0 = 1111 and SUT1:0 = 11: 19 CK + 65 ms in DS40002061A, which corrects the earlier 14 CK; the ATmega2560
/// datasheet gives 14 CK + 65 ms).
/// </summary>
public class ResetTimeoutTests
{
    private const int MCUSR = 0x54;
    private const byte PORF = 0x01, EXTRF = 0x02, WDRF = 0x08;

    /// <summary>Drives D13 high, then counts in r20 forever.</summary>
    private const string LedProgram = """
              sbi 0x04, 5         ; DDRB5: D13 an output
              sbi 0x05, 5         ; PORTB5: D13 high
              clr r20
        loop:
              inc r20
              rjmp loop
        """;

    /// <summary>Drives D13 high and turns on the watchdog's system reset mode with the 16 ms timeout.</summary>
    private const string WatchdogProgram = """
              sbi 0x04, 5         ; DDRB5: D13 an output
              sbi 0x05, 5         ; PORTB5: D13 high
              ldi r16, 0x18       ; WDCE | WDE
              sts 0x60, r16
              ldi r16, 0x08       ; WDE, WDP3:0 = 0: 16 ms
              sts 0x60, r16
        loop:
              rjmp loop
        """;

    /// <summary>A new Uno with <paramref name="source"/> loaded and the cycles at which D13 rises.</summary>
    private static (ArduinoUno Uno, List<long> Rises) Load(string source)
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(source);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        var rises = new List<long>();
        uno.PortB.PinChanged += (pin, high) =>
        {
            if (5 == pin && high)
            {
                rises.Add(uno.Cpu.Cycles);
            }
        };
        return (uno, rises);
    }

    [Fact(DisplayName = "Reset time-out: 19 CK + 65 ms on the ATmega328P (1,040,019 cycles at 16 MHz), 14 CK + 65 ms on the ATmega2560")]
    public void TimeoutLength()
    {
        Assert.Equal(1_040_019, new ArduinoUno().ResetTimeout);
        Assert.Equal(1_040_014, new ArduinoMega2560().ResetTimeout);
        Assert.Equal(520_019, new ArduinoFio().ResetTimeout);
    }

    [Fact(DisplayName = "Reset time-out: a new board starts its program at cycle 0, at the end of its power-on reset")]
    public void NewBoardStartsAtOnce()
    {
        var (uno, rises) = Load(LedProgram);
        Assert.False(uno.HeldInReset);
        Assert.Equal(PORF, uno.Cpu.Data[MCUSR]);
        uno.RunCycles(10);
        Assert.Single(rises);
        Assert.InRange(rises[0], 1, 10);
    }

    [Fact(DisplayName = "Reset time-out: after PowerOn, the program starts ResetTimeout cycles after cycle 0, with PORF")]
    public void PowerOnWaits()
    {
        var (uno, rises) = Load(LedProgram);
        uno.RunCycles(1000);
        rises.Clear();
        uno.PowerOn();
        Assert.Equal(0, uno.Cpu.Cycles);
        Assert.True(uno.HeldInReset);
        Assert.Equal(PORF, uno.Cpu.Data[MCUSR]);
        Assert.True(uno.ResetLine.Level); // the RESET pin pulses low and is high again
        uno.RunCycles(uno.ResetTimeout - 1);
        Assert.True(uno.HeldInReset);
        Assert.Empty(rises);
        Assert.Equal(0, uno.Cpu.Data[0x24]); // DDRB: the pins are inputs during the reset
        uno.RunCycles(11);
        Assert.False(uno.HeldInReset);
        Assert.Single(rises);
        Assert.InRange(rises[0], uno.ResetTimeout + 1, uno.ResetTimeout + 10);
    }

    [Fact(DisplayName = "Reset time-out: after the reset button, the program restarts ResetTimeout cycles later, with EXTRF")]
    public void ResetButtonWaits()
    {
        var (uno, rises) = Load(LedProgram);
        uno.RunCycles(1000);
        rises.Clear();
        long pressed = uno.Cpu.Cycles;
        uno.PressReset();
        Assert.True(uno.HeldInReset);
        Assert.Equal(PORF | EXTRF, uno.Cpu.Data[MCUSR]);
        uno.RunCycles(uno.ResetTimeout - 1);
        Assert.Empty(rises);
        uno.RunCycles(11);
        Assert.Single(rises);
        Assert.InRange(rises[0] - pressed, uno.ResetTimeout + 1, uno.ResetTimeout + 10);
    }

    [Fact(DisplayName = "Reset time-out: pressing the reset button again during the time-out starts it again")]
    public void SecondPressRestarts()
    {
        var (uno, rises) = Load(LedProgram);
        rises.Clear();
        uno.PressReset();
        uno.RunCycles(uno.ResetTimeout / 2);
        long pressed = uno.Cpu.Cycles;
        uno.PressReset();
        uno.RunCycles(uno.ResetTimeout - 1);
        Assert.True(uno.HeldInReset);
        Assert.Empty(rises);
        uno.RunCycles(11);
        Assert.Single(rises);
        Assert.InRange(rises[0] - pressed, uno.ResetTimeout + 1, uno.ResetTimeout + 10);
    }

    [Fact(DisplayName = "Reset time-out: a watchdog reset holds the chip for the time-out, and the watchdog counts from the release")]
    public void WatchdogResetWaits()
    {
        var (uno, rises) = Load(WatchdogProgram);
        int resetLineChanges = 0;
        uno.ResetLine.Changed += _ => ++resetLineChanges;
        long watchdogCycles = 16_000_000 / 128_000 * 2048; // 16 ms
        uno.RunCycles(3 * (watchdogCycles + uno.ResetTimeout));
        Assert.Equal(3, rises.Count);
        Assert.InRange(rises[1] - rises[0], watchdogCycles + uno.ResetTimeout, watchdogCycles + uno.ResetTimeout + 20);
        Assert.InRange(rises[2] - rises[1], watchdogCycles + uno.ResetTimeout, watchdogCycles + uno.ResetTimeout + 20);
        Assert.Equal(WDRF, uno.Cpu.Data[MCUSR] & WDRF);
        Assert.Equal(0, resetLineChanges); // a watchdog reset does not drive the RESET pin
    }
}
