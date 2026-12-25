// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ARMv6-M Architecture Reference Manual (DDI 0419E) and the Cortex-M0+ Technical Reference Manual
// (DDI 0484C).

using System.Numerics;

namespace UBoardSim.Arm;

/// <summary>
/// An Arm Cortex-M0+ core (ARMv6-M): the Thumb instruction set with its 32-bit BL, MSR, MRS, and barrier instructions;
/// the main and process stack pointers; the exception model (reset, NMI, HardFault, SVCall, PendSV, SysTick, and 32
/// external interrupts with 2-bit priorities) and the NVIC, SysTick timer, and system control block of its System
/// Control Space (0xE000E000 to 0xE000EFFF), which the core handles itself; and sleep in WFI and WFE. Every fault is a
/// HardFault, and a fault in the HardFault or NMI handler stops the core (lockup). The MPU's registers are memory: the
/// MPU does not check accesses.
/// <para>
/// Cycles follow the Cortex-M0+ Technical Reference Manual's table for zero-wait-state memory and a single-cycle
/// multiplier: one for most instructions, two for loads, stores, and taken branches (one for a single load or store to
/// the I/O port, <see cref="IoPortMask"/>), 1 + N for LDM, STM, PUSH, and POP (3 + N for a POP that loads PC), three
/// for BL, MSR, MRS, and the barriers, plus the wait states the bus reports (<see cref="IArmBus.TakeWaitCycles"/>).
/// Exception entry takes 15 cycles; an exception return adds 10 cycles for unstacking to the returning instruction's,
/// an estimate.
/// </para>
/// </summary>
public sealed partial class CortexM0Plus
{
    public const int ExceptionReset = 1, ExceptionNmi = 2, ExceptionHardFault = 3, ExceptionSvCall = 11,
        ExceptionPendSv = 14, ExceptionSysTick = 15, ExternalBase = 16;
    public const int ExternalInterrupts = 32;
    const int Exceptions = ExternalBase + ExternalInterrupts;
    const uint ScsLow = 0xE000_E000, ScsHigh = 0xE000_F000;
    /// <summary>The cycles of an exception's entry and return as a Pico takes them from SRAM (tools/measurements/rp_core). An entry
    /// right after a return takes none besides, one from sleep takes one more, and one after the store that made the interrupt
    /// pending overlaps the store's last cycle.</summary>
    const int EntryCycles = 15, ReturnCycles = 9;

    /// <summary>Whether the last instruction returned from an exception, or stored to NVIC_ISPR.</summary>
    bool justReturned, justPended;

    /// <summary>The cycles the last instruction, without its bus waits, went on after SysTick raised its interrupt. The entry overlaps
    /// them, so a handler starts at the same time whatever instruction SysTick interrupts (tools/measurements/rp_core).</summary>
    int cyclesSinceSysTick;

    readonly IArmBus bus;
    readonly uint[] r = new uint[16];
    uint msp, psp;

    /// <summary>The value CPUID reads: the Cortex-M0+ r0p1.</summary>
    public uint CpuId { get; init; } = 0x410C_C601;

    /// <summary>The single-cycle I/O port: a single load or store to an address whose bits under
    /// <see cref="IoPortMask"/> equal <see cref="IoPortBase"/> takes 1 cycle instead of 2 (the Cortex-M0+ TRM's
    /// instruction timing). A mask of 0, the default, means the core has no I/O port.</summary>
    public uint IoPortMask { get; init; }

    /// <inheritdoc cref="IoPortMask"/>
    public uint IoPortBase { get; init; }

    /// <summary>What SYST_CALIB reads.</summary>
    public uint SysTickCalibration { get; init; }

    public CortexM0Plus(IArmBus bus) => this.bus = bus;

    /// <summary>Called with the address and first halfword of an instruction the core does not decode, before the
    /// HardFault it raises, for a host's diagnostics.</summary>
    public Action<uint, ushort>? UndefinedInstruction { get; set; }

