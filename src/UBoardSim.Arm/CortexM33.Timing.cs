// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Armv8-M Architecture Reference Manual (DDI 0553), chapter C2 (the encodings, for the registers each
// instruction reads); the timing rules are fitted to measurements on an RP2350 (tools/measurements/rp2350_timing and
// rp2350_timing2).

using System.Numerics;

namespace UBoardSim.Arm;

public sealed partial class CortexM33
{
    /// <summary>Cycles from the issue of a VDIV or VSQRT to the first cycle an instruction can read its result.
    /// </summary>
    const int FloatingDivideLatency = 15;

    /// <summary>Cycles from the issue of a VDIV or VSQRT until another floating-point operation or move can issue.
    /// </summary>
    const int FloatingDivideOccupancy = 14;

    /// <summary>Cycles from the issue of a floating-point operation to the first cycle a move to a core register can
    /// read its result, and VMRS the flags of a comparison.</summary>
    const int SingleToCoreLatency = 2;

    /// <summary>Cycles from the issue of VFMA, VFMS, VFNMA, VFNMS, VMLA, VMLS, VNMLA, or VNMLS to the first cycle any
    /// instruction can read its result.</summary>
    const int MultiplyAddLatency = 3;

    /// <summary>A taken branch that issues within this many cycles of the end of an access with wait states takes a cycle
    /// less.</summary>
    const int BranchOverlapCycles = 1;

    /// <summary>For each core register, the first cycle an instruction can read it: the result of a load, a division,
    /// or a 32-bit multiplication arrives one cycle after the instruction's last cycle.</summary>
    readonly ulong[] registerReady = new ulong[16];
    ulong latestRegisterReady;

    /// <summary>For each single-precision register, the first cycle a floating-point instruction can read it, and the
    /// first cycle a move to a core register can.</summary>
    readonly ulong[] singleReady = new ulong[32], singleReadyForCore = new ulong[32];
    ulong latestSingleReady;

    /// <summary>The first cycle a floating-point operation or move can issue after a VDIV or VSQRT.</summary>
    ulong floatingDividerFree;

    /// <summary>The first cycle VMRS can read the flags of the last comparison.</summary>
    ulong floatingFlagsReady;

    /// <summary>The cycle after the last access with wait states.</summary>
    ulong slowAccessEnd;

    /// <summary>The core registers the instruction being run loads (or divides into), whose values arrive late.
    /// </summary>
    uint lateResults;

    /// <summary>The single-precision register a VDIV or VSQRT being run writes, or -1.</summary>
    int floatingDivideDestination = -1;

    /// <summary>The single-precision register any other floating-point operation being run writes, or -1, and the cycles
    /// from its issue until a floating-point instruction can read it.</summary>
    int singleResult = -1, singleResultLatency;

    /// <summary>The instruction being run is VCMP or VCMPE.</summary>
    bool comparesSingles;

    /// <summary>Bus wait cycles of the data accesses of the instruction being run.</summary>
    int accessWaitCycles;

    /// <summary>The bus transfers beyond the first that the instruction's unaligned access takes, a cycle each.</summary>
    int extraTransfers;

    /// <summary>The last instruction can be the first of a dual-issued pair: a 16-bit instruction that did
    /// not change the flow and was not itself the second of a pair.</summary>
    bool mayPairNext;

    /// <summary>The instruction being run wrote PC: a taken branch, a load or ALU write to PC, or an exception entry or
    /// return.</summary>
    bool flowChanged;

    /// <summary>The last instruction wrote the condition flags.</summary>
    bool previousSetFlags;

    /// <summary>The instruction being run loads from or stores to the core's own registers (the System Control Space), loads
    /// or stores on the chip's bus, or stores there.</summary>
    bool loadsPrivately, storesPrivately, accessesMemory, storesMemory;

    /// <summary>The cycle after the last load from the core's own registers, the last store on the chip's bus, and the last
    /// store of either kind or exception return.</summary>
    ulong privateLoadEnd = ulong.MaxValue, memoryStoreEnd = ulong.MaxValue, drainEnd = ulong.MaxValue;

    /// <summary>The cycles from SysTick's reaching 0 to the end of the instruction in which it did.</summary>
    int cyclesSinceSysTick;

    uint LoadScs(uint address)
    {
        WaitForStore();
        loadsPrivately = true;
        return AccessScs(address & ~3u, null);
    }

