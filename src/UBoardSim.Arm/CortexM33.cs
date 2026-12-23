// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553) and the Cortex-M33 Technical Reference Manual
// (100230).

using System.Numerics;

namespace UBoardSim.Arm;

/// <summary>
/// An Arm Cortex-M33 core (Armv8-M Mainline with the DSP extension and the single-precision floating-point unit),
/// with the Security Extension: the Thumb instruction set with its 32-bit encodings and IT blocks; the Secure and
/// Non-secure states, which the core starts in the first of; the floating-point registers and FPSCR; the main and process stack
/// pointers with their limit registers (kept, not checked); PRIMASK, BASEPRI, and FAULTMASK; the exception model with
/// configurable fault handlers, priority grouping, and the extended stack frame for floating-point context (saved at
/// once, not lazily); the NVIC, SysTick, and system control block; and the generic coprocessor instructions, which go
/// to the chip's <see cref="IArmCoprocessor"/>s. The instructions' fetches and data accesses are checked against the
/// memory's security attribution and the MPU; exception stacking is not.
/// <para>
/// Cycles follow measurements on an RP2350 running from SRAM (tools/measurements/rp2350_timing and rp2350_timing2; the
/// Cortex-M33 manual does not list instruction timing). An instruction takes 1 cycle, except: a taken branch (B,
/// B&lt;c&gt;, CBZ, CBNZ, BL, BX, BLX, and a write to PC by MOV or ADD) takes 2; TBB and TBH take 4; a load to PC (LDR,
/// POP, or LDM with PC) takes 3 more than its load; LDRD, STRD, a STREX that stores, VMOV of two registers to the core,
/// DMB, DSB, ISB, and 16-bit MULS take 2; LDM, STM, PUSH, POP, VLDM, and VSTM take 1 per register; an unaligned load that
/// crosses a word takes 1 more, and an unaligned store 1 more for each transfer beyond the first; UDIV and SDIV take 1
/// by zero, 2 when the divisor has more significant bits than the dividend, otherwise 4 + d / 4 (at most 11), d being the
/// difference in significant bits. A data access to a region the bus gives wait states adds them, and a taken branch
/// that issues within a cycle of the end of such an access takes 1 less.
/// </para>
/// <para>
/// The result of a load to a core register (the last register's of LDRD, LDM, and POP), of UDIV or SDIV, or of a 32-bit
/// multiplication can be read from the cycle after the instruction's last: an instruction that reads it earlier, as an
/// operand or an address, waits (the data of a store and the accumulator of a multiplication are read late and do not).
/// Loads to the floating-point registers do not delay their results. A move to a core register reads the result of a
/// floating-point operation, and VMRS the flags of a comparison, 2 cycles after its issue; the result of VFMA and its
/// relatives can be read 3 cycles after issue. VDIV and VSQRT issue in 1 cycle; an instruction can read the result 15
/// cycles after issue, and the next floating-point operation or move can issue 14 cycles after it.
/// </para>
/// <para>
/// Two 16-bit instructions issue in the same cycle when the second is NOP, IT, B, or B&lt;c&gt; (a taken B&lt;c&gt;
/// only when the first did not write the flags) and the first did not branch and was not itself the second of a pair; the
/// second then takes a cycle less. An instruction skipped in an IT block takes 1 cycle. Exception entry and return take
/// 12 cycles each (estimates).
/// </para>
/// </summary>
public sealed partial class CortexM33
{
    public const int ExceptionReset = 1, ExceptionNmi = 2, ExceptionHardFault = 3, ExceptionMemManage = 4,
        ExceptionBusFault = 5, ExceptionUsageFault = 6, ExceptionSecureFault = 7, ExceptionSvCall = 11,
        ExceptionDebugMonitor = 12, ExceptionPendSv = 14, ExceptionSysTick = 15, ExternalBase = 16;

    // CFSR bits.
    public const uint FaultUndefined = 1u << 16, FaultInvalidState = 1u << 17, FaultInvalidPc = 1u << 18,
        FaultNoCoprocessor = 1u << 19, FaultUnaligned = 1u << 24, FaultDivideByZero = 1u << 25,
        FaultPreciseBus = 1u << 9, FaultBusAddressValid = 1u << 15;

    const uint ScsLow = 0xE000_E000, ScsHigh = 0xE000_F000, DwtLow = 0xE000_1000, DwtHigh = 0xE000_2000;
    const int EntryCycles = 12, ReturnCycles = 12;

    readonly IArmBus bus;
    readonly uint[] r = new uint[16];

    /// <summary>The number of external interrupts (the RP2350 has 52).</summary>
    public int ExternalInterrupts { get; }

    /// <summary>The number of priority bits implemented (4 on the RP2350).</summary>
    public int PriorityBits { get; init; } = 4;

    /// <summary>The value CPUID reads: the Cortex-M33 r1p0.</summary>
    public uint CpuId { get; init; } = 0x411F_D210;

    /// <summary>What SYST_CALIB reads.</summary>
    public uint SysTickCalibration { get; init; }

    /// <summary>The coprocessors, by number (0 to 7).</summary>
    public IArmCoprocessor?[] Coprocessors { get; } = new IArmCoprocessor?[8];

    public CortexM33(IArmBus bus, int externalInterrupts = 52)
    {
        this.bus = bus;
        ExternalInterrupts = externalInterrupts;
        exceptionCount = ExternalBase + externalInterrupts;
        int exceptions = exceptionCount + ExternalBase;
        pending = new bool[exceptions];
        active = new bool[exceptions];
        priority = new byte[exceptions];
        interruptEnable = new uint[(externalInterrupts + 31) / 32];
        interruptTargets = new uint[interruptEnable.Length];
        bank = secureBank;
    }

    /// <summary>Called with the address and first halfword of an instruction the core does not decode, before the
    /// fault it raises, for a host's diagnostics.</summary>
    public Action<uint, ushort>? UndefinedInstruction { get; set; }

    /// <summary>The program asked for a system reset (AIRCR SYSRESETREQ); the chip carries it out.</summary>
    public Action? SystemResetRequested { get; set; }

    /// <summary>Called when the core runs SEV: the chip signals the other core's event input.</summary>
    public Action? SentEvent { get; set; }

    // Program status.
    bool n, z, c, v, q;
    uint ge;
    /// <summary>ITSTATE: the condition and mask of the IT block in progress, or 0.</summary>
    uint itState;
    public int Ipsr { get; private set; }
    public bool Primask { get => bank.Primask; set => bank.Primask = value; }
    public bool Faultmask { get => bank.Faultmask; private set => bank.Faultmask = value; }
    public uint Basepri { get => bank.Basepri; private set => bank.Basepri = value; }

    /// <summary>CONTROL as the present state sees it: nPRIV (bit 0), SPSEL (bit 1), FPCA (bit 2), SFPA (bit 3).</summary>
    public uint Control
    {
        get => ControlOf(bank, nonSecure);
        private set => SetControl(bank, nonSecure, value);
    }

    public uint Vtor { get => bank.Vtor; set => bank.Vtor = value; }

