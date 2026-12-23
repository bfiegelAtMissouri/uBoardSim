// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapters B3 (exceptions, the security states, and
// function calls between them), B8 and B9 (memory and its security attribution), D1.2 (the registers), and C2.4 (BXNS,
// BLXNS, SG, TT, VLSTM, and VLLDM).

namespace UBoardSim.Arm;

/// <summary>
/// The Security Extension: the Secure and Non-secure states with the registers each has its own copy of, the calls and
/// exceptions between them, and the attribution of memory by the SAU and the chip's IDAU, with the MPU's checks.
/// </summary>
public sealed partial class CortexM33
{
    const int MpuRegionCount = 8;

    /// <summary>The registers each security state has its own copy of.</summary>
    sealed class SecurityBank
    {
        public uint Msp, Psp, MspLimit, PspLimit, Basepri, Vtor, PriorityGroup, Scr, Ccr = 0x0000_0201, Shcsr, Cfsr, Mmfar, Cpacr,
            Fpcar, Fpdscr, MpuControl, MpuRegionNumber, SysTickControl, SysTickReload, SysTickCurrent;

        /// <summary>CONTROL's banked bits: nPRIV (bit 0) and SPSEL (bit 1).</summary>
        public uint Control;

        public bool Primask, Faultmask;
        public readonly uint[] MpuBase = new uint[MpuRegionCount], MpuLimit = new uint[MpuRegionCount];

        public bool SysTickRunning => 1 == (SysTickControl & 1);

        public bool SysTickCountsCycles => 5 == (SysTickControl & 5);
    }

    SecurityBank secureBank = new(), nonSecureBank = new();

    /// <summary>The copy the instructions use: the present state's, or, during an access to the System Control Space, the
    /// one that the access reaches.</summary>
    SecurityBank bank;

    bool nonSecure;

    /// <summary>Whether the core runs in the Non-secure state.</summary>
    public bool NonSecure => nonSecure;

    ref uint msp => ref bank.Msp;
    ref uint psp => ref bank.Psp;
    ref uint mspLimit => ref bank.MspLimit;
    ref uint pspLimit => ref bank.PspLimit;
    ref uint priorityGroup => ref bank.PriorityGroup;
    ref uint scr => ref bank.Scr;
    ref uint ccr => ref bank.Ccr;
    ref uint cpacr => ref bank.Cpacr;
    ref uint mmfar => ref bank.Mmfar;
    ref uint fpcar => ref bank.Fpcar;
    ref uint fpdscr => ref bank.Fpdscr;
    ref uint mpuControl => ref bank.MpuControl;
    ref uint mpuRegionNumber => ref bank.MpuRegionNumber;
    ref uint sysTickControl => ref bank.SysTickControl;
    ref uint sysTickReload => ref bank.SysTickReload;
    ref uint sysTickCurrent => ref bank.SysTickCurrent;
    uint[] mpuBase => bank.MpuBase;
    uint[] mpuLimit => bank.MpuLimit;

    // CONTROL's bits that the states share: FPCA (bit 2), and SFPA (bit 3), which only the Secure state sees.
    const uint FloatingPointActive = 4, SecureFloatingPointActive = 8;
    uint floatingPointControl;

    uint ControlOf(SecurityBank of, bool ofNonSecure) =>
        of.Control | (floatingPointControl & (ofNonSecure ? FloatingPointActive : FloatingPointActive | SecureFloatingPointActive));

    void SetControl(SecurityBank of, bool ofNonSecure, uint value)
    {
        of.Control = value & 3;
        uint shared = ofNonSecure ? FloatingPointActive : FloatingPointActive | SecureFloatingPointActive;
        floatingPointControl = (floatingPointControl & ~shared) | (value & shared);
    }

    // AIRCR's Secure bits.
    const uint PrioritizeSecure = 1u << 14, BusHardNmiNonSecure = 1u << 13, SystemResetSecureOnly = 1u << 3;
    uint securityControl;

    bool FaultsTargetNonSecure => 0 != (securityControl & BusHardNmiNonSecure);

