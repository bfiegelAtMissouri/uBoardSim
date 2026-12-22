// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using UBoardSim.Avr;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The AVR's registers and data space: who has a register, what a write does, and what the core keeps.</summary>
public class AvrRegisterTests
{
    [Fact(DisplayName = "AVR register: it holds what is written; a second read or write of its own is an error; watchers hear each instruction's write")]
    public void Ownership()
    {
        var register = new AvrRegister(0x40);
        var heard = new List<byte>();
        register.Written += heard.Add;
        register.Write(0x5A);
        Assert.Equal(0x5A, register.Read());
        register.OnWrite(value => register.Value = (byte)(value & 0x0F));
        register.OnRead(() => (byte)(register.Value | 0x80));
        register.Write(0x33);
        Assert.Equal((0x03, 0x83), (register.Value, register.Read()));
        Assert.Equal([0x5A, 0x33], heard);
        Assert.Contains("0x40", Assert.Throws<InvalidOperationException>(() => register.OnWrite(_ => { })).Message);
        Assert.Throws<InvalidOperationException>(() => register.OnRead(() => 0));
    }

    [Fact(DisplayName = "AVR register: writing 1 clears a flag and 0 leaves it, for the flags of each peripheral in the register, and its other bits read 0")]
    public void Flags()
    {
        var register = new AvrRegister(0x35);
        register.AddFlags(0x07);
        register.AddFlags(0x20);
        register.Set(0x27);
        register.Write(0xF2);
        Assert.Equal(0x05, register.Read());
    }

    [Fact(DisplayName = "AVR data space: the core keeps R0 to R31, SP, and SREG, and RAMPZ and EIND only on a chip that has them")]
    public void CoreRegisters()
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(16, 0xA5);
        uno.Cpu.WriteData(AvrCpu.RampzAddress, 1);
        Assert.Equal((0xA5, 0, 1), (uno.Cpu.ReadData(16), uno.Io[16].Value, uno.Io[AvrCpu.RampzAddress].Value));
        var mega = new ArduinoMega2560();
        mega.Cpu.WriteData(AvrCpu.RampzAddress, 1);
        Assert.Equal((1, 0), (mega.Cpu.RampZ, mega.Io[AvrCpu.RampzAddress].Value));
        Assert.Equal(uno.Cpu.Bus.Size - 1, uno.Cpu.SP);
    }

    /// <summary><see cref="AvrCpu.Data"/> is for tools and tests: a peripheral that used it could change another's registers
    /// unseen.</summary>
    [Fact(DisplayName = "AVR peripherals use registers, not the whole data space")]
    public void PeripheralsUseRegisters()
    {
        string folder = Path.Combine(Path.GetDirectoryName(SourceFile())!, "..", "..", "src", "UBoardSim.Core", "Peripherals");
        Assert.SkipUnless(Directory.Exists(folder), "The sources are not here.");
        var offenders = Directory.GetFiles(folder, "*.cs").Where(file => File.ReadAllText(file).Contains("pu.Data[", StringComparison.Ordinal));
        Assert.Empty(offenders.Select(Path.GetFileName));
    }

    private static string SourceFile([CallerFilePath] string path = "") => path;
}