    readonly int exceptionCount;
    readonly bool[] pending;
    readonly bool[] active;
    readonly byte[] priority;
    readonly uint[] interruptEnable;
    uint[] interruptLines = [];
    /// <summary>SCR.SEVONPEND.</summary>
    const uint SevOnPend = 0x10;

    uint hfsr, bfar, nsacr;
    uint fpccr = 0xC000_0004;
    readonly Dictionary<uint, uint> otherScs = [];

    // Floating point.
    readonly uint[] s = new uint[32];
    uint fpscr;

    /// <summary>Cycles the core has run.</summary>
    public ulong Cycles { get; private set; }

    /// <summary>The core sleeps in WFI or WFE until an interrupt (or for WFE, an event).</summary>
    public bool Sleeping { get; private set; }
    bool sleepingForEvent;
    bool eventRegister;

    /// <summary>The core has stopped after a fault it could not take (lockup).</summary>
    public bool LockedUp { get; private set; }

    public uint Pc
    {
        get => r[15];
        set => r[15] = value & ~1u;
    }

    public uint Sp => r[13];

    public uint Lr => r[14];

    public uint GetRegister(int index) => r[index];

    public void SetRegister(int index, uint value)
    {
        if (15 == index) Pc = value;
        else if (13 == index) r[13] = value & ~3u;
        else r[index] = value;
    }

    public uint GetSingle(int index) => s[index];

    public uint Fpscr => fpscr;

    /// <summary>The fault status registers: CFSR and HFSR.</summary>
    public (uint Configurable, uint Hard) FaultStatus => (secureBank.Cfsr | nonSecureBank.Cfsr, hfsr);

    /// <summary>BFAR: the address of the last precise bus fault.</summary>
    public uint BusFaultAddress => bfar;

    uint Apsr => (n ? 1u << 31 : 0) | (z ? 1u << 30 : 0) | (c ? 1u << 29 : 0) | (v ? 1u << 28 : 0) | (q ? 1u << 27 : 0)
        | ge << 16;

    /// <summary>xPSR: APSR, the Thumb bit and IT state (EPSR), and the exception number (IPSR).</summary>
    public uint Xpsr => Apsr | 1u << 24 | (itState & 3) << 25 | (itState >> 2) << 10 | (uint)Ipsr;

    /// <summary>Sets APSR (the flags, Q, and GE), as a debugger writes xPSR; the other bits stay.</summary>
    public void SetXpsrFlags(uint value) => SetApsr(value, true);

    void SetApsr(uint value, bool withGe)
    {
        n = 0 != (value & (1u << 31));
        z = 0 != (value & (1u << 30));
        c = 0 != (value & (1u << 29));
        v = 0 != (value & (1u << 28));
        q = 0 != (value & (1u << 27));
        if (withGe) ge = (value >> 16) & 0xF;
    }

    /// <summary>The CPACR fields that exist: the floating-point unit's (CP10 and CP11) and those of the coprocessors
    /// the chip attached; the rest read as zero.</summary>
    uint CpacrWritable
    {
        get
        {
            uint mask = 0x00F0_0000;
            for (int i = 0; Coprocessors.Length > i; ++i)
                if (null != Coprocessors[i]) mask |= 3u << (2 * i);
            return mask;
        }
    }

    const uint MpuRegions = MpuRegionCount, SauRegions = 8;
    uint sauControl, sauRegionNumber;
    readonly uint[] sauBase = new uint[SauRegions], sauLimit = new uint[SauRegions];

    /// <summary>The region an MPU alias register (RBAR_A1 to RLAR_A3) reaches: RNR with its low two bits replaced.
    /// </summary>
    uint MpuAlias(uint offset) => ((mpuRegionNumber & ~3u) | ((offset - 0xD9C) / 8)) & (MpuRegions - 1);

    /// <summary>The chip's Implementation Defined Attribution Unit: the security attribution it gives an address.
    /// Without one, every address is secure, with no region number.</summary>
    public Func<uint, IdauAttribution>? Idau { get; set; }

    bool HandlerMode => 0 != Ipsr;

    bool Privileged => HandlerMode || 0 == (bank.Control & 1);

    bool UsingPsp => !HandlerMode && 0 != (bank.Control & 2);

    int Exceptions => pending.Length;

    /// <summary>Resets the core: the main stack pointer and PC from the vector table at <paramref name="vectorTable"/>,
    /// thread mode, privileged, on MSP.</summary>
    public void Reset(uint vectorTable = 0)
    {
        Array.Clear(pending);
        Array.Clear(active);
        Array.Clear(priority);
        Array.Clear(interruptEnable);
        Array.Clear(s);
        otherScs.Clear();
        dwtControl = cycleCountBase = 0;
        cycleCountOrigin = Cycles;
        fpscr = 0;
        hfsr = bfar = nsacr = 0;
        sauControl = sauRegionNumber = 0;
        Array.Clear(sauBase);
        Array.Clear(sauLimit);
        fpccr = 0xC000_0004;
        secureBank = new SecurityBank();
        nonSecureBank = new SecurityBank();
        nonSecure = false;
        floatingPointControl = securityControl = sfsr = sfar = 0;
        Array.Clear(interruptTargets);
        Array.Clear(remembered);
        Ipsr = 0;
        AccessRulesChanged();
        n = z = c = v = q = false;
        ge = 0;
        itState = 0;
        Sleeping = sleepingForEvent = eventRegister = false;
        LockedUp = false;
        Vtor = vectorTable;
        Array.Clear(r);
        r[13] = msp = bus.Read32(vectorTable) & ~3u;
        psp = 0;
        r[14] = 0xFFFF_FFFF;
        r[15] = bus.Read32(vectorTable + 4) & ~1u;
    }

    /// <summary>Sets the levels of the external interrupt lines (bit n of word n / 32 is IRQ n).</summary>
    public void SetInterruptLines(uint[] levels)
    {
        interruptLines = levels;
        for (int word = 0; levels.Length > word; ++word)
            for (uint bits = levels[word]; 0 != bits; bits &= bits - 1)
            {
                int irq = word * 32 + BitOperations.TrailingZeroCount(bits);
                if (ExternalInterrupts > irq && !active[ExternalBase + irq]) SetPending(ExternalBase + irq);
            }
    }

    /// <summary>Raises NMI.</summary>
    public void RaiseNmi() => SetPending(ExceptionNmi);

    /// <summary>An event from outside the core (another core's SEV): it wakes WFE, or is kept for the next one.</summary>
    public void SignalEvent()
    {
        eventRegister = true;
        if (Sleeping && sleepingForEvent) WakeFromEvent();
    }

    void WakeFromEvent()
    {
        Sleeping = false;
        eventRegister = false;
    }

    /// <summary>The priority of an exception, by its place in the arrays.</summary>
    int Priority(int index) => index switch
    {
        ExceptionReset => -4,
        ExceptionNmi => -2,
        ExceptionHardFault => FaultsTargetNonSecure ? -3 : -1,
        _ when NonSecureCopy(ExceptionHardFault) == index => -1,
        _ => TargetsNonSecure(index) ? AdjustNonSecure(priority[index]) : priority[index],
    };

