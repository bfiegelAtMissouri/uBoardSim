// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapters B3.19 to B3.26 (exception stacking, stack limits,
// lazy floating-point state) and D1.2 (CFSR, HFSR, SFSR, FPCCR, FPCAR).

using UBoardSim.Arm;

namespace UBoardSim.Tests;

/// <summary>The stack limits, the checks of the exceptions' stacking, and the lazy preservation of floating-point state, as the
/// architecture describes them (not measured on a chip).</summary>
public partial class CortexM33SecurityTests
{
    const uint ConfigurationControl = 0xE000_ED14, FloatingPointContextControl = 0xE000_EF34, FloatingPointContextAddress = 0xE000_EF38;
    const uint StackOverflow = 1u << 20, Forced = 1u << 30, LazyActive = 1;
    const string SetMspLimit = "81F30A88", SetMspLimitNonSecure = "81F38A88", MoveToS0 = "00EE101A", MoveToS1 = "00EE901A";

    /// <summary>Runs an instruction that takes r1.</summary>
    void RunWith(string instruction, uint value)
    {
        core.SetRegister(1, value);
        Run(instruction);
        core.SetRegister(1, 0);
    }

    /// <summary>Has interrupt 5 taken now.</summary>
    void Interrupt()
    {
        core.SetInterruptLines([1u << 5]);
        core.Step();
        core.SetInterruptLines([0u]);
    }

    [Theory(DisplayName = "Cortex-M33: an instruction that takes SP below MSPLIM faults (STKOF) and leaves SP and memory alone")]
    [InlineData("FFB5")]                                    // push {r0-r7, lr}
    [InlineData("89B0")]                                    // sub sp, #0x24
    [InlineData("ADF1240D")]                                // sub.w sp, sp, #0x24
    [InlineData("8D46")]                                    // mov sp, r1
    [InlineData("4DF8240D")]                                // str r0, [sp, #-0x24]!
    [InlineData("6DE90A01")]                                // strd r0, r1, [sp, #-0x28]!
    [InlineData("2DE9FF41")]                                // push.w {r0-r8, lr}
    public void StackLimit(string instruction)
    {
        Poke(Shcsr, 1u << 18);
        RunWith(SetMspLimit, SecureStack - 0x20);
        core.SetRegister(0, 0x1234);
        core.SetRegister(1, SecureStack - 0x24);
        Step(instruction);
        Assert.Equal(CortexM33.ExceptionUsageFault, core.Ipsr);
        Assert.Equal(StackOverflow, core.FaultStatus.Configurable);
        Assert.Equal(SecureStack - 0x20, core.Sp);          // the frame just fits
        Assert.Equal(SecureCode, bus.Read32(SecureStack - 8));
        Assert.Equal(0u, bus.Read32(SecureStack - 0x24));
    }

    [Theory(DisplayName = "Cortex-M33: the stack limits do not count at a negative priority with CCR.STKOFHFNMIGN set")]
    [InlineData(true)]
    [InlineData(false)]
    public void StackLimitAtNegativePriority(bool ignored)
    {
        RunWith(SetMspLimit, SecureStack);
        Poke(ConfigurationControl, 0x200 | (ignored ? 1u << 10 : 0));
        RunWith("81F31388", 1);                             // msr faultmask, r1
        Step("81B0");                                       // sub sp, #4
        Assert.Equal(!ignored, core.LockedUp);
        Assert.Equal(ignored ? SecureStack - 4 : SecureStack, core.Sp);
    }

    [Fact(DisplayName = "Cortex-M33: an exception whose frame does not fit above MSPLIM gives way to the stack overflow's fault, and is taken after it")]
    public void StackLimitAtExceptionEntry()
    {
        const uint limit = SecureStack - 0x10;
        EnableInterrupt(5, false);
        RunWith(SetMspLimit, limit);
        Interrupt();
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal(limit, core.Sp);
        Assert.Equal((StackOverflow, Forced), core.FaultStatus);
        Assert.Equal(0u, bus.Read32(SecureStack - 8));      // nothing stacked
        Assert.NotEqual(0u, Peek(Icsr) & 1u << 22);         // the interrupt still waits
    }