    /// <summary>The program asked for a system reset (AIRCR SYSRESETREQ); the chip carries it out.</summary>
    public Action? SystemResetRequested { get; set; }

    // Program status: the flags and the exception number (IPSR).
    bool n, z, c, v;
    public int Ipsr { get; private set; }
    public bool Primask { get; set; }
    /// <summary>CONTROL: SPSEL (bit 1, thread mode uses PSP) and nPRIV (bit 0).</summary>
    public uint Control { get; private set; }

    public uint Vtor { get; set; }

    readonly ExceptionSet pending = new();
    readonly ExceptionSet active = new();
    uint interruptEnable;
    /// <summary>The level of each external interrupt line; an asserted line keeps its interrupt pending.</summary>
    uint interruptLines;
    readonly byte[] priority = new byte[Exceptions];
    uint shpr2, shpr3;
    uint scr;

    /// <summary>SCR.SEVONPEND.</summary>
    const uint SevOnPend = 0x10;
    readonly uint[] mpu = new uint[8];

    uint sysTickControl, sysTickReload, sysTickCurrent;

    /// <summary>SYST_CSR, whose COUNTFLAG a read as the program's would clear.</summary>
    public uint SysTickControl => sysTickControl;

    /// <summary>Cycles the core has run.</summary>
    public ulong Cycles { get; private set; }

    /// <summary>The core sleeps in WFI or WFE until an interrupt (or for WFE, an event).</summary>
    public bool Sleeping { get; private set; }
    bool sleepingForEvent;
    bool eventRegister;

    /// <summary>The core has stopped after a fault in its HardFault or NMI handler.</summary>
    public bool LockedUp { get; private set; }

    public uint Pc
    {
        get => r[15];
        set => r[15] = value & ~1u;
    }

    public uint Sp
    {
        get => r[13];
        set => r[13] = value & ~3u;
    }

    public uint Lr => r[14];

    public uint GetRegister(int index) => r[index];

    public void SetRegister(int index, uint value)
    {
        if (15 == index) Pc = value;
        else if (13 == index) Sp = value;
        else r[index] = value;
    }

    /// <summary>xPSR: the flags (bits 28 to 31), the Thumb bit (24), and the exception number.</summary>
    public uint Xpsr => (n ? 1u << 31 : 0) | (z ? 1u << 30 : 0) | (c ? 1u << 29 : 0) | (v ? 1u << 28 : 0) | 1u << 24 | (uint)Ipsr;

    /// <summary>Sets the condition flags (xPSR bits 28 to 31), as a debugger writes xPSR; the other bits stay.</summary>
    public void SetXpsrFlags(uint value)
    {
        n = 0 != (value & (1u << 31));
        z = 0 != (value & (1u << 30));
        c = 0 != (value & (1u << 29));
        v = 0 != (value & (1u << 28));
    }

    bool HandlerMode => 0 != Ipsr;

    /// <summary>The SP register that thread mode with SPSEL set, or handler mode, does not use now.</summary>
    void SwitchStack(bool usePsp)
    {
        bool usingPsp = !HandlerMode && 0 != (Control & 2);
        if (usingPsp == usePsp) return;
        if (usingPsp) psp = r[13];
        else msp = r[13];
        r[13] = usePsp ? psp : msp;
    }

    /// <summary>Resets the core: the main stack pointer and PC from the vector table at <see cref="Vtor"/> (0 unless
    /// the chip set it), thread mode, privileged, on MSP.</summary>
    public void Reset(uint vectorTable = 0)
    {
        pending.Bits = 0;
        active.Bits = 0;
        Array.Clear(priority);
        interruptEnable = 0;
        shpr2 = shpr3 = scr = 0;
        sysTickControl = sysTickReload = sysTickCurrent = 0;
        Ipsr = 0;
        Primask = false;
        Control = 0;
        n = z = c = v = false;
        Sleeping = sleepingForEvent = eventRegister = false;
        LockedUp = false;
        Vtor = vectorTable;
        Array.Clear(r);
        msp = psp = 0;
        r[13] = msp = bus.Read32(vectorTable) & ~3u;
        r[14] = 0xFFFF_FFFF;
        r[15] = bus.Read32(vectorTable + 4) & ~1u;
    }

