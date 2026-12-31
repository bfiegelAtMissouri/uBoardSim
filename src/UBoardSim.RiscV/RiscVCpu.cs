// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: The RISC-V Instruction Set Manual, Volume II: Privileged Architecture (machine and user mode, traps,
// interrupts, and the machine-level CSRs); ESP32-C3 Technical Reference Manual, version 1.4, chapter 1.

using System.Buffers.Binary;
using System.Numerics;

namespace UBoardSim.RiscV;

/// <summary>The privilege level a hart runs at.</summary>
public enum RiscVPrivilege
{
    /// <summary>User mode (U).</summary>
    User = 0,

    /// <summary>Machine mode (M).</summary>
    Machine = 3,
}

/// <summary>
/// An RV32I hart in machine mode, with user mode and the M, A, C, Zicsr, Zifencei, Zba, Zbb, Zbs, Zbkb, Zcb, and Zcmp
/// extensions as its <see cref="RiscVCoreConfiguration"/> selects; an instruction of an extension it lacks raises the
/// illegal instruction exception. It has the machine trap CSRs (mstatus, misa, mtvec in direct and vectored mode,
/// mscratch, mepc, mcause, mtval), mie and mip, the identity CSRs, the counters (mcycle, minstret, mcountinhibit, and
/// mcounteren), and PMP registers that keep what is written; accesses are not checked against them. A chip adds its
/// own CSRs through <see cref="CustomCsrs"/> and drives the interrupt lines (the bits of mip) through
/// <see cref="SetInterruptLines"/>.
/// <para>
/// Every trap is taken in machine mode. Exceptions are precise: mepc holds the address of the instruction that raised
/// it, and the instruction changes no register. While WFI waits, the core counts one cycle per step; it wakes when an
/// enabled interrupt is pending, whether or not mstatus.MIE allows it to be taken.
/// </para>
/// </summary>
public sealed partial class RiscVCpu
{
    // Exception causes (mcause with bit 31 clear).
    public const int InstructionAddressMisaligned = 0, InstructionAccessFault = 1, IllegalInstruction = 2,
        Breakpoint = 3, LoadAddressMisaligned = 4, LoadAccessFault = 5, StoreAddressMisaligned = 6,
            StoreAccessFault = 7,
        UserEnvironmentCall = 8, MachineEnvironmentCall = 11;

    // Interrupt causes (mcause with bit 31 set) and their bits in mie and mip.
    public const int MachineSoftwareInterrupt = 3, MachineTimerInterrupt = 7, MachineExternalInterrupt = 11;

    /// <summary>Bit 31 of mcause: the trap was an interrupt.</summary>
    public const uint InterruptCauseFlag = 0x8000_0000;

    // CSR numbers.
    public const int Mstatus = 0x300, Misa = 0x301, Mie = 0x304, Mtvec = 0x305, Mcounteren = 0x306, Mstatush = 0x310,
        Mcountinhibit = 0x320, Mscratch = 0x340, Mepc = 0x341, Mcause = 0x342, Mtval = 0x343, Mip = 0x344,
        Pmpcfg0 = 0x3A0, Pmpaddr0 = 0x3B0, Mcycle = 0xB00, Minstret = 0xB02, Mcycleh = 0xB80, Minstreth = 0xB82,
        Cycle = 0xC00, Instret = 0xC02, Cycleh = 0xC80, Instreth = 0xC82, Mvendorid = 0xF11, Marchid = 0xF12,
        Mimpid = 0xF13, Mhartid = 0xF14, Mconfigptr = 0xF15;

    // mstatus fields.
    const uint MstatusMie = 1u << 3, MstatusMpie = 1u << 7, MstatusMppShift = 11, MstatusMpp = 3u << 11,
        MstatusMprv = 1u << 17, MstatusTw = 1u << 21;

    // mcountinhibit and mcounteren bits.
    const uint CounterCycle = 1u << 0, CounterInstret = 1u << 2;

    /// <summary>The GDB register number of the PC; x0 to x31 are 0 to 31.</summary>
    public const int GdbPcRegister = 32;

    /// <summary>The GDB register number of CSR 0; CSR n is this plus n, after the 32 floating point registers GDB
    /// reserves.</summary>
    public const int GdbCsrBase = 65;

    readonly RiscVCoreConfiguration configuration;
    readonly RiscVTiming timing;
    readonly RiscVExtensions extensions;
    readonly bool compressed;
    IRiscVBus bus;
    readonly uint[] x = new uint[32];