    // SFSR's bits, and SFAR.
    public const uint SecureInvalidEntry = 1u << 0, SecureInvalidSignature = 1u << 1, SecureInvalidReturn = 1u << 2,
        SecureAttribution = 1u << 3, SecureInvalidTransition = 1u << 4, SecureAddressValid = 1u << 6;
    uint sfsr, sfar;

    /// <summary>SFSR: the causes of the SecureFaults.</summary>
    public uint SecureFaultStatus => sfsr;

    /// <summary>NVIC_ITNS: the external interrupts that target the Non-secure state.</summary>
    readonly uint[] interruptTargets;

    // ------------------------------------------------------------------------------------------------ Exceptions

    // The exceptions that each state has its own copy of have a second place in the arrays, after all the others.
    int NonSecureCopy(int exception) => exceptionCount + exception;

    int ExceptionNumber(int index) => exceptionCount <= index ? index - exceptionCount : index;

    static bool IsBanked(int exception) => exception is ExceptionHardFault or ExceptionMemManage or ExceptionUsageFault
        or ExceptionSvCall or ExceptionPendSv or ExceptionSysTick;

    /// <summary>The place in the arrays of an exception as the state <paramref name="ofNonSecure"/> sees it.</summary>
    int ExceptionIndex(int exception, bool ofNonSecure) => ofNonSecure && IsBanked(exception) ? NonSecureCopy(exception) : exception;

    /// <summary>Whether the state <paramref name="ofNonSecure"/> has the control of an exception; without it, the exception's
    /// registers read as zero and ignore writes.</summary>
    bool Controls(int exception, bool ofNonSecure) => !ofNonSecure || IsBanked(exception) || TargetsNonSecure(exception);

    bool TargetsNonSecure(int index)
    {
        if (exceptionCount <= index) return true;
        if (ExternalBase <= index) return 0 != (interruptTargets[(index - ExternalBase) / 32] & (1u << ((index - ExternalBase) % 32)));
        return index is ExceptionNmi or ExceptionBusFault && FaultsTargetNonSecure;
    }

    /// <summary>A priority of the Non-secure state as the other exceptions see it: AIRCR.PRIS moves it to the lower half.
    /// </summary>
    int AdjustNonSecure(int value) => 0 <= value && 0 != (securityControl & PrioritizeSecure) ? value >> 1 | 0x80 : value;

    // ------------------------------------------------------------------------------------------------ Attribution

    enum Attribution : byte { Unknown, Secure, NonSecure, NonSecureCallable, Exempt }

    /// <summary>The IDAU's attribution of an address for instruction fetches, where it differs from <see cref="Idau"/>'s; null
    /// where it does not.</summary>
    public Func<uint, IdauAttribution>? InstructionIdau { get; set; }

    /// <summary>The attribution of an address: the SAU's answer, made at least as secure as the IDAU's, unless the IDAU
    /// exempts the address, which then belongs to the state that accesses it.</summary>
    Attribution Attribute(uint address, bool instruction, out int sauRegion, out IdauAttribution idau)
    {
        sauRegion = -1;
        idau = (instruction ? InstructionIdau ?? Idau : Idau)?.Invoke(address) ?? new IdauAttribution(false, false, false, 0, false);
        if (0xE000_0000 == (address & 0xF000_0000) || idau.Exempt) return Attribution.Exempt;
        bool isNonSecure = false, callable = false;
        if (0 == (sauControl & 1)) isNonSecure = 0 != (sauControl & 2);
        else
        {
            int count = 0;
            for (int i = 0; SauRegions > i; ++i)
                if (0 != (sauLimit[i] & 1) && sauBase[i] <= address && (sauLimit[i] | 0x1F) >= address)
                {
                    sauRegion = i;
                    ++count;
                }
            // Two regions that overlap make the address Secure.
            if (1 != count) sauRegion = -1;
            else
            {
                callable = 0 != (sauLimit[sauRegion] & 2);
                isNonSecure = !callable;
            }
        }
        if (!idau.NonSecure && (isNonSecure || (callable && !idau.NonSecureCallable)))
        {
            isNonSecure = false;
            callable = idau.NonSecureCallable;
        }
        return isNonSecure ? Attribution.NonSecure : callable ? Attribution.NonSecureCallable : Attribution.Secure;
    }

