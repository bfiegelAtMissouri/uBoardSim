// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Cpu;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ATmega2560's external memory interface on the Mega, with a static RAM on the bus. Reference: ATmega2560
/// datasheet sections "SRAM Data Memory" (data memory access times) and "External Memory Interface" (XMCRA, XMCRB, the
/// sector limits, the wait states, the bus keeper, and releasing port C pins).
/// </summary>
public class ExternalMemoryTests
{
    private const int XMCRA = 0x74, XMCRB = 0x75;
    private const int PINA = 0x20, DDRA = 0x21, PINC = 0x26, DDRC = 0x27, PORTC = 0x28, PING = 0x32;

    /// <summary>A Mega with <paramref name="source"/> loaded and a static RAM with <paramref name="addressLines"/>
    /// address lines on the bus.</summary>
    private static (ArduinoMega2560 Mega, StaticRam Ram) Load(string source, int addressLines = 15)
    {
        var mega = new ArduinoMega2560();
        var result = AvrAssembler.Assemble(source, ArduinoMega2560.FlashBytes);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        mega.LoadProgram(result.ToBinary());
        var ram = new StaticRam(addressLines);
        mega.ExternalMemory!.Memory = ram;
        return (mega, ram);
    }

    private static void RunToBreak(ArduinoMega2560 mega)
    {
        long end = mega.Cpu.Cycles + 100_000;
        while (TestUtilities.BreakOpcode != mega.Cpu.ProgramWord(mega.Cpu.PC) && mega.Cpu.Cycles < end)
        {
            mega.Step();
        }
        Assert.Equal(TestUtilities.BreakOpcode, mega.Cpu.ProgramWord(mega.Cpu.PC));
    }

    /// <summary>Runs to the next BREAK, steps over it, and returns the cycles of the instruction after it.</summary>
    private static long CyclesOfNext(ArduinoMega2560 mega)
    {
        RunToBreak(mega);
        ++mega.Cpu.PC;
        long before = mega.Cpu.Cycles;
        mega.Step();
        return mega.Cpu.Cycles - before;
    }

    [Fact(DisplayName = "External memory: with SRE clear, data space above 0x21FF is not mapped and the pins are the ports'")]
    public void DisabledByDefault()
    {
        var (mega, ram) = Load("""
              ldi r16, 0x5A
              sts 0x2200, r16
              lds r17, 0x2200
              ldi r18, 0xFF
              out 0x01, r18       ; DDRA: port A outputs
              break
            """);
        RunToBreak(mega);
        Assert.False(mega.ExternalMemory!.Enabled);
        Assert.Equal(0, mega.Cpu.Data[17]);
        Assert.Equal(0, ram.Contents[0x2200]);
        Assert.Equal(PinState.Low, mega.PortA.GetPinState(0)); // DDRA rules the pins
    }

    [Fact(DisplayName = "External memory: with SRE set, LDS, STS, LD, and ST above 0x21FF reach the RAM, at the address its lines see")]
    public void ReadsAndWritesRam()
    {
        var (mega, ram) = Load("""
              ldi r16, 0x80
              sts 0x74, r16       ; XMCRA: SRE
              ldi r16, 0x11
              sts 0x2200, r16
              ldi r16, 0x22
              ldi r26, 0xFF
              ldi r27, 0xFF       ; X = 0xFFFF
              st X, r16
              lds r20, 0x2200
              ld r21, X
              lds r22, 0x7FFF     ; A15 is not on a 32 KB RAM: 0x7FFF and 0xFFFF are the same byte
              ldi r16, 0x33
              sts 0x2000, r16     ; internal SRAM
              break
            """);
        RunToBreak(mega);
        Assert.Equal(0x11, ram.Contents[0x2200]);
        Assert.Equal(0x22, ram.Contents[0x7FFF]);
        Assert.Equal(0x11, mega.Cpu.Data[20]);
        Assert.Equal(0x22, mega.Cpu.Data[21]);
        Assert.Equal(0x22, mega.Cpu.Data[22]);
        Assert.Equal(0x33, mega.Cpu.Data[0x2000]);
        Assert.Equal(0, ram.Contents[0x2000]);
    }

