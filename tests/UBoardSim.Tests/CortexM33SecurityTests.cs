// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapter B3 (security states, exceptions, EXC_RETURN,
// FNC_RETURN, SecureFault), B8 (attribution), and C2.4 (BLXNS, BXNS, SG, TT, VLSTM, VLLDM).

using UBoardSim.Arm;

namespace UBoardSim.Tests;

/// <summary>
/// The Cortex-M33's Security Extension, as the architecture describes it (not measured on a chip). Each test starts a core
/// in the Secure state with memory divided by the SAU: Secure RAM from 0x20000000, a Non-secure callable block at
/// 0x20002000, and Non-secure RAM from 0x20004000 to 0x20007FFF.
/// </summary>
public partial class CortexM33SecurityTests
{
    const uint SecureCode = 0x2000_0100, SecureHandlers = 0x2000_1000, Gateway = 0x2000_2000, SecureScratch = 0x2000_3000,
        SecureStack = 0x2000_3F00, NonSecureVectors = 0x2000_4000, NonSecureHandlers = 0x2000_5000, NonSecureCode = 0x2000_6000,
        NonSecureScratch = 0x2000_7000, NonSecureStack = 0x2000_7F00;

    const uint Vtor = 0xE000_ED08, Aircr = 0xE000_ED0C, Shcsr = 0xE000_ED24, Cpacr = 0xE000_ED88, Nsacr = 0xE000_ED8C,
        MpuControl = 0xE000_ED94, MpuBase = 0xE000_ED9C, MpuLimit = 0xE000_EDA0, SauControl = 0xE000_EDD0, SauRegion = 0xE000_EDD8, SauBase = 0xE000_EDDC,
        SauLimit = 0xE000_EDE0, Icsr = 0xE000_ED04, SetEnable = 0xE000_E100, Targets = 0xE000_E380, Priorities = 0xE000_E400,
        SysTickControl = 0xE000_E010, SysTickReload = 0xE000_E014, NonSecureAlias = 0x2_0000;

    const string CallNonSecure = "8447", BranchNonSecure = "7447", Return = "7047", SecureGateway = "7FE97FE9", Load = "0168", Store = "0160";

    readonly ArmTestBus bus = new();
    readonly CortexM33 core;

    static uint Handler(uint handlers, int exception) => handlers + 0x10 * (uint)exception;

    public CortexM33SecurityTests()
    {
        bus.Write32(ArmTestBus.RamBase, SecureStack);
        bus.Write32(ArmTestBus.RamBase + 4, SecureCode | 1);
        for (int exception = 2; 32 > exception; ++exception)
        {
            bus.Write32(ArmTestBus.RamBase + 4 * (uint)exception, Handler(SecureHandlers, exception) | 1);
            bus.Write32(NonSecureVectors + 4 * (uint)exception, Handler(NonSecureHandlers, exception) | 1);
            Place(Handler(SecureHandlers, exception), Return);
            Place(Handler(NonSecureHandlers, exception), Return);
        }
        core = new CortexM33(bus) { Idau = _ => new IdauAttribution(false, true, false, 0, false) };
        core.Reset(ArmTestBus.RamBase);
        AddSauRegion(0, NonSecureVectors, 0x2000_7FE0 | 1);
        AddSauRegion(1, Gateway, Gateway | 3);
        Poke(SauControl, 1);
        Poke(Vtor + NonSecureAlias, NonSecureVectors);
        core.SetRegister(1, NonSecureStack);
        Run("81F38888");                    // msr msp_ns, r1
        core.SetRegister(1, 0);
    }

    void Place(uint address, string code)
    {
        byte[] bytes = Convert.FromHexString(code);
        for (int i = 0; bytes.Length > i; ++i) bus.Write8(address + (uint)i, bytes[i]);
    }

    /// <summary>Runs one instruction, then puts the PC back.</summary>
    void Run(string instruction)
    {
        uint pc = core.Pc, scratch = core.NonSecure ? NonSecureScratch : SecureScratch;
        Place(scratch, instruction);
        core.Pc = scratch;
        core.Step();
        Assert.Equal(scratch + (uint)instruction.Length / 2, core.Pc);
        core.Pc = pc;
    }

    /// <summary>Runs one instruction at the present PC, which may go elsewhere.</summary>
    void Step(string instruction)
    {
        Place(core.Pc, instruction);
        core.Step();
    }

