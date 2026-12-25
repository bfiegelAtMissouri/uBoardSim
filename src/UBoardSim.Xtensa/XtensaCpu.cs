// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace UBoardSim.Xtensa;

/// <summary>The kinds of interrupt an interrupt number can be (the Xtensa configuration's interrupt types).</summary>
public enum XtensaInterruptType
{
    /// <summary>Follows a level-sensitive input line.</summary>
    Level,
    /// <summary>Latched on a rising edge of an input line, cleared by INTCLEAR.</summary>
    Edge,
    /// <summary>Set by WSR.INTSET and cleared by WSR.INTCLEAR.</summary>
    Software,
    /// <summary>Set when CCOUNT reaches a CCOMPARE register, cleared by writing that CCOMPARE register.</summary>
    Timer,
    /// <summary>The performance monitor interrupt (not emulated; it is never set).</summary>
    Profiling,
    /// <summary>The non-maskable interrupt: edge-triggered, taken whatever INTENABLE and PS.INTLEVEL hold.</summary>
    Nmi,
}

/// <summary>
/// The Xtensa LX7 core of the ESP32-S3 (configuration LX7.0.12): 64 physical address registers in windows of 16,
/// zero-overhead loops, 32-bit multiply and divide, MAC16, booleans, single precision floating point, exception
/// architecture 2 with 32 interrupts at 7 levels, and 3 CCOMPARE timers.
/// </summary>
public sealed partial class XtensaCpu
{
    // Exception causes (EXCCAUSE).
    public const int IllegalInstructionCause = 0;
    public const int SyscallCause = 1;
    public const int InstructionFetchErrorCause = 2;
    public const int LoadStoreErrorCause = 3;
    public const int Level1InterruptCause = 4;
    public const int AllocaCause = 5;
    public const int IntegerDivideByZeroCause = 6;
    public const int LoadStoreAlignmentCause = 9;
    public const int InstructionFetchProhibitedCause = 20;
    public const int LoadProhibitedCause = 28;
    public const int StoreProhibitedCause = 29;
    public const int Coprocessor0DisabledCause = 32;

    // Special register numbers.
    public const int LBEG = 0, LEND = 1, LCOUNT = 2, SAR = 3, BR = 4, LITBASE = 5, SCOMPARE1 = 12, ACCLO = 16,
        ACCHI = 17, M0 = 32, WINDOWBASE = 72, WINDOWSTART = 73, ATOMCTL = 99, MEMCTL = 97, IBREAKENABLE = 96, IBREAKA0 = 128, DBREAKA0 = 144, DBREAKC0 = 160, CONFIGID0 = 176, CONFIGID1 = 208, ICOUNTLEVEL = 237, EPC1 = 177, DEPC = 192, EPS2 = 194,
        EXCSAVE1 = 209, CPENABLE = 224, INTERRUPT = 226, INTCLEAR = 227, INTENABLE = 228, PS = 230, VECBASE = 231,
        EXCCAUSE = 232, DEBUGCAUSE = 233, CCOUNT = 234, PRID = 235, EXCVADDR = 238, CCOMPARE0 = 240;

    // User register numbers.
    public const int THREADPTR = 231, FCR = 232, FSR = 233;

    // PS fields.
    const uint PsIntLevel = 0xF;
    const uint PsExcm = 1u << 4;
    const uint PsUm = 1u << 5;
    const int PsOwbShift = 8;
    const uint PsOwb = 0xFu << PsOwbShift;
    const int PsCallIncShift = 16;
    const uint PsCallInc = 3u << PsCallIncShift;
    const uint PsWoe = 1u << 18;
    const uint PsMask = 0x0007_0F3F;

    /// <summary>The level at which PS.EXCM masks interrupts (XCHAL_EXCM_LEVEL).</summary>
    public const int ExcmLevel = 3;

    /// <summary>The debug exception level (XCHAL_DEBUGLEVEL).</summary>
    public const int DebugLevel = 6;

    /// <summary>The level of each interrupt number of the ESP32-S3 core.</summary>
    public static readonly int[] InterruptLevels =
        [1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 3, 1, 1, 7, 3, 5, 1, 1, 2, 2, 2, 3, 3, 4, 4, 5, 3, 4, 3, 4, 5];

    /// <summary>The type of each interrupt number of the ESP32-S3 core.</summary>
    public static readonly XtensaInterruptType[] InterruptTypes = BuildInterruptTypes();

    /// <summary>The interrupt numbers that the CCOMPARE0, CCOMPARE1, and CCOMPARE2 timers set.</summary>
    public static readonly int[] TimerInterrupts = [6, 15, 16];

    static XtensaInterruptType[] BuildInterruptTypes()
    {
        var types = new XtensaInterruptType[32];
        foreach (int n in new[] { 10, 22, 28, 30 }) types[n] = XtensaInterruptType.Edge;
        types[6] = types[15] = types[16] = XtensaInterruptType.Timer;
        types[7] = types[29] = XtensaInterruptType.Software;
        types[11] = XtensaInterruptType.Profiling;
        types[14] = XtensaInterruptType.Nmi;
        return types;
    }

    static readonly uint[] InterruptVectorOffsets = [0, 0, 0x180, 0x1C0, 0x200, 0x240, 0x280, 0x2C0];
    const uint KernelVectorOffset = 0x300;
    const uint UserVectorOffset = 0x340;
    const uint DoubleVectorOffset = 0x3C0;
    static readonly uint[] OverflowVectorOffsets = [0, 0x00, 0x80, 0x100];
    static readonly uint[] UnderflowVectorOffsets = [0, 0x40, 0xC0, 0x140];

    /// <summary>The reset value of VECBASE (XCHAL_VECBASE_RESET_VADDR).</summary>
    public const uint ResetVecbase = 0x4000_0000;

    /// <summary>The reset vector (XCHAL_RESET_VECTOR_VADDR).</summary>
    public const uint ResetVector = 0x4000_0400;

    IXtensaBus bus;
    readonly uint[] physical = new uint[64];
    readonly uint[] specialRegisters = new uint[256];
    readonly uint[] userRegisters = new uint[256];
    readonly uint[] floatRegisters = new uint[16];
    // The interrupts that INTENABLE and the NMI let through, and LEND, kept beside the array for the check at each instruction.
    uint enabledInterrupts, loopEnd;
    uint softwareInterrupts;
    uint edgeInterrupts;
    uint levelLines;
    uint timerInterrupts;

    public XtensaCpu(IXtensaBus bus)
    {
        this.bus = bus;
        Reset();
    }