    // Machine state.
    bool interruptEnable, previousInterruptEnable, modifyPrivilege, timeoutWait;
    RiscVPrivilege previousPrivilege;
    uint trapVector, scratch, exceptionPc, cause, trapValue, interruptEnables, interruptLines;
    uint counterInhibit, counterEnable;
    ulong cycleCounter, instructionCounter;
    readonly uint[] pmpConfiguration, pmpAddress;

    // LR.W reservation.
    bool reserved;
    uint reservationAddress;

    // Per-instruction state.
    uint instructionBits;
    bool trapped, trapRetires, cycleCounterWritten, instructionCounterWritten, redirected;
    int loadDestination;

    // The memories' times (IRiscVMemoryTiming): the line of code the core fetches from, and whether it has all of it; the
    // unfinished load, its register, when its value comes, and whether an instruction has gone past it; when the next access
    // can begin; and the cycles this step has waited before its instruction.
    IRiscVMemoryTiming? memoryTiming;
    uint codeLine = NoLine;
    int lineShift;
    bool codeLineArriving;
    bool awaiting, wentPast;
    int awaitedRegister, waited;
    ulong awaitedUntil, accessFrom;
    const uint NoLine = uint.MaxValue;

    /// <summary>The time the chip's memories take; null for none beyond the instruction timing's.</summary>
    public IRiscVMemoryTiming? MemoryTiming
    {
        get => memoryTiming;
        set
        {
            memoryTiming = value;
            lineShift = null == value ? 0 : BitOperations.Log2((uint)value.LineSize);
            ForgetLine();
        }
    }

    /// <summary>The cache lost its lines: the core asks again for the one it fetches from.</summary>
    public void ForgetLine() => codeLine = NoLine;

    int FetchWait(uint address, bool jumped = false)
    {
        uint line = address >> lineShift;
        if (line == codeLine && !codeLineArriving) return 0;
        if (!memoryTiming!.IsSlowCode(address))
        {
            codeLine = line;
            codeLineArriving = false;
            return 0;
        }
        codeLine = line;
        return memoryTiming.Fetch(address, Cycles, jumped, out codeLineArriving);
    }

    int AccessWait() => accessFrom > Cycles ? (int)(accessFrom - Cycles) : 0;

    int LoadTime(uint address, int register)
    {
        int wait = AccessWait();
        int late = memoryTiming!.Load(address, Cycles + (ulong)wait, out int busy, out int held);
        accessFrom = Cycles + (ulong)(wait + timing.Load + busy);
        if (0 < late) (awaiting, wentPast, awaitedRegister, awaitedUntil) = (true, false, register, Cycles + (ulong)(wait + timing.Load + late));
        return wait + held;
    }

    // The wait for a load that has not finished. One instruction goes past it, unless it uses the value.
    void AwaitLoad(uint word)
    {
        if (awaitedUntil <= Cycles)
        {
            awaiting = false;
            return;
        }
        if (!wentPast && !ReadsRegister(word, awaitedRegister) && !StoresRegister(word, awaitedRegister))
        {
            wentPast = true;
            return;
        }
        awaiting = false;
        Wait((int)(awaitedUntil - Cycles));
    }

    static bool StoresRegister(uint word, int register) => OpcodeStore == (word & 0x7F) && register == (int)((word >> 20) & 31);

    // Time passes before the instruction, which sees it.
    void Wait(int cycles)
    {
        waited += cycles;
        Cycles += (ulong)cycles;
        if (0 == (counterInhibit & CounterCycle)) cycleCounter += (ulong)cycles;
    }

    // A core that predicts by direction (RiscVTiming.PredictsByDirection) and remembers jumps (RiscVTiming.RememberedJumps):
    // the addresses of the jumps, the one to forget next, whether this instruction went elsewhere as predicted, and whether the
    // one before it did.
    uint[]? rememberedJumps;
    int oldestJump;
    bool predictedRedirect, followsPrediction;

    // The branch predictor of a core that predicts backward branches (RiscVTiming.PredictsBackwardBranches).
    bool predictionValid;
    uint predictedBranch;

    /// <summary>A core with <paramref name="configuration"/>, reset.</summary>
    public RiscVCpu(IRiscVBus bus, RiscVCoreConfiguration? configuration = null)
    {
        this.bus = bus;
        this.configuration = configuration ?? new RiscVCoreConfiguration();
        timing = this.configuration.Timing;
        extensions = this.configuration.Extensions;
        compressed = 0 != (extensions & RiscVExtensions.Compressed);
        pmpConfiguration = new uint[this.configuration.PmpRegions / 4];
        pmpAddress = new uint[this.configuration.PmpRegions];
        Reset();
    }

    /// <summary>The chip's settings for this core.</summary>
    public RiscVCoreConfiguration Configuration => configuration;

    /// <summary>The address of the next instruction.</summary>
    public uint Pc { get; set; }

