// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Arm;

namespace UBoardSim.Tests;

/// <summary>A bus for core tests: 256 KB of RAM at 0x20000000, a character output register at 0x40000000, an exit
/// register at 0x40000004, and a word log at 0x40000008.</summary>
internal sealed class ArmTestBus : IArmBus
{
    public const uint RamBase = 0x2000_0000;
    public readonly byte[] Ram = new byte[256 * 1024];
    public readonly StringBuilder Output = new();
    public readonly List<uint> Log = [];
    public uint? ExitCode;

    int Offset(uint address, int size, bool write)
    {
        uint offset = address - RamBase;
        if ((uint)Ram.Length - size < offset) throw new ArmBusException(address, write);
        return (int)offset;
    }

    public byte Read8(uint address) => Ram[Offset(address, 1, false)];

    public ushort Read16(uint address) => BitConverter.ToUInt16(Ram, Offset(address, 2, false));

    public uint Read32(uint address) => BitConverter.ToUInt32(Ram, Offset(address, 4, false));

    public void Write8(uint address, byte value) => Ram[Offset(address, 1, true)] = value;

    public void Write16(uint address, ushort value) => BitConverter.GetBytes(value).CopyTo(Ram, Offset(address, 2, true));

    public void Write32(uint address, uint value)
    {
        switch (address)
        {
            case 0x4000_0000: Output.Append((char)value); return;
            case 0x4000_0004: ExitCode = value; return;
            case 0x4000_0008: Log.Add(value); return;
        }
        BitConverter.GetBytes(value).CopyTo(Ram, Offset(address, 4, true));
    }
}

/// <summary>
/// The Cortex-M0+ core: the programs in tests/ArmPrograms (built by tools/build_arm_programs.sh), a C program whose
/// output must equal the build computer's and an assembly program of flags, byte operations, and exceptions, and
/// checks of single features.
/// </summary>
public class CortexM0PlusTests
{
    static (CortexM0Plus Core, ArmTestBus Bus) Load(string name)
    {
        var bus = new ArmTestBus();
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ArmPrograms", name + ".bin")).CopyTo(bus.Ram, 0);
        var core = new CortexM0Plus(bus);
        core.Reset(ArmTestBus.RamBase);
        return (core, bus);
    }

    static void Run(CortexM0Plus core, ArmTestBus bus, ulong cycleLimit)
    {
        while (null == bus.ExitCode && cycleLimit > core.Cycles && !core.LockedUp)
            if (0 == core.SkipSleep(1000)) core.Step();
        Assert.False(core.LockedUp, $"locked up at 0x{core.Pc:X8}");
        Assert.Equal(0u, bus.ExitCode);
    }

    [Fact(DisplayName = "Cortex-M0+: a C program's arithmetic, calls, loops, and SysTick, SVC, and PendSV give the build computer's output")]
    public void CoreTestProgram()
    {
        var (core, bus) = Load("core_test");
        Run(core, bus, 200_000_000);
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ArmPrograms", "core_test.expected"));
        Assert.Equal(expected, bus.Output.ToString());
    }

    [Fact(DisplayName = "Cortex-M0+: flags, shifts, byte operations, NVIC preemption, PRIMASK, faults, SVC, WFE, and SysTick log the expected words")]
    public void SystemTestProgram()
    {
        var (core, bus) = Load("system_test");
        Run(core, bus, 1_000_000);
        uint[] expected = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "ArmPrograms", "system_test.expected"))
            .Where(line => 0 < line.Length).Select(line => Convert.ToUInt32(line, 16)).ToArray();
        Assert.Equal(expected, bus.Log.ToArray());
    }

    [Fact(DisplayName = "Cortex-M0+: WFI sleeps until an enabled interrupt line rises, then the handler runs; a fault in HardFault locks up")]
    public void SleepAndLockup()
    {
        var bus = new ArmTestBus();
        // Vectors: SP, reset at 0x20000100, HardFault at 0x20000200, IRQ5 at 0x20000300.
        bus.Write32(0x2000_0000, 0x2000_8000);
        bus.Write32(0x2000_0004, 0x2000_0101);
        bus.Write32(0x2000_000C, 0x2000_0201);
        bus.Write32(0x2000_0000 + 4 * 21, 0x2000_0301);
        // ldr r0, =0xE000E100; movs r1, #32; str r1, [r0] (ISER: IRQ5); wfi; b .
        Convert.FromHexString("02482021016030BFFEE7C04600E100E0").CopyTo(bus.Ram, 0x100);
        bus.Write16(0x2000_0300, 0xDEFF);       // udf: HardFault
        bus.Write16(0x2000_0200, 0xDEFF);       // udf in HardFault: lockup
        var core = new CortexM0Plus(bus);
        core.Reset(ArmTestBus.RamBase);
        for (int i = 0; 4 > i; ++i) core.Step();
        Assert.True(core.Sleeping);
        Assert.Equal(500, core.SkipSleep(500));
        core.SetInterruptLines(1u << 5);
        Assert.True(core.InterruptPending);
        Assert.Equal(0, core.SkipSleep(500));
        core.Step();                            // wakes and takes IRQ5
        Assert.Equal(21, core.Ipsr);
        Assert.Equal(0x2000_0300u, core.Pc);
        Assert.Equal(0x2000_0108u, bus.Read32(core.Sp + 24));   // the stacked return address: the B after WFI
        core.Step();                            // UDF: HardFault
        Assert.Equal(3, core.Ipsr);
        core.Step();                            // UDF in HardFault
        Assert.True(core.LockedUp);
    }

    [Theory(DisplayName = "Cortex-M0+: SysTick's handler starts 15 cycles after the timer reaches 0, whatever instruction it interrupts, as on a Pico")]
    [InlineData("00BF")]                        // nop
    [InlineData("2368")]                        // ldr r3, [r4]
    [InlineData("2360")]                        // str r3, [r4]
    [InlineData("FFE7")]                        // b to the next instruction
    [InlineData("0FCC103C")]                    // ldm r4!, {r0-r3}; subs r4, #16
    public void SysTickEntry(string instructions)
    {
        for (uint reload = 40; 48 > reload; ++reload)
        {
            var bus = new ArmTestBus();
            bus.Write32(0x2000_0000, 0x2000_8000);
            bus.Write32(0x2000_0004, 0x2000_0101);
            bus.Write32(0x2000_003C, 0x2000_0081);
            byte[] row = Convert.FromHexString(instructions);
            for (int at = 0x100; 0x300 > at; at += row.Length) row.CopyTo(bus.Ram, at);
            var core = new CortexM0Plus(bus);
            core.Reset(ArmTestBus.RamBase);
            core.SetRegister(4, 0x2000_1000);
            core.WriteSystemRegister(0xE000_E014, reload);
            core.WriteSystemRegister(0xE000_E018, 0);
            core.WriteSystemRegister(0xE000_E010, 7);
            for (int steps = 0; 100 > steps && 0 == core.Ipsr; ++steps) core.Step();
            Assert.Equal(CortexM0Plus.ExceptionSysTick, core.Ipsr);
            Assert.Equal(15u, reload + 1 - core.ReadSystemRegister(0xE000_E018));
        }
    }
}