    /// <summary>The address of the next instruction.</summary>
    public uint Pc { get; set; }

    /// <summary>True while WAITI waits for an interrupt.</summary>
    public bool Waiting { get; private set; }

    /// <summary>The number of cycles since reset, one for each instruction unless <see cref="Timing"/> gives them more.
    /// </summary>
    public long Cycles
    {
        get => cycles;
        private set
        {
            uint count = CycleCount;
            cycles = value;
            CycleCount = count;
        }
    }

    // CCOUNT is kept as its distance from the number of cycles, so that an instruction advances one number; and the earliest
    // CCOMPARE as the number of cycles at which CCOUNT reaches it.
    long cycles, nextTimer;
    uint cycleOffset;

    uint CycleCount
    {
        get => (uint)cycles + cycleOffset;
        set
        {
            cycleOffset = value - (uint)cycles;
            ScheduleTimers();
        }
    }

    void ScheduleTimers()
    {
        uint count = CycleCount;
        long least = 1L << 32;
        for (int n = 0; 3 > n; ++n)
        {
            uint distance = specialRegisters[CCOMPARE0 + n] - count;
            if (0 != distance) least = Math.Min(least, distance);
        }
        nextTimer = cycles + least;
    }

    /// <summary>The processor ID (PRID). The ESP32-S3 reads 0xCDCD on core 0 and 0xABAB on core 1.</summary>
    public uint ProcessorId { get => specialRegisters[PRID]; set => specialRegisters[PRID] = value; }

    /// <summary>Called for BREAK and BREAK.N with the two immediates. Return true if the host handled it (for example
    /// to stop a test); otherwise the core takes the debug exception if PS.INTLEVEL is below the debug level.</summary>
    public Func<XtensaCpu, int, int, bool>? Break { get; set; }

    /// <summary>Called for SIMCALL. Return true if the host handled it; otherwise SIMCALL does nothing, as on hardware
    /// without a simulator.</summary>
    public Func<XtensaCpu, bool>? SimCall { get; set; }

    /// <summary>Configuration options this core lacks: their instructions, and the special and user registers that
    /// only they have, take the IllegalInstruction exception.</summary>
    public XtensaMissingOptions Missing { get; init; }

    /// <summary>An Xtensa LX6 core as in the classic ESP32: its configuration ID registers (esp32sim,
    /// esp32/src/soc.rs) and its user registers 234 to 236.</summary>
    public bool Lx6 { get; init; }

    /// <summary>Puts the core in its reset state and sets the PC to the reset vector.</summary>
    public void Reset()
    {
        uint prid = specialRegisters[PRID];
        Array.Clear(physical);
        Array.Clear(specialRegisters);
        BreakpointsChanged();
        WatchpointsChanged();
        Array.Clear(userRegisters);
        Array.Clear(floatRegisters);
        Array.Clear(qRegisters);
        softwareInterrupts = edgeInterrupts = levelLines = timerInterrupts = 0;
        specialRegisters[PS] = PsExcm | PsIntLevel;
        specialRegisters[VECBASE] = ResetVecbase;
        loopEnd = 0;
        enabledInterrupts = NmiBit;
        WindowBase = 0;
        WindowStart = 1;
        specialRegisters[PRID] = 0 == prid ? 0xCDCD : prid;
        // Values read on ESP32-S3 silicon after reset (esp32sim, xtensa-lx7/src/state.rs): CPENABLE 0xFF, MEMCTL 1,
        // and the two configuration ID registers.
        specialRegisters[CPENABLE] = 0xFF;
        specialRegisters[MEMCTL] = 1;
        specialRegisters[CONFIGID0] = Lx6 ? 0xC2BC_FFFEu : 0xC2EC_FAFE;
        specialRegisters[CONFIGID1] = Lx6 ? 0x1CC5_FE96u : 0x22F8_6EDF;
        Pc = ResetVector;
        Waiting = false;
        cycles = 0;
        CycleCount = 0;
        ForgetTiming();
    }

    // ------------------------------------------------------------------------------------------------ Registers

    // WINDOWBASE, and the physical number of a0.
    int window;

    int WindowBase
    {
        get => window >> 2;
        set
        {
            window = value << 2;
            FindCallers();
        }
    }

    uint WindowStart
    {
        get => specialRegisters[WINDOWSTART];
        set
        {
            specialRegisters[WINDOWSTART] = value;
            FindCallers();
        }
    }

    uint LoopEnd
    {
        set => specialRegisters[LEND] = loopEnd = value;
    }

    // The first address register of the current window that belongs to a caller's frame, or 16 if none does.
    int callersFirst;

    void FindCallers() =>
        callersFirst = WindowStartBit(WindowBase + 1) ? 4 : WindowStartBit(WindowBase + 2) ? 8 : WindowStartBit(WindowBase + 3) ? 12 : 16;