    void Poke(uint address, uint value)
    {
        uint r0 = core.GetRegister(0), r1 = core.GetRegister(1);
        core.SetRegister(0, address);
        core.SetRegister(1, value);
        Run(Store);
        core.SetRegister(0, r0);
        core.SetRegister(1, r1);
    }

    uint Peek(uint address) => Answer(Load, address);

    /// <summary>Runs an instruction that takes r0 and leaves its result in r1, and returns the result.</summary>
    uint Answer(string instruction, uint argument = 0)
    {
        uint r0 = core.GetRegister(0), r1 = core.GetRegister(1);
        core.SetRegister(0, argument);
        Run(instruction);
        uint value = core.GetRegister(1);
        core.SetRegister(0, r0);
        core.SetRegister(1, r1);
        return value;
    }

    void AddSauRegion(uint number, uint start, uint limit)
    {
        Poke(SauRegion, number);
        Poke(SauBase, start);
        Poke(SauLimit, limit);
    }

    /// <summary>Calls the Non-secure code with BLXNS.</summary>
    void EnterNonSecure()
    {
        core.SetRegister(0, NonSecureCode);
        Step(CallNonSecure);
        Assert.True(core.NonSecure);
        Assert.Equal(NonSecureCode, core.Pc);
    }

    void EnableFloatingPoint()
    {
        Poke(Cpacr, 0xF << 20);
        Poke(Nsacr, 0xC00);
        Poke(Cpacr + NonSecureAlias, 0xF << 20);
    }

    [Fact(DisplayName = "Cortex-M33 security: BLXNS calls a Non-secure function, whose return through FNC_RETURN comes back to the Secure state")]
    public void NonSecureCall()
    {
        EnterNonSecure();
        Assert.Equal(0xFEFF_FFFFu, core.Lr);
        Assert.Equal(NonSecureStack, core.Sp);
        Assert.Equal((SecureCode + 2) | 1, bus.Read32(SecureStack - 8));
        Assert.Equal(0u, bus.Read32(SecureStack - 4));
        Step(Return);
        Assert.False(core.NonSecure);
        Assert.Equal(SecureCode + 2, core.Pc);
        Assert.Equal(SecureStack, core.Sp);
    }

    [Fact(DisplayName = "Cortex-M33 security: SG in Non-secure callable memory enters the Secure state, and BXNS returns from it")]
    public void SecureGatewayCall()
    {
        EnterNonSecure();
        Place(Gateway, SecureGateway + BranchNonSecure);
        core.SetRegister(14, (NonSecureCode + 0x20) | 1);
        core.Pc = Gateway;
        core.Step();
        Assert.False(core.NonSecure);
        Assert.Equal(NonSecureCode + 0x20, core.Lr);
        core.Step();
        Assert.True(core.NonSecure);
        Assert.Equal(NonSecureCode + 0x20, core.Pc);
    }

    [Theory(DisplayName = "Cortex-M33 security: each forbidden crossing sets its SFSR bit and takes SecureFault")]
    [InlineData("entry to Secure memory", CortexM33.SecureInvalidEntry)]
    [InlineData("entry to a gateway without SG", CortexM33.SecureInvalidEntry)]
    [InlineData("load from Secure memory", CortexM33.SecureAttribution | CortexM33.SecureAddressValid)]
    [InlineData("Secure branch to Non-secure memory", CortexM33.SecureInvalidTransition)]
    public void SecureFaults(string crossing, uint status)
    {
        Poke(Shcsr, 1u << 19);
        switch (crossing)
        {
            case "Secure branch to Non-secure memory":
                core.Pc = NonSecureCode;
                core.Step();
                break;
            case "load from Secure memory":
                EnterNonSecure();
                core.SetRegister(0, SecureCode);
                Step(Load);
                break;
            default:
                EnterNonSecure();
                core.Pc = crossing.EndsWith("SG") ? Gateway + 8 : SecureCode;
                core.Step();
                break;
        }
        Assert.Equal(status, core.SecureFaultStatus);
        Assert.Equal(CortexM33.ExceptionSecureFault, core.Ipsr);
        Assert.False(core.NonSecure);
        if (0 != (status & CortexM33.SecureAddressValid)) Assert.Equal(SecureCode, Peek(0xE000_EDE8));
    }

    [Fact(DisplayName = "Cortex-M33 security: without its enable, a SecureFault becomes a Secure HardFault")]
    public void SecureFaultEscalates()
    {
        EnterNonSecure();
        core.SetRegister(0, SecureCode);
        Step(Load);
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.False(core.NonSecure);
        Assert.Equal(1u << 30, core.FaultStatus.Hard);
    }

