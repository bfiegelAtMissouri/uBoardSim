// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Arm;
using UBoardSim.Core.Debugging;
using UBoardSim.Rp2040;
using UBoardSim.Rp2350;
using UBoardSim.Debug;

namespace UBoardSim.Tests;

/// <summary>
/// The GDB server's protocol for the RP2040 and RP2350: each core a thread, the M-profile target description, memory,
/// breakpoints, BKPT, single steps, watchpoints, and the flash written through its XIP window. Reference: the GDB
/// manual, appendices "GDB Remote Serial Protocol" and "Target Descriptions"; ARMv6-M Architecture Reference Manual
/// (DDI 0419E), section C1.5 (BKPT halts with the PC at the BKPT).
/// </summary>
public class ArmGdbStubTests
{
    private const uint Counter = 0x2000_0100;
    private const uint LoopAddress = 0x0C, StoreAddress = 0x0E, BranchAddress = 0x10;

    /// <summary>A boot ROM image both cores run from reset: the vector table, then
    /// 0x08 ldr r1, =Counter; 0x0A movs r0, #0; 0x0C loop: adds r0, #1; 0x0E str r0, [r1]; 0x10 b loop;
    /// 0x12 nop (or BKPT, with <paramref name="bkptAtLoop"/>, at 0x0C instead of the adds); 0x14 the literal; and
    /// 0x18 nop; 0x1A b 0x18, where <see cref="Attached"/> has core 1 wait, out of core 0's breakpoints.</summary>
    private static byte[] Rom(bool bkptAtLoop = false)
    {
        var rom = new byte[0x1C];
        BitConverter.TryWriteBytes(rom.AsSpan(0), 0x2000_1000u);
        BitConverter.TryWriteBytes(rom.AsSpan(4), 0x0000_0009u);
        ushort[] code = [0x4902, 0x2000, bkptAtLoop ? (ushort)0xBE00 : (ushort)0x3001, 0x6008, 0xE7FC, 0xBF00];
        for (int index = 0; code.Length > index; ++index)
        {
            BitConverter.TryWriteBytes(rom.AsSpan(8 + 2 * index), code[index]);
        }
        BitConverter.TryWriteBytes(rom.AsSpan(0x14), Counter);
        BitConverter.TryWriteBytes(rom.AsSpan(0x18), 0xE7FD_BF00u);
        return rom;
    }

    private static (Rp2040Chip Chip, ArmGdbStub Stub) Attached(bool bkptAtLoop = false)
    {
        var chip = new Rp2040Chip();
        chip.LoadRom(Rom(bkptAtLoop));
        chip.Cores[1].SetRegister(15, 0x18);
        var stub = new ArmGdbStub(chip);
        stub.Attach();
        return (chip, stub);
    }

    /// <summary>Runs rounds until the chip halts; returns the stop reply.</summary>
    private static string RunToStop(Func<ulong> runRound, ArmGdbStub stub, CoreExecutionControl execution)
    {
        for (int round = 0; 1000 > round && !execution.Halted; ++round)
        {
            runRound();
        }
        Assert.True(execution.Halted);
        return stub.TakeStopReply()!;
    }

    private static string Hex32(uint value) => Convert.ToHexString(BitConverter.GetBytes(value)).ToLowerInvariant();

    [Fact(DisplayName = "ARM GDB: attaching halts both cores; the cores are threads 1 and 2")]
    public void AttachHalts()
    {
        var (chip, stub) = Attached();
        Assert.True(chip.Execution.Halted);
        uint pc0 = chip.Cores[0].Pc, pc1 = chip.Cores[1].Pc;
        ulong cycles = chip.Cores[0].Cycles;
        ulong time = chip.TimePicoseconds;
        Assert.True(0 < chip.RunRound());
        Assert.True(time < chip.TimePicoseconds);
        Assert.Equal(pc0, chip.Cores[0].Pc);
        Assert.Equal(pc1, chip.Cores[1].Pc);
        Assert.Equal(cycles, chip.Cores[0].Cycles);
        Assert.Equal("T02thread:1;", stub.Handle("?"));
        Assert.Equal("m1,2", stub.Handle("qfThreadInfo"));
        Assert.Equal("l", stub.Handle("qsThreadInfo"));
        Assert.Equal("OK", stub.Handle("T2"));
        Assert.Equal("E01", stub.Handle("T3"));
        Assert.Equal(Convert.ToHexString(Encoding.ASCII.GetBytes("core 1")), stub.Handle("qThreadExtraInfo,2"));
    }

