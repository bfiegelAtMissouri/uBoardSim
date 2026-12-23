// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Xml.Linq;
using UBoardSim.Core.Debugging;
using UBoardSim.Debug;
using UBoardSim.Esp32.C3;
using UBoardSim.RiscV;

namespace UBoardSim.Tests;

/// <summary>
/// The GDB server's protocol for the ESP32-C3: the target description with GDB's RISC-V register numbers, the 'g'
/// packet of x0 to x31 and the PC, CSRs and priv through 'p' and 'P', the core as a single thread, breakpoints,
/// EBREAK and C.EBREAK, single steps, watchpoints, memory, the watchdogs, and "monitor reset". A short program in
/// SRAM1 runs with no ROM. Reference: the GDB manual, appendices "GDB Remote Serial Protocol" and "Target
/// Descriptions"; The RISC-V Instruction Set Manual, Volume I (the ADDI, SW, LW, JAL, EBREAK, and C.EBREAK encodings).
/// </summary>
public class RiscVGdbStubTests
{
    private const uint Code = Esp32C3MemoryMap.InternalSram1Instruction,
        Data = Esp32C3MemoryMap.InternalSram1Data + 0x1_0000;

    // addi a2, a2, 1 (Code); sw a2, 0(a3) (Code + 4); lw a4, 0(a3) (Code + 8); j Code (Code + 12);
    // c.ebreak (Code + 16); ebreak (Code + 18).
    private static readonly uint[] Words = [0x0016_0613, 0x00C6_A023, 0x0006_A703, 0xFF5F_F06F];
    private static readonly byte[] Breaks = [0x02, 0x90, 0x73, 0x00, 0x10, 0x00];

    private static (Esp32C3 Chip, RiscVGdbStub Stub) Attached()
    {
        var chip = new Esp32C3();
        var target = (IRiscVDebugTarget)chip;
        var program = Words.SelectMany(BitConverter.GetBytes).Concat(Breaks).ToArray();
        for (int index = 0; program.Length > index; ++index)
        {
            Assert.True(target.DebugWrite(Code + (uint)index, program[index]));
        }
        chip.Core.Pc = Code;
        chip.Core.SetX(12, 0);
        chip.Core.SetX(13, Data);
        var stub = new RiscVGdbStub(chip, RiscVGdbStub.Esp32C3CsrNames);
        stub.Attach();
        return (chip, stub);
    }

    private static string RunToStop(Esp32C3 chip, RiscVGdbStub stub)
    {
        for (int round = 0; 1000 > round && !chip.Execution.Halted; ++round)
        {
            chip.RunRound();
        }
        Assert.True(chip.Execution.Halted);
        return stub.TakeStopReply()!;
    }

    private static string Hex32(uint value) => Convert.ToHexString(BitConverter.GetBytes(value)).ToLowerInvariant();

    private static string Csr(int number) => $"{RiscVCpu.GdbCsrBase + number:x}";

    private static string ReadDescription(RiscVGdbStub stub)
    {
        var text = new StringBuilder();
        for (int offset = 0; ; offset += 0x100)
        {
            string reply = stub.Handle($"qXfer:features:read:target.xml:{offset:x},100")!;
            Assert.True('m' == reply[0] || 'l' == reply[0]);
            text.Append(reply[1..]);
            if ('l' == reply[0])
            {
                return text.ToString();
            }
        }
    }

    [Fact(DisplayName = "RISC-V GDB: attaching halts the core, which is thread 1, and qSupported offers the target description")]
    public void Attach()
    {
        var (chip, stub) = Attached();
        Assert.True(chip.Execution.Halted);
        Assert.Equal("T02thread:1;", stub.Handle("?"));
        Assert.Equal("m1", stub.Handle("qfThreadInfo"));
        Assert.Equal("l", stub.Handle("qsThreadInfo"));
        Assert.Equal("QC1", stub.Handle("qC"));
        Assert.Equal("1", stub.Handle("qAttached"));
        Assert.Equal("OK", stub.Handle("Hg1"));
        Assert.Equal("E01", stub.Handle("Hg2"));
        Assert.Equal("E01", stub.Handle("T2"));
        Assert.Contains("qXfer:features:read+", stub.Handle("qSupported:multiprocess+;swbreak+"));
    }