    /// <summary>Enables interrupt <paramref name="number"/> and has it target the Non-secure state if asked.</summary>
    void EnableInterrupt(int number, bool forNonSecure)
    {
        if (forNonSecure) Poke(Targets, 1u << number);
        Poke(SetEnable, 1u << number);
    }

    [Fact(DisplayName = "Cortex-M33 security: a Non-secure interrupt of Secure code hides the registers, and its return restores them")]
    public void NonSecureInterruptOfSecureCode()
    {
        EnableInterrupt(5, true);
        for (int i = 0; 13 > i; ++i) core.SetRegister(i, 0x1000u + (uint)i);
        core.SetInterruptLines([1u << 5]);
        core.Step();
        Assert.True(core.NonSecure);
        Assert.Equal(21, core.Ipsr);
        Assert.Equal(Handler(NonSecureHandlers, 21), core.Pc);
        for (int i = 0; 13 > i; ++i) Assert.Equal(0u, core.GetRegister(i));
        Assert.Equal(0xFFFF_FFF8u, core.Lr);        // DCRS, S, FType, and Mode set; ES clear
        Assert.Equal(0xFEFA_125Bu, bus.Read32(SecureStack - 0x20 - 0x28));
        Assert.Equal(0x1004u, bus.Read32(SecureStack - 0x20 - 0x20));
        core.SetInterruptLines([0u]);
        core.Step();
        Assert.False(core.NonSecure);
        Assert.Equal(0, core.Ipsr);
        Assert.Equal(SecureCode, core.Pc);
        Assert.Equal(SecureStack, core.Sp);
        for (int i = 0; 13 > i; ++i) Assert.Equal(0x1000u + (uint)i, core.GetRegister(i));
    }

    [Fact(DisplayName = "Cortex-M33 security: a Secure interrupt of Non-secure code uses the Secure vector table and stack, and keeps the registers")]
    public void SecureInterruptOfNonSecureCode()
    {
        EnableInterrupt(5, false);
        EnterNonSecure();
        core.SetRegister(4, 0x1234);
        core.SetInterruptLines([1u << 5]);
        core.Step();
        Assert.False(core.NonSecure);
        Assert.Equal(Handler(SecureHandlers, 21), core.Pc);
        Assert.Equal(0xFFFF_FFB9u, core.Lr);        // S clear, ES set
        Assert.Equal(0x1234u, core.GetRegister(4));
        Assert.Equal(SecureStack - 8, core.Sp);     // the frame is on the Non-secure stack
        Assert.Equal(NonSecureCode, bus.Read32(NonSecureStack - 0x20 + 0x18));
        core.SetInterruptLines([0u]);
        core.Step();
        Assert.True(core.NonSecure);
        Assert.Equal(NonSecureCode, core.Pc);
        Assert.Equal(NonSecureStack, core.Sp);
    }

    [Theory(DisplayName = "Cortex-M33 security: a Non-secure handler's forged EXC_RETURN, or a spoiled Secure stack, takes SecureFault")]
    [InlineData(true)]
    [InlineData(false)]
    public void ForgedReturns(bool spoiledStack)
    {
        Poke(Shcsr, 1u << 19);
        EnableInterrupt(5, true);
        core.SetInterruptLines([1u << 5]);
        core.Step();
        core.SetInterruptLines([0u]);
        if (spoiledStack) bus.Write32(SecureStack - 0x48, 0);
        else core.SetRegister(14, core.Lr | 1);     // ES: says the handler was a Secure one
        core.Step();
        Assert.Equal(spoiledStack ? CortexM33.SecureInvalidSignature : CortexM33.SecureInvalidReturn, core.SecureFaultStatus);
        Assert.Equal(CortexM33.ExceptionSecureFault, core.Ipsr);
        Assert.False(core.NonSecure);
    }