    [Fact(DisplayName = "Cortex-M33: an exception reserves the floating-point frame, and stores the registers only when its handler uses them")]
    public void LazyFloatingPoint()
    {
        EnableFloatingPoint();
        EnableInterrupt(5, false);
        RunWith(MoveToS0, 0x3F80_0000);
        Interrupt();
        const uint frame = SecureStack - 0x68, context = frame + 0x20;
        Assert.Equal(frame, core.Sp);
        Assert.Equal(0xFFFF_FFE9u, core.Lr);
        Assert.Equal(context, Peek(FloatingPointContextAddress));
        // LSPACT, THREAD, S, HFRDY, LSPEN, ASPEN.
        Assert.Equal(0xC000_001Du, Peek(FloatingPointContextControl));
        Assert.Equal(0u, bus.Read32(context));
        Step(Return);
        Assert.Equal(0x3F80_0000u, core.GetSingle(0));
        Assert.Equal(0xCu, core.Control);
        Assert.Equal(0u, Peek(FloatingPointContextControl) & LazyActive);

        Interrupt();
        RunWith(MoveToS0, 0x4000_0000);
        Assert.Equal(0x3F80_0000u, bus.Read32(context));
        Assert.Equal(0u, Peek(FloatingPointContextControl) & LazyActive);
        Assert.Equal(0x4000_0000u, core.GetSingle(0));
        Step(Return);
        Assert.Equal(0x3F80_0000u, core.GetSingle(0));
        Assert.Equal(SecureStack, core.Sp);
    }

    [Fact(DisplayName = "Cortex-M33: with FPCCR.LSPEN clear, an exception stores the floating-point registers at once, and CLRONRET clears the handler's")]
    public void EagerFloatingPoint()
    {
        EnableFloatingPoint();
        EnableInterrupt(5, false);
        Poke(FloatingPointContextControl, 1u << 31 | 1u << 28);
        Interrupt();                                        // no context: the basic frame
        RunWith(MoveToS1, 0x1234);
        Step(Return);
        Assert.Equal(0u, core.GetSingle(1));
        Assert.Equal(0u, core.Control);
        RunWith(MoveToS0, 0x3F80_0000);
        Interrupt();
        Assert.Equal(0x3F80_0000u, bus.Read32(SecureStack - 0x48));
        Assert.Equal(0u, Peek(FloatingPointContextControl) & LazyActive);
    }

    [Fact(DisplayName = "Cortex-M33 security: a Non-secure handler that uses the FPU stores the Secure registers on the Secure stack, all 32 with FPCCR.TS, and finds them cleared")]
    public void SecureFloatingPointBehindNonSecureHandler()
    {
        EnableFloatingPoint();
        EnableInterrupt(5, true);
        Poke(FloatingPointContextControl, Peek(FloatingPointContextControl) | 1u << 26);
        RunWith(MoveToS0, 0x3F80_0000);
        RunWith("0FEE901A", 0x4000_0000);                   // vmov s31, r1
        Interrupt();
        Assert.True(core.NonSecure);
        const uint context = SecureStack - 0xA8 + 0x20;
        Assert.Equal(0u, Peek(FloatingPointContextControl) & (1u << 26 | 1u << 2 | LazyActive));    // not for the Non-secure state to see
        Assert.Equal(0u, bus.Read32(context));
        RunWith(MoveToS1, 5);
        Assert.Equal(0x3F80_0000u, bus.Read32(context));
        Assert.Equal(0x4000_0000u, bus.Read32(context + 0x84));
        Assert.Equal((0u, 5u, 0u), (core.GetSingle(0), core.GetSingle(1), core.GetSingle(31)));
        Step(Return);
        Assert.False(core.NonSecure);
        Assert.Equal((0x3F80_0000u, 0u, 0x4000_0000u), (core.GetSingle(0), core.GetSingle(1), core.GetSingle(31)));
        Assert.Equal(SecureStack, core.Sp);
    }

    [Fact(DisplayName = "Cortex-M33: a fault of the lazy store ends the instruction, which runs again after the fault's handler")]
    public void LazyStoreFault()
    {
        const uint lazyBusFault = 1u << 13, nowhere = 0x3000_0000;
        EnableFloatingPoint();
        Poke(Shcsr, 1u << 17);
        Poke(Priorities + 4, 0x8000);                       // interrupt 5 below BusFault
        EnableInterrupt(5, false);
        RunWith(MoveToS0, 0x3F80_0000);
        Interrupt();
        Poke(FloatingPointContextAddress, nowhere);
        uint pc = core.Pc;
        core.SetRegister(1, 7);
        Step(MoveToS1);
        Assert.Equal(pc, core.Pc);
        core.Step();
        Assert.Equal(CortexM33.ExceptionBusFault, core.Ipsr);
        Assert.Equal(lazyBusFault, core.FaultStatus.Configurable);
        Assert.Equal(pc, bus.Read32(core.Sp + 24));
        Poke(FloatingPointContextAddress, SecureScratch + 0x100);
        Step(Return);
        core.Step();
        Assert.Equal(7u, core.GetSingle(1));
        Assert.Equal(0x3F80_0000u, bus.Read32(SecureScratch + 0x100));
    }

