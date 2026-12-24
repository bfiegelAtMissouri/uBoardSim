// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapters B3.19 to B3.26 (exception entry and return, stack
// limits, lazy floating-point state, and tail-chaining), D1.2 (FPCCR and FPCAR), and E2.1 (the pseudocode of PushStack, PopStack,
// ExceptionTaken, DerivedLateArrival, PreserveFPState, and UpdateFPCCR).

namespace UBoardSim.Arm;

/// <summary>
/// The core's own use of the stacks: the limits of the stack pointers, the frames of the exceptions with the checks of their
/// accesses, the faults that arise while an exception is entered or left (derived exceptions), and the floating-point
/// registers that are stored only when they are needed (lazy preservation).
/// </summary>
public sealed partial class CortexM33
{
    /// <summary>A stack pointer went below its limit (CFSR.STKOF).</summary>
    public const uint FaultStackOverflow = 1u << 20;

    // The status bits of the core's own accesses to the stacks, in CFSR.
    const uint UnstackingMemoryFault = 1u << 3, StackingMemoryFault = 1u << 4, LazyMemoryFault = 1u << 5, UnstackingBusFault = 1u << 11,
        StackingBusFault = 1u << 12, LazyBusFault = 1u << 13;

    // HFSR's causes.
    const uint HardFaultVectorTable = 1u << 1, HardFaultForced = 1u << 30, HardFaultDebugEvent = 1u << 31;

    // ---------------------------------------------------------------------------------------------- Stack limits

    /// <summary>CCR.STKOFHFNMIGN: at a negative priority the stack limits do not count.</summary>
    const uint StackLimitIgnored = 1u << 10;

    /// <summary>Whether a state has asked for a negative priority: its NMI or HardFault is active, or its FAULTMASK is set.
    /// </summary>
    bool RequestsNegativePriority(bool ofNonSecure) =>
        (active[ExceptionNmi] && ofNonSecure == FaultsTargetNonSecure) || active[ExceptionIndex(ExceptionHardFault, ofNonSecure)]
        || (ofNonSecure ? nonSecureBank : secureBank).Faultmask;

    /// <summary>The limit of the stack pointer in use.</summary>
    uint StackLimit => UsingPsp ? pspLimit : mspLimit;

    bool ExceedsStackLimit(uint pointer) =>
        StackLimit > pointer && !(0 != (ccr & StackLimitIgnored) && RequestsNegativePriority(nonSecure));

    /// <summary>Checks a value that an instruction is about to give its base register, before its first access to memory.
    /// </summary>
    void CheckStackLimit(int register, uint value)
    {
        if (13 == register && ExceedsStackLimit(value)) throw new RefusedAccess(ExceptionUsageFault, FaultStackOverflow, null);
    }

    /// <summary>An instruction's write to a register, which faults for a stack pointer below its limit.</summary>
    void WriteRegister(int index, uint value)
    {
        CheckStackLimit(index, value & ~3u);
        SetRegister(index, value);
    }

    // ---------------------------------------------------------------------------------------------- Faults

    // A fault here is the place of its exception in the arrays, which also says the state it targets.
    const int NoFault = 0, LockUpFault = -1;

    /// <summary>Records a fault in the status registers of the state it targets, and returns its exception.</summary>
    int RecordFault(int exception, uint status, uint? address, bool ofNonSecure)
    {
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
        return ExceptionIndex(exception, ofNonSecure);
    }

    /// <summary>The HardFault that a fault becomes when its own handler cannot run: the Secure state's, unless AIRCR.BFHFNMINS
    /// gives the Non-secure state its own.</summary>
    int HardFaultFor(int fault) => ExceptionIndex(ExceptionHardFault, FaultsTargetNonSecure && TargetsNonSecure(fault));

    /// <summary>The exception that a fault raises: its own if that is enabled and can preempt, else HardFault, else (when HardFault
    /// cannot preempt either) lockup.</summary>
    int Escalate(int fault)
    {
        if (Enabled(fault) && GroupPriorityOf(fault) < ExecutionPriority) return fault;
        int hardFault = HardFaultFor(fault);
        if (GroupPriorityOf(hardFault) >= ExecutionPriority) return LockUpFault;
        if (ExceptionHardFault != ExceptionNumber(fault)) hfsr |= HardFaultForced;
        return hardFault;
    }

    int LockUp()
    {
        LockedUp = true;
        return 1;
    }

    /// <summary>A fault of an instruction, of kind <paramref name="exception"/>, recorded for the present state, or the Secure state
    /// with <paramref name="toSecure"/>, and taken. Returns the cycles used.</summary>
    int Fault(int exception, uint status, uint? address = null, bool toSecure = false)
    {
        int fault = Escalate(RecordFault(exception, status, address, nonSecure && !toSecure));
        return LockUpFault == fault ? LockUp() : EnterException(fault, r[15]);
    }