    /// <summary>The group priority of an exception: the bits of its priority above PRIGROUP of the state it targets.</summary>
    int GroupPriorityOf(int index)
    {
        int value = Priority(index);
        if (0 > value) return value;
        return TargetsNonSecure(index) ? AdjustNonSecure(GroupPriority(nonSecureBank, priority[index])) : GroupPriority(secureBank, value);
    }

    /// <summary>The bits of a priority value above the PRIGROUP of <paramref name="of"/>.</summary>
    static int GroupPriority(SecurityBank of, int value) => value & (int)(0xFFu << (int)(of.PriorityGroup + 1)) & 0xFF;

    bool Enabled(int index)
    {
        int exception = ExceptionNumber(index);
        uint shcsr = (exceptionCount <= index ? nonSecureBank : secureBank).Shcsr;
        if (ExternalBase <= exception) return 0 != (interruptEnable[(exception - ExternalBase) / 32] & (1u << ((exception - ExternalBase) % 32)));
        return exception switch
        {
            ExceptionMemManage => 0 != (shcsr & (1u << 16)),
            ExceptionBusFault => 0 != (shcsr & (1u << 17)),
            ExceptionUsageFault => 0 != (shcsr & (1u << 18)),
            ExceptionSecureFault => 0 != (shcsr & (1u << 19)),
            _ => true,
        };
    }

    /// <summary>The priority the core runs at, from its active exceptions and the mask registers; 256 when nothing
    /// raises it.</summary>
    int ExecutionPriority
    {
        get
        {
            int best = ActivePriority;
            if (0 != secureBank.Basepri) best = Math.Min(best, GroupPriority(secureBank, (int)secureBank.Basepri));
            if (secureBank.Primask) best = Math.Min(best, 0);
            if (secureBank.Faultmask) best = Math.Min(best, FaultsTargetNonSecure ? -3 : -1);
            if (0 != nonSecureBank.Basepri) best = Math.Min(best, AdjustNonSecure(GroupPriority(nonSecureBank, (int)nonSecureBank.Basepri)));
            if (nonSecureBank.Primask) best = Math.Min(best, AdjustNonSecure(0));
            if (nonSecureBank.Faultmask) best = Math.Min(best, FaultsTargetNonSecure ? -1 : AdjustNonSecure(0));
            return best;
        }
    }

    int ActivePriority
    {
        get
        {
            int best = 256;
            for (int e = 1; Exceptions > e; ++e)
                if (active[e]) best = Math.Min(best, GroupPriorityOf(e));
            return best;
        }
    }

    bool anyPending;

    /// <summary>The highest-priority pending and enabled exception, or 0.</summary>
    int PendingException()
    {
        int best = 0, bestPriority = int.MaxValue;
        anyPending = false;
        for (int e = 1; Exceptions > e; ++e)
        {
            if (!pending[e]) continue;
            anyPending = true;
            if (!Enabled(e)) continue;
            int p = Priority(e);
            if (p < bestPriority)
            {
                best = e;
                bestPriority = p;
            }
        }
        return best;
    }

    /// <summary>Whether an interrupt would wake the core from WFI: a pending, enabled exception whose group priority
    /// is above the active exceptions' (the mask registers let it wake the core without taking it).</summary>
    public bool InterruptPending
    {
        get
        {
            int e = PendingException();
            return 0 != e && GroupPriorityOf(e) < ActivePriority;
        }
    }

    bool mayHavePending = true;

    /// <summary>Whether the sleeping core wakes: from WFI for an interrupt that PRIMASK alone holds back, too; from WFE
    /// for an event, or an interrupt the core can take now (measured on a Pico 2 W: a WFE with PRIMASK set slept through
    /// the timer's interrupt until the watchdog reset the chip). With SCR.SEVONPEND set, an interrupt that becomes
    /// pending is an event.</summary>
    bool Wakes
    {
        get
        {
            if (!sleepingForEvent) return InterruptPending;
            if (eventRegister) return true;
            int exception = PendingException();
            return 0 != exception && GroupPriorityOf(exception) < ExecutionPriority;
        }
    }

    /// <summary>Runs one instruction, or takes one exception, or (sleeping) passes one cycle. Returns the cycles used.
    /// </summary>
    public int Step()
    {
        if (LockedUp) return Tick(1);
        if (Sleeping)
        {
            if (Wakes) WakeFromEvent();
            else return Tick(1);
        }
        if (mayHavePending)
        {
            int exception = PendingException();
            mayHavePending = anyPending;
            if (0 != exception && GroupPriorityOf(exception) < ExecutionPriority)
            {
                ForgetPairing();
                return Tick(EnterException(exception, r[15]));
            }
        }
        uint pc = r[15];
        fetchCycles = 0;
        try
        {
            return Tick(Execute()) + fetchCycles;
        }
        catch (ArmBusException e)
        {
            r[15] = pc;
            ForgetPairing();
            return Tick(Fault(ExceptionBusFault, FaultPreciseBus | FaultBusAddressValid, e.Address)) + fetchCycles;
        }
        catch (RefusedAccess e)
        {
            r[15] = pc;
            ForgetPairing();
            return Tick(Fault(e.Exception, e.Status, e.Address)) + fetchCycles;
        }
        catch (ArmCoprocessorException)
        {
            r[15] = pc;
            ForgetPairing();
            return Tick(Fault(ExceptionUsageFault, FaultNoCoprocessor)) + fetchCycles;
        }
    }

    void SetPending(int exception)
    {
        if (0 != ((secureBank.Scr | nonSecureBank.Scr) & SevOnPend) && !pending[exception]) eventRegister = true;
        pending[exception] = true;
        mayHavePending = true;
    }

    /// <summary>Skips up to <paramref name="cycles"/> cycles while the core sleeps, stopping early when the SysTick
    /// timer would fire. Returns the cycles skipped (0 if the core is awake).</summary>
    public int SkipSleep(int cycles)
    {
        if (!Sleeping || Wakes) return 0;
        if (secureBank.SysTickCountsCycles) cycles = (int)Math.Min(cycles, Math.Max(1u, secureBank.SysTickCurrent));
        if (nonSecureBank.SysTickCountsCycles) cycles = (int)Math.Min(cycles, Math.Max(1u, nonSecureBank.SysTickCurrent));
        return Tick(cycles);
    }

    /// <summary>The cycles the present instruction waited for its fetch, already counted.</summary>
    int fetchCycles;

    int Tick(int cycles)
    {
        Cycles += (ulong)cycles;
        if (secureBank.SysTickCountsCycles) CountSysTick(secureBank, (uint)cycles);
        if (nonSecureBank.SysTickCountsCycles) CountSysTick(nonSecureBank, (uint)cycles);
        return cycles;
    }

    /// <summary>Counts <paramref name="ticks"/> of SysTick's reference clock, which it counts when CLKSOURCE is 0.
    /// </summary>
    public void CountSysTickReference(uint ticks)
    {
        if (secureBank.SysTickRunning && !secureBank.SysTickCountsCycles) CountSysTick(secureBank, ticks);
        if (nonSecureBank.SysTickRunning && !nonSecureBank.SysTickCountsCycles) CountSysTick(nonSecureBank, ticks);
    }