    /// <summary>An access to the core's own registers right after a store on the chip's bus waits a cycle, which SysTick
    /// counts before it is read.</summary>
    void WaitForStore()
    {
        if (memoryStoreEnd != Cycles) return;
        ++fetchCycles;
        Tick(1);
    }

    /// <summary>The cycle more that an access on the chip's bus, BX, BLX, or MOV PC takes right after a load from the core's own
    /// registers, and a DSB right after a store or an exception's return.</summary>
    int PrivateBusStall(ushort first, ushort second, int stall)
    {
        ulong now = Cycles + (ulong)stall;
        if (privateLoadEnd == now)
        {
            bool registerBranch = 0x4700 == (first & 0xFF00) || 0x4687 == (first & 0xFF87);
            return accessesMemory || storesMemory || registerBranch ? 1 : 0;
        }
        return drainEnd == now && 0xF3BF == first && 0x8F40 == (second & 0xFFF0) ? 1 : 0;
    }

    void RecordAccesses(ulong end)
    {
        if (loadsPrivately) privateLoadEnd = end;
        if (storesMemory) memoryStoreEnd = end;
        if (storesMemory || storesPrivately || justReturned) drainEnd = end;
    }

    void LateResult(int register) => lateResults |= 1u << register;

    void ForgetPairing() => mayPairNext = false;

    /// <summary>The cycles the instruction waits before it issues: for a core register it reads early (an operand or
    /// an address, not the data of a store or the accumulator of a multiplication) whose late result has not arrived,
    /// for a single-precision register it reads whose result has not arrived, and for the floating-point divider.
    /// </summary>
    int IssueStall(bool wide, ushort first, ushort second)
    {
        ulong now = Cycles;
        ulong ready = now;
        if (latestRegisterReady > now)
        {
            uint reads = (wide ? CoreReads32(first, second) : CoreReads16(first)) & 0x7FFF;
            for (; 0 != reads; reads &= reads - 1) ready = Math.Max(ready, registerReady[BitOperations.TrailingZeroCount(reads)]);
        }
        if (wide && latestSingleReady > now && IsFloatingPoint(first, second))
        {
            bool loadOrStore = 0xEC00 == (first & 0xFE00) && 0xEC40 != (first & 0xFFE0) || 0xED00 == (first & 0xFF00);
            if (!loadOrStore) ready = Math.Max(ready, floatingDividerFree);
            // VMRS waits for a comparison's flags and for a division.
            if (0xEEF1 == first && 0 != (second & 0x10))
            {
                ready = Math.Max(ready, floatingFlagsReady);
                if (floatingDividerFree > now) ready = Math.Max(ready, floatingDividerFree + FloatingDivideLatency - FloatingDivideOccupancy);
            }
            bool toCore = 0xEE10 == (first & 0xFF10) && 0 != (second & 0x10) || 0xEC50 == (first & 0xFFF0);
            var arrival = toCore ? singleReadyForCore : singleReady;
            for (uint used = SingleReads(first, second); 0 != used; used &= used - 1)
                ready = Math.Max(ready, arrival[BitOperations.TrailingZeroCount(used)]);
        }
        return (int)(ready - now);
    }

    /// <summary>Records when the results of the instruction just run arrive: <paramref name="issue"/> is its first
    /// cycle and <paramref name="cycles"/> its length (after any stall).</summary>
    void RecordResults(ulong issue, int cycles)
    {
        if (0 != lateResults)
        {
            ulong ready = issue + (ulong)cycles + 1;
            for (uint results = lateResults; 0 != results; results &= results - 1)
                registerReady[BitOperations.TrailingZeroCount(results)] = ready;
            latestRegisterReady = Math.Max(latestRegisterReady, ready);
        }
        if (0 <= floatingDivideDestination)
        {
            singleReady[floatingDivideDestination] = singleReadyForCore[floatingDivideDestination] = issue + FloatingDivideLatency;
            latestSingleReady = Math.Max(latestSingleReady, issue + FloatingDivideLatency);
            floatingDividerFree = issue + FloatingDivideOccupancy;
        }
        else if (0 <= singleResult || comparesSingles)
        {
            ulong forCore = issue + SingleToCoreLatency;
            if (comparesSingles) floatingFlagsReady = forCore;
            else
            {
                singleReady[singleResult] = issue + (ulong)singleResultLatency;
                singleReadyForCore[singleResult] = Math.Max(forCore, singleReady[singleResult]);
                forCore = singleReadyForCore[singleResult];
            }
            latestSingleReady = Math.Max(latestSingleReady, forCore);
        }
    }