    /// <summary>The privilege level the hart runs at.</summary>
    public RiscVPrivilege Privilege { get; private set; }

    /// <summary>True while WFI waits for an interrupt.</summary>
    public bool Waiting { get; private set; }

    /// <summary>The cycles the core has run since it was created, whatever mcycle and mcountinhibit hold.</summary>
    public ulong Cycles { get; private set; }

    /// <summary>The privilege level of the core's loads and stores: <see cref="Privilege"/>, or mstatus.MPP in machine
    /// mode while mstatus.MPRV is set.</summary>
    public RiscVPrivilege LoadStorePrivilege =>
        modifyPrivilege && RiscVPrivilege.Machine == Privilege ? previousPrivilege : Privilege;

    /// <summary>
    /// The chip's monitor of exclusive accesses, for a core that shares memory: called for the read of an LR.W or an AMO,
    /// it reserves the address and returns true, or returns false where the memory takes no exclusive accesses (an LR.W
    /// then reserves nothing, and an AMO raises the store/AMO access fault). Null for a memory that no other core or DMA
    /// writes: the core's own reservation decides alone.
    /// </summary>
    public Func<uint, bool>? ExclusiveRead { get; set; }

    /// <summary>With <see cref="ExclusiveRead"/>: the write of an SC.W whose reservation the core still holds. True if the
    /// monitor holds it too, false if the write is refused; it ends the reservation.</summary>
    public Func<uint, bool>? ExclusiveWrite { get; set; }

    /// <summary>The CSRs the chip adds, asked before the core's own.</summary>
    public IRiscVCustomCsrs? CustomCsrs { get; set; }

    /// <summary>
    /// Chooses which pending interrupt to take, given the bits of mip that are pending and enabled (never 0), and
    /// returns its cause number. Null for the order of the privileged specification for the standard interrupts
    /// (external, software, timer), then the lowest numbered of the others; a chip whose interrupt controller
    /// prioritizes interrupts itself sets this.
    /// </summary>
    public Func<uint, int>? SelectInterrupt { get; set; }

    /// <summary>Called for EBREAK and C.EBREAK. Return true if the host handled it (for example to stop a test): the
    /// instruction then does nothing. Otherwise the core takes the breakpoint exception.</summary>
    public Func<RiscVCpu, bool>? Break { get; set; }

    /// <summary>Called for ECALL. Return true if the host handled it: the instruction then does nothing more.
    /// Otherwise the core takes the environment call exception.</summary>
    public Func<RiscVCpu, bool>? EnvironmentCall { get; set; }

    /// <summary>Called with the address and bits of an instruction the core does not execute, before the illegal
    /// instruction exception it raises, for a host's diagnostics.</summary>
    public Action<uint, uint>? IllegalInstructionExecuted { get; set; }

    bool Has(RiscVExtensions extension) => 0 != (extensions & extension);

    /// <summary>Puts the core in its reset state: registers 0, machine mode, interrupts disabled, mtvec at its reset
    /// value, and the PC at the reset vector.</summary>
    public void Reset()
    {
        Array.Clear(x);
        Array.Clear(pmpConfiguration);
        Array.Clear(pmpAddress);
        Pc = configuration.ResetVector;
        Privilege = RiscVPrivilege.Machine;
        interruptEnable = previousInterruptEnable = modifyPrivilege = timeoutWait = false;
        previousPrivilege = Has(RiscVExtensions.UserMode) ? configuration.ResetPreviousPrivilege : RiscVPrivilege.Machine;
        trapVector = 0;
        WriteTrapVector(configuration.ResetTrapVector);
        scratch = exceptionPc = cause = trapValue = interruptEnables = interruptLines = 0;
        counterInhibit = configuration.ResetCounterInhibit;
        counterEnable = 0;
        cycleCounter = instructionCounter = 0;
        reserved = false;
        Waiting = false;
        blocked = unblocked = false;
        predictionValid = false;
        loadDestination = 0;
        awaiting = false;
        accessFrom = 0;
        codeLine = NoLine;
        redirected = false;
    }

    // ------------------------------------------------------------------------------------------------ Registers

    /// <summary>Integer register x<paramref name="n"/> (x0 reads 0).</summary>
    public uint GetX(int n) => x[n & 31];

    /// <summary>Sets integer register x<paramref name="n"/>; writes to x0 are ignored.</summary>
    public void SetX(int n, uint value)
    {
        if (0 != (n & 31)) x[n & 31] = value;
    }