    /// <summary>Sets the levels of the 32 external interrupt lines (bit n is IRQ n).</summary>
    public void SetInterruptLines(uint levels)
    {
        interruptLines = levels;
        for (uint bits = levels; 0 != bits; bits &= bits - 1)
        {
            int irq = BitOperations.TrailingZeroCount(bits);
            if (!active[ExternalBase + irq]) SetPending(ExternalBase + irq);
        }
    }

    void SetPending(int exception)
    {
        if (0 != (scr & SevOnPend) && !pending[exception]) eventRegister = true;
        pending[exception] = true;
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

    int Priority(int exception) => exception switch
    {
        ExceptionReset => -3,
        ExceptionNmi => -2,
        ExceptionHardFault => -1,
        _ => priority[exception],
    };

    /// <summary>The priority the core runs at: the highest (numerically lowest) priority of an active exception, or 0
    /// with PRIMASK set; 256 when nothing raises it.</summary>
    int ExecutionPriority
    {
        get
        {
            int best = 256;
            for (int e = 1; Exceptions > e; ++e)
                if (active[e]) best = Math.Min(best, Priority(e));
            if (Primask) best = Math.Min(best, 0);
            return best;
        }
    }

    bool Enabled(int exception) => ExternalBase > exception || 0 != (interruptEnable & (1u << (exception - ExternalBase)));

    /// <summary>The exceptions that can be taken when pending: the system exceptions and the enabled interrupts.</summary>
    ulong EnabledMask => 0xFFFFul | (ulong)interruptEnable << ExternalBase;

    /// <summary>The pending exception that would preempt now, or 0.</summary>
    int PreemptingException()
    {
        int best = 0, bestPriority = int.MaxValue;
        for (int e = 1; Exceptions > e; ++e)
        {
            if (!pending[e] || !Enabled(e)) continue;
            int p = Priority(e);
            if (p < bestPriority)
            {
                best = e;
                bestPriority = p;
            }
        }
        return 0 != best && bestPriority < ExecutionPriority ? best : 0;
    }

    /// <summary>The highest-priority pending and enabled exception, whether or not it can preempt now, or 0.</summary>
    int PendingException()
    {
        int best = 0, bestPriority = int.MaxValue;
        for (int e = 1; Exceptions > e; ++e)
        {
            if (!pending[e] || !Enabled(e)) continue;
            if (Priority(e) < bestPriority)
            {
                best = e;
                bestPriority = Priority(e);
            }
        }
        return best;
    }

    /// <summary>Whether the sleeping core wakes: from WFI for an interrupt that PRIMASK alone holds back, too; from WFE
    /// for an event, or an interrupt the core can take now. With SCR.SEVONPEND set, an interrupt that becomes pending is
    /// an event.</summary>
    bool Wakes => sleepingForEvent
        ? eventRegister || (0 != (pending.Bits & EnabledMask) && 0 != PreemptingException())
        : InterruptPending;

    /// <summary>Whether an interrupt would wake the core from WFI: any pending, enabled exception with a priority above
    /// the execution priority (PRIMASK lets an interrupt wake the core without taking it).</summary>
    public bool InterruptPending
    {
        get
        {
            if (0 == (pending.Bits & EnabledMask)) return false;
            int e = PendingException();
            if (0 == e) return false;
            int floor = 256;
            for (int x = 1; Exceptions > x; ++x)
                if (active[x]) floor = Math.Min(floor, Priority(x));
            return Priority(e) < floor;
        }
    }

    /// <summary>Runs one instruction, or takes one exception, or (sleeping) passes one cycle. Returns the cycles used.
    /// </summary>
    public int Step()
    {
        if (LockedUp) return Tick(1);
        bool slept = Sleeping;
        if (slept)
        {
            if (Wakes) WakeFromEvent();
            else return Tick(1);
        }
        int exception = 0 != (pending.Bits & EnabledMask) ? PreemptingException() : 0;
        if (0 != exception)
        {
            int cycles = EnterException(exception, r[15]);
            int overlap = justPended ? 1 : ExceptionSysTick == exception ? Math.Min(cyclesSinceSysTick, EntryCycles - 1) : 0;
            if (!LockedUp) cycles = justReturned ? 0 : cycles + (slept ? 1 : 0) - overlap;
            justReturned = justPended = false;
            cyclesSinceSysTick = 0;
            return Tick(cycles + bus.TakeWaitCycles());
        }
        justReturned = justPended = false;
        cyclesSinceSysTick = 0;
        uint pc = r[15];
        try
        {
            int cycles = Execute();
            int total = Tick(cycles + bus.TakeWaitCycles());
            cyclesSinceSysTick = Math.Min(cyclesSinceSysTick, cycles - 1);
            return total;
        }
        catch (ArmBusException)
        {
            r[15] = pc;
            return Tick(Fault() + bus.TakeWaitCycles());
        }
    }

    /// <summary>Skips up to <paramref name="cycles"/> cycles while the core sleeps, stopping early when the SysTick
    /// timer would fire. Returns the cycles skipped (0 if the core is awake).</summary>
    public int SkipSleep(int cycles)
    {
        if (!Sleeping || Wakes) return 0;
        if (0 != (sysTickControl & 1) && 0 != (sysTickControl & 4)) cycles = (int)Math.Min(cycles, Math.Max(1u, sysTickCurrent));
        return Tick(cycles);
    }

    /// <summary>An interrupt line rose a cycle ago: the entry to its handler, if it comes now, overlaps the last instruction by that
    /// cycle.</summary>
    public void LineRose() => justPended = true;

    /// <summary>Whether the core sleeps with nothing to wake it.</summary>
    public bool Asleep => Sleeping && !Wakes;

    /// <summary>The cycles the sleeping core can pass before its SysTick may wake it.</summary>
    public int CyclesToSysTick => 0 != (sysTickControl & 1) && 0 != (sysTickControl & 4) ? (int)Math.Max(1u, sysTickCurrent) : int.MaxValue;

    /// <summary>Passes <paramref name="cycles"/> in which the core does nothing, for a chip whose bus holds it back or that knows
    /// when it woke. Returns them.</summary>
    public int Stall(int cycles) => Tick(cycles);

    int Tick(int cycles)
    {
        Cycles += (ulong)cycles;
        // SysTick on the processor clock (CLKSOURCE 1); the chip drives the reference clock (CountSysTickReference).
        if (0 != (sysTickControl & 1) && 0 != (sysTickControl & 4)) CountSysTick((uint)cycles);
        return cycles;
    }

    /// <summary>Counts <paramref name="ticks"/> of SysTick's reference clock, which it counts when CLKSOURCE is 0.
    /// </summary>
    public void CountSysTickReference(uint ticks)
    {
        if (0 != (sysTickControl & 1) && 0 == (sysTickControl & 4)) CountSysTick(ticks);
    }

    /// <summary>Reference-clock ticks until SysTick raises its interrupt, while it is enabled on the reference clock
    /// (CLKSOURCE 0) with TICKINT set; otherwise null. A sleeping chip uses it to wake in time.</summary>
    public ulong? SysTickReferenceTicksToInterrupt
    {
        get
        {
            if (0 == (sysTickControl & 1) || 0 != (sysTickControl & 4) || 0 == (sysTickControl & 2)) return null;
            if (0 != sysTickCurrent) return sysTickCurrent;
            return 0 == sysTickReload ? null : (ulong)sysTickReload + 1;
        }
    }

    void CountSysTick(uint ticks)
    {
        while (0 < ticks)
        {
            if (0 == sysTickCurrent)
            {
                sysTickCurrent = sysTickReload;
                --ticks;
                if (0 == sysTickReload) break;
                continue;
            }
            uint step = Math.Min(ticks, sysTickCurrent);
            sysTickCurrent -= step;
            ticks -= step;
            if (0 == sysTickCurrent)
            {
                // COUNTFLAG, and the interrupt with TICKINT.
                sysTickControl |= 1u << 16;
                if (0 != (sysTickControl & 2))
                {
                    SetPending(ExceptionSysTick);
                    cyclesSinceSysTick = (int)Math.Min(ticks, int.MaxValue);
                }
            }
        }
    }

    /// <summary>A fault: HardFault, or lockup in the HardFault or NMI handler. Returns the cycles used.</summary>
    int Fault()
    {
        if (ExceptionHardFault == Ipsr || ExceptionNmi == Ipsr || active[ExceptionHardFault])
        {
            LockedUp = true;
            return 1;
        }
        return EnterException(ExceptionHardFault, r[15]);
    }

    /// <summary>Stacks the context, with <paramref name="returnAddress"/> as the stacked PC, and starts the handler of
    /// <paramref name="exception"/>. Returns the cycles used.</summary>
    int EnterException(int exception, uint returnAddress)
    {
        uint sp = r[13];
        bool realign = 0 != (sp & 4);
        uint frame = (sp - 0x20) & ~4u;
        uint xpsr = Xpsr | (realign ? 1u << 9 : 0);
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
        }
        catch (ArmBusException)
        {
            LockedUp = ExceptionHardFault == exception || ExceptionNmi == exception;
            if (LockedUp) return 1;
        }
        r[13] = frame;
        r[14] = HandlerMode ? 0xFFFF_FFF1 : 0 != (Control & 2) ? 0xFFFF_FFFD : 0xFFFF_FFF9;
        // Handler mode uses MSP.
        if (!HandlerMode && 0 != (Control & 2))
        {
            psp = r[13];
            r[13] = msp;
        }
        Ipsr = exception;
        pending[exception] = false;
        active[exception] = true;
        eventRegister = true;
        uint handler;
        try
        {
            handler = bus.Read32(Vtor + 4 * (uint)exception);
        }
        catch (ArmBusException)
        {
            LockedUp = true;
            return 1;
        }
        r[15] = handler & ~1u;
        return EntryCycles;
    }