    /// <summary>Whether a 16-bit instruction can issue in the same cycle as the 16-bit instruction before it: NOP, IT,
    /// B, and B&lt;c&gt; (a taken B&lt;c&gt; only when the instruction before did not write the flags).</summary>
    static bool IssuesAsSecond(ushort op, bool taken, bool previousSetFlags)
    {
        if (0xBF00 == op) return true;
        if (0xBF00 == (op & 0xFF00) && 0 != (op & 0xF)) return true;
        if (0b11100 == op >> 11) return true;
        if (0xD == op >> 12 && 0xE > ((op >> 8) & 0xF)) return !taken || !previousSetFlags;
        return false;
    }

    /// <summary>Whether a 16-bit instruction writes the condition flags, given the IT state before it runs.</summary>
    bool SetsFlags16(ushort op)
    {
        bool outsideIt = !InItBlock;
        switch (op >> 11)
        {
            case 0b00000: case 0b00001: case 0b00010: case 0b00011: case 0b00100: case 0b00110: case 0b00111:
                return outsideIt;
            case 0b00101:
                return true;
            case 0b01000:
                if (0 == (op & 0x400))
                {
                    int opcode = (op >> 6) & 15;
                    return 8 == opcode || 10 == opcode || 11 == opcode || outsideIt;
                }
                return 1 == ((op >> 8) & 3);
            default:
                return false;
        }
    }

    static uint Bit(int register) => 1u << register;

    /// <summary>The core registers a 16-bit instruction reads before it executes. A store's data registers are read
    /// late and are left out; PC is left out.</summary>
    static uint CoreReads16(ushort op)
    {
        int low = op & 7, middle = (op >> 3) & 7, high = (op >> 6) & 7, top = (op >> 8) & 7;
        switch (op >> 11)
        {
            case 0b00000: case 0b00001: case 0b00010:
                return Bit(middle);
            case 0b00011:
                return Bit(middle) | (0 == (op & 0x400) ? Bit(high) : 0);
            case 0b00100:
                return 0;
            case 0b00101: case 0b00110: case 0b00111:
                return Bit(top);
            case 0b01000:
                if (0 == (op & 0x400))
                {
                    int opcode = (op >> 6) & 15;
                    return 9 == opcode || 15 == opcode ? Bit(middle) : Bit(low) | Bit(middle);
                }
                {
                    int rm = (op >> 3) & 15, rdn = low | ((op >> 4) & 8);
                    return ((op >> 8) & 3) switch
                    {
                        0 or 1 => Bit(rdn) | Bit(rm),
                        _ => Bit(rm),
                    };
                }
            case 0b01001:
                return 0;
            case 0b01010: case 0b01011:
                return Bit(middle) | Bit(high);
            case 0b01100: case 0b01101: case 0b01110: case 0b01111: case 0b10000: case 0b10001:
                return Bit(middle);
            case 0b10010: case 0b10011: case 0b10101:
                return Bit(13);
            case 0b10100:
                return 0;
            case 0b10110: case 0b10111:
                if (0xB100 == (op & 0xF500)) return Bit(low);
                return ((op >> 8) & 0xFF) switch
                {
                    0xB0 or 0xB4 or 0xB5 or 0xBC or 0xBD => Bit(13),
                    0xB2 or 0xBA => Bit(middle),
                    _ => 0,
                };
            case 0b11000: case 0b11001:
                return Bit(top);
            default:
                return 0;
        }
    }

