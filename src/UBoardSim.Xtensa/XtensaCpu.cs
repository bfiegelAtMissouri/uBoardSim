// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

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
    public const int LoadProhibitedCause = 28;
    public const int StoreProhibitedCause = 29;
    public const int Coprocessor0DisabledCause = 32;

    // Special register numbers.
    public const int LBEG = 0, LEND = 1, LCOUNT = 2, SAR = 3, BR = 4, LITBASE = 5, SCOMPARE1 = 12, ACCLO = 16,
        ACCHI = 17, M0 = 32, WINDOWBASE = 72, WINDOWSTART = 73, ATOMCTL = 99, MEMCTL = 97, CONFIGID0 = 176, CONFIGID1 = 208, ICOUNTLEVEL = 237, EPC1 = 177, DEPC = 192, EPS2 = 194,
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
        Array.Clear(userRegisters);
        Array.Clear(floatRegisters);
        Array.Clear(qRegisters);
        softwareInterrupts = edgeInterrupts = levelLines = timerInterrupts = 0;
        specialRegisters[PS] = PsExcm | PsIntLevel;
        specialRegisters[VECBASE] = ResetVecbase;
        WindowBase = 0;
        specialRegisters[WINDOWSTART] = 1;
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
        set => window = value << 2;
    }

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
            case LCOUNT: case LBEG: case LEND: case LITBASE: case SCOMPARE1: case ACCLO:
                specialRegisters[sr] = value;
                break;
            case SAR: specialRegisters[sr] = value & 0x3F; break;
            case BR: specialRegisters[sr] = value & 0xFFFF; break;
            case ACCHI: specialRegisters[sr] = value & 0xFF; break;
            case WINDOWBASE: WindowBase = (int)(value & 0xF); break;
            case CCOUNT: CycleCount = value; break;
            case WINDOWSTART: specialRegisters[sr] = value & 0xFFFF; break;
            case PS: specialRegisters[sr] = value & PsMask; break;
            case INTERRUPT: softwareInterrupts |= value & SoftwareMask; break;
            case INTCLEAR:
                softwareInterrupts &= ~value;
                edgeInterrupts &= ~(value & ~NmiBit);
                break;
            case INTENABLE: specialRegisters[sr] = value; break;
            case CCOMPARE0: case CCOMPARE0 + 1: case CCOMPARE0 + 2:
                specialRegisters[sr] = value;
                timerInterrupts &= ~(1u << TimerInterrupts[sr - CCOMPARE0]);
                ScheduleTimers();
                break;
            case CPENABLE: specialRegisters[sr] = value & 0xFF; break;
            case VECBASE: specialRegisters[sr] = value & ~0x3FFu; break;
            case EXCCAUSE: specialRegisters[sr] = value & 0x3F; break;
            case ICOUNTLEVEL: specialRegisters[sr] = value & 0xF; break;
            case PRID: case CONFIGID0: case CONFIGID1: case DEBUGCAUSE: break;
            default: specialRegisters[sr] = value; break;
        }
    }

    /// <summary>A user register as RUR reads it.</summary>
    public uint ReadUser(int ur) => userRegisters[ur];

    /// <summary>A user register as WUR writes it.</summary>
    public void WriteUser(int ur, uint value) => userRegisters[ur] = ur switch
    {
        FCR => value & 0xFFFF_F07F,
        FSR => value & 0x0000_0F80,
        _ => HasPie ? MaskUser(ur, value) : value,
    };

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
            uint enabled = Interrupts & (specialRegisters[INTENABLE] | NmiBit);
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

    /// <summary>Takes the highest-level requested interrupt if its level is above the current level. Returns true if one
    /// was taken.</summary>
    bool TakeInterrupt()
    {
        uint requested = Interrupts;
        uint enabled = requested & (specialRegisters[INTENABLE] | NmiBit);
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

    /// <summary>Takes the debug exception (for BREAK) if PS.INTLEVEL is below the debug level.</summary>
    void DebugException(uint cause)
    {
        uint ps = specialRegisters[PS];
        if (DebugLevel <= (ps & PsIntLevel)) return;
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
        if (4 > highest || 0 == (ps & PsWoe) || 0 != (ps & PsExcm)) return false;
        int windowBase = WindowBase;
        int n;
        if (WindowStartBit(windowBase + 1)) n = 1;
        else if (8 <= highest && WindowStartBit(windowBase + 2)) n = 2;
        else if (12 <= highest && WindowStartBit(windowBase + 3)) n = 3;
        else return false;
        int m = (windowBase + n) & 15;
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
        int done = 0;
        uint pc = Pc;
        while (true)
        {
            try
            {
                while (true)
                {
                    pc = Pc;
                    int taken = 1;
                    if ((0 == (Interrupts & (specialRegisters[INTENABLE] | NmiBit)) || !TakeInterrupt()) && !Waiting && !Hooked(pc))
                    {
                        uint word = pc - codeStart < codeSpan
                            ? Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(codeMemory), codeOffset + (nint)(pc - codeStart)))
                            : FetchSlow(pc);
                        if (codeCached && (pc & lineMask) != fetchedLine)
                        {
                            fetchedLine = pc & lineMask;
                            waited += Timing!.FetchLine(fetchedLine);
                        }
                        ref readonly var entry = ref Decoded(word);
                        ref readonly var instruction = ref entry.Instruction;
                        if (4 > instruction.HighestAr || !WindowOverflowCheck(instruction.HighestAr)) Execute(in instruction, pc);
                        if (null != Timing) taken += ExtraCycles(in entry.Timing, pc, instruction.Length);
                    }
                    cycles += taken;
                    if (cycles >= nextTimer) TimersReached((uint)taken);
                    if ((done += taken) >= count || Waiting || true == attention?.Wanted) return done;
                }
            }
            catch (XtensaBusException error)
            {
                Pc = pc;
                GeneralException(fetching ? InstructionFetchErrorCause : error.Write ? StoreProhibitedCause : LoadProhibitedCause,
                    fetching ? pc : error.Address);
                fetching = false;
                waited = 0;
            }
            if (++cycles >= nextTimer) TimersReached(1);
            if (++done >= count || true == attention?.Wanted) return done;
        }
    }

    // CCOUNT has reached a CCOMPARE, or passed it, in the cycles just taken.
    void TimersReached(uint taken)
    {
        uint before = CycleCount - taken;
        for (int n = 0; 3 > n; ++n)
            if (specialRegisters[CCOMPARE0 + n] - before - 1 < taken) timerInterrupts |= 1u << TimerInterrupts[n];
        ScheduleTimers();
    }

    bool Hooked(uint pc) =>
        null != hooks && 0 != (hookFilter[(pc >> 6) & (HookFilterWords - 1)] & (1UL << (int)(pc & 63)))
        && hooks.TryGetValue(pc, out var hook) && hook(this);

    // ------------------------------------------------------------------------------------------------ Host hooks

    const int HookFilterWords = 1024;
    Dictionary<uint, Func<XtensaCpu, bool>>? hooks;
    readonly ulong[] hookFilter = new ulong[HookFilterWords];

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
        Array.Clear(hookFilter);
        foreach (uint hooked in hooks.Keys) hookFilter[(hooked >> 6) & (HookFilterWords - 1)] |= 1UL << (int)(hooked & 63);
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

    // The code region the core fetches from directly (see IXtensaBus.TryMapCode). codeSpan is the number of
    // addresses from codeStart at which all 4 bytes of a fetch are inside the region (0: no region).
    byte[] codeMemory = [];
    int codeOffset;
    uint codeStart, codeSpan;
    bool codeCached;

    // Recently used code regions, so that moving between IRAM and flash code does not ask the bus each time.
    readonly (byte[] Memory, int Offset, uint Start, uint Span, bool Cached)[] codeRegions = new (byte[], int, uint, uint, bool)[4];
    int nextCodeRegion;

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
        codeSpan = 0;
        codeCached = false;
        codeMemory = [];
        Array.Clear(codeRegions);
        ForgetData();
    }

    // The regions of memory the core loads from and stores to directly (see IXtensaBus.TryMapData), the last used first.
    struct DataRegion
    {
        public byte[] Memory;
        public int Offset;
        public uint Start, Span; // Span as codeSpan
        public bool Writable, Cached;
    }

    DataRegion data = new() { Memory = [] };
    readonly DataRegion[] dataRegions = new DataRegion[6];
    int nextDataRegion;

    void ForgetData()
    {
        data = new() { Memory = [] };
        Array.Clear(dataRegions);
    }

    /// <summary>Makes the region that holds <paramref name="address"/> the one in use; false if there is none.</summary>
    bool FindData(uint address)
    {
        foreach (ref var region in dataRegions.AsSpan())
        {
            if (address - region.Start >= region.Span) continue;
            data = region;
            return true;
        }
        if (!bus.TryMapData(address, out var memory, out int offset, out uint start, out uint end, out bool writable) || 4 > end - start) return false;
        data = new() { Memory = memory, Offset = offset, Start = start, Span = end - start - 3, Writable = writable, Cached = true == Timing?.IsCached(start) };
        dataRegions[nextDataRegion] = data;
        nextDataRegion = (nextDataRegion + 1) % dataRegions.Length;
        return address - start < data.Span;
    }

    ref byte Data(uint address) => ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(data.Memory), data.Offset + (nint)(address - data.Start));

    /// <summary>The address is in memory the core reaches directly, which <see cref="data"/> now holds; if not, or for a store
    /// if it is read-only, the bus takes the access.</summary>
    bool IsDirect(uint address, bool write)
    {
        if ((address - data.Start < data.Span || FindData(address)) && (!write || data.Writable))
        {
            if (data.Cached) UseDataLine(address, write);
            return true;
        }
        if (write) SlowWrite(address);
        else SlowRead(address);
        return false;
    }

    uint Load32(uint address) => IsDirect(address, false) ? Unsafe.ReadUnaligned<uint>(ref Data(address)) : bus.Read32(address);

    ushort Load16(uint address) => IsDirect(address, false) ? Unsafe.ReadUnaligned<ushort>(ref Data(address)) : bus.Read16(address);

    byte Load8(uint address) => IsDirect(address, false) ? Data(address) : bus.Read8(address);

    // A literal of code in internal memory comes with the code's fetches.
    uint LoadLiteral(uint address)
    {
        if (address - data.Start >= data.Span && !FindData(address)) return bus.Read32(address);
        if (data.Cached) UseDataLine(address, false);
        return Unsafe.ReadUnaligned<uint>(ref Data(address));
    }

    void Store32(uint address, uint value)
    {
        if (IsDirect(address, true)) Unsafe.WriteUnaligned(ref Data(address), value);
        else bus.Write32(address, value);
    }

    void Store16(uint address, ushort value)
    {
        if (IsDirect(address, true)) Unsafe.WriteUnaligned(ref Data(address), value);
        else bus.Write16(address, value);
    }

    void Store8(uint address, byte value)
    {
        if (IsDirect(address, true)) Data(address) = value;
        else bus.Write8(address, value);
    }

    bool fetching; // the bus was asked for an instruction, and has not answered

    uint FetchSlow(uint pc)
    {
        foreach (var region in codeRegions)
        {
            if (pc - region.Start < region.Span)
            {
                (codeMemory, codeOffset, codeStart, codeSpan, codeCached) = region;
                return BinaryPrimitives.ReadUInt32LittleEndian(codeMemory.AsSpan(codeOffset + (int)(pc - codeStart)));
            }
        }
        fetching = true;
        uint word = bus.Fetch(pc);
        fetching = false;
        if (bus.TryMapCode(pc, out var memory, out int offset, out uint start, out uint end) && 4 <= end - start)
        {
            (codeMemory, codeOffset, codeStart, codeSpan, codeCached) = (memory, offset, start, end - start - 3, true == Timing?.IsCached(start));
            codeRegions[nextCodeRegion] = (memory, offset, start, codeSpan, codeCached);
            nextCodeRegion = (nextCodeRegion + 1) % codeRegions.Length;
        }
        return word;
    }

    // Decoded instructions by instruction word, two to a set: decoding depends only on the instruction's bytes, so the cache
    // needs no invalidation when memory changes.
    const int DecodeCacheBits = 14;

    struct DecodedInstruction
    {
        public XtensaInstruction Instruction;
        public InstructionTiming Timing;
        public uint Key;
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
            first = new() { Key = key, Instruction = instruction, Timing = new(in instruction) };
        }
        return ref first;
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