    /// <summary>Returns from an exception to the context EXC_RETURN <paramref name="excReturn"/> names. Returns the
    /// added cycles.</summary>
    int ReturnFromException(uint excReturn)
    {
        active[Ipsr] = false;
        bool toThread = 0 != (excReturn & 8);
        bool fromPsp = 0 != (excReturn & 4);
        // Pick the stack the frame is on.
        if (toThread && fromPsp)
        {
            msp = r[13];
            r[13] = psp;
            Control |= 2;
        }
        else if (toThread) Control &= ~2u;
        uint frame = r[13];
        r[0] = bus.Read32(frame);
        r[1] = bus.Read32(frame + 4);
        r[2] = bus.Read32(frame + 8);
        r[3] = bus.Read32(frame + 12);
        r[12] = bus.Read32(frame + 16);
        r[14] = bus.Read32(frame + 20);
        r[15] = bus.Read32(frame + 24) & ~1u;
        uint xpsr = bus.Read32(frame + 28);
        r[13] = frame + 0x20 + (0 != (xpsr & (1u << 9)) ? 4u : 0);
        n = 0 != (xpsr & (1u << 31));
        z = 0 != (xpsr & (1u << 30));
        c = 0 != (xpsr & (1u << 29));
        v = 0 != (xpsr & (1u << 28));
        Ipsr = toThread ? 0 : (int)(xpsr & 0x3F);
        // A level-sensitive line still asserted makes its interrupt pending again.
        SetInterruptLines(interruptLines);
        if (toThread && 0 != (scr & 2)) Sleeping = true;
        justReturned = true;
        return ReturnCycles;
    }