    /// <summary>Of two faults, the one to take: the one with the higher priority, or the lower number.</summary>
    int MoreUrgent(int fault, int other)
    {
        if (NoFault == other || LockUpFault == fault) return fault;
        if (NoFault == fault || LockUpFault == other) return other;
        return Precedes(other, fault) ? other : fault;
    }

    bool Precedes(int exception, int other)
    {
        int priorityOf = Priority(exception), otherPriority = Priority(other);
        return priorityOf < otherPriority || (priorityOf == otherPriority && ExceptionNumber(exception) < ExceptionNumber(other));
    }

    // ---------------------------------------------------------------------------------------------- Exceptions

    // EXC_RETURN: the state of the exception (ES, set for Secure), the stack pointer and the mode to return to, the frame's type
    // (clear with floating-point context), whether the callee-saved registers follow the usual rules (DCRS, clear when they
    // are on the Secure stack), and the state to return to (S, set for Secure).
    const uint ReturnExceptionSecure = 1u << 0, ReturnReserved = 1u << 1, ReturnProcessStack = 1u << 2, ReturnThread = 1u << 3,
        ReturnBasicFrame = 1u << 4, ReturnDefaultRegisters = 1u << 5, ReturnSecure = 1u << 6, ReturnOnes = 0xFFFF_FF80;

    // The additional state context on the Secure stack: a signature, a reserved word, and r4 to r11.
    const uint AdditionalContextSize = 0x28, ContextSignature = 0xFEFA_125A;

    // The frame: the core registers; S0 to S15, FPSCR, and a reserved word; and S16 to S31.
    const uint BasicFrameSize = 0x20, FloatingPointFrameSize = 0x48, UpperFrameSize = 0x40, FrameStatusOffset = 0x40;

    // The stacked xPSR: SFPA of the Secure state, and whether the frame was moved to align it.
    const uint FrameSecureFloatingPoint = 1u << 20, FrameRealigned = 1u << 9;

    /// <summary>What a stack access's attribution or the MPU refuses, as the fault of the state that owns the stack, or
    /// <see cref="NoFault"/>. The core's own accesses record no address, except for a SecureFault.</summary>
    int CheckStackAccess(uint address, bool write, uint memoryFault, uint secureFault, bool ofNonSecure, bool privileged, bool faultPriority)
    {
        if (ofNonSecure && AttributeData(address) is Attribution.Secure or Attribution.NonSecureCallable)
            return RecordFault(ExceptionSecureFault, secureFault | SecureAddressValid, address, false);
        var (readable, writable, _, _) = MpuPermissions(ofNonSecure ? nonSecureBank : secureBank, address, privileged, faultPriority);
        return (write ? writable : readable) ? NoFault : RecordFault(ExceptionMemManage, memoryFault, null, ofNonSecure);
    }

    /// <summary>Stores a word of a frame on the present stack, unless an earlier store of the frame faulted.</summary>
    void Stack(ref int fault, uint address, uint value)
    {
        if (NoFault != fault) return;
        if (checksData)
            fault = CheckStackAccess(address, true, StackingMemoryFault, SecureAttribution, nonSecure, Privileged, RequestsNegativePriority(nonSecure));
        if (NoFault == fault)
        {
            try
            {
                bus.Write32(address, value);
                return;
            }
            catch (ArmBusException)
            {
                fault = RecordFault(ExceptionBusFault, StackingBusFault, null, nonSecure);
            }
        }
        fault = Escalate(fault);
    }

    /// <summary>Loads a word of a frame from the present stack, unless an earlier load of the frame faulted.</summary>
    uint Unstack(ref int fault, uint address)
    {
        if (NoFault != fault) return 0;
        if (checksData)
            fault = CheckStackAccess(address, false, UnstackingMemoryFault, SecureAttribution, nonSecure, Privileged, RequestsNegativePriority(nonSecure));
        if (NoFault != fault) return 0;
        try
        {
            return bus.Read32(address);
        }
        catch (ArmBusException)
        {
            fault = RecordFault(ExceptionBusFault, UnstackingBusFault, null, nonSecure);
            return 0;
        }
    }

    /// <summary>Moves the stack pointer down to a new frame. Below its limit, it stops at the limit, and the frame is not
    /// stored.</summary>
    void AllocateFrame(ref int fault, uint frame)
    {
        if (!ExceedsStackLimit(frame))
        {
            r[13] = frame;
            return;
        }
        r[13] = StackLimit;
        fault = Escalate(RecordFault(ExceptionUsageFault, FaultStackOverflow, null, nonSecure));
    }