    /// <summary>A register as GDB numbers them for RISC-V: x0 to x31, the PC (32), then CSR n at
    /// <see cref="GdbCsrBase"/> + n. Null for a register the core does not have.</summary>
    public uint? ReadGdbRegister(int number)
    {
        if (0 <= number && 32 > number) return x[number];
        if (GdbPcRegister == number) return Pc;
        if (GdbCsrBase <= number && GdbCsrBase + 4096 > number && TryReadCsr(number - GdbCsrBase, out uint value))
            return value;
        return null;
    }

    /// <summary>Writes a register numbered as in <see cref="ReadGdbRegister"/>; false if the core does not have it or
    /// it is read-only.</summary>
    public bool WriteGdbRegister(int number, uint value)
    {
        if (0 <= number && 32 > number)
        {
            SetX(number, value);
            return true;
        }
        if (GdbPcRegister == number)
        {
            Pc = value;
            return true;
        }
        return GdbCsrBase <= number && GdbCsrBase + 4096 > number && TryWriteCsr(number - GdbCsrBase, value);
    }

    // ------------------------------------------------------------------------------------------------ CSRs

    /// <summary>Reads a CSR as a debugger does: without the privilege check (and with operand 0 for a chip's
    /// CSRs). False if the CSR does not exist.</summary>
    public bool TryReadCsr(int number, out uint value)
    {
        value = 0;
        if (!CsrExists(number)) return false;
        value = ReadCsr(number, 0, RiscVCsrOperation.Set);
        return true;
    }

    /// <summary>Writes a CSR as a debugger does: without the privilege check. False if the CSR does not exist or is
    /// read-only.</summary>
    public bool TryWriteCsr(int number, uint value)
    {
        if (!CsrExists(number) || 3 == ((number >> 10) & 3)) return false;
        WriteCsr(number, value, value, RiscVCsrOperation.Write);
        return true;
    }

    bool IsCounter(int number) => (0xB00 <= number && 0xB1F >= number) || (0xB80 <= number && 0xB9F >= number) ||
        (0xC00 <= number && 0xC1F >= number) || (0xC80 <= number && 0xC9F >= number) ||
        (Mcountinhibit <= number && 0x33F >= number);

    /// <summary>Whether the core or its chip has CSR <paramref name="number"/>.</summary>
    public bool CsrExists(int number)
    {
        if (null != CustomCsrs && CustomCsrs.Implements(number)) return true;
        switch (number)
        {
            case Mstatus: case Misa: case Mtvec: case Mstatush: case Mscratch: case Mepc: case Mcause: case Mtval:
            case Mvendorid: case Marchid: case Mimpid: case Mhartid: case Mconfigptr:
                return true;
            case Mie: case Mip:
                return configuration.InterruptCsrs;
            case Mcounteren:
                return Has(RiscVExtensions.UserMode);
        }
        if (Pmpcfg0 <= number && Pmpcfg0 + pmpConfiguration.Length > number) return true;
        if (Pmpaddr0 <= number && Pmpaddr0 + pmpAddress.Length > number) return true;
        // The counters, except time (0xC01, 0xC81) and its machine-mode spaces, which hold nothing (0xB01, 0xB81,
        // 0x321, 0x322).
        if (configuration.Counters && IsCounter(number))
            return 1 != (number & 0x1F) && Mcountinhibit + 1 != number && Mcountinhibit + 2 != number;
        return false;
    }

    /// <summary>True if user mode may read counter CSR <paramref name="number"/> (0xC00 to 0xC9F): its bit in
    /// mcounteren is set.</summary>
    bool CounterEnabledForUser(int number) => 0 != (counterEnable & (1u << (number & 0x1F)));

    uint MstatusValue
    {
        get
        {
            uint value = (interruptEnable ? MstatusMie : 0) | (previousInterruptEnable ? MstatusMpie : 0) |
                ((uint)previousPrivilege << (int)MstatusMppShift);
            if (Has(RiscVExtensions.UserMode))
                value |= (modifyPrivilege ? MstatusMprv : 0) | (timeoutWait ? MstatusTw : 0);
            return value;
        }
    }

    uint MisaValue
    {
        get
        {
            if (configuration.Misa is { } misa) return misa;
            uint value = 0x4000_0000 | (1u << ('I' - 'A'));
            if (Has(RiscVExtensions.Atomic)) value |= 1u << ('A' - 'A');
            if (Has(RiscVExtensions.Compressed)) value |= 1u << ('C' - 'A');
            if (Has(RiscVExtensions.Multiply)) value |= 1u << ('M' - 'A');
            if (Has(RiscVExtensions.UserMode)) value |= 1u << ('U' - 'A');
            return value;
        }
    }

