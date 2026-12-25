// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Debugging;
using UBoardSim.Debug;
using UBoardSim.Esp32;
using UBoardSim.Xtensa;

namespace UBoardSim.Tests;

/// <summary>
/// The GDB server's protocol for the ESP32, ESP32-S2, and ESP32-S3: the 'g' packet in the order Espressif's GDB gives
/// each chip, the cores as threads, breakpoints at odd addresses, BREAK, single steps, and watchpoints. A short program
/// in the ESP32-S2's internal RAM runs with no ROM. Reference: the GDB manual, appendix "GDB Remote Serial Protocol";
/// Xtensa Instruction Set Architecture Reference Manual (the ADDI, J, S32I, and BREAK encodings).
/// </summary>
public class XtensaGdbStubTests
{
    private const uint Code = 0x4003_0000, Data = 0x3FFF_0000;

    // Code: addi a2, a2, 1 (Code); s32i a2, a3, 0 (Code + 3); j Code (Code + 6); break 1, 15 (Code + 9).
    private static readonly byte[] Program = [0x22, 0xC2, 0x01, 0x22, 0x63, 0x00, 0x86, 0xFD, 0xFF, 0xF0, 0x41, 0x00];

    private static (Esp32S2 Chip, XtensaGdbStub Stub) Attached()
    {
        var chip = new Esp32S2();
        var target = (IXtensaDebugTarget)chip;
        for (int index = 0; Program.Length > index; ++index)
        {
            Assert.True(target.DebugWrite(Code + (uint)index, Program[index]));
        }
        chip.Core.Pc = Code;
        chip.Core.SetPhysical(2, 0);
        chip.Core.SetPhysical(3, Data);
        var stub = new XtensaGdbStub(chip, XtensaGdbRegisters.Esp32S2);
        stub.Attach();
        return (chip, stub);
    }

    private static string RunToStop(Esp32S2 chip, XtensaGdbStub stub)
    {
        for (int round = 0; 1000 > round && !chip.Execution.Halted; ++round)
        {
            chip.RunRound();
        }
        Assert.True(chip.Execution.Halted);
        return stub.TakeStopReply()!;
    }

    private static string Hex32(uint value) => Convert.ToHexString(BitConverter.GetBytes(value)).ToLowerInvariant();

    private static int Index((string Name, int Size)[] layout, string name) =>
        Array.FindIndex(layout, register => name == register.Name);

    [Fact(DisplayName = "Xtensa GDB: the 'g' packet holds each chip's registers in Espressif's GDB's order, and the cores are threads")]
    public void Registers()
    {
        var (chip, stub) = Attached();
        string registers = stub.Handle("g")!;
        Assert.Equal(2 * XtensaGdbRegisters.Esp32S2.Sum(register => register.Size), registers.Length);
        Assert.Equal(Hex32(Code), registers[..8]);
        Assert.Equal(Hex32(Data), stub.Handle($"p{Index(XtensaGdbRegisters.Esp32S2, "ar3"):x}"));
        Assert.Equal("OK", stub.Handle($"P{Index(XtensaGdbRegisters.Esp32S2, "ar2"):x}={Hex32(0x41)}"));
        Assert.Equal(0x41u, chip.Core.GetA(2));
        Assert.Equal("OK", stub.Handle($"P{Index(XtensaGdbRegisters.Esp32S2, "sar"):x}={Hex32(5)}"));
        Assert.Equal(5u, chip.Core.ReadSpecial(XtensaCpu.SAR));
        Assert.Equal("m1", stub.Handle("qfThreadInfo"));
        Assert.Equal("", stub.Handle("qXfer:features:read:target.xml:0,100"));

        var s3 = new Esp32S3();
        var s3Stub = new XtensaGdbStub(s3, XtensaGdbRegisters.Esp32S3);
        s3Stub.Attach();
        Assert.Equal("m1,2", s3Stub.Handle("qfThreadInfo"));
        Assert.Equal(2 * XtensaGdbRegisters.Esp32S3.Sum(register => register.Size), s3Stub.Handle("g")!.Length);
        var esp32 = new UBoardSim.Esp32.Classic.Esp32();
        var esp32Stub = new XtensaGdbStub(esp32, XtensaGdbRegisters.Esp32);
        esp32Stub.Attach();
        Assert.Equal("m1,2", esp32Stub.Handle("qfThreadInfo"));
        Assert.Equal(2 * XtensaGdbRegisters.Esp32.Sum(register => register.Size), esp32Stub.Handle("g")!.Length);
    }