    [Fact(DisplayName = "ARM GDB: qXfer reads the M-profile target description in pieces")]
    public void TargetDescription()
    {
        var (_, stub) = Attached();
        Assert.Contains("qXfer:features:read+", stub.Handle("qSupported:multiprocess+;xmlRegisters=arm"));
        var description = new StringBuilder();
        for (int offset = 0; ; offset += 100)
        {
            string reply = stub.Handle($"qXfer:features:read:target.xml:{offset:x},64")!;
            description.Append(reply[1..]);
            if ('l' == reply[0])
            {
                break;
            }
            Assert.Equal('m', reply[0]);
            Assert.Equal(100, reply.Length - 1); // a 0x64-byte piece
        }
        string xml = description.ToString();
        Assert.Contains("org.gnu.gdb.arm.m-profile", xml);
        Assert.Contains("<reg name=\"xpsr\" bitsize=\"32\"/>", xml);
        Assert.Equal("E00", stub.Handle("qXfer:features:read:other.xml:0,64"));
    }

    [Fact(DisplayName = "ARM GDB: registers of the selected core in GDB's order, and a register writes")]
    public void Registers()
    {
        var (chip, stub) = Attached();
        string registers = stub.Handle("g")!;
        Assert.Equal(17 * 8, registers.Length);
        Assert.Equal(Hex32(chip.Cores[0].Pc), registers.Substring(15 * 8, 8));
        Assert.Equal(Hex32(0x2000_1000), registers.Substring(13 * 8, 8));
        Assert.Equal(Hex32(chip.Cores[0].Xpsr), stub.Handle("p10"));
        Assert.Equal("OK", stub.Handle("P3=" + Hex32(0x1234_5678)));
        Assert.Equal(0x1234_5678u, chip.Cores[0].GetRegister(3));
        Assert.Equal("OK", stub.Handle("Hg2"));
        Assert.Equal("OK", stub.Handle("P3=" + Hex32(0xCAFE)));
        Assert.Equal(0xCAFEu, chip.Cores[1].GetRegister(3));
        Assert.Equal(0x1234_5678u, chip.Cores[0].GetRegister(3));
        Assert.Equal("QC2", stub.Handle("qC"));
        Assert.Equal("OK", stub.Handle("P10=" + Hex32(0xF000_0000)));
        Assert.Equal(0xF000_0000u, chip.Cores[1].Xpsr & 0xF000_0000);
        Assert.Equal("E01", stub.Handle("p11"));
    }