    ref uint Address(int n) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(physical), (window + n) & 63);

    /// <summary>Address register a<paramref name="n"/> of the current window.</summary>
    public uint GetA(int n) => Address(n);

    /// <summary>Sets address register a<paramref name="n"/> of the current window.</summary>
    public void SetA(int n, uint value) => Address(n) = value;

    /// <summary>One of the 64 physical address registers.</summary>
    public uint GetPhysical(int n) => physical[n & 63];

    /// <summary>Sets physical address register <paramref name="n"/> (AR0 to AR63), as a debugger does.</summary>
    public void SetPhysical(int n, uint value) => physical[n & 63] = value;

    /// <summary>The bits of floating point register f<paramref name="n"/>.</summary>
    public uint GetF(int n) => floatRegisters[n];

    public void SetF(int n, uint bits) => floatRegisters[n] = bits;

    /// <summary>A special register as RSR reads it.</summary>
    public uint ReadSpecial(int sr) => sr switch
    {
        INTERRUPT => Interrupts,
        ACCHI => (uint)(sbyte)specialRegisters[ACCHI],
        CCOUNT => CycleCount,
        WINDOWBASE => (uint)WindowBase,
        _ => specialRegisters[sr],
    };

    /// <summary>A special register as WSR writes it.</summary>
    public void WriteSpecial(int sr, uint value)
    {
        switch (sr)
        {
            case LCOUNT: case LBEG: case LITBASE: case SCOMPARE1: case ACCLO:
                specialRegisters[sr] = value;
                break;
            case SAR: specialRegisters[sr] = value & 0x3F; break;
            case BR: specialRegisters[sr] = value & 0xFFFF; break;
            case ACCHI: specialRegisters[sr] = value & 0xFF; break;
            case WINDOWBASE: WindowBase = (int)(value & 0xF); break;
            case CCOUNT: CycleCount = value; break;
            case WINDOWSTART: WindowStart = value & 0xFFFF; break;
            case PS: specialRegisters[sr] = value & PsMask; break;
            case INTERRUPT: softwareInterrupts |= value & SoftwareMask; break;
            case INTCLEAR:
                softwareInterrupts &= ~value;
                edgeInterrupts &= ~(value & ~NmiBit);
                break;
            case LEND: LoopEnd = value; break;
            case INTENABLE:
                specialRegisters[sr] = value;
                enabledInterrupts = value | NmiBit;
                break;
            case CCOMPARE0: case CCOMPARE0 + 1: case CCOMPARE0 + 2:
                specialRegisters[sr] = value;
                timerInterrupts &= ~(1u << TimerInterrupts[sr - CCOMPARE0]);
                ScheduleTimers();
                break;
            case CPENABLE: specialRegisters[sr] = value & 0xFF; break;
            case VECBASE: specialRegisters[sr] = value & ~0x3FFu; break;
            case EXCCAUSE: specialRegisters[sr] = value & 0x3F; break;
            case ICOUNTLEVEL: specialRegisters[sr] = value & 0xF; break;
            case IBREAKENABLE: case IBREAKA0: case IBREAKA0 + 1:
                specialRegisters[sr] = IBREAKENABLE == sr ? value & 3 : value;
                BreakpointsChanged();
                break;
            case DBREAKA0: case DBREAKA0 + 1: case DBREAKC0: case DBREAKC0 + 1:
                specialRegisters[sr] = value;
                WatchpointsChanged();
                break;
            case PRID: case CONFIGID0: case CONFIGID1: case DEBUGCAUSE: break;
            default: specialRegisters[sr] = value; break;
        }
    }

    /// <summary>A user register as RUR reads it.</summary>
    public uint ReadUser(int ur) => userRegisters[ur];

    /// <summary>A user register as WUR writes it.</summary>
    public void WriteUser(int ur, uint value)
    {
        if (HasPie && GPIO_OUT == ur) SetGpioOut(value);
        else userRegisters[ur] = HasPie && FCR != ur && FSR != ur ? MaskUser(ur, value) : value;
    }

    // ------------------------------------------------------------------------------------------------ Interrupts

    static uint MaskOf(XtensaInterruptType type)
    {
        uint mask = 0;
        for (int n = 0; 32 > n; ++n)
            if (type == InterruptTypes[n]) mask |= 1u << n;
        return mask;
    }

    static readonly uint SoftwareMask = MaskOf(XtensaInterruptType.Software);
    static readonly uint EdgeMask = MaskOf(XtensaInterruptType.Edge) | MaskOf(XtensaInterruptType.Nmi);
    static readonly uint LevelMask = MaskOf(XtensaInterruptType.Level);
    const uint NmiBit = 1u << 14;

    /// <summary>The INTERRUPT register: the interrupts now requested.</summary>
    public uint Interrupts => softwareInterrupts | edgeInterrupts | (levelLines & LevelMask) | timerInterrupts;

    /// <summary>Sets the input line of an external interrupt. A level interrupt follows the line; an edge interrupt (and
    /// the NMI) is latched when the line rises.</summary>
    public void SetInterruptLine(int n, bool high)
    {
        uint bit = 1u << n;
        bool wasHigh = 0 != (levelLines & bit);
        if (high) levelLines |= bit; else levelLines &= ~bit;
        if (high && !wasHigh && 0 != (EdgeMask & bit)) edgeInterrupts |= bit;
    }

    /// <summary>True if an interrupt would be taken before the next instruction.</summary>
    public bool InterruptPending
    {
        get
        {
            uint enabled = Interrupts & enabledInterrupts;
            if (0 == enabled) return false;
            if (0 != (enabled & NmiBit)) return true;
            uint ps = specialRegisters[PS];
            int current = (int)(ps & PsIntLevel);
            if (0 != (ps & PsExcm) && ExcmLevel > current) current = ExcmLevel;
            for (uint bits = enabled; 0 != bits; bits &= bits - 1)
                if (InterruptLevels[BitOperations.TrailingZeroCount(bits)] > current) return true;
            return false;
        }
    }

    /// <summary>Sets all 32 interrupt input lines at once (bit n is line n), as <see cref="SetInterruptLine"/> does for
    /// each.</summary>
    public void SetInterruptLines(uint lines)
    {
        uint rising = lines & ~levelLines;
        levelLines = lines;
        edgeInterrupts |= rising & EdgeMask;
    }

    /// <summary>Lets <paramref name="passed"/> cycles pass while the core waits in WAITI (CCOUNT counts them and the
    /// CCOMPARE timers fire), without stepping.</summary>
    public void AdvanceWhileWaiting(uint passed)
    {
        if (0 == passed) return;
        uint before = CycleCount;
        for (int n = 0; 3 > n; ++n)
            if (specialRegisters[CCOMPARE0 + n] - before - 1 < passed) timerInterrupts |= 1u << TimerInterrupts[n];
        CycleCount = before + passed;
    }

    /// <summary>
    /// While the core waits in WAITI with no interrupt to take, counts up to <paramref name="maxCycles"/> cycles at
    /// once, stopping at the cycle where a CCOMPARE timer fires, and returns the cycles counted: the same as that many
    /// <see cref="Step"/> calls. Returns 0 if the core is not waiting or an interrupt is pending.
    /// </summary>
    public int SkipWait(int maxCycles)
    {
        if (!Waiting || InterruptPending || 0 >= maxCycles) return 0;
        uint skipped = (uint)maxCycles;
        uint ccount = CycleCount;
        for (int n = 0; 3 > n; ++n)
        {
            uint distance = specialRegisters[CCOMPARE0 + n] - ccount;
            if (0 != distance && distance < skipped) skipped = distance;
        }
        AdvanceWhileWaiting(skipped);
        Cycles += skipped;
        return (int)skipped;
    }

    /// <summary>The cycles a waiting core can count before a CCOMPARE timer fires.</summary>
    public uint CyclesUntilTimer
    {
        get
        {
            uint least = uint.MaxValue, ccount = CycleCount;
            for (int n = 0; 3 > n; ++n)
            {
                uint distance = specialRegisters[CCOMPARE0 + n] - ccount;
                if (0 != distance) least = Math.Min(least, distance);
            }
            return least;
        }
    }

    /// <summary>Counts <paramref name="count"/> cycles, fewer than <see cref="CyclesUntilTimer"/>, that passed while the core
    /// waited, although an interrupt may be pending now.</summary>
    public void CountPastWait(int count)
    {
        AdvanceWhileWaiting((uint)count);
        Cycles += count;
    }

    /// <summary>The number of cycles at which the last instruction of <see cref="Run"/> began.</summary>
    public long LastStart { get; private set; }

    /// <summary>Takes the highest-level requested interrupt if its level is above the current level. Returns true if one
    /// was taken.</summary>
    bool TakeInterrupt()
    {
        uint requested = Interrupts;
        uint enabled = requested & enabledInterrupts;
        if (0 == enabled) return false;
        uint ps = specialRegisters[PS];
        int current = (int)(ps & PsIntLevel);
        if (0 != (ps & PsExcm) && ExcmLevel > current) current = ExcmLevel;
        int best = 0;
        for (uint bits = enabled; 0 != bits; bits &= bits - 1)
        {
            int level = InterruptLevels[BitOperations.TrailingZeroCount(bits)];
            if (level > best) best = level;
        }
        if (best <= current && 0 == (enabled & NmiBit)) return false;
        if (0 != (enabled & NmiBit))
        {
            // The NMI is taken whatever the current level. As in esp32sim, taking it clears its request, and INTCLEAR
            // does not.
            best = InterruptLevels[14];
            edgeInterrupts &= ~NmiBit;
        }
        Waiting = false;
        if (1 == best)
        {
            GeneralException(Level1InterruptCause);
            return true;
        }
        specialRegisters[EPC1 + best - 1] = Pc;
        specialRegisters[EPS2 + best - 2] = ps;
        specialRegisters[PS] = (ps & ~PsIntLevel) | (uint)best | PsExcm;
        Pc = specialRegisters[VECBASE] + InterruptVectorOffsets[best];
        return true;
    }

    // ------------------------------------------------------------------------------------------------ Exceptions

    /// <summary>Takes a general (level 1) exception at the current PC.</summary>
    void GeneralException(int cause)
    {
        specialRegisters[EXCCAUSE] = (uint)cause;
        uint ps = specialRegisters[PS];
        uint vecbase = specialRegisters[VECBASE];
        if (0 != (ps & PsExcm))
        {
            specialRegisters[DEPC] = Pc;
            Pc = vecbase + DoubleVectorOffset;
        }
        else
        {
            specialRegisters[EPC1] = Pc;
            Pc = vecbase + (0 != (ps & PsUm) ? UserVectorOffset : KernelVectorOffset);
        }
        specialRegisters[PS] = ps | PsExcm;
    }

    void GeneralException(int cause, uint virtualAddress)
    {
        specialRegisters[EXCVADDR] = virtualAddress;
        GeneralException(cause);
    }

    bool CanDebug => DebugLevel > (specialRegisters[PS] & PsIntLevel);

    /// <summary>Takes the debug exception if PS.INTLEVEL is below the debug level.</summary>
    void DebugException(uint cause)
    {
        uint ps = specialRegisters[PS];
        if (!CanDebug) return;
        specialRegisters[DEBUGCAUSE] = cause;
        specialRegisters[EPC1 + DebugLevel - 1] = Pc;
        specialRegisters[EPS2 + DebugLevel - 2] = ps;
        specialRegisters[PS] = (ps & ~PsIntLevel) | DebugLevel | PsExcm;
        Pc = specialRegisters[VECBASE] + InterruptVectorOffsets[DebugLevel];
    }

    // ------------------------------------------------------------------------------------------------ Windows

    bool WindowStartBit(int frame) => 0 != (specialRegisters[WINDOWSTART] & (1u << (frame & 15)));

    /// <summary>The window overflow check of an instruction that names registers up to a<paramref name="highest"/>:
    /// takes the overflow exception and returns true if one of those registers belongs to a caller's frame.</summary>
    bool WindowOverflowCheck(int highest)
    {
        uint ps = specialRegisters[PS];
        if (callersFirst > highest || 0 == (ps & PsWoe) || 0 != (ps & PsExcm)) return false;
        int windowBase = WindowBase;
        int m = (windowBase + (callersFirst >> 2)) & 15;
        int size = WindowStartBit(m + 1) ? 1 : WindowStartBit(m + 2) ? 2 : 3;
        specialRegisters[PS] = (ps & ~PsOwb) | ((uint)windowBase << PsOwbShift) | PsExcm;
        WindowBase = m;
        specialRegisters[EPC1] = Pc;
        Pc = specialRegisters[VECBASE] + OverflowVectorOffsets[size];
        return true;
    }

    // ------------------------------------------------------------------------------------------------ Running

    /// <summary>Executes one instruction, or takes one interrupt, or (while waiting) counts one cycle.</summary>
    public void Step() => Run(1, null);

    /// <summary>
    /// Makes steps as <see cref="Step"/> does, at least one, until they took <paramref name="count"/> cycles or more, and
    /// returns how many they took: it stops before a step when <paramref name="attention"/> is wanted or the core waits.
    /// </summary>
    public int Run(int count, XtensaAttention? attention)
    {
        long start = cycles, end = start + count;
        while (true)
        {
            try
            {
                RunUntil(end, attention);
                return (int)(cycles - start);
            }
            catch (XtensaBusException error)
            {
                // The instruction did not get to change the PC. A core that does not take the bus's interrupt executes what the
                // bus holds, which is no instruction.
                bool waitsForInterrupt = error.Interrupts && refusedFetch != Pc;
                refusedFetch = waitsForInterrupt ? Pc : NoLine;
                if (error.Watchpoint is int watchpoint) DebugException(DebugCauseWatchpoint | (uint)watchpoint << 8);
                else if (error.Interrupts && !waitsForInterrupt) GeneralException(IllegalInstructionCause);
                else if (!waitsForInterrupt) GeneralException(error.Cause ?? (fetching ? InstructionFetchErrorCause : error.Write ? StoreProhibitedCause : LoadProhibitedCause),
                    fetching ? Pc : error.Address);
                fetching = false;
                waited = 0;
            }
            LastStart = cycles;
            if (++cycles >= nextTimer) TimersReached(1);
            if (cycles >= end || true == attention?.Wanted) return (int)(cycles - start);
        }
    }

    /// <summary>The last cycle at which <see cref="Run"/> begins an instruction that reaches what another core can reach too; it stops
    /// before a later one. The core that runs the other one's instructions in between raises it.</summary>
    public long SharedUntil
    {
        get => sharedUntil;
        set => sharedUntil = value;
    }

    long sharedUntil = long.MaxValue;

    // Apart from Run's exception handler, which would keep this loop's variables out of registers.
    void RunUntil(long end, XtensaAttention? attention)
    {
        bool timed = null != Timing;
        CodeLine line = scratch;
        uint start = 0, span = 0;
        while (true)
        {
            int taken = 1;
            if ((0 != (Interrupts & enabledInterrupts) && TakeInterrupt()) || Waiting) ++cycles;
            else
            {
                stopAt = Math.Min(end, nextTimer);
                span = 0; // the line's bytes may have changed
                do
                {
                    uint pc = Pc;
                    if (pc - start >= span) line = EnterLine(pc, out start, out span);
                    ref var entry = ref line.At(pc);
                    var traits = entry.Traits;
                    if (InstructionTraits.Shared < traits)
                    {
                        if (InstructionTraits.Undecoded == traits)
                        {
                            entry = ref DecodeInLine(line, pc);
                            traits = entry.Traits;
                        }
                        // Before its hook, which must not run twice.
                        if (0 != (traits & InstructionTraits.Shared) && cycles > sharedUntil) goto TooSoon;
                        if (0 != (traits & (InstructionTraits.Stops | InstructionTraits.Hooked))) stopAt = 0;
                        if (0 != (traits & InstructionTraits.Hooked) && true == hooks?.TryGetValue(pc, out var hook) && hook(this))
                        {
                            taken = 1;
                            ++cycles;
                            break;
                        }
                        if (0 != (traits & InstructionTraits.Hooked) && IsBreakpoint(pc) && CanDebug)
                        {
                            DebugException(DebugCauseBreakpoint);
                            taken = 1;
                            ++cycles;
                            break;
                        }
                    }
                    if (0 != (traits & InstructionTraits.Shared) && cycles > sharedUntil) goto TooSoon;
                    ref readonly var instruction = ref entry.Instruction;
                    if ((callersFirst > instruction.HighestAr || !WindowOverflowCheck(instruction.HighestAr))
                        && (0 == (traits & InstructionTraits.Checked) || CanExecute(in instruction)))
                        Execute(in instruction, pc);
                    if (timed) taken = 1 + ExtraCycles(in entry.Timing, entry.WordFetch, pc + (uint)instruction.Length);
                    cycles += taken;
                }
                while (cycles < stopAt);
            }
            if (cycles >= nextTimer) TimersReached((uint)taken);
            if (cycles >= end || Waiting || true == attention?.Wanted)
            {
                LastStart = cycles - taken;
                return;
            }
            continue;

        TooSoon:
            LastStart = cycles - taken;
            return;
        }
    }

    // The number of cycles at which RunUntil looks again for interrupts, timers, and the end of its run. What can bring one of
    // them sooner sets it to 0: an instruction with the Stops trait, a hook, and an access through the bus.
    long stopAt;

    // CCOUNT has reached a CCOMPARE, or passed it, in the cycles just taken.
    void TimersReached(uint taken)
    {
        uint before = CycleCount - taken;
        for (int n = 0; 3 > n; ++n)
            if (specialRegisters[CCOMPARE0 + n] - before - 1 < taken) timerInterrupts |= 1u << TimerInterrupts[n];
        ScheduleTimers();
    }

    // ------------------------------------------------------------------------------------------------ Host hooks

    Dictionary<uint, Func<XtensaCpu, bool>>? hooks;

    /// <summary>
    /// Calls <paramref name="hook"/> each time the core is about to execute the instruction at
    /// <paramref name="address"/>. A hook that returns true has taken the core somewhere else (it changed the PC), and
    /// the instruction is not executed; one that returns false lets it execute. Null removes the hook. Hooks stay
    /// through a reset.
    /// </summary>
    public void SetHook(uint address, Func<XtensaCpu, bool>? hook)
    {
        hooks ??= [];
        if (null == hook) hooks.Remove(address);
        else hooks[address] = hook;
        ForgetInstructions();
    }

    void ForgetInstructions()
    {
        Array.Clear(codeLines);
        scratch.Start = NoLine;
    }

    // ------------------------------------------------------------------------------------------------ Debug option

    // DEBUGCAUSE's bits for a match of IBREAKA, and of DBREAKA, whose number is in bits 8 to 11.
    const uint DebugCauseBreakpoint = 1 << 1, DebugCauseWatchpoint = 1 << 2;

    // DBREAKC: the accesses that match, and the address bits compared, of the low 6.
    const uint WatchStores = 1u << 31, WatchLoads = 1u << 30, WatchMask = 0x3F;

    bool IsBreakpoint(uint pc) => (0 != (specialRegisters[IBREAKENABLE] & 1) && pc == specialRegisters[IBREAKA0])
        || (0 != (specialRegisters[IBREAKENABLE] & 2) && pc == specialRegisters[IBREAKA0 + 1]);

    uint breakpointsMarked;

    // The decoded instructions carry the breakpoints as they do the host's hooks.
    void BreakpointsChanged()
    {
        uint enabled = specialRegisters[IBREAKENABLE];
        if (0 == (enabled | breakpointsMarked)) return;
        breakpointsMarked = enabled;
        ForgetInstructions();
    }

    // The addresses where a store of up to 4 bytes could reach a watchpoint, and whether a watchpoint waits for loads: then the
    // core takes every load through the bus.
    uint watchedFirst, watchedSpan;
    bool watchesLoads;

    static (uint First, uint Size) WatchedBytes(uint address, uint control)
    {
        uint size = (~control & WatchMask) + 1;
        return (address & ~(size - 1), size);
    }

    void WatchpointsChanged()
    {
        uint first = uint.MaxValue, last = 0;
        bool watchedLoads = watchesLoads;
        watchesLoads = false;
        for (int n = 0; 2 > n; ++n)
        {
            uint control = specialRegisters[DBREAKC0 + n];
            if (0 != (control & WatchLoads)) watchesLoads = true;
            if (0 == (control & WatchStores)) continue;
            var (start, size) = WatchedBytes(specialRegisters[DBREAKA0 + n], control);
            first = Math.Min(first, start - Math.Min(start, 3));
            last = Math.Max(last, start + (size - 1));
        }
        watchedFirst = first;
        watchedSpan = last >= first ? last - first + 1 : 0;
        if (watchesLoads != watchedLoads) ForgetData();
    }

    // Before a load or store: its watchpoint's debug exception.
    void CheckWatchpoints(uint address, uint size, bool write)
    {
        if (!CanDebug) return;
        for (int n = 0; 2 > n; ++n)
        {
            uint control = specialRegisters[DBREAKC0 + n];
            if (0 == (control & (write ? WatchStores : WatchLoads))) continue;
            var (first, watched) = WatchedBytes(specialRegisters[DBREAKA0 + n], control);
            if (address - first < watched || first - address < size) throw new XtensaBusException(address, write) { Watchpoint = n };
        }
    }

    // ------------------------------------------------------------------------------------------------ Region protection

    // Each 512 MB of the address space has a 4-bit mode for instructions and one for data. The one that ESP-IDF gives the regions
    // with nothing in them allows no access; the others differ in what a cache would do, and take every access here.
    const uint NoAccess = 15;

    readonly uint[] instructionRegionModes = [2, 2, 2, 2, 2, 2, 2, 2], dataRegionModes = [2, 2, 2, 2, 2, 2, 2, 2];

    uint ReadTlb(uint address, bool instruction, bool attributes) =>
        (address & 0xE000_0000) | (attributes ? (instruction ? instructionRegionModes : dataRegionModes)[address >> 29] : 0);

    void WriteTlb(uint address, uint value, bool instruction)
    {
        (instruction ? instructionRegionModes : dataRegionModes)[address >> 29] = value & 0xF;
        InvalidateCode();
    }

    void CheckRegion(uint address, bool write)
    {
        if (NoAccess == dataRegionModes[address >> 29])
            throw new XtensaBusException(address, write) { Cause = write ? StoreProhibitedCause : LoadProhibitedCause };
    }

    /// <summary>
    /// For a hook about to write a8 to a15 of the current window (to call a function with CALL8): spills the frames
    /// those registers still hold, as an instruction using a15 would. Returns true if the core took a window overflow
    /// exception, after which it comes back to the same instruction (and so to the hook) again.
    /// </summary>
    public bool SpillForCall() => WindowOverflowCheck(15);

    /// <summary>
    /// From a hook in a windowed function, calls <paramref name="target"/> as CALL8 would, with
    /// <paramref name="arguments"/> in its a2 to a7 (a10 to a15 here), returning to <paramref name="returnAddress"/>,
    /// where the callee's result is in a10. Call <see cref="SpillForCall"/> first.
    /// </summary>
    public void CallFunction(uint target, uint returnAddress, params uint[] arguments)
    {
        if (6 < arguments.Length) throw new ArgumentException("CALL8 passes at most 6 arguments in registers.", nameof(arguments));
        for (int i = 0; arguments.Length > i; ++i) SetA(10 + i, arguments[i]);
        SetA(8, (2u << 30) | (returnAddress & 0x3FFF_FFFF));
        specialRegisters[PS] = (specialRegisters[PS] & ~PsCallInc) | (2u << PsCallIncShift);
        Pc = target;
    }

    // A range of memory the core reaches directly (see IXtensaBus.TryMapCode and TryMapData). Span is the number of addresses
    // from Start at which all 4 bytes of a word are inside the range.
    sealed class Region(byte[] memory, int offset, uint start, uint span, bool writable, bool cached)
    {
        public readonly byte[] Memory = memory;
        public readonly int Offset = offset;
        public readonly uint Start = start, Span = span;
        public readonly bool Writable = writable, Cached = cached;

        public ref byte At(uint address) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(Memory), Offset + (nint)(address - Start));
    }

    static readonly Region NoRegion = new([], 0, 0, 0, false, false);

    // The regions used last, and those of each 64 KB of the address space, by the low bits of its number.
    const int RegionSlots = 1024;
    Region code = NoRegion, data = NoRegion, literals = NoRegion;
    readonly Region[] codeRegions = NewRegions(), dataRegions = NewRegions();

    static Region[] NewRegions()
    {
        var regions = new Region[RegionSlots];
        Array.Fill(regions, NoRegion);
        return regions;
    }

    static ref Region Slot(Region[] regions, uint address) => ref regions[(int)(address >> 16) & (RegionSlots - 1)];

    /// <summary>
    /// The bus the core reads and writes data through. A debugger puts a bus in front of the chip's that reports the
    /// core's data accesses to its watchpoints, and takes it away again; instruction fetches keep their mapping.
    /// </summary>
    public IXtensaBus Bus
    {
        get => bus;
        set
        {
            bus = value;
            ForgetData();
        }
    }

    /// <summary>The bus's mapping of code changed: the core stops fetching from the regions it holds.</summary>
    public void InvalidateCode()
    {
        code = literals = NoRegion;
        Array.Fill(codeRegions, NoRegion);
        ForgetData();
    }

    void ForgetData()
    {
        data = NoRegion;
        Array.Fill(dataRegions, NoRegion);
    }

    /// <summary>Makes the region that holds <paramref name="address"/> the one in use; false if there is none.</summary>
    bool FindData(uint address)
    {
        ref var slot = ref Slot(dataRegions, address);
        if (address - slot.Start >= slot.Span)
        {
            if (watchesLoads || NoAccess == dataRegionModes[address >> 29]) return false;
            if (!bus.TryMapData(address, out var memory, out int offset, out uint start, out uint end, out bool writable) || 4 > end - start) return false;
            slot = new(memory, offset, start, end - start - 3, writable, true == Timing?.IsCached(start));
        }
        data = slot;
        return address - data.Start < data.Span;
    }

    ref byte Data(uint address) => ref data.At(address);

    /// <summary>The address is in memory the core reaches directly, which <see cref="data"/> now holds; if not, or for a store
    /// if it is read-only, the bus takes the access.</summary>
    bool IsDirect(uint address, bool write)
    {
        if ((address - data.Start < data.Span || FindData(address)) && (!write || data.Writable))
        {
            if (data.Cached) UseDataLine(address, write);
            return true;
        }
        stopAt = 0;
        CheckRegion(address, write);
        if (write) SlowWrite(address);
        else SlowRead(address);
        return false;
    }

    uint Load32(uint address) => IsDirect(address, false) ? Unsafe.ReadUnaligned<uint>(ref Data(address)) : BusLoad32(address);

    ushort Load16(uint address) => IsDirect(address, false) ? Unsafe.ReadUnaligned<ushort>(ref Data(address)) : BusLoad16(address);

    byte Load8(uint address) => IsDirect(address, false) ? Data(address) : BusLoad8(address);

    uint BusLoad32(uint address)
    {
        if (watchesLoads) CheckWatchpoints(address, 4, false);
        return bus.Read32(address);
    }

    ushort BusLoad16(uint address)
    {
        if (watchesLoads) CheckWatchpoints(address, 2, false);
        return bus.Read16(address);
    }

    byte BusLoad8(uint address)
    {
        if (watchesLoads) CheckWatchpoints(address, 1, false);
        return bus.Read8(address);
    }

    // A literal is in the memory that holds the code, and comes with the code's fetches from internal memory.
    uint LoadLiteral(uint address)
    {
        if (address - literals.Start >= literals.Span && !FindLiterals(address))
        {
            stopAt = 0;
            CheckRegion(address, false);
            return bus.Read32(address);
        }
        if (literals.Cached) UseDataLine(address, false);
        return Unsafe.ReadUnaligned<uint>(ref literals.At(address));
    }

    bool FindLiterals(uint address)
    {
        ref var slot = ref Slot(codeRegions, address);
        if (address - slot.Start >= slot.Span && !MapCode(address, ref slot)) return false;
        literals = slot;
        return address - literals.Start < literals.Span;
    }

    bool MapCode(uint address, ref Region slot)
    {
        if (!bus.TryMapCode(address, out var memory, out int offset, out uint start, out uint end) || 4 > end - start) return false;
        slot = new(memory, offset, start, end - start - 3, false, true == Timing?.IsCached(start));
        return true;
    }

    void Store32(uint address, uint value)
    {
        if (address - watchedFirst < watchedSpan) CheckWatchpoints(address, 4, true);
        if (IsDirect(address, true)) Unsafe.WriteUnaligned(ref Data(address), value);
        else bus.Write32(address, value);
    }

    void Store16(uint address, ushort value)
    {
        if (address - watchedFirst < watchedSpan) CheckWatchpoints(address, 2, true);
        if (IsDirect(address, true)) Unsafe.WriteUnaligned(ref Data(address), value);
        else bus.Write16(address, value);
    }

    void Store8(uint address, byte value)
    {
        if (address - watchedFirst < watchedSpan) CheckWatchpoints(address, 1, true);
        if (IsDirect(address, true)) Data(address) = value;
        else bus.Write8(address, value);
    }

    uint refusedFetch = NoLine; // where the bus raised an interrupt in place of an instruction

    bool fetching; // the bus was asked for an instruction, and has not answered

    uint fetchedWord; // what the bus answered when no region holds the instruction

    /// <summary>Makes the region that holds the instruction at <paramref name="pc"/> the one in use; without one, returns null
    /// and leaves the instruction in <see cref="fetchedWord"/>.</summary>
    Region? FindCode(uint pc)
    {
        ref var slot = ref Slot(codeRegions, pc);
        if (pc - slot.Start >= slot.Span)
        {
            fetching = true;
            if (NoAccess == instructionRegionModes[pc >> 29]) throw new XtensaBusException(pc) { Cause = InstructionFetchProhibitedCause };
            fetchedWord = bus.Fetch(pc);
            fetching = false;
            if (!MapCode(pc, ref slot)) return null;
        }
        code = slot;
        return pc - code.Start < code.Span ? code : null;
    }

    // Decoded instructions by instruction word, two to a set: decoding depends only on the instruction's bytes, so the cache
    // needs no invalidation when memory changes.
    const int DecodeCacheBits = 14;

    [Flags]
    enum InstructionTraits : byte
    {
        None = 0,
        /// <summary>It reaches what the other core can reach too: memory, registers, or pins.</summary>
        Shared = 1,
        /// <summary>CanExecute tells whether the core can execute it now.</summary>
        Checked = 2,
        /// <summary>It can let an interrupt in, move a timer, or make the core wait, or the program changed code before it (ISYNC).
        /// </summary>
        Stops = 4,
        /// <summary>The host has a hook at its address, or the program a breakpoint.</summary>
        Hooked = 8,
        /// <summary>The line does not hold it decoded yet.</summary>
        Undecoded = 16,
    }

    struct DecodedInstruction
    {
        public XtensaInstruction Instruction;
        public InstructionTiming Timing;
        public uint Key;
        public InstructionTraits Traits;
        public FetchWait WordFetch; // set in a CodeLine, where its address is known
    }

    readonly DecodedInstruction[] decoded = NewDecodeCache();

    static DecodedInstruction[] NewDecodeCache()
    {
        var cache = new DecodedInstruction[1 << DecodeCacheBits];
        // No instruction of 2 or 3 bytes has this key, and as one of 4 it is Illegal.
        Array.Fill(cache, new() { Key = uint.MaxValue, Instruction = new(XtensaOp.Illegal, 4, 0, 0, 0, 0) });
        return cache;
    }

    ref readonly DecodedInstruction Decoded(uint word)
    {
        // Op0, the low 4 bits, gives the length: 3 bytes below 8, 2 below 14, and 4 for the vector instructions.
        uint op0 = word & 0xF;
        uint key = 8 > op0 ? word & 0xFF_FFFF : 0xE > op0 ? word & 0xFFFF : word;
        int slot = (int)((key * 0x9E37_79B1u) >> (32 - DecodeCacheBits));
        ref var first = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(decoded), slot);
        if (key == first.Key) return ref first;
        return ref DecodedSlowly(word, key, slot);
    }

    ref readonly DecodedInstruction DecodedSlowly(uint word, uint key, int slot)
    {
        // The set's other half; what is found there or decoded now comes to the front.
        ref var first = ref decoded[slot];
        ref var second = ref decoded[slot ^ 1];
        if (key == second.Key) (first, second) = (second, first);
        else
        {
            second = first;
            var instruction = XtensaDecoder.Decode(word, Lx6, HasPie);
            first = new() { Key = key, Instruction = instruction, Timing = new(in instruction), Traits = TraitsOf(in instruction) };
        }
        return ref first;
    }

    InstructionTraits TraitsOf(in XtensaInstruction instruction)
    {
        var traits = NeedsCheck(in instruction) ? InstructionTraits.Checked : InstructionTraits.None;
        if (instruction.Op is XtensaOp.WSR or XtensaOp.XSR or XtensaOp.RSIL or XtensaOp.WAITI or XtensaOp.RFE or XtensaOp.RFDE
            or XtensaOp.RFWO or XtensaOp.RFWU or XtensaOp.RFI or XtensaOp.ISYNC or XtensaOp.BREAK or XtensaOp.BREAK_N or XtensaOp.SIMCALL)
            traits |= InstructionTraits.Stops;
        if (ReachesShared(instruction.Op)) traits |= InstructionTraits.Shared;
        return traits;
    }

    // L32R is not among them: what it loads is part of the code.
    static bool ReachesShared(XtensaOp op) => op is XtensaOp.Pie or XtensaOp.RUR or XtensaOp.WUR or XtensaOp.RER or XtensaOp.WER
        or XtensaOp.LDDR32_P or XtensaOp.SDDR32_P or (>= XtensaOp.L8UI and <= XtensaOp.S32C1I) or XtensaOp.L32E or XtensaOp.S32E
        or XtensaOp.S32NB or XtensaOp.L32I_N or XtensaOp.S32I_N or (>= XtensaOp.LSI and <= XtensaOp.SSXP)
        or (>= XtensaOp.MULA_DA_LDINC and <= XtensaOp.LDDEC) or XtensaOp.SIMCALL;

    // The instructions of a line of code, decoded, so that running through them asks neither for their memory nor for their
    // meaning. The line's bytes are compared with the memory's each time the core enters it.
    const int CodeLineSize = 32, CodeLineSlots = 1 << 13;

    [StructLayout(LayoutKind.Sequential)]
    struct CodeBytes
    {
        Vector128<byte> first, second;
        uint rest; // of an instruction that begins in the line

        public CodeBytes(ref byte memory)
        {
            first = Vector128.LoadUnsafe(ref memory);
            second = Vector128.LoadUnsafe(ref memory, 16);
            rest = Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref memory, CodeLineSize));
        }

        public readonly bool Equal(ref byte memory) =>
            first == Vector128.LoadUnsafe(ref memory) && second == Vector128.LoadUnsafe(ref memory, 16)
            && rest == Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref memory, CodeLineSize));

        public uint Word(int offset) => Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref Unsafe.As<CodeBytes, byte>(ref this), offset));
    }

    [InlineArray(CodeLineSize)]
    struct EntryNumbers
    {
        byte first;
    }

    sealed class CodeLine
    {
        public uint Start = NoLine;
        public CodeBytes Bytes;
        // For each address in the line, the number of its instruction in the list, whose first is the Undecoded one.
        EntryNumbers numbers;
        DecodedInstruction[] entries = new DecodedInstruction[12];
        int count = 1;
        // The instruction cache's Changes when it last held the line.
        public int HeldAt = -1;

        public CodeLine() => entries[0].Traits = InstructionTraits.Undecoded;

        public void Clear(uint start)
        {
            Start = start;
            numbers = default;
            count = 1;
            HeldAt = -1;
        }

        public ref DecodedInstruction At(uint pc) =>
            ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(entries), Unsafe.Add(ref Unsafe.As<EntryNumbers, byte>(ref numbers), pc & (CodeLineSize - 1)));

        public ref DecodedInstruction Add(uint pc, in DecodedInstruction instruction)
        {
            if (entries.Length == count) Array.Resize(ref entries, CodeLineSize + 1);
            entries[count] = instruction;
            numbers[(int)(pc & (CodeLineSize - 1))] = (byte)count;
            return ref entries[count++];
        }
    }

    readonly CodeLine?[] codeLines = new CodeLine?[CodeLineSlots];
    readonly CodeLine scratch = new(); // for an instruction that no region holds with its whole line

    /// <summary>The decoded line that holds the instruction at <paramref name="pc"/>, and the addresses the core can run through
    /// before it asks again.</summary>
    CodeLine EnterLine(uint pc, out uint start, out uint span)
    {
        var region = code;
        if (pc - region.Start >= region.Span) region = FindCode(pc);
        start = pc & ~(CodeLineSize - 1u);
        span = CodeLineSize;
        CodeLine? line;
        if (null == region || start < region.Start || start - region.Start + CodeLineSize > region.Span)
        {
            line = scratch;
            line.Clear(pc);
            AddDecoded(line, pc, null == region ? fetchedWord : Unsafe.ReadUnaligned<uint>(ref region.At(pc)));
            (start, span) = (pc, 1);
        }
        else
        {
            ref var slot = ref codeLines[(int)((start >> 5) ^ (start >> 18)) & (CodeLineSlots - 1)];
            line = slot ??= new();
            ref byte memory = ref region.At(start);
            if (start != line.Start || !line.Bytes.Equal(ref memory))
            {
                line.Clear(start);
                line.Bytes = new(ref memory);
            }
        }
        if (!code.Cached) return line;
        if ((pc & lineMask) != fetchedLine)
        {
            fetchedLine = pc & lineMask;
            if (Timing!.CodeCacheChanges != line.HeldAt)
            {
                waited += Timing.FetchLine(fetchedLine);
                if (CodeLineSize <= Timing.LineSize && CodeLineSize == span) line.HeldAt = Timing.CodeCacheChanges;
            }
        }
        // The core waits for each line of the cache, which can be shorter.
        if (CodeLineSize == span && CodeLineSize > Timing!.LineSize) (start, span) = (fetchedLine, (uint)Timing.LineSize);
        return line;
    }

    ref DecodedInstruction DecodeInLine(CodeLine line, uint pc) =>
        ref AddDecoded(line, pc, line.Bytes.Word((int)(pc & (CodeLineSize - 1))));

    ref DecodedInstruction AddDecoded(CodeLine line, uint pc, uint word)
    {
        ref var entry = ref line.Add(pc, in Decoded(word));
        if (true == hooks?.ContainsKey(pc) || IsBreakpoint(pc)) entry.Traits |= InstructionTraits.Hooked;
        entry.WordFetch = 4 < (pc & 3) + (uint)entry.Instruction.Length ? FetchWait.AfterJump | FetchWait.AfterLiteral
            : 0 == (pc & 3) ? FetchWait.AfterLiteral : FetchWait.None;
        return ref entry;
    }

    /// <summary>Runs <paramref name="count"/> steps.</summary>
    public void Run(long count)
    {
        for (long i = 0; count > i; ++i) Step();
    }
}

/// <summary>Xtensa configuration options a core can lack (the XCHAL_HAVE_* settings of its core-isa.h).</summary>
[Flags]
public enum XtensaMissingOptions
{
    None = 0,
    /// <summary>Zero-overhead loops (XCHAL_HAVE_LOOPS): LOOP, LOOPNEZ, LOOPGTZ, and LBEG, LEND, and LCOUNT.</summary>
    Loops = 1,
    /// <summary>The MAC16 option (XCHAL_HAVE_MAC16): its multiplies and loads, and ACCLO, ACCHI, and M0 to M3.
    /// </summary>
    Mac16 = 2,
    /// <summary>Boolean registers (XCHAL_HAVE_BOOLEANS): the boolean logic, BF, BT, MOVF, MOVT, and BR.</summary>
    Booleans = 4,
    /// <summary>The single-precision floating-point coprocessor (XCHAL_HAVE_FP): its instructions and FCR and FSR.
    /// </summary>
    FloatingPoint = 8,
    /// <summary>The conditional store (XCHAL_HAVE_S32C1I): S32C1I and SCOMPARE1.</summary>
    S32C1I = 16,
}