    // The attributions of data already looked up, by the 32-byte block, the SAU's smallest region.
    const int BlockBits = 5, RememberedBlocks = 128;
    readonly uint[] rememberedBlocks = new uint[RememberedBlocks];
    readonly Attribution[] remembered = new Attribution[RememberedBlocks];

    Attribution AttributeData(uint address)
    {
        uint block = address >> BlockBits;
        uint slot = block % RememberedBlocks;
        if (Attribution.Unknown != remembered[slot] && block == rememberedBlocks[slot]) return remembered[slot];
        rememberedBlocks[slot] = block;
        return remembered[slot] = Attribute(address, false, out _, out _);
    }

    /// <summary>Whether a data access of the core at <paramref name="address"/> goes out as a Non-secure one: the state's,
    /// except that the Secure state accesses Non-secure memory as such.</summary>
    public bool AccessIsNonSecure(uint address) => nonSecure || Attribution.NonSecure == AttributeData(address);

    /// <summary>What the MPU of <paramref name="of"/> allows at an address, with the region that matches (or -1).</summary>
    (bool Read, bool Write, bool Execute, int Region) MpuPermissions(SecurityBank of, uint address, bool privileged, bool faultPriority)
    {
        // The default memory map: no code in the peripheral, device, and system regions.
        bool executable = (address >> 29) is 0 or 1 or 3 or 4;
        const uint enable = 1, faultEnable = 2, privilegedDefault = 4;
        if (0 == (of.MpuControl & enable) || (faultPriority && 0 == (of.MpuControl & faultEnable)) || 0xE000_0000 == (address & 0xFFF0_0000))
            return (true, true, executable, -1);
        int match = -1, count = 0;
        for (int i = 0; MpuRegionCount > i; ++i)
            if (0 != (of.MpuLimit[i] & 1) && (of.MpuBase[i] & ~0x1Fu) <= address && (of.MpuLimit[i] | 0x1F) >= address)
            {
                match = i;
                ++count;
            }
        if (1 != count)
        {
            bool allowed = 0 == count && privileged && 0 != (of.MpuControl & privilegedDefault);
            return (allowed, allowed, allowed && executable, -1);
        }
        uint permission = (of.MpuBase[match] >> 1) & 3;
        bool readable = privileged || 0 != (permission & 1);
        return (readable, readable && 0 == (permission & 2), readable && 0 == (of.MpuBase[match] & 1), match);
    }

    /// <summary>An access that the memory's attribution or the MPU refuses.</summary>
    sealed class RefusedAccess(int exception, uint status, uint? address) : Exception
    {
        public int Exception { get; } = exception;
        public uint Status { get; } = status;
        public uint? Address { get; } = address;
    }

    /// <summary>Whether data accesses need a check: in the Non-secure state, or with the MPU enabled.</summary>
    bool checksData;

    /// <summary>The instruction is an LDRT, a STRT, or one of their relatives, whose access is an unprivileged one.</summary>
    bool unprivilegedAccess;

    void SetUnprivilegedAccess(bool unprivileged)
    {
        if (unprivileged == unprivilegedAccess) return;
        unprivilegedAccess = unprivileged;
        bus.SetSecurity(nonSecure, Privileged && !unprivileged);
    }

    void CheckData(uint address, int size, bool write)
    {
        CheckDataAt(address, write);
        uint last = address + (uint)size - 1;
        if (address >> BlockBits != last >> BlockBits) CheckDataAt(last, write);
    }