    void CountSysTick(SecurityBank of, uint ticks)
    {
        while (0 < ticks)
        {
            if (0 == of.SysTickCurrent)
            {
                of.SysTickCurrent = of.SysTickReload;
                --ticks;
                if (0 == of.SysTickReload) break;
                continue;
            }
            uint step = Math.Min(ticks, of.SysTickCurrent);
            of.SysTickCurrent -= step;
            ticks -= step;
            if (0 == of.SysTickCurrent)
            {
                of.SysTickControl |= 1u << 16;
                if (0 != (of.SysTickControl & 2)) SetPending(ExceptionIndex(ExceptionSysTick, ReferenceEquals(of, nonSecureBank)));
            }
        }
    }

    /// <summary>A fault of kind <paramref name="exception"/>, recorded in the status register of its state (the present one, or
    /// the Secure state with <paramref name="toSecure"/>): taken if its handler is enabled and can preempt, else escalated
    /// to HardFault; lockup if HardFault cannot preempt either. A fault of an exception's return has the return's
    /// <paramref name="excReturn"/> and stacks nothing. Returns the cycles used.</summary>
    int Fault(int exception, uint status, uint? address = null, bool toSecure = false, uint? excReturn = null)
    {
        bool ofNonSecure = nonSecure && !toSecure;
        var of = ofNonSecure ? nonSecureBank : secureBank;
        switch (exception)
        {
            case ExceptionBusFault:
                secureBank.Cfsr |= status;
                if (address is uint busAddress) bfar = busAddress;
                break;
            case ExceptionSecureFault:
                sfsr |= status;
                if (address is uint secureAddress) sfar = secureAddress;
                break;
            default:
                of.Cfsr |= status;
                if (ExceptionMemManage == exception && address is uint memoryAddress) of.Mmfar = memoryAddress;
                break;
        }
        int Take(int index) => excReturn is uint value ? TakeException(index, value, true) : EnterException(index, r[15]);
        int faultIndex = ExceptionIndex(exception, ofNonSecure);
        if (Enabled(faultIndex) && GroupPriorityOf(faultIndex) < ExecutionPriority) return Take(faultIndex);
        // A HardFault goes to the Secure state, unless AIRCR.BFHFNMINS gives the Non-secure state its own.
        bool hardNonSecure = FaultsTargetNonSecure && (TargetsNonSecure(faultIndex) || (ExceptionHardFault == exception && ofNonSecure));
        int hardFault = ExceptionIndex(ExceptionHardFault, hardNonSecure);
        if (GroupPriorityOf(hardFault) < ExecutionPriority)
        {
            hfsr |= 1u << 30;
            return Take(hardFault);
        }
        LockedUp = true;
        return 1;
    }

    // EXC_RETURN: the state of the exception (ES, set for Secure), the stack pointer and the mode to return to, the frame's type
    // (clear with floating-point context), whether the callee-saved registers follow the usual rules (DCRS, clear when they
    // are on the Secure stack), and the state to return to (S, set for Secure).
    const uint ReturnExceptionSecure = 1u << 0, ReturnReserved = 1u << 1, ReturnProcessStack = 1u << 2, ReturnThread = 1u << 3,
        ReturnBasicFrame = 1u << 4, ReturnDefaultRegisters = 1u << 5, ReturnSecure = 1u << 6, ReturnOnes = 0xFFFF_FF80;

    // The additional state context on the Secure stack: a signature, a reserved word, and r4 to r11.
    const uint AdditionalContextSize = 0x28, ContextSignature = 0xFEFA_125A;

    // The stacked xPSR: SFPA of the Secure state, and whether the frame was moved to align it.
    const uint FrameSecureFloatingPoint = 1u << 20, FrameRealigned = 1u << 9;

    /// <summary>Stacks the context, with <paramref name="returnAddress"/> as the stacked PC, and starts the handler of
    /// the exception at <paramref name="exception"/> in the arrays. Returns the cycles used.</summary>
    int EnterException(int exception, uint returnAddress)
    {
        exclusiveSet = false;
        bool floatingPoint = 0 != (Control & FloatingPointActive);
        bool upperRegisters = floatingPoint && !nonSecure && StacksUpperRegisters;
        uint size = upperRegisters ? 0xA8u : floatingPoint ? 0x68u : 0x20u;
        uint sp = r[13];
        bool realign = 0 != (sp & 4);
        uint frame = (sp - size) & ~7u;
        uint xpsr = (Xpsr & ~FrameRealigned) | (realign ? FrameRealigned : 0)
            | (0 != (Control & SecureFloatingPointActive) ? FrameSecureFloatingPoint : 0);
        try
        {
            bus.Write32(frame, r[0]);
            bus.Write32(frame + 4, r[1]);
            bus.Write32(frame + 8, r[2]);
            bus.Write32(frame + 12, r[3]);
            bus.Write32(frame + 16, r[12]);
            bus.Write32(frame + 20, r[14]);
            bus.Write32(frame + 24, returnAddress);
            bus.Write32(frame + 28, xpsr);
            if (floatingPoint)
            {
                for (int i = 0; 16 > i; ++i) bus.Write32(frame + 32 + 4 * (uint)i, s[i]);
                bus.Write32(frame + 96, fpscr);
                for (int i = 16; upperRegisters && 32 > i; ++i) bus.Write32(frame + 40 + 4 * (uint)i, s[i]);
            }
        }
        catch (ArmBusException)
        {
            if (ExceptionNumber(exception) is ExceptionHardFault or ExceptionNmi)
            {
                LockedUp = true;
                return 1;
            }
        }
        r[13] = frame;
        uint excReturn = ReturnOnes | ReturnDefaultRegisters | (nonSecure ? 0 : ReturnSecure) | (floatingPoint ? 0 : ReturnBasicFrame)
            | (HandlerMode ? 0 : ReturnThread);
        return TakeException(exception, excReturn, false);
    }