    [Fact(DisplayName = "ARM GDB: a breakpoint halts the chip before its instruction; continuing from it runs past it")]
    public void Breakpoint()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"Z0,{StoreAddress:x},2"));
        Assert.Null(stub.Handle("c"));
        Assert.Null(stub.TakeStopReply());
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(StoreAddress, chip.Cores[0].Pc);
        Assert.Equal(HaltReason.Breakpoint, chip.Execution.Reason);
        uint before = chip.Cores[0].GetRegister(0);
        Assert.Null(stub.Handle("vCont;c"));
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(StoreAddress, chip.Cores[0].Pc);
        Assert.Equal(before + 1, chip.Cores[0].GetRegister(0));
        Assert.Equal("OK", stub.Handle($"z0,{StoreAddress:x},2"));
        Assert.Empty(chip.Execution.Breakpoints);
    }

    [Fact(DisplayName = "ARM GDB: a step runs one instruction of the chosen core, including a step from a breakpoint")]
    public void Step()
    {
        var (chip, stub) = Attached();
        stub.Handle($"Z0,{LoopAddress:x},2");
        stub.Handle("c");
        RunToStop(chip.RunRound, stub, chip.Execution);
        stub.Handle($"z0,{LoopAddress:x},2");
        Assert.Null(stub.Handle("s"));
        Assert.Equal("T05thread:1;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(StoreAddress, chip.Cores[0].Pc);
        Assert.Equal(HaltReason.Step, chip.Execution.Reason);
        uint corePc = chip.Cores[1].Pc;
        Assert.Null(stub.Handle("vCont;s:2;c"));
        Assert.Equal("T05thread:2;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.NotEqual(corePc, chip.Cores[1].Pc);
        Assert.Equal("QC2", stub.Handle("qC"));
    }

    [Fact(DisplayName = "ARM GDB: with a debugger attached BKPT halts with the PC at it, and resuming there halts again")]
    public void BreakInstruction()
    {
        var (chip, stub) = Attached(bkptAtLoop: true);
        stub.Handle("c");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(LoopAddress, chip.Cores[0].Pc);
        Assert.Equal(HaltReason.BreakInstruction, chip.Execution.Reason);
        stub.Handle("c");
        RunToStop(chip.RunRound, stub, chip.Execution);
        Assert.Equal(LoopAddress, chip.Cores[0].Pc);
        Assert.Equal("OK", stub.Handle("Pf=" + Hex32(StoreAddress)));
        stub.Handle("c");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(LoopAddress, chip.Cores[0].Pc);
        Assert.False(chip.Cores[0].LockedUp);
    }

    [Fact(DisplayName = "ARM GDB: write, read, and access watchpoints halt after the instruction that touched the address")]
    public void Watchpoints()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"Z2,{Counter:x},4"));
        stub.Handle("c");
        Assert.Equal($"T05thread:1;watch:{Counter:x};", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(BranchAddress, chip.Cores[0].Pc);
        Assert.Equal(chip.Cores[0].GetRegister(0), BitConverter.ToUInt32(Convert.FromHexString(stub.Handle($"m{Counter:x},4")!)));
        Assert.Equal("OK", stub.Handle($"z2,{Counter:x},4"));
        Assert.False(chip.Execution.HasWatches);
        // The literal load at 0x08 has passed, so a read watch on the literal never fires; an access watch on the
        // counter does.
        Assert.Equal("OK", stub.Handle($"Z4,{Counter + 2:x},1"));
        stub.Handle("c");
        Assert.Equal($"T05thread:1;watch:{Counter + 2:x};", RunToStop(chip.RunRound, stub, chip.Execution));
        stub.Handle("D");
        Assert.False(chip.Execution.HasWatches);
        Assert.False(chip.Execution.Halted);
        Assert.True(0 < chip.RunRound());
    }

    [Fact(DisplayName = "ARM GDB: memory reads and writes SRAM, programs the flash through its XIP window, and refuses holes")]
    public void Memory()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle("M20000200,4:01020304"));
        Assert.Equal("01020304", stub.Handle("m20000200,4"));
        Assert.Equal("OK", stub.Handle("X10000010,2:ª»"));
        Assert.Equal(0xAA, chip.Flash.Data[0x10]);
        Assert.Equal(0xBB, chip.Flash.Data[0x11]);
        Assert.Equal("aabb", stub.Handle("m10000010,2"));
        Assert.Equal("E01", stub.Handle("m30000000,4"));
        Assert.Equal("00100020", stub.Handle("m0,4")); // the ROM's initial SP
    }

    [Fact(DisplayName = "RP2040: while the cores are halted, time goes on; the timer and the watchdog's countdown pause as DBGPAUSE and CTRL.PAUSE_DBG say")]
    public void Rp2040PausesForDebug()
    {
        var (chip, _) = Attached();
        chip.Resets.Write(0x00, 0); // take the timer out of reset
        Assert.Equal(7u, chip.Timer.Read(0x2C));
        chip.Watchdog.Write(0x2C, (1u << 9) | 12); // a tick every 12 clk_ref cycles
        chip.Watchdog.Write(0x04, 0x10_0000);
        chip.Watchdog.Write(0x00, 0x4600_0000); // enabled, PAUSE_DBG0 and PAUSE_DBG1
        ulong timer = chip.Timer.Time;
        uint countdown = chip.Watchdog.Read(0x00) & 0xFF_FFFF;
        chip.RunSeconds(0.01);
        Assert.Equal(timer, chip.Timer.Time);
        Assert.Equal(countdown, chip.Watchdog.Read(0x00) & 0xFF_FFFF);
        chip.Timer.Write(0x2C, 0);
        Assert.Equal(1u, chip.Timer.Read(0x2C));
        chip.Watchdog.Write(0x00, 0x4000_0000);
        chip.RunSeconds(0.01);
        Assert.True(timer < chip.Timer.Time);
        Assert.True(countdown > (chip.Watchdog.Read(0x00) & 0xFF_FFFF));
        Assert.True(chip.Execution.Halted);
    }

    [Fact(DisplayName = "RP2350: while the cores are halted, the timers pause as DBGPAUSE says and MTIME as MTIME_CTRL says")]
    public void Rp2350PausesForDebug()
    {
        var chip = new Rp2350Chip();
        chip.LoadRom(Rom());
        var stub = new ArmGdbStub(chip);
        stub.Attach();
        chip.Resets.Write(0x00, 0); // take the timers out of reset
        Assert.Equal(7u, chip.Timers[0].Read(0x2C));
        foreach (int generator in new[] { 2, 3 }) // the TICKS block's TIMER0 and TIMER1 generators
        {
            chip.Ticks.Write((uint)(12 * generator + 4), 12);
            chip.Ticks.Write((uint)(12 * generator), 1);
        }
        chip.Timers[1].Write(0x2C, 0);
        ulong time0 = chip.Timers[0].Time, time1 = chip.Timers[1].Time;
        ulong picoseconds = chip.TimePicoseconds;
        chip.RunSeconds(0.01);
        Assert.True(picoseconds + 10_000_000_000 <= chip.TimePicoseconds);
        Assert.Equal(time0, chip.Timers[0].Time);
        Assert.True(time1 < chip.Timers[1].Time);
        Assert.True(chip.Bus.Sio.TimerPausesForDebug);
    }

    [Fact(DisplayName = "ARM GDB: \"monitor reset\" resets the chip and leaves it halted; detaching lets it run")]
    public void ResetAndDetach()
    {
        var (chip, stub) = Attached();
        stub.Handle("c");
        for (int round = 0; 10 > round; ++round)
        {
            chip.RunRound();
        }
        stub.Interrupt();
        Assert.Equal("T02thread:1;", stub.TakeStopReply());
        int resets = chip.ResetCount;
        Assert.Equal("OK", stub.Handle("qRcmd," + Convert.ToHexString(Encoding.ASCII.GetBytes("reset halt"))));
        Assert.Equal(resets + 1, chip.ResetCount);
        Assert.True(chip.Execution.Halted);
        Assert.Equal(8u, chip.Cores[0].Pc);
        Assert.Equal("OK", stub.Handle("D"));
        Assert.False(chip.Execution.Attached);
        Assert.True(0 < chip.RunRound());
    }

    [Fact(DisplayName = "ARM GDB: the RP2350's Cortex-M33 cores halt at a breakpoint and step the same way")]
    public void Rp2350()
    {
        var chip = new Rp2350Chip();
        chip.LoadRom(Rom());
        var stub = new ArmGdbStub(chip);
        stub.Attach();
        Assert.Equal("OK", stub.Handle($"Z0,{StoreAddress:x},2"));
        stub.Handle("c");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(StoreAddress, chip.Cores[0].Pc);
        stub.Handle($"z0,{StoreAddress:x},2");
        stub.Handle("s");
        Assert.Equal("T05thread:1;", RunToStop(chip.RunRound, stub, chip.Execution));
        Assert.Equal(BranchAddress, chip.Cores[0].Pc);
        Assert.Equal(17 * 8, stub.Handle("g")!.Length);
    }
}