    [Fact(DisplayName = "RISC-V GDB: the target description numbers x0 to x31, the PC, each CSR the core has, and priv as GDB does")]
    public void TargetDescription()
    {
        var (_, stub) = Attached();
        var target = XDocument.Parse(ReadDescription(stub)).Root!;
        Assert.Equal("riscv:rv32", target.Element("architecture")!.Value);
        var features = target.Elements("feature").ToDictionary(
            feature => (string)feature.Attribute("name")!,
            feature => feature.Elements("reg").ToDictionary(
                register => (string)register.Attribute("name")!, register => (int)register.Attribute("regnum")!));
        var cpu = features["org.gnu.gdb.riscv.cpu"];
        Assert.Equal(33, cpu.Count);
        Assert.Equal(0, cpu["zero"]);
        Assert.Equal(2, cpu["sp"]);
        Assert.Equal(31, cpu["t6"]);
        Assert.Equal(32, cpu["pc"]);
        var csrs = features["org.gnu.gdb.riscv.csr"];
        Assert.Equal(65 + 0x300, csrs["mstatus"]);
        Assert.Equal(65 + 0x341, csrs["mepc"]);
        Assert.Equal(65 + 0x7A5, csrs["tcontrol"]);
        Assert.Equal(65 + 0x3B0 + 15, csrs["pmpaddr15"]);
        Assert.Equal(65 + 0x7E2, csrs["mpccr"]);
        Assert.Equal(65 + 0x805, csrs["cpu_gpio_out"]);
        Assert.Equal(65 + 0x800, csrs["csr2048"]);
        Assert.DoesNotContain("satp", csrs.Keys);
        Assert.DoesNotContain("mcycle", csrs.Keys);
        Assert.DoesNotContain("fcsr", csrs.Keys);
        Assert.Equal(4161, features["org.gnu.gdb.riscv.virtual"]["priv"]);
        Assert.Equal("E00", stub.Handle("qXfer:features:read:other.xml:0,100"));
    }

    [Fact(DisplayName = "RISC-V GDB: 'g' holds x0 to x31 and the PC; 'p' and 'P' reach the registers, the CSRs, and priv")]
    public void Registers()
    {
        var (chip, stub) = Attached();
        string registers = stub.Handle("g")!;
        Assert.Equal(33 * 8, registers.Length);
        Assert.Equal(Hex32(Data), registers[(13 * 8)..(14 * 8)]);
        Assert.Equal(Hex32(Code), registers[(32 * 8)..]);
        Assert.Equal(Hex32(Data), stub.Handle("pd"));
        Assert.Equal("OK", stub.Handle($"Pc={Hex32(0x41)}"));
        Assert.Equal(0x41u, chip.Core.GetX(12));
        Assert.Equal("OK", stub.Handle($"P0={Hex32(7)}"));
        Assert.Equal(Hex32(0), stub.Handle("p0"));
        Assert.Equal("OK", stub.Handle($"P20={Hex32(Code + 4)}"));
        Assert.Equal(Code + 4, chip.Core.Pc);

        var replaced = new StringBuilder(registers);
        replaced.Remove(14 * 8, 8).Insert(14 * 8, Hex32(0x1234_5678));
        Assert.Equal("OK", stub.Handle("G" + replaced));
        Assert.Equal(0x1234_5678u, chip.Core.GetX(14));
        Assert.Equal(Code, chip.Core.Pc);

        Assert.Equal("OK", stub.Handle($"P{Csr(RiscVCpu.Mscratch)}={Hex32(0xCAFE)}"));
        Assert.True(chip.Core.TryReadCsr(RiscVCpu.Mscratch, out uint scratch));
        Assert.Equal(0xCAFEu, scratch);
        Assert.Equal(Hex32(0xCAFE), stub.Handle($"p{Csr(RiscVCpu.Mscratch)}"));
        Assert.Equal("E01", stub.Handle($"P{Csr(RiscVCpu.Mvendorid)}={Hex32(1)}"));
        Assert.Equal("E01", stub.Handle($"p{Csr(0x180)}"));
        Assert.Equal("E01", stub.Handle("p21"));
        Assert.Equal("03", stub.Handle($"p{RiscVGdbStub.PrivilegeRegister:x}"));
        Assert.Equal("E01", stub.Handle($"P{RiscVGdbStub.PrivilegeRegister:x}=00"));
    }