    void CheckDataAt(uint address, bool write)
    {
        if (nonSecure && AttributeData(address) is Attribution.Secure or Attribution.NonSecureCallable)
            throw new RefusedAccess(ExceptionSecureFault, SecureAttribution | SecureAddressValid, address);
        var (readable, writable, _, _) = MpuPermissions(bank, address, Privileged && !unprivilegedAccess, 0 > ExecutionPriority);
        const uint dataViolation = 1u << 1, addressValid = 1u << 7;
        if (!(write ? writable : readable)) throw new RefusedAccess(ExceptionMemManage, dataViolation | addressValid, address);
    }

    const uint NoBlock = uint.MaxValue;
    const ushort SecureGateway = 0xE97F;

    /// <summary>The block whose instructions the present state may run, as last checked.</summary>
    uint checkedBlock = NoBlock;

    void CheckFetch(uint address)
    {
        var attribution = Attribute(address, true, out _, out _);
        if (nonSecure && attribution is Attribution.Secure or Attribution.NonSecureCallable)
        {
            // The Secure state begins at an SG in Non-secure callable memory.
            if (Attribution.NonSecureCallable == attribution && SecureGateway == bus.Fetch16(address) && SecureGateway == bus.Fetch16(address + 2)) return;
            throw new RefusedAccess(ExceptionSecureFault, SecureInvalidEntry, null);
        }
        if (!nonSecure && Attribution.NonSecure == attribution)
            throw new RefusedAccess(ExceptionSecureFault, SecureInvalidTransition, null);
        const uint instructionViolation = 1u << 0;
        if (!MpuPermissions(bank, address, Privileged, 0 > ExecutionPriority).Execute)
            throw new RefusedAccess(ExceptionMemManage, instructionViolation, null);
        checkedBlock = address >> BlockBits;
    }

    /// <summary>Applies a change of the security state, the privilege, the MPU, or the SAU.</summary>
    void AccessRulesChanged()
    {
        bank = nonSecure ? nonSecureBank : secureBank;
        checksData = nonSecure || 0 != (bank.MpuControl & 1);
        checkedBlock = NoBlock;
        bus.SetSecurity(nonSecure, Privileged);
    }

    /// <summary>The result of the TT instructions for <paramref name="address"/>, from the MPU's regions and, in the Secure
    /// state, the security attribution. <paramref name="alternate"/> (TTA and TTAT) asks for the Non-secure state's MPU.
    /// </summary>
    uint TestTarget(uint address, bool unprivileged, bool alternate)
    {
        bool ofNonSecure = nonSecure || alternate;
        var of = ofNonSecure ? nonSecureBank : secureBank;
        bool privileged = !unprivileged && (HandlerMode || 0 == (of.Control & 1));
        var (readable, writable, _, region) = MpuPermissions(of, address, privileged, false);
        uint result = 0 <= region ? 1u << 16 | (uint)region : 0;
        if (readable) result |= 1u << 18;
        if (writable) result |= 1u << 19;
        if (nonSecure) return result;
        var attribution = Attribute(address, false, out int sauRegion, out var idau);
        if (0 <= sauRegion) result |= 1u << 17 | (uint)sauRegion << 8;
        if (idau.RegionValid && !idau.Exempt) result |= 1u << 23 | (uint)idau.Region << 24;
        if (Attribution.NonSecure != attribution) return result | 1u << 22;
        if (readable) result |= 1u << 20;
        if (writable) result |= 1u << 21;
        return result;
    }

    // ------------------------------------------------------------------------------------------------ State changes

    /// <summary>Keeps the stack pointer in use in its register, before a change of state, mode, or CONTROL.SPSEL.</summary>
    void SaveStackPointer()
    {
        if (UsingPsp) psp = r[13];
        else msp = r[13];
    }

    void LoadStackPointer() => r[13] = UsingPsp ? psp : msp;

    void SwitchState(bool toNonSecure)
    {
        SaveStackPointer();
        nonSecure = toNonSecure;
        AccessRulesChanged();
        LoadStackPointer();
    }

    const uint FunctionReturnAddress = 0xFEFF_FFFE;