    /// <summary>The core registers a 32-bit instruction reads before it executes. A store's data registers are read
    /// late and are left out, and so is a multiplication's accumulator; PC may be included and is masked by the caller.
    /// </summary>
    static uint CoreReads32(ushort first, ushort second)
    {
        uint op1 = (uint)(first >> 11) & 3, op2 = (uint)(first >> 4) & 0x7F;
        int rn = first & 15, rd = (second >> 8) & 15, rm = second & 15, rt = (second >> 12) & 15;
        switch (op1)
        {
            case 1:
                if (0 == (op2 & 0x64)) return Bit(rn);
                if (0x04 == (op2 & 0x64)) return DualExclusiveReads(first, second);
                if (0x20 == (op2 & 0x60)) return Bit(rn) | Bit(rm);
                return CoprocessorReads(first, second);
            case 2:
                if (0 != (second & 0x8000))
                {
                    uint branchOp = (uint)(second >> 12) & 7, op = (uint)(first >> 4) & 0x7F;
                    // MSR reads Rn; B, BL, hints, barriers, and MRS read no core register.
                    return 0 == (branchOp & 5) && (0x38 == op || 0x39 == op) ? Bit(rn) : 0;
                }
                if (0 == (op2 & 0x20)) return Bit(rn);
                return ((first >> 4) & 0x1F) switch
                {
                    0b00100 => 0,
                    0b01100 => Bit(rd),
                    0b10110 => Bit(rn) | Bit(rd),
                    _ => Bit(rn),
                };
            default:
                if (0 != (op2 & 0x40)) return CoprocessorReads(first, second);
                if (0 == (op2 & 0x71) || 0x01 == (op2 & 0x67) || 0x03 == (op2 & 0x67) || 0x05 == (op2 & 0x67))
                {
                    // Single loads and stores: Rn, and Rm in the register-offset form.
                    if (15 == rn) return 0;
                    bool registerOffset = 0 == (first & 0x80) && 0 == (second & 0x800) && 0 == (second & 0xFC0);
                    return Bit(rn) | (registerOffset ? Bit(rm) : 0);
                }
                if (0x20 == (op2 & 0x70)) return Bit(rn) | Bit(rm);
                if (0x30 == (op2 & 0x78)) return Bit(rn) | Bit(rm);
                if (0x38 == (op2 & 0x78)) return Bit(rn) | Bit(rm);
                return 0;
        }
    }

    /// <summary>The core registers of the load and store dual, exclusive, acquire, release, and table branch
    /// encodings.</summary>
    static uint DualExclusiveReads(ushort first, ushort second)
    {
        uint op1 = (uint)(first >> 7) & 3, op2 = (uint)(first >> 4) & 3, op3 = (uint)(second >> 4) & 15;
        int rn = first & 15;
        bool tableBranch = 1 == op1 && 1 == op2 && 2 > op3;
        return Bit(rn) | (tableBranch ? Bit(second & 15) : 0);
    }

    /// <summary>The core registers of the coprocessor encodings: the floating-point unit's and the generic MCR and
    /// MCRR.</summary>
    static uint CoprocessorReads(ushort first, ushort second)
    {
        int rt = (second >> 12) & 15;
        if (IsFloatingPoint(first, second))
        {
            if (0xEC00 == (first & 0xFE00))
            {
                if (0xEC40 == (first & 0xFFE0)) return 0 != (first & 0x10) ? 0 : Bit(rt) | Bit(first & 15);
                return Bit(first & 15);
            }
            if (0xED00 == (first & 0xFF00)) return Bit(first & 15);
            // VMOV to a single or half a double, and VMSR, read Rt.
            if (0xEE00 == (first & 0xFF00) && 0 != (second & 0x10) && 0 == (first & 0x10)) return Bit(rt);
            return 0;
        }
        uint op1 = (uint)(first >> 4) & 0x3F;
        if (0x04 == (op1 & 0x3E)) return 0 == (op1 & 1) ? Bit(rt) | Bit(first & 15) : 0;
        if (0x20 == (op1 & 0x30) && 0 != (second & 0x10) && 0 == (op1 & 1)) return Bit(rt);
        return 0;
    }

    /// <summary>Whether a 32-bit encoding is a floating-point instruction (the coprocessor space with coprocessor 10
    /// or 11).</summary>
    static bool IsFloatingPoint(ushort first, ushort second) => 0xEC00 == (first & 0xEC00) && 0xA == ((second >> 8) & 0xE);

    static int SingleD(ushort first, ushort second) => ((second >> 12) & 15) << 1 | ((first >> 6) & 1);

    static int SingleN(ushort first, ushort second) => (first & 15) << 1 | ((second >> 7) & 1);

    static int SingleM(ushort second) => (second & 15) << 1 | ((second >> 5) & 1);

    /// <summary>Whether a floating-point encoding is VDIV or VSQRT (single precision).</summary>
    static bool IsFloatingDivide(ushort first, ushort second)
    {
        if (0xEE00 != (first & 0xFF00) || 0 != (second & 0x10) || 0 != (second & 0x100)) return false;
        uint opc1 = (uint)((first >> 4) & 3) | (uint)((first >> 7) & 1) << 2, opc3 = (uint)(second >> 6) & 3;
        if (4 == opc1) return 0 == (opc3 & 1);
        return 7 == opc1 && 3 == opc3 && 1 == (first & 15);
    }