    /// <summary>Starts a handler once the context is on the stack. With <paramref name="afterReturn"/>, in place of the
    /// return from another exception with that <paramref name="excReturn"/>.</summary>
    int TakeException(int exception, uint excReturn, bool afterReturn)
    {
        bool toNonSecure = TargetsNonSecure(exception), backgroundSecure = 0 != (excReturn & ReturnSecure);
        bool floatingPoint = 0 == (excReturn & ReturnBasicFrame);
        if (backgroundSecure)
        {
            bool stacked = afterReturn && 0 == (excReturn & ReturnExceptionSecure);
            if (toNonSecure && !stacked)
            {
                // A Non-secure handler must not see the Secure code's registers.
                uint frame = r[13] - AdditionalContextSize;
                try
                {
                    bus.Write32(frame, ContextSignature | (floatingPoint ? 0u : 1));
                    for (int i = 4; 12 > i; ++i) bus.Write32(frame + 8 + 4 * (uint)(i - 4), r[i]);
                }
                catch (ArmBusException)
                {
                    LockedUp = true;
                    return 1;
                }
                r[13] = frame;
                Array.Clear(r, 4, 8);
                if (floatingPoint)
                {
                    Array.Clear(s, 0, StacksUpperRegisters ? 32 : 16);
                    fpscr = 0;
                }
            }
            if (toNonSecure) excReturn |= ReturnDefaultRegisters;
            else if (stacked) excReturn &= ~ReturnDefaultRegisters;
        }
        if (toNonSecure && backgroundSecure)
        {
            Array.Clear(r, 0, 4);
            r[12] = 0;
            SetApsr(0, true);
        }
        SaveStackPointer();
        nonSecure = toNonSecure;
        bank = nonSecure ? nonSecureBank : secureBank;
        excReturn &= ~(ReturnExceptionSecure | ReturnProcessStack);
        if (!toNonSecure) excReturn |= ReturnExceptionSecure;
        if (0 != (bank.Control & 2)) excReturn |= ReturnProcessStack;
        bank.Control &= ~2u;
        Ipsr = ExceptionNumber(exception);
        AccessRulesChanged();
        LoadStackPointer();
        r[14] = excReturn;
        floatingPointControl = 0;
        itState = 0;
        pending[exception] = false;
        active[exception] = true;
        eventRegister = true;
        uint handler;
        try
        {
            handler = bus.Read32(Vtor + 4 * (uint)Ipsr);
        }
        catch (ArmBusException)
        {
            LockedUp = true;
            return 1;
        }
        flowChanged = true;
        r[15] = handler & ~1u;
        return EntryCycles;
    }

    /// <summary>Returns from an exception to the context EXC_RETURN <paramref name="excReturn"/> names. Returns the
    /// added cycles.</summary>
    int ReturnFromException(uint excReturn)
    {
        // Exception return, like entry, clears the local exclusive monitor.
        exclusiveSet = false;
        mayHavePending = true;
        int index = ExceptionIndex(Ipsr, nonSecure);
        bool wasActive = active[index];
        active[index] = false;
        if (nonSecure && ReturnDefaultRegisters != (excReturn & (ReturnExceptionSecure | ReturnDefaultRegisters)))
            return Fault(ExceptionSecureFault, SecureInvalidReturn, null, true, excReturn);
        if (!wasActive || ReturnOnes != (excReturn & (ReturnOnes | ReturnReserved)))
            return Fault(ExceptionUsageFault, FaultInvalidPc, null, false, excReturn);
        bool exceptionSecure = !nonSecure && 0 != (excReturn & ReturnExceptionSecure);
        var exceptionBank = exceptionSecure ? secureBank : nonSecureBank;
        if (ExceptionNmi != Ipsr) exceptionBank.Faultmask = false;
        bool toThread = 0 != (excReturn & ReturnThread), toSecure = 0 != (excReturn & ReturnSecure);
        bool floatingPoint = 0 == (excReturn & ReturnBasicFrame);
        SaveStackPointer();
        exceptionBank.Control = (exceptionBank.Control & ~2u) | (0 != (excReturn & ReturnProcessStack) ? 2u : 0);
        int handler = Ipsr;
        bool handlerNonSecure = nonSecure;
        nonSecure = !toSecure;
        bank = nonSecure ? nonSecureBank : secureBank;
        // Only whether IPSR is 0 matters until it is unstacked.
        Ipsr = toThread ? 0 : handler;
        AccessRulesChanged();
        LoadStackPointer();
        if (toSecure && (!exceptionSecure || 0 == (excReturn & ReturnDefaultRegisters)))
        {
            uint context = r[13];
            if ((ContextSignature | (floatingPoint ? 0u : 1)) != bus.Read32(context))
            {
                // The frame stays where it is, and the SecureFault takes the place of the return.
                (Ipsr, nonSecure) = (handler, handlerNonSecure);
                AccessRulesChanged();
                LoadStackPointer();
                return Fault(ExceptionSecureFault, SecureInvalidSignature, null, true, excReturn);
            }
            for (int i = 4; 12 > i; ++i) r[i] = bus.Read32(context + 8 + 4 * (uint)(i - 4));
            r[13] = context + AdditionalContextSize;
        }
        uint frame = r[13];
        r[0] = bus.Read32(frame);
        r[1] = bus.Read32(frame + 4);
        r[2] = bus.Read32(frame + 8);
        r[3] = bus.Read32(frame + 12);
        r[12] = bus.Read32(frame + 16);
        r[14] = bus.Read32(frame + 20);
        flowChanged = true;
        r[15] = bus.Read32(frame + 24) & ~1u;
        uint xpsr = bus.Read32(frame + 28);
        uint size = 0x20;
        if (floatingPoint)
        {
            bool upperRegisters = toSecure && StacksUpperRegisters;
            for (int i = 0; 16 > i; ++i) s[i] = bus.Read32(frame + 32 + 4 * (uint)i);
            fpscr = bus.Read32(frame + 96);
            for (int i = 16; upperRegisters && 32 > i; ++i) s[i] = bus.Read32(frame + 40 + 4 * (uint)i);
            size = upperRegisters ? 0xA8u : 0x68;
        }
        floatingPointControl = (floatingPoint ? FloatingPointActive : 0)
            | (toSecure && 0 != (xpsr & FrameSecureFloatingPoint) ? SecureFloatingPointActive : 0);
        r[13] = frame + size + (0 != (xpsr & FrameRealigned) ? 4u : 0);
        SetApsr(xpsr, true);
        itState = ((xpsr >> 25) & 3) | ((xpsr >> 10) & 0x3F) << 2;
        keepItState = true;
        Ipsr = toThread ? 0 : (int)(xpsr & 0x1FF);
        SetInterruptLines(interruptLines);
        if (toThread && 0 != (exceptionBank.Scr & 2)) Sleeping = true;
        return ReturnCycles;
    }

    /// <summary>A branch that interworks (BX, BLX, POP, LDR to PC): an EXC_RETURN value in handler mode returns from
    /// the exception, and a target with bit 0 clear faults (INVSTATE). Returns the added cycles.</summary>
    int BranchWritePc(uint target)
    {
        if (HandlerMode && 0xFF00_0000 == (target & 0xFF00_0000)) return ReturnFromException(target);
        if (nonSecure && FunctionReturnAddress == (target & ~1u)) return ReturnToSecureCaller();
        flowChanged = true;
        r[15] = target & ~1u;
        return 0 == (target & 1) ? Fault(ExceptionUsageFault, FaultInvalidState) : 0;
    }

    /// <summary>Whether the core answers an access itself: the System Control Space, or the DWT.</summary>
    static bool InScs(uint address) => 0xE000_0000 == (address & 0xFFFD_0000)
        && (address & 0xFFFF) is >= 0xE000 and < 0xF000 or >= 0x1000 and < 0x2000;

    /// <summary>The Non-secure copies' addresses, which the Secure state reaches them at.</summary>
    const uint NonSecureAlias = 0x0002_0000;