    /// <summary>BXNS and BLXNS: with bit 0 of the target clear, a branch to the Non-secure state; BLXNS keeps the return
    /// address and the exception number on the Secure stack and gives the called function FNC_RETURN to return to.</summary>
    int BranchNonSecure(uint address, ushort op, uint target)
    {
        if (nonSecure) return Undefined(address, op);
        bool link = 0 != (op & 0x80);
        if (0 != (target & 1))
        {
            if (link) r[14] = (address + 2) | 1;
            return 2 + BranchWritePc(target);
        }
        if (link)
        {
            uint frame = r[13] - 8;
            Store32(frame, (address + 2) | 1);
            Store32(frame + 4, (uint)Ipsr | (0 != (floatingPointControl & SecureFloatingPointActive) ? FrameSecureFloatingPoint : 0));
            r[13] = frame;
            r[14] = FunctionReturnAddress | 1;
            if (HandlerMode) Ipsr = 1;
        }
        floatingPointControl &= ~SecureFloatingPointActive;
        SwitchState(true);
        flowChanged = true;
        r[15] = target;
        return 2;
    }

    /// <summary>The return of a Non-secure function to the Secure code that called it with BLXNS.</summary>
    int ReturnToSecureCaller()
    {
        SwitchState(false);
        uint frame = r[13];
        uint target = Load32(frame), status = Load32(frame + 4);
        r[13] = frame + 8;
        int exception = (int)(status & 0x1FF);
        flowChanged = true;
        r[15] = target & ~1u;
        // The function must return in the mode it was called in: IPSR then reads 1 if that was handler mode.
        if (Ipsr != (0 == exception ? 0 : 1)) return Fault(ExceptionUsageFault, FaultInvalidPc);
        Ipsr = exception;
        AccessRulesChanged();
        if (0 != (status & FrameSecureFloatingPoint)) floatingPointControl |= SecureFloatingPointActive;
        else floatingPointControl &= ~SecureFloatingPointActive;
        return 0 == (target & 1) ? Fault(ExceptionUsageFault, FaultInvalidState) : 0;
    }

    /// <summary>SG: from the Non-secure state, the entry to the Secure state (<see cref="CheckFetch"/> has found that the
    /// memory allows it), with bit 0 of LR clear so that the function's BXNS returns there; otherwise nothing.</summary>
    int EnterSecureGateway(uint address)
    {
        if (!nonSecure || Attribution.NonSecureCallable != Attribute(address, true, out _, out _)) return 1;
        r[14] &= ~1u;
        floatingPointControl &= ~SecureFloatingPointActive;
        itState = 0;
        keepItState = true;
        SwitchState(false);
        return 1;
    }

    /// <summary>VLSTM and VLLDM: around a call to a Non-secure function, they save the Secure state's floating-point
    /// registers at the address in <paramref name="rn"/> and clear them, and load them again. They do nothing when the
    /// Secure state has no floating-point context. The registers are stored at once, not lazily.</summary>
    int SaveOrLoadSecureFloatingPoint(uint address, ushort first, int rn, bool load)
    {
        if (nonSecure) return Undefined(address, first);
        if (0 == (floatingPointControl & SecureFloatingPointActive)) return 1;
        uint target = r[rn];
        if (0 != (target & 7)) throw new UnalignedAccess();
        const uint statusOffset = 0x40, upperOffset = 0x48;
        int registers = StacksUpperRegisters ? 32 : 16;
        for (int i = 0; registers > i; ++i)
        {
            uint place = target + 4 * (uint)i + (16 <= i ? upperOffset - statusOffset : 0);
            if (load) s[i] = Load32(place);
            else
            {
                Store32(place, s[i]);
                s[i] = 0;
            }
        }
        if (load) fpscr = Load32(target + statusOffset);
        else
        {
            Store32(target + statusOffset, fpscr);
            fpscr = 0;
        }
        if (load) floatingPointControl |= FloatingPointActive;
        else floatingPointControl &= ~FloatingPointActive;
        return registers + 1;
    }

    /// <summary>FPCCR.TS: the Secure state's S16 to S31 are stacked and cleared like the others.</summary>
    bool StacksUpperRegisters => 0 != (fpccr & (1u << 26));
}