    [Fact(DisplayName = "Cortex-M33 security: each state has its own stack pointers, CONTROL, PRIMASK, VTOR, and SysTick, and the Secure state reaches the others")]
    public void BankedRegisters()
    {
        Assert.Equal(NonSecureStack, Answer("EFF38881"));   // mrs r1, msp_ns
        core.SetRegister(1, 1);
        Run("81F39088");                                    // msr primask_ns, r1
        Assert.False(core.Primask);
        Poke(SysTickReload, 100);
        Poke(SysTickReload + NonSecureAlias, 200);
        EnterNonSecure();
        Assert.True(core.Primask);
        Assert.Equal(200u, Peek(SysTickReload));
        Assert.Equal(NonSecureVectors, Peek(Vtor));
        // The alias, the SAU, ITNS, and NSACR read as zero from the Non-secure state.
        foreach (uint address in new[] { Vtor + NonSecureAlias, SauControl, Targets, Nsacr }) Assert.Equal(0u, Peek(address));
        Step(Return);
        Assert.Equal(100u, Peek(SysTickReload));
        Assert.Equal(ArmTestBus.RamBase, Peek(Vtor));
        Assert.Equal(200u, Peek(SysTickReload + NonSecureAlias));
    }

    [Fact(DisplayName = "Cortex-M33 security: both SysTicks run, and each interrupts into its own state")]
    public void TwoSysTicks()
    {
        Poke(SysTickReload + NonSecureAlias, 50);
        Poke(SysTickControl + NonSecureAlias, 7);
        for (uint i = 0; 60 > i; ++i) bus.Write16(SecureCode + 2 * i, 0xBF00);
        for (int i = 0; 120 > i && 0 == core.Ipsr; ++i)
        {
            core.Step();
            if (SecureCode + 0x40 <= core.Pc && SecureHandlers > core.Pc) core.Pc = SecureCode;
        }
        Assert.Equal(CortexM33.ExceptionSysTick, core.Ipsr);
        Assert.True(core.NonSecure);
        Assert.Equal(0u, Answer("EFF31481") & 2);           // mrs r1, control: the handler uses the main stack
    }

    [Fact(DisplayName = "Cortex-M33 security: the Non-secure state sees and changes only the interrupts that target it")]
    public void InterruptTargets()
    {
        Poke(Targets, 1u << 5);
        Poke(SetEnable, 1u << 6);
        Poke(Priorities + 4, 0x0040_0000);                  // interrupt 6
        EnterNonSecure();
        Poke(SetEnable, 3u << 5);
        Assert.Equal(1u << 5, Peek(SetEnable));
        Poke(Priorities + 4, 0x0080_8000);
        Assert.Equal(0x8000u, Peek(Priorities + 4));
        Step(Return);
        Assert.Equal(3u << 5, Peek(SetEnable));
        Assert.Equal(0x0040_8000u, Peek(Priorities + 4));
    }

    [Theory(DisplayName = "Cortex-M33 security: AIRCR.PRIS puts Non-secure priorities below the Secure ones")]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void PrioritizedSecureExceptions(bool prioritize, bool preempts)
    {
        // Interrupt 5 is Secure with priority 0x40; interrupt 6 is Non-secure with 0x20, which PRIS makes 0x90.
        Poke(Targets, 1u << 6);
        Poke(SetEnable, 3u << 5);
        Poke(Priorities + 4, 0x0020_4000);
        Poke(Aircr, 0x05FA_0000 | (prioritize ? 1u << 14 : 0));
        core.SetInterruptLines([1u << 5]);
        core.Step();
        Assert.Equal(21, core.Ipsr);
        Place(core.Pc, "00BF");
        core.SetInterruptLines([3u << 5]);
        core.Step();
        Assert.Equal(preempts ? 22 : 21, core.Ipsr);
        Assert.Equal(preempts, core.NonSecure);
    }

    [Theory(DisplayName = "Cortex-M33 security: a Non-secure undefined instruction becomes the HardFault of the state that AIRCR.BFHFNMINS selects")]
    [InlineData(false)]
    [InlineData(true)]
    public void HardFaultTarget(bool toNonSecure)
    {
        Poke(Aircr, 0x05FA_0000 | (toNonSecure ? 1u << 13 : 0));
        EnterNonSecure();
        Step("00DE");
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal(toNonSecure, core.NonSecure);
    }

    [Fact(DisplayName = "Cortex-M33 security: the Non-secure state uses the FPU only with NSACR's leave")]
    public void NonSecureFloatingPoint()
    {
        Poke(Cpacr, 0xF << 20);
        Poke(Cpacr + NonSecureAlias, 0xF << 20);
        EnterNonSecure();
        Step("00EE101A");                                   // vmov s0, r1
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal(CortexM33.FaultNoCoprocessor, core.FaultStatus.Configurable);
    }