    /// <summary>The access to the System Control Space under way is to the Non-secure state's registers.</summary>
    bool scsNonSecure;

    /// <summary>The System Control Space at <paramref name="address"/>, read or (with <paramref name="value"/>) written: the
    /// present state's registers, or from the Secure state the Non-secure ones at their alias. Unprivileged accesses fault,
    /// and the alias reads as zero from the Non-secure state.</summary>
    uint AccessScs(uint address, uint? value, uint lanes = 0xFFFF_FFFF)
    {
        if (!Privileged || unprivilegedAccess) throw new ArmBusException(address, null != value);
        bool alias = 0 != (address & NonSecureAlias);
        if (alias && nonSecure) return 0;
        var present = bank;
        scsNonSecure = nonSecure || alias;
        if (alias) bank = nonSecureBank;
        try
        {
            if (value is not uint written) return ReadScs(address & ~NonSecureAlias);
            WriteScs(address & ~NonSecureAlias, written, lanes);
            return 0;
        }
        finally
        {
            bank = present;
        }
    }

    // The DWT's cycle counter: CYCCNT counts the core's cycles while DEMCR.TRCENA and DWT_CTRL.CYCCNTENA are both set.
    uint dwtControl, cycleCountBase;
    ulong cycleCountOrigin;

    bool CycleCounting => 0 != (dwtControl & 1) && 0 != (otherScs.GetValueOrDefault(0xDFCu) & (1u << 24));

    /// <summary>Folds the cycles counted so far into CYCCNT, before a change to what counts.</summary>
    void SnapshotCycleCount()
    {
        if (CycleCounting) cycleCountBase += (uint)(Cycles - cycleCountOrigin);
        cycleCountOrigin = Cycles;
    }

    /// <summary>DWT_CTRL (the written value; its read-only fields read 0) and CYCCNT; the other DWT registers read 0.
    /// </summary>
    uint ReadDwt(uint offset) => offset switch
    {
        0x000 => dwtControl,
        0x004 => CycleCounting ? cycleCountBase + (uint)(Cycles - cycleCountOrigin) : cycleCountBase,
        _ => 0,
    };

    void WriteDwt(uint offset, uint value)
    {
        SnapshotCycleCount();
        if (0x000 == offset) dwtControl = value & 0x0FFF_FFFF;
        else if (0x004 == offset) cycleCountBase = value;
    }

    bool UnalignedTrap => 0 != (ccr & 8);

    uint Load32(uint address)
    {
        if (InScs(address)) return AccessScs(address & ~3u, null);
        if (checksData) CheckData(address, 4, false);
        accessWaitCycles += bus.AccessWaitCycles(address, 4, false);
        if (0 == (address & 3)) return bus.Read32(address);
        if (UnalignedTrap) throw new UnalignedAccess();
        ++extraTransfers;
        return (uint)(bus.Read8(address) | bus.Read8(address + 1) << 8 | bus.Read8(address + 2) << 16 | bus.Read8(address + 3) << 24);
    }

    uint Load16(uint address)
    {
        if (InScs(address)) return (AccessScs(address & ~3u, null) >> (int)(8 * (address & 2))) & 0xFFFF;
        if (checksData) CheckData(address, 2, false);
        accessWaitCycles += bus.AccessWaitCycles(address, 2, false);
        if (0 == (address & 1)) return bus.Read16(address);
        if (UnalignedTrap) throw new UnalignedAccess();
        if (3 == (address & 3)) ++extraTransfers;
        return (uint)(bus.Read8(address) | bus.Read8(address + 1) << 8);
    }

    uint Load8(uint address)
    {
        if (InScs(address)) return (AccessScs(address & ~3u, null) >> (int)(8 * (address & 3))) & 0xFF;
        if (checksData) CheckData(address, 1, false);
        accessWaitCycles += bus.AccessWaitCycles(address, 1, false);
        return bus.Read8(address);
    }

    void Store32(uint address, uint value)
    {
        if (InScs(address))
        {
            AccessScs(address & ~3u, value);
            return;
        }
        if (checksData) CheckData(address, 4, true);
        accessWaitCycles += bus.AccessWaitCycles(address, 4, true);
        if (0 == (address & 3))
        {
            bus.Write32(address, value);
            return;
        }
        if (UnalignedTrap) throw new UnalignedAccess();
        extraTransfers += 0 != (address & 1) ? 2 : 1;
        for (int i = 0; 4 > i; ++i) bus.Write8(address + (uint)i, (byte)(value >> (8 * i)));
    }

    void Store16(uint address, uint value)
    {
        if (InScs(address))
        {
            WriteScsPart(address, value, 0xFFFF);
            return;
        }
        if (checksData) CheckData(address, 2, true);
        accessWaitCycles += bus.AccessWaitCycles(address, 2, true);
        if (0 == (address & 1))
        {
            bus.Write16(address, (ushort)value);
            return;
        }
        if (UnalignedTrap) throw new UnalignedAccess();
        if (3 == (address & 3)) ++extraTransfers;
        bus.Write8(address, (byte)value);
        bus.Write8(address + 1, (byte)(value >> 8));
    }

    void Store8(uint address, uint value)
    {
        if (InScs(address)) WriteScsPart(address, value, 0xFF);
        else
        {
            if (checksData) CheckData(address, 1, true);
            accessWaitCycles += bus.AccessWaitCycles(address, 1, true);
            bus.Write8(address, (byte)value);
        }
    }

    /// <summary>An aligned word access the instruction requires (LDM, STM, LDRD, STRD, LDREX, STREX): an unaligned
    /// address faults.</summary>
    uint LoadAligned32(uint address)
    {
        if (0 != (address & 3)) throw new UnalignedAccess();
        return Load32(address);
    }

    void StoreAligned32(uint address, uint value)
    {
        if (0 != (address & 3)) throw new UnalignedAccess();
        Store32(address, value);
    }

    /// <summary>An unaligned access that faults (UNALIGNED).</summary>
    sealed class UnalignedAccess : Exception;

    void WriteScsPart(uint address, uint value, uint mask)
    {
        int shift = (int)(8 * (address & 3));
        uint word = address & ~3u;
        AccessScs(word, (AccessScs(word, null) & ~(mask << shift)) | ((value & mask) << shift), mask << shift);
    }

    uint PriorityWord(int first)
    {
        uint value = 0;
        for (int i = 0; 4 > i; ++i)
            if (exceptionCount > first + i && Controls(first + i, scsNonSecure))
                value |= (uint)priority[ExceptionIndex(first + i, scsNonSecure)] << (8 * i);
        return value;
    }

    void SetPriorityWord(int first, uint value, uint lanes)
    {
        byte mask = (byte)(0xFF << (8 - PriorityBits));
        for (int i = 0; 4 > i; ++i)
            if (0 != (lanes & (0xFFu << (8 * i))) && exceptionCount > first + i && Controls(first + i, scsNonSecure))
                priority[ExceptionIndex(first + i, scsNonSecure)] = (byte)((value >> (8 * i)) & mask);
    }