    [Theory(DisplayName = "External memory: an access takes 1 cycle more, and 2, 3, or 4 more with 1, 2, or 3 wait states")]
    [InlineData(0x80, 1)] // SRL = 000: one sector, SRW11:10 = 00
    [InlineData(0x84, 2)] // SRW11:10 = 01
    [InlineData(0x88, 3)] // SRW11:10 = 10
    [InlineData(0x8C, 4)] // SRW11:10 = 11
    public void AccessCycles(int xmcra, int extra)
    {
        var (mega, _) = Load($"""
              ldi r16, {xmcra}
              sts 0x74, r16
              ldi r26, 0x00
              ldi r27, 0x30       ; X = 0x3000
              break
              sts 0x3000, r16
              break
              lds r17, 0x3000
              break
              st X, r16
              break
              ld r17, X
              break
              sts 0x2000, r16     ; internal: no extra cycles
              break
            """);
        Assert.Equal(2 + extra, CyclesOfNext(mega));
        Assert.Equal(2 + extra, CyclesOfNext(mega));
        Assert.Equal(2 + extra, CyclesOfNext(mega));
        Assert.Equal(2 + extra, CyclesOfNext(mega));
        Assert.Equal(2, CyclesOfNext(mega));
    }

    [Fact(DisplayName = "External memory: SRL2:0 = 100 splits the space at 0x8000; the lower sector uses SRW01:00, the upper SRW11:10")]
    public void Sectors()
    {
        var (mega, _) = Load("""
              ldi r16, 0xCD       ; SRE, SRL = 100, SRW11:10 = 11, SRW01:00 = 01
              sts 0x74, r16
              break
              sts 0x7FFF, r16     ; lower sector: 1 wait state
              break
              sts 0x8000, r16     ; upper sector: 3 wait states
              break
            """);
        Assert.Equal(2 + 2, CyclesOfNext(mega));
        Assert.Equal(2 + 4, CyclesOfNext(mega));
        Assert.Equal(1, mega.ExternalMemory!.WaitStates(0x2200));
        Assert.Equal(3, mega.ExternalMemory.WaitStates(0xFFFF));
    }

    [Theory(DisplayName = "External memory: SRL2:0 = 000 and 001 make one sector with SRW11:10's wait states")]
    [InlineData(0x80 | 0x00 | 0x08 | 0x01)]
    [InlineData(0x80 | 0x10 | 0x08 | 0x01)]
    public void OneSector(int xmcra)
    {
        var mega = new ArduinoMega2560();
        mega.Cpu.WriteData(XMCRA, (byte)xmcra);
        Assert.Equal(2, mega.ExternalMemory!.WaitStates(0x2200));
        Assert.Equal(2, mega.ExternalMemory.WaitStates(0xFFFF));
    }

    [Theory(DisplayName = "External memory: a stack in external memory adds 1 cycle per PUSH and POP, and 3 (or 5 with a wait state) per CALL, RET, and interrupt")]
    [InlineData(0x80, 1, 3)]
    [InlineData(0x84, 2, 5)]
    public void ExternalStack(int xmcra, int byteExtra, int returnExtra)
    {
        var (mega, ram) = Load($"""
              ldi r16, {xmcra}
              sts 0x74, r16
              ldi r16, 0xFF
              out 0x3D, r16       ; SPL
              out 0x3E, r16       ; SPH: SP = 0xFFFF, in external memory
              ldi r17, 0xA5
              break
              push r17
              break
              pop r18
              break
              call sub
              break
        sub:
              break
              ret
        """, addressLines: 16);
        Assert.Equal(2 + byteExtra, CyclesOfNext(mega)); // PUSH
        Assert.Equal(0xA5, ram.Contents[0xFFFF]);
        Assert.Equal(2 + byteExtra, CyclesOfNext(mega)); // POP
        Assert.Equal(0xA5, mega.Cpu.Data[18]);
        Assert.Equal(5 + returnExtra, CyclesOfNext(mega)); // CALL with a 3-byte return address
        Assert.Equal(5 + returnExtra, CyclesOfNext(mega)); // RET
        long before = mega.Cpu.Cycles;
        AvrInterrupt.Raise(mega.Cpu, 0x02);
        Assert.Equal(5 + returnExtra, mega.Cpu.Cycles - before);
    }

