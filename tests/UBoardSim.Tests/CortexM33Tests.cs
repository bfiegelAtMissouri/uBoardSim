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

    /// <summary>Runs <paramref name="setup"/> instructions of <paramref name="code"/> (Thumb, as hexadecimal bytes, at
    /// 0x20000100), then returns the cycles of each of the next <paramref name="measured"/> instructions. r1 and r6
    /// point to a word at 0x20001000 that holds 0x20001011.</summary>
    static int[] StepCycles(string code, int setup, int measured, Action<CortexM33>? prepare = null, bool waitStates = false)
    {
        var testBus = new ArmTestBus();
        testBus.Write32(0x2000_0000, 0x2000_8000);
        testBus.Write32(0x2000_0004, 0x2000_0101);
        testBus.Write32(0x2000_1000, 0x2000_1011);
        Convert.FromHexString(code).CopyTo(testBus.Ram, 0x100);
        var core = new CortexM33(waitStates ? new WaitStateBus(testBus) : testBus);
        core.Reset(ArmTestBus.RamBase);
        core.SetRegister(1, 0x2000_1000);
        core.SetRegister(6, 0x2000_1000);
        prepare?.Invoke(core);
        for (int i = 0; setup > i; ++i) core.Step();
        var cycles = new int[measured];
        for (int i = 0; measured > i; ++i) cycles[i] = core.Step();
        return cycles;
    }

    /// <summary>The test bus, with 1 wait cycle for a read and 2 for a write at 0x20003000 to 0x20003FFF.</summary>
    sealed class WaitStateBus(ArmTestBus inner) : IArmBus
    {
        public byte Read8(uint address) => inner.Read8(address);
        public ushort Read16(uint address) => inner.Read16(address);
        public uint Read32(uint address) => inner.Read32(address);
        public void Write8(uint address, byte value) => inner.Write8(address, value);
        public void Write16(uint address, ushort value) => inner.Write16(address, value);
        public void Write32(uint address, uint value) => inner.Write32(address, value);
        public int AccessWaitCycles(uint address, int size, bool write) => 0x2000_3000 == (address & 0xFFFF_F000) ? (write ? 2 : 1) : 0;
    }

    // The expected cycles below are the RP2350's, measured from SRAM (tools/measurements/rp2350_timing): each
    // instruction's share of the loops there.
    [Theory(DisplayName = "Cortex-M33 timing: ALU instructions, dual-issued NOPs and branches, taken and not-taken branches, and IT")]
    [InlineData("nop; nop; nop: the second issues with the first", "00BF00BF00BF", 0, new[] { 1, 0, 1 })]
    [InlineData("adds; adds; add.w: 1 cycle each, no pairing", "0132013304F10104", 0, new[] { 1, 1, 1 })]
    [InlineData("mov; b (taken) pairs; nop after a taken branch does not", "1A46FFE700BF", 0, new[] { 1, 1, 1 })]
    [InlineData("movs; beq (taken, reads the flags movs wrote): 2", "0022FFD000BF", 0, new[] { 1, 2 })]
    [InlineData("mov; beq (taken, flags from earlier): pairs", "00222346FFD000BF", 1, new[] { 1, 1 })]
    [InlineData("movs; beq (not taken) pairs; nop after the pair's second does not", "012200D000BF00BF", 0, new[] { 1, 0, 1 })]
    [InlineData("cmp; ite (pairs); moveq; movne (skipped)", "0022002A0CBF23462B46", 1, new[] { 1, 0, 1, 1 })]
    public void AluAndBranchTiming(string description, string code, int setup, int[] expected)
    {
        int[] cycles = StepCycles(code, setup, expected.Length);
        Assert.True(expected.SequenceEqual(cycles), $"{description}: expected {string.Join(", ", expected)}, got {string.Join(", ", cycles)}");
    }

    [Theory(DisplayName = "Cortex-M33 timing: loads take 1 cycle and an early read of the result in the next cycle waits 1")]
    [InlineData("ldr r2; adds r2 (use at distance 1)", "0A680132", new[] { 1, 2 })]
    [InlineData("ldr r2; nop (pairs); adds r2: still the next cycle", "0A6800BF0132", new[] { 1, 0, 2 })]
    [InlineData("ldr r2; nop; nop; adds r2: no wait", "0A6800BF00BF0132", new[] { 1, 0, 1, 1 })]
    [InlineData("ldr r2; ldr r3, [r2] (address, across a word); ldr r4; str r4 (store data is read late)", "0A6813680C684C60", new[] { 1, 3, 1, 1 })]
    [InlineData("ldm.w 4; stm.w 4; ldrd; strd; push 4; pop 4", "91E83C0081E83C00D1E90023C1E90023F0B4F0BC", new[] { 4, 4, 2, 2, 4, 4 })]
    public void LoadStoreTiming(string description, string code, int[] expected)
    {
        int[] cycles = StepCycles(code, 0, expected.Length);
        Assert.True(expected.SequenceEqual(cycles), $"{description}: expected {string.Join(", ", expected)}, got {string.Join(", ", cycles)}");
    }

    [Fact(DisplayName = "Cortex-M33 timing: taken branches take 2 cycles, a load to PC 4, CBZ and CBNZ 2 taken and 1 not taken")]
    public void BranchTiming()
    {
        // bl f; b.w g; f: push {lr}; pop {pc}; g: cbz r2 (taken); nop; cbnz r2 (not taken); nop (pairs with it)
        Assert.Equal([2, 1, 4, 2, 2, 1, 0], StepCycles("00F002F800F002B800B500BD02B100BF02B900BF00BF", 0, 7));
        // ldr pc, [r1], the word at r1 a Thumb address
        Assert.Equal([4], StepCycles("D1F800F0", 0, 1));
    }

    [Fact(DisplayName = "Cortex-M33 timing: MULS takes 2 cycles, MUL, MLA, and UMULL 1")]
    public void MultiplyTiming() =>
        Assert.Equal([1, 2, 1, 1, 1], StepCycles("03235A4303FB04F203FB0422A4FB0523", 0, 5));

    [Theory(DisplayName = "Cortex-M33 timing: UDIV and SDIV take 1 cycle by zero, 2, or 4 + d / 4 for d the difference in significant bits")]
    [InlineData(100u, 7u, false, 5)]
    [InlineData(7u, 100u, false, 2)]
    [InlineData(0xFFFF_FFFFu, 1u, false, 11)]
    [InlineData(0xFFFF_FFFFu, 3u, false, 11)]
    [InlineData(0xFFFF_FFFFu, 0x1_0000u, false, 7)]
    [InlineData(0xFFFF_FF9Cu, 7u, true, 5)]
    [InlineData(5u, 0u, false, 1)]
    public void DivideTiming(uint dividend, uint divisor, bool signed, int expected)
    {
        string code = signed ? "93FBF4F2" : "B3FBF4F2";
        Assert.Equal([expected], StepCycles(code, 0, 1, core =>
        {
            core.SetRegister(3, dividend);
            core.SetRegister(4, divisor);
        }));
    }

    [Fact(DisplayName = "Cortex-M33 timing: a division's result read in the next cycle waits 1")]
    public void DivideResultTiming() =>
        Assert.Equal([5, 2], StepCycles("B3FBF4F20132", 0, 2, core =>
        {
            core.SetRegister(3, 100);
            core.SetRegister(4, 7);
        }));

    [Fact(DisplayName = "Cortex-M33 timing: VDIV and VSQRT issue in 1 cycle, their result arrives 15 cycles after issue, and the divider is busy 14")]
    public void FloatingPointTiming()
    {
        // Setup: CPACR full access to CP10 and CP11; s1 = 1.5, s2 = 2.25. Then vdiv s0; vmov r2, s0 (waits);
        // vsqrt s3; vsqrt s0 (waits for the divider); vadd (waits for the divider); vldr s5; vadd reading s5 (no wait).
        string code = "0B484FF470010160F7EE080AB0EE021A80EE810A10EE102AF1EEE01AB1EEE00A30EE812AD6ED002A32EE813AFEE7000088ED00E0";
        Assert.Equal([1, 15, 1, 14, 14, 1, 1], StepCycles(code, 5, 7));
    }

    [Fact(DisplayName = "Cortex-M33 timing: the bus's wait states add to a load's and a store's cycles")]
    public void WaitStateTiming() =>
        Assert.Equal([2, 3], StepCycles("0A680A60", 0, 2, core => core.SetRegister(1, 0x2000_3000), true));
}