    /// <summary>The single-precision registers a floating-point instruction reads (a double's two halves for the
    /// double-precision loads, stores, and moves).</summary>
    static uint SingleReads(ushort first, ushort second)
    {
        bool doublePrecision = 0 != (second & 0x100);
        int singleD = SingleD(first, second), singleN = SingleN(first, second), singleM = SingleM(second);
        int doubleD = ((first >> 6) & 1) << 4 | ((second >> 12) & 15), doubleM = ((second >> 5) & 1) << 4 | (second & 15);
        if (0xEC00 == (first & 0xFE00) || 0xED00 == (first & 0xFF00))
        {
            if (0xEC40 == (first & 0xFFE0))
            {
                // VMOV of two singles or a double to two core registers reads them.
                if (0 == (first & 0x10)) return 0;
                return Range(doublePrecision ? 2 * doubleM : singleM, 2);
            }
            // VSTR, VSTM, and VPUSH read the registers they store.
            if (0 != (first & 0x10)) return 0;
            int firstRegister = doublePrecision ? 2 * doubleD : singleD;
            bool index = 0 != (first & 0x100), writeBack = 0 != (first & 0x20);
            int count = index && !writeBack ? (doublePrecision ? 2 : 1) : second & 0xFF;
            return Range(firstRegister, count);
        }
        if (0xEE00 == (first & 0xFF00))
        {
            if (0 != (second & 0x10))
            {
                // VMOV from a single, or from half a double, to a core register.
                if (0 == (first & 0x10)) return 0;
                int coprocessor = (second >> 8) & 15;
                if (10 == coprocessor && 0xEE10 == (first & 0xFFF0)) return Bit(singleN);
                if (11 == coprocessor && 0xEE10 == (first & 0xFF90) && 0 == (second & 0x6F))
                    return Bit(2 * (((second >> 7) & 1) << 4 | (first & 15)) + ((first >> 5) & 1));
                return 0;
            }
            if (doublePrecision) return 0;
            uint opc1 = (uint)((first >> 4) & 3) | (uint)((first >> 7) & 1) << 2;
            uint opc2 = (uint)first & 15, opc3 = (uint)(second >> 6) & 3;
            switch (opc1)
            {
                case 0: case 1: case 5: case 6:
                    return Bit(singleD) | Bit(singleN) | Bit(singleM);
                case 2: case 3: case 4:
                    return Bit(singleN) | Bit(singleM);
                default:
                    if (0 == (opc3 & 1)) return 0;
                    return opc2 switch
                    {
                        3 or 4 => Bit(singleD) | Bit(singleM),
                        5 or 10 or 11 or 14 or 15 => Bit(singleD),
                        _ => Bit(singleM),
                    };
            }
        }
        if (0xFE00 == (first & 0xFF00))
        {
            // VSEL and VMAXNM/VMINNM read Sn and Sm; VRINT and VCVT with a rounding mode read Sm.
            if (0 == (first & 0x80) || 0xFE80 == (first & 0xFFB0)) return Bit(singleN) | Bit(singleM);
            return Bit(singleM);
        }
        return 0;
    }

    static uint Range(int start, int count)
    {
        if (0 >= count || 32 <= start) return 0;
        int end = Math.Min(32, start + count);
        return (32 == end ? 0xFFFF_FFFFu : (1u << end) - 1) & ~((1u << start) - 1);
    }

    /// <summary>The significant bits of a signed divisor as the divider's early termination counts them: below its sign
    /// bits, so none for -1 and 7 for -100.</summary>
    static int SignedDivisorBits(uint divisor) => 32 - BitOperations.LeadingZeroCount(0 != (divisor & 0x8000_0000) ? ~divisor : divisor);

    static int SignificantBits(uint value) => 32 - BitOperations.LeadingZeroCount(value);

    /// <summary>Division takes 1 cycle by zero, 2 cycles when the divisor has more significant bits than the dividend, and
    /// otherwise 4 + d / 4 (at most 11), where d is the dividend's significant bits less the divisor's.</summary>
    static int DivideCycles(uint divisor, int dividendBits, int divisorBits)
    {
        if (0 == divisor) return 1;
        int difference = dividendBits - divisorBits;
        return 0 > difference ? 2 : Math.Min(11, 4 + difference / 4);
    }

    static uint Magnitude(uint value) => 0 != (value & 0x8000_0000) ? 0u - value : value;
}