    [Fact(DisplayName = "External memory: SRE takes port A, port C, and PG2:0 whatever DDRx holds, with WR and RD high and ALE low")]
    public void PinsTakenOver()
    {
        var (mega, _) = Load("""
              ldi r16, 0xFF
              out 0x01, r16       ; DDRA: outputs, which SRE overrides
              ldi r16, 0x80
              sts 0x74, r16
              break
            """);
        RunToBreak(mega);
        Assert.Equal(PinState.Input, mega.PortA.GetPinState(0));
        Assert.Equal(PinState.Low, mega.PortC.GetPinState(7));
        var portG = mega.Port('G');
        Assert.Equal(PinState.High, portG.GetPinState(0)); // WR
        Assert.Equal(PinState.High, portG.GetPinState(1)); // RD
        Assert.Equal(PinState.Low, portG.GetPinState(2)); // ALE
        Assert.Equal(PinState.Input, portG.GetPinState(3)); // not part of the interface
    }

    [Fact(DisplayName = "External memory: a write drives A15:8, the low address on AD7:0 with an ALE pulse, then the data with a WR pulse")]
    public void WriteOnPins()
    {
        var (mega, _) = Load("""
              ldi r16, 0x80
              sts 0x74, r16       ; XMCRA: SRE
              ldi r16, 0x80
              sts 0x75, r16       ; XMCRB: XMBK, the bus keeper
              ldi r16, 0x5A
              break
              sts 0xABCD, r16
              break
            """);
        RunToBreak(mega);
        var events = new List<string>();
        var portG = mega.Port('G');
        portG.PinChanged += (pin, high) =>
        {
            if (2 == pin)
            {
                events.Add($"ALE {(high ? 1 : 0)} AD {mega.Cpu.Data[PINA]:X2} A {mega.Cpu.Data[PINC]:X2}");
            }
            if (0 == pin)
            {
                events.Add($"WR {(high ? 1 : 0)} AD {mega.Cpu.Data[PINA]:X2}");
            }
        };
        ++mega.Cpu.PC;
        RunToBreak(mega);
        Assert.Equal(["ALE 1 AD CD A AB", "ALE 0 AD CD A AB", "WR 0 AD 5A", "WR 1 AD 5A"], events);
        Assert.Equal(PinState.Input, mega.PortA.GetPinState(0)); // AD7:0 released after the access
        Assert.Equal(0x5A, mega.Cpu.Data[PINA]); // the bus keeper holds the data
        Assert.Equal(0xAB, mega.Cpu.Data[PINC]); // A15:8 keep the address
    }

    [Fact(DisplayName = "External memory: a read pulses RD while the memory drives AD7:0")]
    public void ReadOnPins()
    {
        var (mega, ram) = Load("""
              ldi r16, 0x80
              sts 0x74, r16
              break
              lds r17, 0x3456
              break
            """);
        ram.Contents[0x3456] = 0xC3;
        RunToBreak(mega);
        var events = new List<string>();
        mega.Port('G').PinChanged += (pin, high) =>
        {
            if (1 == pin)
            {
                events.Add($"RD {(high ? 1 : 0)} AD {mega.Cpu.Data[PINA]:X2}");
            }
        };
        ++mega.Cpu.PC;
        RunToBreak(mega);
        Assert.Equal("RD 1 AD C3", events[^1]);
        Assert.StartsWith("RD 0", events[0]);
        Assert.Equal(0xC3, mega.Cpu.Data[17]);
    }