    /// <summary>A branch target from BX, BLX, or POP: an EXC_RETURN value in handler mode returns from the exception,
    /// and a target with bit 0 clear (which would leave Thumb state) faults. Returns the added cycles.</summary>
    int BranchTo(uint target)
    {
        if (HandlerMode && 0xF000_0000 == (target & 0xF000_0000)) return ReturnFromException(target);
        r[15] = target & ~1u;
        return 0 == (target & 1) ? Fault() : 0;
    }

    bool InScs(uint address)
    {
        if (ScsLow > address || ScsHigh <= address) return false;
        bus.PrivateAccess();
        return true;
    }

    /// <summary>The address of the last single load or store, for its cycle count.</summary>
    uint accessAddress;

    /// <summary>The cycles of a single load or store: 1 to the single-cycle I/O port, 2 elsewhere.</summary>
    int SingleAccessCycles() => 0 != IoPortMask && IoPortBase == (accessAddress & IoPortMask) ? 1 : 2;

    uint Load32(uint address)
    {
        accessAddress = address;
        if (0 != (address & 3)) throw new ArmBusException(address);
        return InScs(address) ? ReadSystemRegister(address) : bus.Read32(address);
    }

    uint Load16(uint address)
    {
        accessAddress = address;
        if (0 != (address & 1)) throw new ArmBusException(address);
        return InScs(address) ? (ReadSystemRegister(address & ~3u) >> (int)(8 * (address & 2))) & 0xFFFF : bus.Read16(address);
    }

