// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;

namespace UBoardSim.Tests;

/// <summary>
/// The Cortex-M33 core: the programs in tests/ArmPrograms (built by tools/build_arm_programs.sh), the C programs whose
/// output must equal the build computer's (integer and single-precision floating point) and an assembly program of the
/// exception model, and checks of single features.
/// </summary>
public class CortexM33Tests
{
    static (CortexM33 Core, ArmTestBus Bus) Load(string name)
    {
        var bus = new ArmTestBus();
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ArmPrograms", name + ".bin")).CopyTo(bus.Ram, 0);
        var core = new CortexM33(bus);
        core.Reset(ArmTestBus.RamBase);
        return (core, bus);
    }

    static void Run(CortexM33 core, ArmTestBus bus, ulong cycleLimit)
    {
        while (null == bus.ExitCode && cycleLimit > core.Cycles && !core.LockedUp)
            if (0 == core.SkipSleep(1000)) core.Step();
        Assert.False(core.LockedUp, $"locked up at 0x{core.Pc:X8}");
        Assert.Equal(0u, bus.ExitCode);
    }

    static string Expected(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "ArmPrograms", name + ".expected"));

    [Fact(DisplayName = "Cortex-M33: a C program's arithmetic, calls, loops, and SysTick, SVC, and PendSV give the build computer's output")]
    public void CoreTestProgram()
    {
        var (core, bus) = Load("core_test_m33");
        Run(core, bus, 200_000_000);
        Assert.Equal(Expected("core_test_m33"), bus.Output.ToString());
    }

    [Fact(DisplayName = "Cortex-M33: a C program's single-precision arithmetic, conversions, and comparisons give the build computer's results")]
    public void FloatTestProgram()
    {
        var (core, bus) = Load("float_test_m33");
        Run(core, bus, 200_000_000);
        Assert.Equal(Expected("float_test_m33"), bus.Output.ToString());
    }

    [Fact(DisplayName = "Cortex-M33 with the RP2350's double-precision coprocessor: pico-sdk's canned sequences give the build computer's results")]
    public void DoubleCoprocessorProgram()
    {
        var (core, bus) = Load("dcp_test_m33");
        core.Coprocessors[4] = new UBoardSim.Rp2350.DoubleCoprocessor();
        Run(core, bus, 200_000_000);
        Assert.Equal(Expected("dcp_test_m33"), bus.Output.ToString());
    }

    [Fact(DisplayName = "Cortex-M33: faults and escalation, BASEPRI, FAULTMASK, priority grouping, IT blocks, FP frames, exclusives, and tail-chaining log the expected words")]
    public void SystemTestProgram()
    {
        var (core, bus) = Load("system_test_m33");
        Run(core, bus, 1_000_000);
        uint[] expected = Expected("system_test_m33").Split('\n')
            .Where(line => 0 < line.Length).Select(line => Convert.ToUInt32(line, 16)).ToArray();
        Assert.Equal(expected, bus.Log.ToArray());
    }

    /// <summary>A core on the test bus running <paramref name="code"/> (Thumb, as hexadecimal bytes) at 0x20000100,
    /// with the main stack at 0x20008000.</summary>
    static (CortexM33 Core, ArmTestBus Bus) Program(string code)
    {
        var bus = new ArmTestBus();
        bus.Write32(0x2000_0000, 0x2000_8000);
        bus.Write32(0x2000_0004, 0x2000_0101);
        Convert.FromHexString(code).CopyTo(bus.Ram, 0x100);
        var core = new CortexM33(bus);
        core.Reset(ArmTestBus.RamBase);
        return (core, bus);
    }

    [Fact(DisplayName = "Cortex-M33: WFI sleeps until an enabled interrupt line rises, then the handler runs; a fault in HardFault locks up")]
    public void SleepAndLockup()
    {
        // ldr r0, =0xE000E100; movs r1, #32; str r1, [r0] (ISER: IRQ5); wfi; b .
        var (core, bus) = Program("02482021016030BFFEE7C04600E100E0");
        bus.Write32(0x2000_000C, 0x2000_0201);
        bus.Write32(0x2000_0000 + 4 * 21, 0x2000_0301);
        bus.Write16(0x2000_0300, 0xDEFF);       // udf: HardFault (UsageFault is disabled)
        bus.Write16(0x2000_0200, 0xDEFF);       // udf in HardFault: lockup
        for (int i = 0; 4 > i; ++i) core.Step();
        Assert.True(core.Sleeping);
        Assert.Equal(500, core.SkipSleep(500));
        core.SetInterruptLines([1u << 5]);
        Assert.True(core.InterruptPending);
        Assert.Equal(0, core.SkipSleep(500));
        core.Step();                            // wakes and takes IRQ5
        Assert.Equal(21, core.Ipsr);
        Assert.Equal(0x2000_0300u, core.Pc);
        Assert.Equal(0x2000_0108u, bus.Read32(core.Sp + 24));   // the stacked return address: the B after WFI
        core.Step();                            // UDF: escalates to HardFault
        Assert.Equal(3, core.Ipsr);
        Assert.Equal(1u << 30, core.FaultStatus.Hard);          // FORCED
        core.Step();                            // UDF in HardFault
        Assert.True(core.LockedUp);
    }

    /// <summary>A coprocessor that records what it is given and returns fixed values.</summary>
    sealed class RecordingCoprocessor : IArmCoprocessor
    {
        public readonly List<string> Calls = [];

        public void Write(int opc1, int crn, int crm, int opc2, uint value) =>
            Calls.Add($"MCR {opc1} c{crn} c{crm} {opc2} {value:X8}");

        public uint Read(int opc1, int crn, int crm, int opc2, bool alternate)
        {
            Calls.Add($"MRC {opc1} c{crn} c{crm} {opc2}");
            return 0x1234_5678;
        }

        public void Write64(int opc1, int crm, uint low, uint high) => Calls.Add($"MCRR {opc1} c{crm} {low:X8} {high:X8}");

        public (uint Low, uint High) Read64(int opc1, int crm, bool alternate)
        {
            Calls.Add($"MRRC {opc1} c{crm}");
            return (0xAAAA_0001, 0xBBBB_0002);
        }

        public void Operate(int opc1, int crd, int crn, int crm, int opc2) => Calls.Add($"CDP {opc1} c{crd} c{crn} c{crm} {opc2}");
    }

    [Fact(DisplayName = "Cortex-M33: MCR, MRC, MCRR, MRRC, and CDP reach the chip's coprocessor once CPACR grants access; without it they fault (NOCP)")]
    public void Coprocessor()
    {
        // ldr r0, =0xE000ED88; movs r1, #0x30; str r1, [r0] (CPACR: CP2 full access);
        // movs r2, #5; mcr p2, #1, r2, c3, c4, #2; mrc p2, #0, r3, c1, c2, #3;
        // movs r4, #6; mcrr p2, #3, r2, r4, c7; mrrc p2, #2, r5, r6, c8; cdp p2, #4, c1, c2, c3, #5; b .
        var (core, _) = Program("074830210160052223EE542211EE7232062444EC372256EC285242EEA312FEE788ED00E0");
        var unit = new RecordingCoprocessor();
        core.Coprocessors[2] = unit;
        for (int i = 0; 10 > i; ++i) core.Step();
        Assert.Equal(["MCR 1 c3 c4 2 00000005", "MRC 0 c1 c2 3", "MCRR 3 c7 00000005 00000006", "MRRC 2 c8", "CDP 4 c1 c2 c3 5"],
            unit.Calls);
        Assert.Equal(0x1234_5678u, core.GetRegister(3));
        Assert.Equal(0xAAAA_0001u, core.GetRegister(5));
        Assert.Equal(0xBBBB_0002u, core.GetRegister(6));

        // Without the CPACR grant the first coprocessor instruction is a UsageFault, escalated to HardFault.
        (core, var bus) = Program("052223EE5422FEE7");
        bus.Write32(0x2000_000C, 0x2000_0201);
        core.Coprocessors[2] = unit;
        core.Step();
        core.Step();
        Assert.Equal(3, core.Ipsr);
        Assert.Equal(1u << 19, core.FaultStatus.Configurable);  // NOCP
    }
}