    /// <summary>Stacks the context, with <paramref name="returnAddress"/> as the stacked PC, and starts the handler of
    /// the exception at <paramref name="exception"/> in the arrays. Returns the cycles used.</summary>
    int EnterException(int exception, uint returnAddress)
    {
        exclusiveSet = false;
        bool floatingPoint = 0 != (floatingPointControl & FloatingPointActive);
        bool refused = nonSecure && 0 == (nsacr & FloatingPointCoprocessor);
        bool upperRegisters = floatingPoint && !nonSecure && StacksUpperRegisters;
        uint size = BasicFrameSize + (floatingPoint && !refused ? FloatingPointFrameSize : 0) + (upperRegisters ? UpperFrameSize : 0);
        uint sp = r[13], frame = (sp - size) & ~7u;
        uint xpsr = (Xpsr & ~FrameRealigned) | (0 != (sp & 4) ? FrameRealigned : 0)
            | (0 != (Control & SecureFloatingPointActive) ? FrameSecureFloatingPoint : 0);
        int fault = NoFault;
        AllocateFrame(ref fault, frame);
        Stack(ref fault, frame, r[0]);
        Stack(ref fault, frame + 4, r[1]);
        Stack(ref fault, frame + 8, r[2]);
        Stack(ref fault, frame + 12, r[3]);
        Stack(ref fault, frame + 16, r[12]);
        Stack(ref fault, frame + 20, r[14]);
        Stack(ref fault, frame + 24, returnAddress);
        Stack(ref fault, frame + 28, xpsr);
        if (floatingPoint)
        {
            uint context = frame + BasicFrameSize;
            // Two contexts cannot wait to be stored: whoever arranged that is after the first one.
            if (LazyStatePending) fault = MoreUrgent(fault, Escalate(RecordFault(ExceptionSecureFault, SecureLazyState, null, false)));
            else if (refused) fault = MoreUrgent(fault, Escalate(RecordFault(ExceptionUsageFault, FaultNoCoprocessor, null, false)));
            else if (0 != (fpccr & LazyPreservation)) DeferFloatingPointState(context, ExceedsStackLimit(context));
            else StackFloatingPoint(ref fault, context, upperRegisters);
        }
        uint excReturn = ReturnOnes | ReturnDefaultRegisters | (nonSecure ? 0 : ReturnSecure) | (floatingPoint ? 0 : ReturnBasicFrame)
            | (HandlerMode ? 0 : ReturnThread);
        return TakeException(exception, excReturn, false, fault);
    }

    /// <summary>Stacks r4 to r11 of the Secure code behind an exception that the Non-secure state is to handle.</summary>
    void StackAdditionalContext(ref int fault, uint excReturn)
    {
        uint context = r[13] - AdditionalContextSize;
        int contextFault = NoFault;
        AllocateFrame(ref contextFault, context);
        Stack(ref contextFault, context, ContextSignature | (0 == (excReturn & ReturnBasicFrame) ? 0u : 1));
        for (int i = 4; 12 > i; ++i) Stack(ref contextFault, context + 8 + 4 * (uint)(i - 4), r[i]);
        fault = MoreUrgent(fault, contextFault);
    }

    /// <summary>Starts a handler once the context is on the stack, with the core in the state, the mode, and on the stack of the
    /// background code. With <paramref name="afterReturn"/>, in place of the return from another exception with that <paramref
    /// name="excReturn"/>. A fault of the stacking (<paramref name="derived"/>) is taken first if its priority is higher, and
    /// otherwise waits.</summary>
    int TakeException(int exception, uint excReturn, bool afterReturn, int derived = NoFault)
    {
        bool backgroundSecure = 0 != (excReturn & ReturnSecure), ignoresStacking = false;
        // Behind a Non-secure exception, or a Secure one that took its place, r4 to r11 are on the Secure stack already.
        const uint notStacked = ReturnExceptionSecure | ReturnDefaultRegisters;
        bool contextStacked = afterReturn && notStacked != (excReturn & notStacked);
        uint handler;
        while (true)
        {
            bool toNonSecure = TargetsNonSecure(exception);
            if (backgroundSecure && toNonSecure && !contextStacked)
            {
                StackAdditionalContext(ref derived, excReturn);
                contextStacked = true;
                if (ignoresStacking) derived = NoFault;
            }
            if (LockUpFault == derived)
            {
                Activate(exception, excReturn, contextStacked);
                return LockUp();
            }
            if (NoFault != derived)
            {
                bool first = Precedes(derived, exception);
                SetPending(first ? exception : derived);
                if (first) exception = derived;
                derived = NoFault;
                ignoresStacking = true;
                if (first) continue;
            }
            if (ReadVector(exception, out handler)) break;
            // The handler cannot be found: HardFault takes its place, or the core locks up.
            hfsr |= HardFaultVectorTable;
            int hardFault = vectorRefused ? ExceptionHardFault : ExceptionIndex(ExceptionHardFault, FaultsTargetNonSecure && toNonSecure);
            if (!Precedes(hardFault, exception))
            {
                Activate(exception, excReturn, contextStacked);
                return LockUp();
            }
            SetPending(exception);
            exception = hardFault;
            ignoresStacking = true;
        }
        Activate(exception, excReturn, contextStacked);
        flowChanged = true;
        r[15] = handler & ~1u;
        return EntryCycles;
    }