    [Fact(DisplayName = "External memory: XMM2:0 = 001 releases PC7, and a 64 KB RAM then sees the port's PC7 level as A15")]
    public void ReleasedPinUsesPortLevel()
    {
        var (mega, ram) = Load("""
              ldi r16, 0x80
              sts 0x74, r16       ; SRE
              ldi r16, 0x01
              sts 0x75, r16       ; XMM = 001: PC7 is a port pin
              sbi 0x07, 7         ; DDRC7: an output, low
              ldi r16, 0x77
              sts 0x8100, r16     ; A15 = PC7 = 0: RAM address 0x0100
              sbi 0x08, 7         ; PORTC7 high
              ldi r16, 0x88
              sts 0x2300, r16     ; A15 = PC7 = 1: RAM address 0xA300
              break
            """, addressLines: 16);
        RunToBreak(mega);
        Assert.Equal(7, mega.ExternalMemory!.HighAddressBits);
        Assert.Equal(0x77, ram.Contents[0x0100]);
        Assert.Equal(0, ram.Contents[0x8100]);
        Assert.Equal(0x88, ram.Contents[0xA300]);
        Assert.Equal(0, ram.Contents[0x2300]);
        Assert.Equal(PinState.High, mega.PortC.GetPinState(7)); // still the port's
    }

    [Theory(DisplayName = "External memory: with no memory on the bus, a read gets the bus keeper's low address, the pull-ups' 0xFF, or a floating 0")]
    [InlineData(0x80, 0x00, 0x56)] // XMBK: the low address byte the interface drove
    [InlineData(0x00, 0xFF, 0xFF)] // PORTA pull-ups
    [InlineData(0x00, 0x00, 0x00)] // floating
    public void ReadWithoutMemory(int xmcrb, int porta, int expected)
    {
        var mega = new ArduinoMega2560();
        var result = AvrAssembler.Assemble($"""
              ldi r16, {porta}
              out 0x02, r16       ; PORTA: pull-ups on AD7:0
              ldi r16, {xmcrb}
              sts 0x75, r16
              ldi r16, 0x80
              sts 0x74, r16
              lds r17, 0x3456
              break
            """, ArduinoMega2560.FlashBytes);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        mega.LoadProgram(result.ToBinary());
        RunToBreak(mega);
        Assert.Equal(expected, mega.Cpu.Data[17]);
    }

    [Fact(DisplayName = "External memory: a reset clears XMCRA and XMCRB and gives the pins back to the ports")]
    public void ResetReleases()
    {
        var (mega, _) = Load("""
              ldi r16, 0x8C
              sts 0x74, r16
              ldi r16, 0x83
              sts 0x75, r16
              break
            """);
        RunToBreak(mega);
        mega.PressReset();
        Assert.Equal(0, mega.Cpu.Data[XMCRA]);
        Assert.Equal(0, mega.Cpu.Data[XMCRB]);
        Assert.False(mega.ExternalMemory!.Enabled);
        Assert.Equal(PinState.Input, mega.Port('G').GetPinState(0));
        Assert.Equal(PinState.Input, mega.PortC.GetPinState(0));
        Assert.Equal(0, mega.Cpu.Data[DDRA] | mega.Cpu.Data[DDRC] | mega.Cpu.Data[PORTC] | mega.Cpu.Data[PING] & 0x07);
    }

    [Fact(DisplayName = "External memory: XMCRB's reserved bits 6:3 read 0")]
    public void ReservedBits()
    {
        var mega = new ArduinoMega2560();
        mega.Cpu.WriteData(XMCRB, 0xFF);
        Assert.Equal(0x87, mega.Cpu.Data[XMCRB]);
    }
}