    uint Load8(uint address)
    {
        accessAddress = address;
        return InScs(address) ? (ReadSystemRegister(address & ~3u) >> (int)(8 * (address & 3))) & 0xFF : bus.Read8(address);
    }

    void Store32(uint address, uint value)
    {
        accessAddress = address;
        if (0 != (address & 3)) throw new ArmBusException(address, true);
        if (InScs(address)) WriteSystemRegister(address, value);
        else bus.Write32(address, value);
    }

    void Store16(uint address, uint value)
    {
        accessAddress = address;
        if (0 != (address & 1)) throw new ArmBusException(address, true);
        if (InScs(address)) WriteScsPart(address, value, 0xFFFF);
        else bus.Write16(address, (ushort)value);
    }

    void Store8(uint address, uint value)
    {
        accessAddress = address;
        if (InScs(address)) WriteScsPart(address, value, 0xFF);
        else bus.Write8(address, (byte)value);
    }

    /// <summary>A byte or halfword write to the SCS: the interrupt priority registers take them; other registers see
    /// the value in its lane.</summary>
    void WriteScsPart(uint address, uint value, uint mask)
    {
        int shift = (int)(8 * (address & 3));
        uint word = address & ~3u;
        uint old = 0xE000_E400 <= word && 0xE000_E41C >= word || 0xE000_ED1C == word || 0xE000_ED20 == word ? ReadSystemRegister(word) : 0;
        WriteSystemRegister(word, (old & ~(mask << shift)) | ((value & mask) << shift));
    }

    uint PriorityWord(int first) =>
        (uint)(priority[first] | priority[first + 1] << 8 | priority[first + 2] << 16 | priority[first + 3] << 24);

    /// <summary>Reads a register of the System Control Space (0xE000E000 to 0xE000EFFF) as the program does.</summary>
    public uint ReadSystemRegister(uint address)
    {
        uint offset = address - ScsLow;
        switch (offset)
        {
            case 0x010:
            {
                uint value = sysTickControl;
                sysTickControl &= ~(1u << 16);
                return value;
            }
            case 0x014: return sysTickReload;
            case 0x018: return sysTickCurrent;
            case 0x01C: return SysTickCalibration;
            case 0x100: return interruptEnable;
            case 0x180: return interruptEnable;
            case 0x200: case 0x280: return PendingExternal();
            case >= 0x400 and <= 0x41C: return PriorityWord(ExternalBase + (int)(offset - 0x400));
            case 0xD00: return CpuId;
            case 0xD04:
            {
                int pendingNumber = PendingException();
                bool externalPending = false;
                for (int e = ExternalBase; Exceptions > e; ++e) externalPending |= pending[e];
                return (pending[ExceptionNmi] ? 1u << 31 : 0) | (pending[ExceptionPendSv] ? 1u << 28 : 0)
                    | (pending[ExceptionSysTick] ? 1u << 26 : 0) | (externalPending ? 1u << 22 : 0)
                    | (uint)pendingNumber << 12 | (uint)Ipsr;
            }
            case 0xD08: return Vtor;
            case 0xD0C: return 0xFA05_0000;
            case 0xD10: return scr;
            case 0xD14: return 0x0000_0208;
            case 0xD1C: return shpr2;
            case 0xD20: return shpr3;
            case 0xD24: return pending[ExceptionSvCall] ? 1u << 15 : 0;
            case 0xD90: return 0x0000_0800;
            case >= 0xD94 and <= 0xDA0: return mpu[(offset - 0xD94) / 4];
            default: return 0;
        }
    }