    /// <summary>The last vector read was refused by the memory's attribution: the vector table of the Non-secure state is in
    /// Secure memory.</summary>
    bool vectorRefused;

    /// <summary>Reads an exception's vector, as a privileged access of the state that the exception targets.</summary>
    bool ReadVector(int exception, out uint handler)
    {
        bool toNonSecure = TargetsNonSecure(exception);
        uint address = (toNonSecure ? nonSecureBank : secureBank).Vtor + 4 * (uint)ExceptionNumber(exception);
        handler = 0;
        vectorRefused = toNonSecure && AttributeData(address) is Attribution.Secure or Attribution.NonSecureCallable;
        if (vectorRefused) return false;
        bus.SetSecurity(toNonSecure, true);
        try
        {
            handler = bus.Read32(address);
            return true;
        }
        catch (ArmBusException)
        {
            return false;
        }
    }

    /// <summary>Makes an exception the active one: the registers cleared that its handler must not see, EXC_RETURN in LR, and the
    /// state and the stack of the exception.</summary>
    void Activate(int exception, uint excReturn, bool contextStacked)
    {
        bool toNonSecure = TargetsNonSecure(exception), backgroundSecure = 0 != (excReturn & ReturnSecure);
        if (backgroundSecure)
        {
            if (toNonSecure || !contextStacked) excReturn |= ReturnDefaultRegisters;
            else excReturn &= ~ReturnDefaultRegisters;
        }
        if (toNonSecure && backgroundSecure)
        {
            Array.Clear(r, 0, 13);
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
    }

    /// <summary>Ends the active state of the exception that returns. At a negative priority, the exception that has this priority
    /// ends, whatever IPSR says; otherwise FAULTMASK is cleared with it.</summary>
    void Deactivate(int index, SecurityBank of)
    {
        int priorityOfActive = ActivePriority;
        switch (priorityOfActive)
        {
            case -1: active[ExceptionIndex(ExceptionHardFault, FaultsTargetNonSecure)] = false; break;
            case -2: active[ExceptionNmi] = false; break;
            case -3: active[ExceptionHardFault] = false; break;
            default:
                active[index] = false;
                of.Faultmask = false;
                break;
        }
    }

    /// <summary>Puts the core in the state, the mode, and on the stack that EXC_RETURN names. IPSR gets its value from the frame; until
    /// then, only whether it is 0 matters.</summary>
    void BecomeBackground(uint excReturn)
    {
        SaveStackPointer();
        nonSecure = 0 == (excReturn & ReturnSecure);
        bank = nonSecure ? nonSecureBank : secureBank;
        if (0 != (excReturn & ReturnThread)) Ipsr = 0;
        AccessRulesChanged();
        LoadStackPointer();
    }

    /// <summary>Takes a fault of an exception's return in place of the return: the frame stays on the stack for the return
    /// from the fault's handler.</summary>
    int FailReturn(int fault, uint excReturn)
    {
        fault = Escalate(fault);
        return LockUpFault == fault ? LockUp() : TakeException(fault, excReturn, true);
    }

    /// <summary>Returns from an exception to the context EXC_RETURN <paramref name="excReturn"/> names. Returns the
    /// added cycles.</summary>
    int ReturnFromException(uint excReturn)
    {
        // Exception return, like entry, clears the local exclusive monitor.
        exclusiveSet = false;
        mayHavePending = justReturned = true;
        bool fromNonSecure = nonSecure;
        bool invalid = fromNonSecure && ReturnDefaultRegisters != (excReturn & (ReturnExceptionSecure | ReturnDefaultRegisters));
        if (fromNonSecure) excReturn &= ~ReturnExceptionSecure;
        bool exceptionSecure = 0 != (excReturn & ReturnExceptionSecure);
        invalid |= !exceptionSecure && 0 == (excReturn & ReturnDefaultRegisters);
        int index = ExceptionIndex(Ipsr, !exceptionSecure);
        bool wasActive = active[index] && exceptionSecure != TargetsNonSecure(index);
        int fault = invalid ? RecordFault(ExceptionSecureFault, SecureInvalidReturn, null, false)
            : !wasActive || ReturnOnes != (excReturn & (ReturnOnes | ReturnReserved)) ? RecordFault(ExceptionUsageFault, FaultInvalidPc, null, fromNonSecure)
            : NoFault;
        var exceptionBank = exceptionSecure ? secureBank : nonSecureBank;
        Deactivate(index, exceptionBank);
        exceptionBank.Control = (exceptionBank.Control & ~2u) | (0 != (excReturn & ReturnProcessStack) ? 2u : 0);
        if (NoFault == fault && 0 != (fpccr & ClearOnReturn) && 0 != (floatingPointControl & FloatingPointActive))
        {
            if (0 != (secureBank.FloatingPointState & LazyStateActive)) fault = RecordFault(ExceptionSecureFault, SecureLazyState, null, false);
            else ClearFloatingPoint(false);
        }
        BecomeBackground(excReturn);
        if (NoFault != fault) return FailReturn(fault, excReturn);

        bool toThread = 0 != (excReturn & ReturnThread), toSecure = !nonSecure;
        bool floatingPoint = 0 == (excReturn & ReturnBasicFrame);
        uint frame = r[13];
        if (toSecure && (!exceptionSecure || 0 == (excReturn & ReturnDefaultRegisters)))
        {
            uint signature = Unstack(ref fault, frame);
            if (NoFault == fault && (ContextSignature | (floatingPoint ? 0u : 1)) != signature)
                fault = RecordFault(ExceptionSecureFault, SecureInvalidSignature, null, false);
            for (int i = 4; 12 > i; ++i)
            {
                uint value = Unstack(ref fault, frame + 8 + 4 * (uint)(i - 4));
                if (NoFault == fault) r[i] = value;
            }
            if (NoFault != fault) return FailReturn(fault, excReturn);
            frame += AdditionalContextSize;
        }
        for (int i = 0; 4 > i; ++i) r[i] = Unstack(ref fault, frame + 4 * (uint)i);
        r[12] = Unstack(ref fault, frame + 16);
        r[14] = Unstack(ref fault, frame + 20);
        uint target = Unstack(ref fault, frame + 24), xpsr = Unstack(ref fault, frame + 28);
        if (NoFault != fault) return FailReturn(fault, excReturn);
        if (toThread != (0 == (xpsr & 0x1FF))) return FailReturn(RecordFault(ExceptionUsageFault, FaultInvalidPc, null, nonSecure), excReturn);
        uint size = BasicFrameSize;
        if (floatingPoint)
        {
            bool upperRegisters = toSecure && StacksUpperRegisters;
            fault = ReturnFloatingPoint(frame + BasicFrameSize, upperRegisters);
            if (NoFault != fault) return FailReturn(fault, excReturn);
            size += FloatingPointFrameSize + (upperRegisters ? UpperFrameSize : 0);
        }
        flowChanged = true;
        r[15] = target & ~1u;
        floatingPointControl = (floatingPoint ? FloatingPointActive : 0)
            | (toSecure && 0 != (xpsr & FrameSecureFloatingPoint) ? SecureFloatingPointActive : 0);
        r[13] = frame + size + (0 != (xpsr & FrameRealigned) ? 4u : 0);
        SetApsr(xpsr, true);
        itState = ((xpsr >> 25) & 3) | ((xpsr >> 10) & 0x3F) << 2;
        keepItState = true;
        Ipsr = (int)(xpsr & 0x1FF);
        SetInterruptLines(interruptLines);
        if (toThread && 0 != (exceptionBank.Scr & 2)) Sleeping = true;
        return ReturnCycles;
    }

    // ------------------------------------------------------------------------------------- Lazy floating-point state

    // FPCCR's bits that the states share.
    const uint LazyPreservation = 1u << 30, LazyPreservationSecureOnly = 1u << 29, ClearOnReturn = 1u << 28, ClearOnReturnSecureOnly = 1u << 27,
        TreatAsSecure = 1u << 26, MonitorReady = 1u << 8, SecureFaultReady = 1u << 7, BusFaultReady = 1u << 6, HardFaultReady = 1u << 4,
        ContextSecure = 1u << 2;
    const uint SharedFloatingPointBits = LazyPreservation | LazyPreservationSecureOnly | ClearOnReturn | ClearOnReturnSecureOnly | TreatAsSecure
        | MonitorReady | SecureFaultReady | BusFaultReady | HardFaultReady | ContextSecure;

    // FPCCR's bits that each state has its own copy of.
    const uint AutomaticPreservation = 1u << 31, UsageFaultReady = 1u << 10, StackLimitViolated = 1u << 9, MemManageReady = 1u << 5,
        ContextOfThread = 1u << 3, ContextUnprivileged = 1u << 1, LazyStateActive = 1u << 0;
    const uint BankedFloatingPointBits = AutomaticPreservation | UsageFaultReady | StackLimitViolated | MemManageReady | ContextOfThread
        | ContextUnprivileged | LazyStateActive;

    const uint FloatingPointCoprocessor = 1u << 10;

    /// <summary>FPCCR's shared bits as they are after a reset, with the banked ones of <see cref="SecurityBank"/>.</summary>
    const uint SharedFloatingPointReset = LazyPreservation | ContextSecure;

    uint fpccr = SharedFloatingPointReset;

    /// <summary>FPCCR.TS: the Secure state's S16 to S31 are stacked and cleared like the others.</summary>
    bool StacksUpperRegisters => 0 != (fpccr & TreatAsSecure);

    /// <summary>The state that the contents of the floating-point registers belong to.</summary>
    SecurityBank FloatingPointOwner => 0 != (fpccr & ContextSecure) ? secureBank : nonSecureBank;

    /// <summary>The floating-point registers still hold a context whose place on a stack is reserved but empty.</summary>
    bool LazyStatePending => 0 != (FloatingPointOwner.FloatingPointState & LazyStateActive);

    /// <summary>The bits of FPCCR's shared part that the Non-secure state sees.</summary>
    uint VisibleFloatingPointBits =>
        LazyPreservation | ClearOnReturn | MonitorReady | (FaultsTargetNonSecure ? HardFaultReady | BusFaultReady : 0);

    uint ReadFpccr() => bank.FloatingPointState | (fpccr & (scsNonSecure ? VisibleFloatingPointBits : SharedFloatingPointBits));

    void WriteFpccr(uint value)
    {
        uint writable = SharedFloatingPointBits;
        if (scsNonSecure)
        {
            writable = VisibleFloatingPointBits;
            if (0 != (fpccr & LazyPreservationSecureOnly)) writable &= ~LazyPreservation;
            if (0 != (fpccr & ClearOnReturnSecureOnly)) writable &= ~ClearOnReturn;
        }
        bank.FloatingPointState = value & BankedFloatingPointBits;
        fpccr = (fpccr & ~writable) | (value & writable);
    }

    void ClearFloatingPoint(bool upperRegisters)
    {
        Array.Clear(s, 0, upperRegisters ? 32 : 16);
        fpscr = 0;
    }

    /// <summary>Whether CPACR and NSACR let a state use the floating-point unit; if not, whether the fault is the Secure
    /// state's.</summary>
    bool AllowsFloatingPoint(bool ofNonSecure, bool privileged, out bool toSecure)
    {
        uint access = ((ofNonSecure ? nonSecureBank : secureBank).Cpacr >> 20) & 3;
        toSecure = !ofNonSecure;
        if (0 == (access & 1) || (1 == access && !privileged)) return false;
        toSecure = true;
        return !ofNonSecure || 0 != (nsacr & FloatingPointCoprocessor);
    }

    int CheckFloatingPointAccess(bool ofNonSecure, bool privileged) => AllowsFloatingPoint(ofNonSecure, privileged, out bool toSecure)
        ? NoFault : RecordFault(ExceptionUsageFault, FaultNoCoprocessor, null, !toSecure);

    /// <summary>Stores the floating-point registers in an exception's frame at once (FPCCR.LSPEN clear).</summary>
    void StackFloatingPoint(ref int fault, uint context, bool upperRegisters)
    {
        if (NoFault != fault) return;
        fault = CheckFloatingPointAccess(nonSecure, Privileged);
        if (NoFault != fault)
        {
            fault = Escalate(fault);
            return;
        }
        for (int i = 0; 16 > i; ++i) Stack(ref fault, context + 4 * (uint)i, s[i]);
        Stack(ref fault, context + FrameStatusOffset, fpscr);
        for (int i = 16; upperRegisters && 32 > i; ++i) Stack(ref fault, context + FloatingPointFrameSize + 4 * (uint)(i - 16), s[i]);
        if (upperRegisters) ClearFloatingPoint(true);
    }

    /// <summary>Leaves the floating-point registers where they are, with the place on the stack where they belong in FPCAR, and
    /// what the store must know of the present code in FPCCR (UpdateFPCCR).</summary>
    void DeferFloatingPointState(uint context, bool exceedsLimit)
    {
        fpcar = context & ~7u;
        int execution = ExecutionPriority;
        bool Ready(int exception, bool ofNonSecure)
        {
            int index = ExceptionIndex(exception, ofNonSecure);
            return Enabled(index) && Priority(index) < execution;
        }
        uint UsageReady(bool ofNonSecure) => Ready(ExceptionUsageFault, ofNonSecure) ? UsageFaultReady : 0;
        const uint monitorEnable = 1u << 16;
        fpccr = (fpccr & ~(ContextSecure | HardFaultReady | BusFaultReady | SecureFaultReady | MonitorReady)) | (nonSecure ? 0 : ContextSecure)
            | (-1 < execution ? HardFaultReady : 0) | (Ready(ExceptionBusFault, false) ? BusFaultReady : 0)
            | (Ready(ExceptionSecureFault, false) ? SecureFaultReady : 0)
            | (0 != (otherScs.GetValueOrDefault(0xDFCu) & monitorEnable) && Ready(ExceptionDebugMonitor, false) ? MonitorReady : 0);
        secureBank.FloatingPointState = (secureBank.FloatingPointState & ~UsageFaultReady) | UsageReady(false);
        nonSecureBank.FloatingPointState = (nonSecureBank.FloatingPointState & ~UsageFaultReady) | UsageReady(true);
        bank.FloatingPointState = (bank.FloatingPointState & (AutomaticPreservation | UsageFaultReady)) | LazyStateActive
            | (exceedsLimit ? StackLimitViolated : 0) | (Privileged ? 0 : ContextUnprivileged) | (HandlerMode ? 0 : ContextOfThread)
            | (Ready(ExceptionMemManage, nonSecure) ? MemManageReady : 0);
    }

    /// <summary>The instruction gives way to an exception of its own floating-point state's store, and runs again after it.
    /// </summary>
    sealed class InstructionAbandoned : Exception;

    /// <summary>Stores the waiting floating-point context where FPCAR says, as the code it belongs to would have (its state, its
    /// privilege, and the faults that it could take), before an instruction uses the registers (PreserveFPState).</summary>
    void PreserveFloatingPointState()
    {
        bool ofNonSecure = 0 == (fpccr & ContextSecure);
        var owner = ofNonSecure ? nonSecureBank : secureBank;
        bool privileged = 0 == (owner.FloatingPointState & ContextUnprivileged), upperRegisters = !ofNonSecure && StacksUpperRegisters;
        int fault = CheckFloatingPointAccess(ofNonSecure, privileged);
        if (NoFault == fault && 0 == (owner.FloatingPointState & StackLimitViolated))
        {
            uint context = owner.Fpcar;
            bus.SetSecurity(ofNonSecure, privileged);
            for (int i = 0; 16 > i; ++i) StoreLazily(ref fault, context + 4 * (uint)i, s[i], ofNonSecure, privileged);
            StoreLazily(ref fault, context + FrameStatusOffset, fpscr, ofNonSecure, privileged);
            for (int i = 16; upperRegisters && 32 > i; ++i)
                StoreLazily(ref fault, context + FloatingPointFrameSize + 4 * (uint)(i - 16), s[i], ofNonSecure, privileged);
            bus.SetSecurity(nonSecure, Privileged);
        }
        if (NoFault != fault) RaiseLazyFault(fault);
        if (upperRegisters) ClearFloatingPoint(true);
        secureBank.FloatingPointState &= ~LazyStateActive;
        nonSecureBank.FloatingPointState &= ~LazyStateActive;
    }

    void StoreLazily(ref int fault, uint address, uint value, bool ofNonSecure, bool privileged)
    {
        if (NoFault != fault) return;
        if (ofNonSecure || 0 != (secureBank.MpuControl & 1))
            fault = CheckStackAccess(address, true, LazyMemoryFault, SecureLazyStore, ofNonSecure, privileged, 0 == (fpccr & HardFaultReady));
        if (NoFault != fault) return;
        try
        {
            bus.Write32(address, value);
        }
        catch (ArmBusException)
        {
            fault = RecordFault(ExceptionBusFault, LazyBusFault, null, ofNonSecure);
        }
    }

    /// <summary>Makes a fault of the lazy store pending: as itself, or as HardFault if the code whose context it is could not have
    /// taken it. An exception that can preempt now ends the instruction (TakePreserveFPException).</summary>
    void RaiseLazyFault(int fault)
    {
        uint banked = (TargetsNonSecure(fault) ? nonSecureBank : secureBank).FloatingPointState;
        bool ready = 0 != (ExceptionNumber(fault) switch
        {
            ExceptionMemManage => banked & MemManageReady,
            ExceptionUsageFault => banked & UsageFaultReady,
            ExceptionBusFault => fpccr & BusFaultReady,
            _ => fpccr & SecureFaultReady,
        });
        int exception = ready ? fault : HardFaultFor(fault);
        bool preempts = Enabled(exception) && GroupPriorityOf(exception) < ExecutionPriority;
        if (!preempts && 0 == (fpccr & HardFaultReady))
        {
            LockUp();
            throw new InstructionAbandoned();
        }
        if (!ready) hfsr |= HardFaultForced;
        SetPending(exception);
        if (preempts) throw new InstructionAbandoned();
    }

    /// <summary>Prepares the floating-point registers for an instruction (ExecuteFPCheck): a context that waits in them is stored, they
    /// belong to the present state from now on, and exceptions stack them (CONTROL.FPCA, and SFPA in the Secure state). A
    /// new context starts with the state's FPDSCR.</summary>
    void UseFloatingPoint()
    {
        if (LazyStatePending) PreserveFloatingPointState();
        uint contextActive = nonSecure ? FloatingPointActive : FloatingPointActive | SecureFloatingPointActive;
        fpccr = nonSecure ? fpccr & ~ContextSecure : fpccr | ContextSecure;
        if (0 == (bank.FloatingPointState & AutomaticPreservation) || contextActive == (floatingPointControl & contextActive)) return;
        floatingPointControl |= contextActive;
        fpscr = fpdscr;
    }

    /// <summary>Gives the code that an exception returns to its floating-point registers: they are still there if nothing used
    /// them in between, and come from the frame otherwise. Returns a fault, with the registers cleared.</summary>
    int ReturnFloatingPoint(uint context, bool upperRegisters)
    {
        if (nonSecure && 0 != (secureBank.FloatingPointState & LazyStateActive))
            return RecordFault(ExceptionSecureFault, SecureLazyState, null, false);
        if (0 != (bank.FloatingPointState & LazyStateActive))
        {
            bank.FloatingPointState &= ~LazyStateActive;
            return NoFault;
        }
        int fault = CheckFloatingPointAccess(nonSecure, Privileged);
        for (int i = 0; 16 > i; ++i) s[i] = Unstack(ref fault, context + 4 * (uint)i);
        fpscr = Unstack(ref fault, context + FrameStatusOffset);
        for (int i = 16; upperRegisters && 32 > i; ++i) s[i] = Unstack(ref fault, context + FloatingPointFrameSize + 4 * (uint)(i - 16));
        if (NoFault != fault) ClearFloatingPoint(upperRegisters);
        return fault;
    }

    /// <summary>VLSTM and VLLDM: around a call to a Non-secure function, they save the Secure state's floating-point
    /// registers at the address in <paramref name="rn"/>, and load them again. They do nothing when the Secure state has no
    /// floating-point context. With FPCCR.LSPEN set, VLSTM only reserves the place: the registers are stored if the function
    /// uses the floating-point unit.</summary>
    int SaveOrLoadSecureFloatingPoint(uint address, ushort first, int rn, bool load)
    {
        if (nonSecure) return Undefined(address, first);
        if (0 == (floatingPointControl & SecureFloatingPointActive)) return 1;
        uint target = r[rn];
        int registers = StacksUpperRegisters ? 32 : 16;
        if (load)
        {
            if (0 != (secureBank.FloatingPointState & LazyStateActive))
            {
                secureBank.FloatingPointState &= ~LazyStateActive;
                floatingPointControl |= FloatingPointActive;
                return 1;
            }
            if (0 != (target & 7)) throw new UnalignedAccess();
            try
            {
                for (int i = 0; registers > i; ++i) s[i] = Load32(target + 4 * (uint)i + (16 <= i ? FloatingPointFrameSize - FrameStatusOffset : 0));
                fpscr = Load32(target + FrameStatusOffset);
            }
            catch (Exception e) when (e is RefusedAccess or ArmBusException)
            {
                ClearFloatingPoint(StacksUpperRegisters);
                throw;
            }
            floatingPointControl |= FloatingPointActive;
            return registers + 1;
        }
        if (LazyStatePending)
        {
            r[15] = address;
            return Fault(ExceptionSecureFault, SecureLazyState);
        }
        if (0 != (target & 7)) throw new UnalignedAccess();
        if (0 != (fpccr & LazyPreservation))
        {
            DeferFloatingPointState(target, false);
            floatingPointControl &= ~FloatingPointActive;
            return 1;
        }
        for (int i = 0; registers > i; ++i) Store32(target + 4 * (uint)i + (16 <= i ? FloatingPointFrameSize - FrameStatusOffset : 0), s[i]);
        Store32(target + FrameStatusOffset, fpscr);
        if (StacksUpperRegisters) ClearFloatingPoint(true);
        floatingPointControl &= ~FloatingPointActive;
        return registers + 1;
    }
}