    [Fact(DisplayName = "Cortex-M33 security: the Secure floating-point registers go where VLSTM said when the Non-secure state uses the FPU, and VLLDM brings them back")]
    public void SecureFloatingPointAroundCall()
    {
        const uint area = SecureStack - 0x100;
        EnableFloatingPoint();
        core.SetRegister(0, area);
        Run("20EC000A");                                    // vlstm r0: no context yet, so nothing
        Assert.Equal(0u, bus.Read32(area));
        core.SetRegister(1, 0x3F80_0000);
        Run("00EE101A");                                    // vmov s0, r1
        Assert.Equal(0xCu, core.Control);
        Poke(FloatingPointContextControl, Peek(FloatingPointContextControl) | 1u << 26);     // TS
        Run("20EC000A");
        Assert.Equal(0u, bus.Read32(area));                 // only reserved so far
        Assert.Equal(8u, core.Control);
        EnterNonSecure();
        Assert.Equal(0u, core.Control);
        Step("00EE901A");                                   // vmov s1, r1 stores and clears them first
        Assert.Equal(0x3F80_0000u, bus.Read32(area));
        Assert.Equal(0u, core.GetSingle(0));
        Assert.Equal(4u, core.Control);                     // SFPA is not the Non-secure state's to see
        Step(Return);
        core.SetRegister(0, area);
        Run("30EC000A");                                    // vlldm r0
        Assert.Equal(0x3F80_0000u, core.GetSingle(0));
        Assert.Equal(0xCu, core.Control);
    }

    [Fact(DisplayName = "Cortex-M33 security: TT gives the SAU's region and, for the Non-secure state, only the MPU's answer")]
    public void TestTarget()
    {
        const string test = "40E800F1", testAlternate = "40E880F1";
        const uint readable = 1u << 18, writable = 1u << 19, nonSecureReadable = 1u << 20, nonSecureWritable = 1u << 21, secure = 1u << 22,
            sauValid = 1u << 17;
        Assert.Equal(readable | writable | secure, Answer(test, SecureCode));
        Assert.Equal(readable | writable | nonSecureReadable | nonSecureWritable | sauValid, Answer(test, NonSecureCode));
        Assert.Equal(readable | writable | secure | sauValid | 1u << 8, Answer(test, Gateway));
        // A read-only region of the Non-secure MPU, for any privilege.
        Poke(MpuBase + NonSecureAlias, NonSecureCode | 3u << 1);
        Poke(MpuLimit + NonSecureAlias, NonSecureCode | 1);
        Poke(MpuControl + NonSecureAlias, 5);
        Assert.Equal(readable | nonSecureReadable | sauValid | 1u << 16, Answer(testAlternate, NonSecureCode));
        EnterNonSecure();
        Assert.Equal(readable | 1u << 16, Answer(test, NonSecureCode));
        Assert.Equal(readable | writable, Answer(test, SecureCode));
    }

    [Theory(DisplayName = "Cortex-M33: the MPU refuses a store to a read-only region, an unprivileged load, and code in an execute-never region")]
    [InlineData("store")]
    [InlineData("unprivileged load")]
    [InlineData("fetch")]
    public void MemoryProtection(string access)
    {
        const uint target = 0x2000_0800, dataViolation = 1u << 1 | 1u << 7, fetchViolation = 1;
        Poke(Shcsr, 1u << 16);
        Poke(MpuBase, target | ("unprivileged load" == access ? 0u : 2u << 1) | 1);  // read-only for the privileged, or unprivileged access refused
        Poke(MpuLimit, target | 1);
        Poke(MpuControl, 5);
        Assert.Equal(0u, Peek(target));
        core.SetRegister(0, target);
        if ("fetch" == access)
        {
            core.Pc = target;
            core.Step();
        }
        else Step("store" == access ? Store : "50F8001E");  // ldrt r1, [r0]
        Assert.Equal(CortexM33.ExceptionMemManage, core.Ipsr);
        Assert.Equal("fetch" == access ? fetchViolation : dataViolation, core.FaultStatus.Configurable);
        if ("fetch" != access) Assert.Equal(target, Peek(0xE000_ED34));
    }

    [Fact(DisplayName = "Cortex-M33: unprivileged code cannot reach the System Control Space")]
    public void UnprivilegedSystemControl()
    {
        core.SetRegister(1, 1);
        Run("81F31488");                                    // msr control, r1
        core.SetRegister(0, Icsr);
        Step(Load);
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal(Icsr, core.BusFaultAddress);
    }
}