    uint PendingExternal()
    {
        uint bits = 0;
        for (int i = 0; ExternalInterrupts > i; ++i)
            if (pending[ExternalBase + i]) bits |= 1u << i;
        return bits;
    }

    /// <summary>Writes a register of the System Control Space as the program does.</summary>
    public void WriteSystemRegister(uint address, uint value)
    {
        uint offset = address - ScsLow;
        switch (offset)
        {
            case 0x010: sysTickControl = (sysTickControl & (1u << 16)) | (value & 7); break;
            case 0x014: sysTickReload = value & 0xFF_FFFF; break;
            case 0x018:
                sysTickCurrent = 0;
                sysTickControl &= ~(1u << 16);
                break;
            case 0x100: interruptEnable |= value; break;
            case 0x180: interruptEnable &= ~value; break;
            case 0x200:
                justPended = true;
                for (int i = 0; ExternalInterrupts > i; ++i)
                    if (0 != (value & (1u << i))) SetPending(ExternalBase + i);
                break;
            case 0x280:
                for (int i = 0; ExternalInterrupts > i; ++i)
                    if (0 != (value & (1u << i))) pending[ExternalBase + i] = false;
                break;
            case >= 0x400 and <= 0x41C:
            {
                int first = ExternalBase + (int)(offset - 0x400);
                for (int i = 0; 4 > i; ++i) priority[first + i] = (byte)((value >> (8 * i)) & 0xC0);
                break;
            }
            case 0xD04:
                if (0 != (value & (1u << 31))) SetPending(ExceptionNmi);
                if (0 != (value & (1u << 28))) SetPending(ExceptionPendSv);
                if (0 != (value & (1u << 27))) pending[ExceptionPendSv] = false;
                if (0 != (value & (1u << 26))) SetPending(ExceptionSysTick);
                if (0 != (value & (1u << 25))) pending[ExceptionSysTick] = false;
                break;
            case 0xD08: Vtor = value & ~0xFFu; break;
            case 0xD0C:
                if (0x05FA == value >> 16 && 0 != (value & 4)) SystemResetRequested?.Invoke();
                break;
            case 0xD10: scr = value & 0x16; break;
            case 0xD1C:
                shpr2 = value & 0xC000_0000;
                priority[ExceptionSvCall] = (byte)(shpr2 >> 24);
                break;
            case 0xD20:
                shpr3 = value & 0xC0C0_0000;
                priority[ExceptionPendSv] = (byte)(shpr3 >> 16);
                priority[ExceptionSysTick] = (byte)(shpr3 >> 24);
                break;
            case >= 0xD94 and <= 0xDA0: mpu[(offset - 0xD94) / 4] = value; break;
        }
    }
}

/// <summary>A set of exception numbers (0 to 63) as bits, indexed like an array of flags.</summary>
sealed class ExceptionSet
{
    public ulong Bits;

    public bool this[int exception]
    {
        get => 0 != (Bits & (1ul << exception));
        set
        {
            if (value) Bits |= 1ul << exception;
            else Bits &= ~(1ul << exception);
        }
    }
}