    uint ReadCsr(int number, uint operand, RiscVCsrOperation operation)
    {
        if (null != CustomCsrs && CustomCsrs.Implements(number)) return CustomCsrs.Read(number, operand, operation);
        switch (number)
        {
            case Mstatus: return MstatusValue;
            case Misa: return MisaValue;
            case Mie: return interruptEnables;
            case Mtvec: return trapVector;
            case Mcounteren: return counterEnable;
            case Mstatush: return 0;
            case Mcountinhibit: return counterInhibit;
            case Mscratch: return scratch;
            case Mepc: return exceptionPc & (compressed ? ~1u : ~3u);
            case Mcause: return cause;
            case Mtval: return configuration.TrapValueReadsZero ? 0 : trapValue;
            case Mip: return interruptLines & configuration.ImplementedInterrupts;
            case Mcycle: case Cycle: return (uint)cycleCounter;
            case Mcycleh: case Cycleh: return (uint)(cycleCounter >> 32);
            case Minstret: case Instret: return (uint)instructionCounter;
            case Minstreth: case Instreth: return (uint)(instructionCounter >> 32);
            case Mvendorid: return configuration.VendorId;
            case Marchid: return configuration.ArchitectureId;
            case Mimpid: return configuration.ImplementationId;
            case Mhartid: return configuration.HartId;
            case Mconfigptr: return 0;
        }
        if (Pmpcfg0 <= number && Pmpcfg0 + pmpConfiguration.Length > number) return pmpConfiguration[number - Pmpcfg0];
        if (Pmpaddr0 <= number && Pmpaddr0 + pmpAddress.Length > number) return pmpAddress[number - Pmpaddr0];
        // The hardware performance monitor counters and events read 0.
        return 0;
    }

    void WriteCsr(int number, uint value, uint operand, RiscVCsrOperation operation)
    {
        if (null != CustomCsrs && CustomCsrs.Implements(number))
        {
            CustomCsrs.Write(number, value, operand, operation);
            return;
        }
        switch (number)
        {
            case Mstatus:
                interruptEnable = 0 != (value & MstatusMie);
                previousInterruptEnable = 0 != (value & MstatusMpie);
                if (Has(RiscVExtensions.UserMode))
                {
                    // MPP holds only the modes the hart has. Its low bit selects machine mode, so a write of the
                    // unimplemented supervisor (1) or hypervisor (2) level gives machine or user mode.
                    int selectingBit = (int)MstatusMppShift + (configuration.PreviousPrivilegeRoundsToNearest ? 1 : 0);
                    previousPrivilege = 0 != (value & (1u << selectingBit)) ? RiscVPrivilege.Machine : RiscVPrivilege.User;
                    modifyPrivilege = 0 != (value & MstatusMprv);
                    timeoutWait = 0 != (value & MstatusTw);
                }
                return;
            case Mie:
                interruptEnables = value & configuration.ImplementedInterrupts;
                return;
            case Mtvec:
                WriteTrapVector(value);
                return;
            case Mcounteren:
                counterEnable = configuration.Counters ? value & configuration.CounterEnableMask : 0;
                return;
            case Mcountinhibit:
                counterInhibit = value & (CounterCycle | CounterInstret);
                return;
            case Mscratch: scratch = value; return;
            case Mepc: exceptionPc = value & (compressed ? ~1u : ~3u); return;
            case Mcause: cause = value & configuration.CauseMask; return;
            case Mtval: trapValue = value; return;
            case Mcycle:
                cycleCounter = (cycleCounter & 0xFFFF_FFFF_0000_0000) | value;
                cycleCounterWritten = true;
                return;
            case Mcycleh:
                cycleCounter = (cycleCounter & 0xFFFF_FFFF) | ((ulong)value << 32);
                cycleCounterWritten = true;
                return;
            case Minstret:
                instructionCounter = (instructionCounter & 0xFFFF_FFFF_0000_0000) | value;
                instructionCounterWritten = true;
                return;
            case Minstreth:
                instructionCounter = (instructionCounter & 0xFFFF_FFFF) | ((ulong)value << 32);
                instructionCounterWritten = true;
                return;
        }
        if (Pmpcfg0 <= number && Pmpcfg0 + pmpConfiguration.Length > number) pmpConfiguration[number - Pmpcfg0] = value;
        else if (Pmpaddr0 <= number && Pmpaddr0 + pmpAddress.Length > number) pmpAddress[number - Pmpaddr0] = value;
        // mip has no bits software can write here, and mstatush, the hardware performance monitor counters, and
        // their events hold nothing.
    }

    void WriteTrapVector(uint value)
    {
        uint mode = value & 3;
        if (configuration.VectoredTrapsOnly) mode = 1;
        else if (configuration.TrapVectorModeIsOneBit) mode &= 1;
        else if (1 < mode) mode = trapVector & 3;
        trapVector = (value & ~(configuration.TrapVectorAlignment - 1) & ~3u) | mode;
    }