    [Fact(DisplayName = "RISC-V GDB: memory reads and writes SRAM on both buses, and refuses addresses nothing answers")]
    public void Memory()
    {
        var (_, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"M{Data:x},4:78563412"));
        Assert.Equal("78563412", stub.Handle($"m{Data:x},4"));
        uint instructionAlias = Data - Esp32C3MemoryMap.InternalSram1Data + Esp32C3MemoryMap.InternalSram1Instruction;
        Assert.Equal("78563412", stub.Handle($"m{instructionAlias:x},4"));
        Assert.Equal("OK", stub.Handle($"X{Data:x},2:}}]A"));
        Assert.Equal("7d41", stub.Handle($"m{Data:x},2"));
        Assert.Equal("13061600", stub.Handle($"m{Code:x},4"));
        Assert.Equal("E01", stub.Handle("m10000000,4"));
        Assert.Equal("E01", stub.Handle("M10000000,1:00"));
    }

    [Fact(DisplayName = "RISC-V GDB: a breakpoint halts before its instruction, and continuing runs past it")]
    public void Breakpoint()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"Z0,{Code + 4:x},4"));
        Assert.Null(stub.Handle("c"));
        Assert.Null(stub.TakeStopReply());
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip, stub));
        Assert.Equal(Code + 4, chip.Core.Pc);
        Assert.Equal(1u, chip.Core.GetX(12));
        Assert.Null(stub.Handle("vCont;c"));
        RunToStop(chip, stub);
        Assert.Equal(Code + 4, chip.Core.Pc);
        Assert.Equal(2u, chip.Core.GetX(12));
        Assert.Equal("OK", stub.Handle($"z0,{Code + 4:x},4"));
        Assert.Equal("OK", stub.Handle($"Z1,{Code + 8:x},4"));
        stub.Handle("c");
        RunToStop(chip, stub);
        Assert.Equal(Code + 8, chip.Core.Pc);
    }

    [Fact(DisplayName = "RISC-V GDB: a step runs one instruction, also through vCont and from an address")]
    public void Step()
    {
        var (chip, stub) = Attached();
        Assert.Equal("vCont;c;C;s;S", stub.Handle("vCont?"));
        stub.Handle("s");
        Assert.Equal("T05thread:1;", RunToStop(chip, stub));
        Assert.Equal(Code + 4, chip.Core.Pc);
        stub.Handle("vCont;s:1;c");
        RunToStop(chip, stub);
        Assert.Equal(Code + 8, chip.Core.Pc);
        stub.Handle("s");
        RunToStop(chip, stub);
        stub.Handle("s");
        RunToStop(chip, stub);
        Assert.Equal(Code, chip.Core.Pc);
        stub.Handle($"s{Code + 8:x}");
        RunToStop(chip, stub);
        Assert.Equal(Code + 12, chip.Core.Pc);
        Assert.Equal(HaltReason.Step, chip.Execution.Reason);
    }

    [Fact(DisplayName = "RISC-V GDB: with a debugger attached C.EBREAK and EBREAK halt with the PC at them, and resuming there halts again")]
    public void BreakInstructions()
    {
        var (chip, stub) = Attached();
        chip.Core.Pc = Code + 16;
        stub.Handle("c");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip, stub));
        Assert.Equal(Code + 16, chip.Core.Pc);
        Assert.Equal(HaltReason.BreakInstruction, chip.Execution.Reason);
        stub.Handle("c");
        RunToStop(chip, stub);
        Assert.Equal(Code + 16, chip.Core.Pc);
        stub.Handle($"c{Code + 18:x}");
        Assert.Equal("T05thread:1;swbreak:;", RunToStop(chip, stub));
        Assert.Equal(Code + 18, chip.Core.Pc);
        Assert.True(chip.Core.TryReadCsr(RiscVCpu.Mcause, out uint cause));
        Assert.Equal(0u, cause);
    }

    [Fact(DisplayName = "RISC-V GDB: write, read, and access watchpoints halt after the instruction; detaching takes the watching bus away")]
    public void Watchpoints()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"Z2,{Data:x},4"));
        stub.Handle("c");
        Assert.Equal($"T05thread:1;watch:{Data:x};", RunToStop(chip, stub));
        Assert.Equal(Code + 8, chip.Core.Pc);
        Assert.Equal("01000000", stub.Handle($"m{Data:x},4"));
        Assert.IsType<RiscVWatchingBus>(chip.Core.Bus);
        Assert.Equal("OK", stub.Handle($"z2,{Data:x},4"));
        Assert.Equal("OK", stub.Handle($"Z3,{Data + 2:x},1"));
        stub.Handle("c");
        Assert.Equal($"T05thread:1;rwatch:{Data + 2:x};", RunToStop(chip, stub));
        Assert.Equal(Code + 12, chip.Core.Pc);
        Assert.Equal(1u, chip.Core.GetX(14));
        Assert.Equal("OK", stub.Handle($"z3,{Data + 2:x},1"));
        Assert.Equal("OK", stub.Handle($"Z4,{Data:x},4"));
        stub.Handle("c");
        Assert.Equal($"T05thread:1;watch:{Data:x};", RunToStop(chip, stub));
        Assert.Equal(Code + 8, chip.Core.Pc);
        Assert.Equal("OK", stub.Handle("D"));
        chip.RunRound();
        Assert.IsNotType<RiscVWatchingBus>(chip.Core.Bus);
        Assert.False(chip.Execution.Halted);
    }

    [Fact(DisplayName = "RISC-V GDB: attaching disables the timer group and RTC watchdogs, as Espressif's OpenOCD does at a halt")]
    public void WatchdogsDisabled()
    {
        var chip = new Esp32C3();
        chip.Bus.Write32(0x6001_F064, RiscVDebugSupport.WatchdogKey);
        chip.Bus.Write32(0x6001_F048, 1u << 31 | 3u << 29);
        chip.Bus.Write32(0x6001_F064, 0);
        chip.Bus.Write32(0x6000_80A8, RiscVDebugSupport.WatchdogKey);
        chip.Bus.Write32(0x6000_8090, 1u << 31 | 3u << 28);
        chip.Bus.Write32(0x6000_80A8, 0);
        Assert.NotEqual(0u, chip.Bus.Read32(0x6001_F048));
        Assert.NotEqual(0u, chip.Bus.Read32(0x6000_8090) & (1u << 31));
        new RiscVGdbStub(chip).Attach();
        Assert.Equal(0u, chip.Bus.Read32(0x6001_F048));
        Assert.Equal(0u, chip.Bus.Read32(0x6002_0048));
        Assert.Equal(0u, chip.Bus.Read32(0x6000_8090) & (1u << 31));
    }

    [Fact(DisplayName = "RISC-V GDB: while the core is halted, the cycle counter (mpccr) goes on, and a system timer unit does unless its stall bit is set, as on a XIAO ESP32C3")]
    public void HaltedTime()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle($"P{Csr(0x7E0)}={Hex32(1)}"));
        Assert.Equal("OK", stub.Handle($"P{Csr(0x7E1)}={Hex32(1)}"));
        stub.Handle("s");
        RunToStop(chip, stub);
        string count = stub.Handle($"p{Csr(0x7E2)}")!;
        Assert.NotEqual(Hex32(0), count);
        const uint Configuration = 0x6002_3000, Latch = 0x6002_3004, Low = 0x6002_3044, UnitOn = 1u << 30, StallUnit = 1u << 28;
        uint Unit()
        {
            chip.Bus.Write32(Latch, 1u << 30);
            return chip.Bus.Read32(Low);
        }
        chip.Bus.Write32(Configuration, UnitOn);
        uint timer = Unit();
        ulong cycles = chip.Cycles;
        for (int round = 0; 50 > round; ++round) Assert.True(0 < chip.RunRound());
        Assert.True(cycles < chip.Cycles);
        Assert.NotEqual(count, stub.Handle($"p{Csr(0x7E2)}"));
        Assert.True(timer < Unit());
        chip.Bus.Write32(Configuration, UnitOn | StallUnit);
        timer = Unit();
        for (int round = 0; 50 > round; ++round) chip.RunRound();
        Assert.Equal(timer, Unit());
        Assert.Equal(Code + 4, chip.Core.Pc);
    }

    [Fact(DisplayName = "RISC-V GDB: \"monitor reset halt\" resets the chip and leaves it halted at the reset vector; detaching lets it run")]
    public void MonitorReset()
    {
        var (chip, stub) = Attached();
        Assert.Equal("OK", stub.Handle("qRcmd," + Convert.ToHexString(Encoding.ASCII.GetBytes("reset halt"))));
        Assert.Equal(1, chip.Resets);
        Assert.True(chip.Execution.Halted);
        Assert.Equal(RiscVCoreConfiguration.Esp32C3.ResetVector, chip.Core.Pc);
        Assert.Equal("", stub.Handle("qRcmd," + Convert.ToHexString(Encoding.ASCII.GetBytes("unknown"))));
        Assert.Equal("OK", stub.Handle("D"));
        Assert.False(chip.Execution.Halted);
        Assert.False(chip.Execution.Attached);
    }

    [Fact(DisplayName = "GDB server: OpenOCD's \"monitor halt\" stops the chip, and the step after \"monitor gdb_sync\" runs nothing and reports the halt")]
    public void OpenOcdMonitorCommands()
    {
        static string Command(string text) => "qRcmd," + Convert.ToHexString(Encoding.ASCII.GetBytes(text));
        var (chip, stub) = Attached();
        stub.Handle("c");
        chip.RunRound();
        Assert.False(chip.Execution.Halted);
        Assert.Equal("OK", stub.Handle(Command("halt")));
        Assert.NotNull(stub.TakeStopReply());
        uint pc = chip.Core.Pc;
        Assert.Equal("OK", stub.Handle(Command("gdb_sync")));
        Assert.Null(stub.Handle("s"));
        Assert.NotNull(stub.TakeStopReply());
        Assert.Equal(pc, chip.Core.Pc);
        Assert.Null(stub.Handle("s"));
        RunToStop(chip, stub);
        Assert.NotEqual(pc, chip.Core.Pc);
        Assert.Equal("", stub.Handle(Command("flash banks")));
    }
}