    [Fact(DisplayName = "Xtensa GDB: a breakpoint at an odd address halts before its instruction, and continuing runs past it")]
    public void Breakpoint()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"Z0,{Code + 3:x},3"));
        stub.Handle("c");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip, stub));
        Assert.Equal(Code + 3, chip.Core.Pc);
        Assert.Equal(1u, chip.Core.GetA(2));
        stub.Handle("c");
        RunToStop(chip, stub);
        Assert.Equal(Code + 3, chip.Core.Pc);
        Assert.Equal(2u, chip.Core.GetA(2));
    }

    [Fact(DisplayName = "Xtensa GDB: a step runs one instruction")]
    public void Step()
    {
        var (chip, stub) = Attached();
        stub.Handle("s");
        Assert.Equal("T05thread:1;", RunToStop(chip, stub));
        Assert.Equal(Code + 3, chip.Core.Pc);
        stub.Handle("s");
        RunToStop(chip, stub);
        stub.Handle("s");
        RunToStop(chip, stub);
        Assert.Equal(Code, chip.Core.Pc);
    }

    [Fact(DisplayName = "Xtensa GDB: with a debugger attached BREAK halts with the PC at it")]
    public void BreakInstruction()
    {
        var (chip, stub) = Attached();
        chip.Core.Pc = Code + 9;
        stub.Handle("c");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip, stub));
        Assert.Equal(Code + 9, chip.Core.Pc);
        Assert.Equal(HaltReason.BreakInstruction, chip.Execution.Reason);
    }

    [Fact(DisplayName = "Xtensa GDB: a write watchpoint halts after the store; detaching lets the core run without the watch")]
    public void Watchpoint()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"Z2,{Data:x},4"));
        stub.Handle("c");
        Assert.Equal($"T05thread:1;watch:{Data:x};", RunToStop(chip, stub));
        Assert.Equal(Code + 6, chip.Core.Pc);
        Assert.Equal("01000000", stub.Handle($"m{Data:x},4"));
        Assert.IsType<XtensaWatchingBus>(chip.Core.Bus);
        stub.Handle("D");
        chip.RunRound();
        Assert.IsNotType<XtensaWatchingBus>(chip.Core.Bus);
        Assert.False(chip.Execution.Halted);
    }

    [Fact(DisplayName = "Xtensa GDB: attaching disables the timer group and RTC watchdogs, as Espressif's OpenOCD does at a halt")]
    public void WatchdogsDisabled()
    {
        var chip = new Esp32S2();
        chip.Bus.Write32(0x3F41_F064, XtensaDebugSupport.WatchdogKey);
        chip.Bus.Write32(0x3F41_F048, 1u << 31 | 3u << 29);
        chip.Bus.Write32(0x3F41_F064, 0);
        Assert.NotEqual(0u, chip.Bus.Read32(0x3F41_F048));
        new XtensaGdbStub(chip, XtensaGdbRegisters.Esp32S2).Attach();
        Assert.Equal(0u, chip.Bus.Read32(0x3F41_F048));
        Assert.Equal(0u, chip.Bus.Read32(0x3F42_0048));
        Assert.Equal(0u, chip.Bus.Read32(0x3F40_8094) & (1u << 31));
    }

    [Fact(DisplayName = "Xtensa GDB: while the core is halted, time goes on and the core's cycle counter stands still")]
    public void HaltedTime()
    {
        var (chip, _) = Attached();
        uint ccount = chip.Core.ReadSpecial(XtensaCpu.CCOUNT);
        ulong cycles = chip.Cycles;
        Assert.True(0 < chip.RunRound());
        Assert.True(cycles < chip.Cycles);
        Assert.Equal(ccount, chip.Core.ReadSpecial(XtensaCpu.CCOUNT));
        Assert.Equal(Code, chip.Core.Pc);
    }

    [Fact(DisplayName = "Xtensa GDB: an ESP32-S3's system timer runs on while a debugger halts the cores, its stall bits set, as on a real Feather")]
    public void SystemTimerOnHalt()
    {
        var chip = new Esp32S3();
        new XtensaGdbStub(chip, XtensaGdbRegisters.Esp32S3).Attach();
        Assert.True(chip.Execution.Halted);
        const uint Configuration = 0x6002_3000, Latch = 0x6002_3004, Low = 0x6002_3044;
        uint Unit()
        {
            chip.Bus.Write32(Latch, 1u << 30);
            return chip.Bus.Read32(Low);
        }
        chip.Bus.Write32(Configuration, 0xFF80_0000);
        uint before = Unit();
        for (int round = 0; 50 > round; ++round) Assert.True(0 < chip.RunRound());
        Assert.True(before < Unit());
    }
}