    // ------------------------------------------------------------------------------------------------ Interrupts

    /// <summary>The interrupt lines (bit n is cause n), as mip reads them.</summary>
    public uint InterruptLines => interruptLines;

    /// <summary>Sets every interrupt line at once (bit n drives mip bit n). Lines are level sensitive: an interrupt
    /// stays pending while its line is set.</summary>
    public void SetInterruptLines(uint lines) => interruptLines = lines;

    /// <summary>Sets interrupt line <paramref name="n"/> (mip bit n).</summary>
    public void SetInterruptLine(int n, bool asserted)
    {
        if (asserted) interruptLines |= 1u << n;
        else interruptLines &= ~(1u << n);
    }

    uint PendingEnabled => interruptLines & configuration.ImplementedInterrupts &
        (configuration.InterruptCsrs ? interruptEnables : uint.MaxValue);

    bool InterruptsEnabled => interruptEnable
        || (RiscVPrivilege.Machine != Privilege && !configuration.InterruptEnableGatesUserMode);

    /// <summary>True if an interrupt would be taken before the next instruction.</summary>
    public bool InterruptPending => 0 != PendingEnabled && InterruptsEnabled;

    /// <summary>True while the core waits (in WFI or H3.BLOCK) and no enabled interrupt is pending to wake it.</summary>
    public bool Asleep => Waiting && 0 == PendingEnabled;

    /// <summary>mie, for the CSRs of <see cref="Hazard3Csrs"/> that save and restore its bits.</summary>
    internal uint InterruptEnables
    {
        get => interruptEnables;
        set => interruptEnables = value & configuration.ImplementedInterrupts;
    }

    // H3.BLOCK's state: waiting in it, and an unblock signal received since the last one.
    bool blocked, unblocked;

    /// <summary>Called when the core executes H3.UNBLOCK. A chip sends the signal to its cores, this one among them if
    /// it is wired so.</summary>
    public Action? UnblockSent { get; set; }

    /// <summary>An unblock signal reaches the core: it ends an H3.BLOCK, or the next one falls through.</summary>
    public void SignalUnblock()
    {
        if (blocked) Waiting = blocked = false;
        else unblocked = true;
    }

    static int DefaultInterruptOrder(uint pending)
    {
        if (0 != (pending & (1u << MachineExternalInterrupt))) return MachineExternalInterrupt;
        if (0 != (pending & (1u << MachineSoftwareInterrupt))) return MachineSoftwareInterrupt;
        if (0 != (pending & (1u << MachineTimerInterrupt))) return MachineTimerInterrupt;
        return BitOperations.TrailingZeroCount(pending);
    }

    /// <summary>
    /// While the core waits in WFI with no interrupt to wake it, counts up to <paramref name="maxCycles"/> cycles at
    /// once and returns the cycles counted: the same as that many <see cref="Step"/> calls. Returns 0 if the core is
    /// not waiting or an enabled interrupt is pending.
    /// </summary>
    public int SkipWait(int maxCycles)
    {
        if (!Waiting || 0 != PendingEnabled || 0 >= maxCycles) return 0;
        trapped = true;
        return Tick(maxCycles);
    }

    /// <summary>Passes <paramref name="cycles"/> in which the core does nothing, for a chip whose bus holds it back or that knows
    /// when it woke. Returns them.</summary>
    public int Stall(int cycles) => Tick(cycles);

    // ------------------------------------------------------------------------------------------------ Traps

    /// <summary>Enters the trap handler in machine mode for <paramref name="trapCause"/> (with bit 31 set for an
    /// interrupt), with mepc at <paramref name="pc"/>.</summary>
    void EnterTrap(uint trapCause, uint value, uint pc)
    {
        exceptionPc = pc;
        cause = trapCause;
        trapValue = value;
        previousInterruptEnable = interruptEnable;
        interruptEnable = false;
        previousPrivilege = Privilege;
        Privilege = RiscVPrivilege.Machine;
        reserved = false;
        Waiting = false;
        uint target = trapVector & ~3u;
        if (0 != (trapCause & InterruptCauseFlag) && 1 == (trapVector & 3)) target += 4 * (trapCause & 0x7FFF_FFFF);
        Pc = target;
        trapped = true;
        redirected = true;
        CustomCsrs?.TrapEntered(trapCause);
    }