    // SHCSR's enables: MemManage and UsageFault are banked; BusFault's and SecureFault's are the Secure state's.
    const uint MemManageEnable = 1u << 16, BusFaultEnable = 1u << 17, UsageFaultEnable = 1u << 18, SecureFaultEnable = 1u << 19;

    uint ReadShcsr()
    {
        bool Active(int exception) => Controls(exception, scsNonSecure) && active[ExceptionIndex(exception, scsNonSecure)];
        bool Pending(int exception) => Controls(exception, scsNonSecure) && pending[ExceptionIndex(exception, scsNonSecure)];
        uint enables = bank.Shcsr | (Controls(ExceptionBusFault, scsNonSecure) ? secureBank.Shcsr & BusFaultEnable : 0);
        return enables | (Active(ExceptionMemManage) ? 1u : 0) | (Active(ExceptionBusFault) ? 2u : 0)
            | (Active(ExceptionUsageFault) ? 8u : 0) | (Active(ExceptionSecureFault) ? 1u << 4 : 0)
            | (Active(ExceptionSvCall) ? 1u << 7 : 0) | (Active(ExceptionPendSv) ? 1u << 10 : 0)
            | (Active(ExceptionSysTick) ? 1u << 11 : 0) | (Pending(ExceptionUsageFault) ? 1u << 12 : 0)
            | (Pending(ExceptionMemManage) ? 1u << 13 : 0) | (Pending(ExceptionBusFault) ? 1u << 14 : 0)
            | (Pending(ExceptionSvCall) ? 1u << 15 : 0);
    }

    void WriteShcsr(uint value)
    {
        const uint banked = MemManageEnable | UsageFaultEnable;
        bank.Shcsr = (bank.Shcsr & ~banked) | (value & banked);
        uint shared = !scsNonSecure ? BusFaultEnable | SecureFaultEnable : FaultsTargetNonSecure ? BusFaultEnable : 0;
        secureBank.Shcsr = (secureBank.Shcsr & ~shared) | (value & shared);
    }

    /// <summary>The bits of CFSR that the access reaches: BFSR is the Secure state's unless AIRCR.BFHFNMINS is set.</summary>
    uint BusFaultBits => scsNonSecure && !FaultsTargetNonSecure ? 0 : 0xFF00u;

    uint VisibleInterrupts(int word) => scsNonSecure ? interruptTargets[word] : uint.MaxValue;

    uint ExternalBits(bool[] flags, int word)
    {
        uint bits = 0;
        if (interruptTargets.Length <= word) return 0;
        for (int i = 0; 32 > i; ++i)
        {
            int e = ExternalBase + word * 32 + i;
            if (exceptionCount > e && flags[e]) bits |= 1u << i;
        }
        return bits & VisibleInterrupts(word);
    }

    uint ReadScs(uint address)
    {
        if (DwtHigh > address) return ReadDwt(address - DwtLow);
        uint offset = address - ScsLow;
        int words = interruptEnable.Length;
        switch (offset)
        {
            case 0x004: return (uint)(words - 1);
            case 0x010:
            {
                uint value = sysTickControl;
                sysTickControl &= ~(1u << 16);
                return value;
            }
            case 0x014: return sysTickReload;
            case 0x018: return sysTickCurrent;
            case 0x01C: return SysTickCalibration;
            case >= 0x100 and < 0x140: return (offset - 0x100) / 4 < words ? interruptEnable[(offset - 0x100) / 4] & VisibleInterrupts((int)(offset - 0x100) / 4) : 0;
            case >= 0x180 and < 0x1C0: return (offset - 0x180) / 4 < words ? interruptEnable[(offset - 0x180) / 4] & VisibleInterrupts((int)(offset - 0x180) / 4) : 0;
            case >= 0x200 and < 0x240: return ExternalBits(pending, (int)(offset - 0x200) / 4);
            case >= 0x280 and < 0x2C0: return ExternalBits(pending, (int)(offset - 0x280) / 4);
            case >= 0x300 and < 0x340: return ExternalBits(active, (int)(offset - 0x300) / 4);
            case >= 0x380 and < 0x3C0: return !scsNonSecure && (offset - 0x380) / 4 < words ? interruptTargets[(offset - 0x380) / 4] : 0;
            case >= 0x400 and < 0x5F0: return PriorityWord(ExternalBase + (int)(offset - 0x400));
            case 0xD00: return CpuId;
            case 0xD04:
            {
                int pendingNumber = PendingException();
                // The Non-secure state does not learn the number of an exception that targets the Secure state.
                if (scsNonSecure && !TargetsNonSecure(pendingNumber)) pendingNumber = 0;
                bool externalPending = false;
                for (int e = ExternalBase; exceptionCount > e; ++e) externalPending |= pending[e];
                int activeCount = 0;
                for (int e = 1; Exceptions > e; ++e)
                    if (active[e]) ++activeCount;
                return (pending[ExceptionNmi] && Controls(ExceptionNmi, scsNonSecure) ? 1u << 31 : 0)
                    | (pending[ExceptionIndex(ExceptionPendSv, scsNonSecure)] ? 1u << 28 : 0)
                    | (pending[ExceptionIndex(ExceptionSysTick, scsNonSecure)] ? 1u << 26 : 0) | (externalPending ? 1u << 22 : 0)
                    | (uint)ExceptionNumber(pendingNumber) << 12 | (1 >= activeCount ? 1u << 11 : 0) | (uint)Ipsr;
            }
            case 0xD08: return Vtor;
            case 0xD0C: return 0xFA05_0000 | priorityGroup << 8 | (scsNonSecure ? securityControl & BusHardNmiNonSecure : securityControl);
            case 0xD10: return scr;
            case 0xD14: return ccr;
            case 0xD18: return PriorityWord(4);
            case 0xD1C: return PriorityWord(8);
            case 0xD20: return PriorityWord(12);
            case 0xD24: return ReadShcsr();
            case 0xD28: return (bank.Cfsr & ~0xFF00u) | (secureBank.Cfsr & BusFaultBits);
            case 0xD2C: return hfsr;
            case 0xD34: return mmfar;
            case 0xD38: return bfar;
            case 0xD90: return MpuRegions << 8;
            case 0xD94: return mpuControl;
            case 0xD98: return mpuRegionNumber;
            case 0xD9C: return mpuBase[mpuRegionNumber];
            case 0xDA0: return mpuLimit[mpuRegionNumber];
            case 0xDA4 or 0xDAC or 0xDB4: return mpuBase[MpuAlias(offset)];
            case 0xDA8 or 0xDB0 or 0xDB8: return mpuLimit[MpuAlias(offset)];
            case >= 0xDD0 and <= 0xDE8 when scsNonSecure: return 0;
            case 0xDD0: return sauControl;
            case 0xDD4: return SauRegions;
            case 0xDD8: return sauRegionNumber;
            case 0xDDC: return sauBase[sauRegionNumber];
            case 0xDE0: return sauLimit[sauRegionNumber];
            case 0xDE4: return sfsr;
            case 0xDE8: return sfar;
            case 0xD88: return cpacr;
            case 0xD8C: return scsNonSecure ? 0 : nsacr;
            case 0xF34: return fpccr;
            case 0xF38: return fpcar;
            case 0xF3C: return fpdscr;
            // MVFR0, MVFR1, MVFR2: single precision, square root, divide, FMA, and the v8 additions.
            case 0xF40: return 0x1011_0021;
            case 0xF44: return 0x1100_0011;
            case 0xF48: return 0x0000_0040;
            default: return otherScs.GetValueOrDefault(offset);
        }
    }