    [Theory(DisplayName = "Cortex-M33: the stacking of an exception is checked by the bus and the MPU, and its fault comes first")]
    [InlineData(false)]
    [InlineData(true)]
    public void StackingFault(bool byMpu)
    {
        const uint stackingMemoryFault = 1u << 4, stackingBusFault = 1u << 12, stack = 0x2000_0900;
        EnableInterrupt(5, false);
        Poke(MpuBase, (stack - 0x20) | 2u << 1 | 1);        // read-only
        Poke(MpuLimit, (stack - 0x20) | 1);
        if (byMpu) Poke(MpuControl, 5);
        core.SetRegister(13, byMpu ? stack : 0x3000_0000);
        Interrupt();
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal((byMpu ? stackingMemoryFault : stackingBusFault, Forced), core.FaultStatus);
        core.SetRegister(13, SecureStack);
        Assert.NotEqual(0u, Peek(Icsr) & 1u << 22);
    }

    [Fact(DisplayName = "Cortex-M33 security: a Non-secure stack pointer into Secure memory stacks nothing there, and takes SecureFault")]
    public void NonSecureStackInSecureMemory()
    {
        Poke(Shcsr, 1u << 19);
        EnableInterrupt(5, true);
        EnterNonSecure();
        core.SetRegister(13, SecureStack);
        uint before = bus.Read32(SecureStack - 0x20);
        Interrupt();
        Assert.Equal(CortexM33.ExceptionSecureFault, core.Ipsr);
        Assert.False(core.NonSecure);
        Assert.Equal(CortexM33.SecureAttribution | CortexM33.SecureAddressValid, core.SecureFaultStatus);
        Assert.Equal(before, bus.Read32(SecureStack - 0x20));
        Assert.Equal(SecureStack - 0x20, Peek(0xE000_EDE8));    // SFAR
    }

    [Theory(DisplayName = "Cortex-M33: a return whose frame cannot be read, or holds the wrong mode, takes its fault with the frame still on the stack")]
    [InlineData(false)]
    [InlineData(true)]
    public void UnstackingFault(bool wrongMode)
    {
        const uint unstackingBusFault = 1u << 11;
        EnableInterrupt(5, false);
        Interrupt();
        uint excReturn = core.Lr, frame = core.Sp;
        if (wrongMode) bus.Write32(frame + 28, 0x0100_0000 | 21);   // thread mode with an exception number
        else core.SetRegister(13, 0x3000_0000);
        Step(Return);
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.Equal((wrongMode ? CortexM33.FaultInvalidPc : unstackingBusFault, Forced), core.FaultStatus);
        Assert.Equal(excReturn, core.Lr);
        Assert.Equal(wrongMode ? frame : 0x3000_0000, core.Sp);
        // The handler repairs the frame, and returns to the interrupted code.
        core.SetRegister(13, frame);
        bus.Write32(frame + 28, 0x0100_0000);
        Step(Return);
        Assert.Equal((0, SecureCode), (core.Ipsr, core.Pc));
    }

    [Fact(DisplayName = "Cortex-M33 security: a Non-secure vector table in Secure memory is not read: HardFault with VECTTBL")]
    public void VectorTableInSecureMemory()
    {
        EnableInterrupt(5, true);
        Poke(Vtor + NonSecureAlias, ArmTestBus.RamBase);
        Interrupt();
        Assert.Equal(CortexM33.ExceptionHardFault, core.Ipsr);
        Assert.False(core.NonSecure);
        Assert.Equal(1u << 1, core.FaultStatus.Hard);
    }

    [Fact(DisplayName = "Cortex-M33 security: the Non-secure state has a stack limit of its own")]
    public void NonSecureStackLimit()
    {
        Poke(Shcsr + NonSecureAlias, 1u << 18);
        RunWith(SetMspLimitNonSecure, NonSecureStack - 0x20);
        EnterNonSecure();
        Step("89B0");
        Assert.Equal(CortexM33.ExceptionUsageFault, core.Ipsr);
        Assert.True(core.NonSecure);
        Assert.Equal(StackOverflow, Peek(0xE000_ED28));
    }
}