    /// <summary>Raises the breakpoint exception at the instruction about to execute, as a trigger that matches its
    /// address does. A CSR write there takes effect all the same (<paramref name="writesCsr"/>, the RP2350's erratum
    /// E29).</summary>
    internal void RaiseTriggerBreakpoint(bool writesCsr)
    {
        uint pc = Pc;
        if (writesCsr)
        {
            uint word = FetchParcel(pc);
            if (3 == (word & 3))
            {
                word |= FetchParcel(pc + 2) << 16;
                if (OpcodeSystem == (word & 0x7F) && 0 != ((word >> 12) & 3)) AccessCsr(word, out _);
            }
        }
        EnterTrap(Breakpoint, pc, pc);
    }

    /// <summary>Takes exception <paramref name="exceptionCause"/> at the instruction at <paramref name="pc"/> and
    /// returns its cycles.</summary>
    int RaiseException(int exceptionCause, uint value, uint pc)
    {
        EnterTrap((uint)exceptionCause, value, pc);
        return timing.TrapEntry;
    }

    int RaiseIllegalInstruction(uint pc)
    {
        IllegalInstructionExecuted?.Invoke(pc, instructionBits);
        return RaiseException(IllegalInstruction, instructionBits, pc);
    }

    // ------------------------------------------------------------------------------------------------ Running

    /// <summary>The wait states the accesses of an instruction met on the bus, taken after it (the count starts again at
    /// 0), for a core whose pipeline stands still during them; null for a bus without any.</summary>
    public Func<int>? TakeBusWaits { get; set; }

    /// <summary>Executes one instruction, or takes one interrupt, or (while waiting) counts one cycle. Returns the
    /// cycles used.</summary>
    public int Step()
    {
        waited = 0;
        int cycles = StepNow();
        if (null != TakeBusWaits)
        {
            int waits = TakeBusWaits();
            if (0 < waits) Wait(waits);
        }
        return cycles + waited;
    }

    bool NeedsLoaded(uint word, int register) => ReadsRegister(word, register) || (timing.StoresWaitForLoads && StoresRegister(word, register));

    // The stall of an instruction that follows a load into a register.
    int LoadStall(uint word, int register)
    {
        if (!NeedsLoaded(word, register)) return 0;
        bool isAddress = OpcodeLoad == (word & 0x7F) || (OpcodeStore == (word & 0x7F) && register == (int)((word >> 15) & 31));
        return isAddress ? timing.LoadUseStall + timing.LoadAddressStall : timing.LoadUseStall;
    }

    int StepNow()
    {
        trapped = trapRetires = cycleCounterWritten = instructionCounterWritten = false;
        uint pending = PendingEnabled;
        if (Waiting)
        {
            if (0 == pending)
            {
                trapped = true;
                return Tick(1);
            }
            Waiting = blocked = false;
        }
        if (0 != pending && InterruptsEnabled)
        {
            int number = (SelectInterrupt ?? DefaultInterruptOrder)(pending);
            EnterTrap(InterruptCauseFlag | (uint)number, 0, Pc);
            loadDestination = 0;
            return Tick(timing.TrapEntry);
        }
        uint pc = Pc;
        if (null != hooks && 0 != (hookFilter[(pc >> 6) & (HookFilterWords - 1)] & (1UL << (int)(pc & 63))) &&
            hooks.TryGetValue(pc, out var hook) && hook(this))
        {
            int hookCycles = trapped ? timing.TrapEntry : 1;
            trapped = true;
            return Tick(hookCycles);
        }
        int cycles = 0;
        followsPrediction = predictedRedirect;
        predictedRedirect = false;
        bool afterRedirect = redirected;
        redirected = false;
        int previousLoad = loadDestination;
        loadDestination = 0;
        if (null != memoryTiming) Wait(FetchWait(pc, afterRedirect));
        uint parcel;
        try
        {
            parcel = FetchParcel(pc);
        }
        catch (RiscVBusException)
        {
            return Tick(RaiseException(InstructionAccessFault, pc, pc));
        }
        try
        {
            if (3 == (parcel & 3) || !compressed)
            {
                uint high;
                try
                {
                    high = FetchParcel(pc + 2);
                }
                catch (RiscVBusException)
                {
                    return Tick(RaiseException(InstructionAccessFault, pc + 2, pc));
                }
                uint word = parcel | (high << 16);
                instructionBits = word;
                if (null != memoryTiming)
                {
                    if (0 != (pc & 2)) Wait(FetchWait(pc + 2));
                    if (awaiting) AwaitLoad(word);
                }
                if (afterRedirect && 0 != (pc & 2)) cycles += timing.MisalignedTargetPenalty;
                if (0 != previousLoad) cycles += LoadStall(word, previousLoad);
                cycles += Execute(word, pc, 4);
            }
            else
            {
                instructionBits = parcel;
                ref readonly var instruction = ref RiscVCompressed.Decode((ushort)parcel);
                if (null == instruction.Mnemonic || instruction.Requires != (extensions & instruction.Requires))
                    return Tick(RaiseIllegalInstruction(pc));
                if (0 != instruction.Expanded)
                {
                    if (awaiting) AwaitLoad(instruction.Expanded);
                    if (0 != previousLoad) cycles += LoadStall(instruction.Expanded, previousLoad);
                    cycles += Execute(instruction.Expanded, pc, 2);
                }
                else
                {
                    if (0 != previousLoad && 2 == previousLoad) cycles += timing.LoadUseStall;
                    cycles += ExecutePushPop((ushort)parcel, pc);
                }
            }
        }
        catch (RiscVBusException error)
        {
            x[0] = 0;
            loadDestination = 0;
            return Tick(RaiseException(error.Write ? StoreAccessFault : LoadAccessFault, error.Address, pc));
        }
        return Tick(cycles);
    }