    void WriteScs(uint address, uint value, uint lanes = 0xFFFF_FFFF)
    {
        if (DwtHigh > address)
        {
            WriteDwt(address - DwtLow, value);
            return;
        }
        uint offset = address - ScsLow;
        if (0xDFC == offset) SnapshotCycleCount();
        int words = interruptEnable.Length;
        bool rulesChanged = false;
        switch (offset)
        {
            case 0x010: sysTickControl = (sysTickControl & (1u << 16)) | (value & 7); break;
            case 0x014: sysTickReload = value & 0xFF_FFFF; break;
            case 0x018:
                sysTickCurrent = 0;
                sysTickControl &= ~(1u << 16);
                break;
            case >= 0x100 and < 0x140:
                if ((offset - 0x100) / 4 < words) interruptEnable[(offset - 0x100) / 4] |= value & VisibleInterrupts((int)(offset - 0x100) / 4);
                mayHavePending = true;
                break;
            case >= 0x180 and < 0x1C0:
                if ((offset - 0x180) / 4 < words) interruptEnable[(offset - 0x180) / 4] &= ~(value & VisibleInterrupts((int)(offset - 0x180) / 4));
                break;
            case >= 0x200 and < 0x240:
            case >= 0x280 and < 0x2C0:
            {
                bool set = 0x280 > offset;
                int word = (int)((offset & 0x3F) / 4);
                for (int i = 0; 32 > i; ++i)
                {
                    int e = ExternalBase + word * 32 + i;
                    if (exceptionCount <= e || 0 == (value & (1u << i)) || !Controls(e, scsNonSecure)) continue;
                    if (set) SetPending(e);
                    else pending[e] = false;
                }
                mayHavePending = true;
                break;
            }
            case >= 0x380 and < 0x3C0:
                if (!scsNonSecure && (offset - 0x380) / 4 < words) interruptTargets[(offset - 0x380) / 4] = value;
                mayHavePending = true;
                break;
            case >= 0x400 and < 0x5F0:
                SetPriorityWord(ExternalBase + (int)(offset - 0x400), value, lanes);
                mayHavePending = true;
                break;
            case 0xD04:
                if (0 != (value & (1u << 31)) && Controls(ExceptionNmi, scsNonSecure)) SetPending(ExceptionNmi);
                if (0 != (value & (1u << 28))) SetPending(ExceptionIndex(ExceptionPendSv, scsNonSecure));
                if (0 != (value & (1u << 27))) pending[ExceptionIndex(ExceptionPendSv, scsNonSecure)] = false;
                if (0 != (value & (1u << 26))) SetPending(ExceptionIndex(ExceptionSysTick, scsNonSecure));
                if (0 != (value & (1u << 25))) pending[ExceptionIndex(ExceptionSysTick, scsNonSecure)] = false;
                break;
            case 0xD08: Vtor = value & ~0x7Fu; break;
            case 0xD0C:
                if (0x05FA != value >> 16) break;
                priorityGroup = (value >> 8) & 7;
                bool resets = 0 != (value & 4) && (!scsNonSecure || 0 == (securityControl & SystemResetSecureOnly));
                if (!scsNonSecure) securityControl = value & (PrioritizeSecure | BusHardNmiNonSecure | SystemResetSecureOnly);
                mayHavePending = true;
                if (resets) SystemResetRequested?.Invoke();
                break;
            case 0xD10: scr = value & (scsNonSecure ? 0x16u : 0x1E); break;
            case 0xD14: ccr = (value & 0x0007_031A) | 0x200; break;
            case 0xD18: SetPriorityWord(4, value, lanes & 0xFFFF_FFFF); mayHavePending = true; break;
            case 0xD1C: SetPriorityWord(8, value, lanes); mayHavePending = true; break;
            case 0xD20: SetPriorityWord(12, value, lanes); mayHavePending = true; break;
            case 0xD24: WriteShcsr(value); mayHavePending = true; break;
            case 0xD28:
                bank.Cfsr &= ~(value & ~0xFF00u);
                secureBank.Cfsr &= ~(value & BusFaultBits);
                break;
            case 0xD2C: hfsr &= ~value; break;
            case 0xD34: mmfar = value; break;
            case 0xD38: bfar = value; break;
            case 0xD94:
                mpuControl = value & 7;
                rulesChanged = true;
                break;
            case 0xD98: mpuRegionNumber = value & (MpuRegions - 1); break;
            case 0xD9C:
                mpuBase[mpuRegionNumber] = value;
                rulesChanged = true;
                break;
            // RLAR bit 4 (PXN) is Armv8.1-M; it is RES0 here.
            case 0xDA0:
                mpuLimit[mpuRegionNumber] = value & ~0x10u;
                rulesChanged = true;
                break;
            case 0xDA4 or 0xDAC or 0xDB4: mpuBase[MpuAlias(offset)] = value; rulesChanged = true; break;
            case 0xDA8 or 0xDB0 or 0xDB8: mpuLimit[MpuAlias(offset)] = value & ~0x10u; rulesChanged = true; break;
            case >= 0xDD0 and <= 0xDE8 when scsNonSecure: break;
            case 0xDD0: sauControl = value & 3; rulesChanged = true; break;
            case 0xDD8: sauRegionNumber = value & (SauRegions - 1); break;
            case 0xDDC: sauBase[sauRegionNumber] = value & ~0x1Fu; rulesChanged = true; break;
            case 0xDE0: sauLimit[sauRegionNumber] = value & ~0x1Cu; rulesChanged = true; break;
            case 0xD88: cpacr = value & CpacrWritable; break;
            case 0xDE4: sfsr &= ~value; break;
            case 0xDE8: sfar = value; break;
            case 0xD8C:
                if (!scsNonSecure) nsacr = value;
                break;
            case 0xF00:
                if (ExternalInterrupts > (int)(value & 0x1FF) && Controls(ExternalBase + (int)(value & 0x1FF), scsNonSecure)) SetPending(ExternalBase + (int)(value & 0x1FF));
                break;
            case 0xF34: fpccr = value; break;
            case 0xF38: fpcar = value & ~7u; break;
            case 0xF3C: fpdscr = value & 0x07C0_0000; break;
            default: otherScs[offset] = value; break;
        }
        if (!rulesChanged) return;
        Array.Clear(remembered);
        AccessRulesChanged();
    }
}

/// <summary>An IDAU's attribution of an address: exempt from security checks, non-secure, or secure (and then
/// possibly non-secure callable), with the IDAU's region number when it has one.</summary>
public readonly record struct IdauAttribution(bool Exempt, bool NonSecure, bool NonSecureCallable, int Region,
    bool RegionValid);