    /// <summary>Runs <paramref name="count"/> steps.</summary>
    public void Run(long count)
    {
        for (long i = 0; count > i; ++i) Step();
    }

    int Tick(int cycles)
    {
        Cycles += (ulong)cycles;
        if (!cycleCounterWritten && 0 == (counterInhibit & CounterCycle)) cycleCounter += (ulong)cycles;
        if ((!trapped || trapRetires) && !instructionCounterWritten && 0 == (counterInhibit & CounterInstret)) ++instructionCounter;
        return cycles;
    }

    // ------------------------------------------------------------------------------------------------ Host hooks

    const int HookFilterWords = 1024;
    Dictionary<uint, Func<RiscVCpu, bool>>? hooks;
    readonly ulong[] hookFilter = new ulong[HookFilterWords];

    /// <summary>
    /// Calls <paramref name="hook"/> each time the core is about to execute the instruction at
    /// <paramref name="address"/>. A hook that returns true has taken the core somewhere else (it changed the PC), and
    /// the instruction is not executed; one that returns false lets it execute. Null removes the hook. Hooks stay
    /// through a reset.
    /// </summary>
    public void SetHook(uint address, Func<RiscVCpu, bool>? hook)
    {
        hooks ??= [];
        if (null == hook) hooks.Remove(address);
        else hooks[address] = hook;
        Array.Clear(hookFilter);
        foreach (uint hooked in hooks.Keys)
            hookFilter[(hooked >> 6) & (HookFilterWords - 1)] |= 1UL << (int)(hooked & 63);
    }

    // ------------------------------------------------------------------------------------------------ Fetching

    // The code region the core fetches from directly (see IRiscVBus.TryMapCode). codeSpan is the number of addresses
    // from codeStart at which both bytes of a parcel are inside the region (0: no region).
    byte[] codeMemory = [];
    int codeOffset;
    uint codeStart, codeSpan;

    // Recently used code regions, so that moving between regions does not ask the bus each time.
    readonly (byte[] Memory, int Offset, uint Start, uint Span)[] codeRegions = new (byte[], int, uint, uint)[4];
    int nextCodeRegion;

    /// <summary>
    /// The bus the core reads and writes data through. A debugger puts a bus in front of the chip's that reports the
    /// core's data accesses to its watchpoints, and takes it away again; instruction fetches keep their mapping.
    /// </summary>
    public IRiscVBus Bus
    {
        get => bus;
        set => bus = value;
    }

    /// <summary>The bus's mapping of code changed: the core stops fetching from the regions it holds.</summary>
    public void InvalidateCode()
    {
        codeSpan = 0;
        codeMemory = [];
        Array.Clear(codeRegions);
    }

    uint FetchParcel(uint address)
    {
        if (address - codeStart < codeSpan)
            return BinaryPrimitives.ReadUInt16LittleEndian(codeMemory.AsSpan(codeOffset + (int)(address - codeStart)));
        return FetchSlow(address);
    }

    uint FetchSlow(uint address)
    {
        foreach (var region in codeRegions)
        {
            if (address - region.Start < region.Span)
            {
                (codeMemory, codeOffset, codeStart, codeSpan) = region;
                return BinaryPrimitives.ReadUInt16LittleEndian(
                    codeMemory.AsSpan(codeOffset + (int)(address - codeStart)));
            }
        }
        uint parcel = bus.Fetch16(address);
        if (bus.TryMapCode(address, out var memory, out int offset, out uint start, out uint end) && 2 <= end - start)
        {
            (codeMemory, codeOffset, codeStart, codeSpan) = (memory, offset, start, end - start - 1);
            codeRegions[nextCodeRegion] = (memory, offset, start, codeSpan);
            nextCodeRegion = (nextCodeRegion + 1) % codeRegions.Length;
        }
        return parcel;
    }
}
