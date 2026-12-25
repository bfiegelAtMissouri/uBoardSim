// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

// The cycles instructions take on an LX7 core, as measured on an ESP32-S3 (tools/measurements/s3_cycles). An instruction
// takes 1 cycle, and more when it waits for the result of one before it, goes somewhere else, or is a slow one.
public sealed partial class XtensaCpu
{
    /// <summary>The chip's memories and buses, for a core whose instructions take the cycles they take on the chip. Null for a
    /// core that runs an instruction a cycle.</summary>
    public IXtensaTiming? Timing { get; init; }

    // A float register's result is ready this many cycles after the next instruction; the same for an address register.
    const int FloatLatency = 3, JumpCycles = 2, IsyncCycles = 5, StoreCycles = 4, SlowWriteAnswer = 2;

    enum TimingClass : byte { Plain, LoadLiteral, Isync, Memw, Store, RaiseLevel, CompareAndSwap, StoreRelease, WriteSpecial }

    /// <summary>What an instruction's time depends on: the address registers it needs at its start, the floating-point registers
    /// it needs, and the register it leaves for the instructions after it, with how many cycles late; and the same for vectors (XtensaCpu.PieTiming.cs). A boolean register counts
    /// as address register 16.</summary>
    readonly struct InstructionTiming
    {
        public readonly uint Needs, Late;
        public readonly ushort NeedsFloat, LateFloat, NeedsVector, LateVector;
        public readonly byte Latency;
        public readonly TimingClass Class;
        public readonly bool IsPlain;

        const uint Booleans = 1u << 16;

        public InstructionTiming(in XtensaInstruction i)
        {
            uint r = 1u << (i.R & 15), s = 1u << (i.S & 15), t = 1u << (i.T & 15);
            switch (i.Op)
            {
                case >= XtensaOp.AND and <= XtensaOp.SUBX8:
                case >= XtensaOp.QUOU and <= XtensaOp.REMS:
                case >= XtensaOp.MIN and <= XtensaOp.MOVGEZ:
                case XtensaOp.SRC or XtensaOp.ADD_N:
                    Needs = s | t;
                    break;
                case >= XtensaOp.MULL and <= XtensaOp.MULSH:
                case XtensaOp.MUL16U or XtensaOp.MUL16S:
                    (Needs, Late, Latency) = (s | t, r, 1);
                    break;
                case XtensaOp.MOVF or XtensaOp.MOVT: Needs = s | Booleans; break;
                case XtensaOp.NEG or XtensaOp.ABS or XtensaOp.SRL or XtensaOp.SRA or XtensaOp.SRAI or XtensaOp.SRLI or XtensaOp.EXTUI:
                    Needs = t;
                    break;
                case XtensaOp.SLL or XtensaOp.SLLI or XtensaOp.SEXT or XtensaOp.CLAMPS or XtensaOp.NSA or XtensaOp.NSAU:
                case >= XtensaOp.SSR and <= XtensaOp.SSA8B:
                case XtensaOp.ADDI or XtensaOp.ADDMI or XtensaOp.ADDI_N or XtensaOp.MOV_N or XtensaOp.MOVSP or XtensaOp.JX:
                case >= XtensaOp.CALLX0 and <= XtensaOp.CALLX12:
                case >= XtensaOp.BEQZ and <= XtensaOp.BGEUI:
                case XtensaOp.BBCI or XtensaOp.BBSI or XtensaOp.BEQZ_N or XtensaOp.BNEZ_N:
                case >= XtensaOp.LOOP and <= XtensaOp.LOOPGTZ:
                    Needs = s;
                    break;
                case XtensaOp.BF or XtensaOp.BT:
                case >= XtensaOp.ANDB and <= XtensaOp.ALL8:
                    Needs = Booleans;
                    break;
                case >= XtensaOp.BNONE and <= XtensaOp.BBS: Needs = s | t; break;
                case XtensaOp.RET or XtensaOp.RET_N or XtensaOp.RETW or XtensaOp.RETW_N: Needs = 1; break;
                case XtensaOp.WSR or XtensaOp.XSR:
                    Needs = t;
                    Class = PS == i.Imm ? TimingClass.WriteSpecial : TimingClass.Plain;
                    break;
                case XtensaOp.WUR: Needs = t; break;
                case XtensaOp.RUR when QACC_L_0 + 5 > i.Imm: NeedsVector = (ushort)(QACC_H_0 > i.Imm ? AccxBit : QaccBit); break;
                case XtensaOp.L32R: (Late, Latency, Class) = (t, 1, TimingClass.LoadLiteral); break;
                case >= XtensaOp.L8UI and <= XtensaOp.L32I:
                case XtensaOp.L32AI or XtensaOp.L32E or XtensaOp.L32I_N:
                    (Needs, Late, Latency) = (s, t, 1);
                    break;
                // A store reads the value it stores late enough not to wait for a load or a multiplication.
                case XtensaOp.S8I or XtensaOp.S16I or XtensaOp.S32I or XtensaOp.S32E or XtensaOp.S32NB or XtensaOp.S32I_N:
                    (Needs, Class) = (s, TimingClass.Store);
                    break;
                case XtensaOp.S32RI: (Needs, Class) = (s, TimingClass.StoreRelease); break;
                case XtensaOp.S32C1I: (Needs, Class) = (s | t, TimingClass.CompareAndSwap); break;
                case XtensaOp.ISYNC: Class = TimingClass.Isync; break;
                case XtensaOp.MEMW: Class = TimingClass.Memw; break;
                case XtensaOp.RSIL: Class = TimingClass.RaiseLevel; break;

                case XtensaOp.LSI or XtensaOp.LSIP: Needs = s; break;
                case XtensaOp.LSX or XtensaOp.LSXP: Needs = s | t; break;
                case XtensaOp.SSI or XtensaOp.SSIP: (Needs, NeedsFloat, Class) = (s, (ushort)t, TimingClass.Store); break;
                case XtensaOp.SSX or XtensaOp.SSXP: (Needs, NeedsFloat, Class) = (s | t, (ushort)r, TimingClass.Store); break;
                case XtensaOp.ADD_S or XtensaOp.SUB_S or XtensaOp.MUL_S:
                    (NeedsFloat, LateFloat, Latency) = ((ushort)(s | t), (ushort)r, FloatLatency);
                    break;
                case >= XtensaOp.MADD_S and <= XtensaOp.DIVN_S:
                    (NeedsFloat, LateFloat, Latency) = ((ushort)(r | s | t), (ushort)r, FloatLatency);
                    break;
                case >= XtensaOp.ROUND_S and <= XtensaOp.UTRUNC_S:
                    (NeedsFloat, Late, Latency) = ((ushort)s, r, 2);
                    break;
                case XtensaOp.FLOAT_S or XtensaOp.UFLOAT_S: (Needs, LateFloat, Latency) = (s, (ushort)r, 1); break;
                case XtensaOp.RFR: (NeedsFloat, Late, Latency) = ((ushort)s, r, 1); break;
                case XtensaOp.WFR: Needs = s; break;
                case >= XtensaOp.UN_S and <= XtensaOp.ULE_S:
                    (NeedsFloat, Late, Latency) = ((ushort)(s | t), Booleans, 1);
                    break;
                case XtensaOp.MOV_S or XtensaOp.ABS_S or XtensaOp.NEG_S:
                case >= XtensaOp.DIV0_S and <= XtensaOp.ADDEXPM_S:
                    NeedsFloat = (ushort)s;
                    break;
                case >= XtensaOp.MOVEQZ_S and <= XtensaOp.MOVGEZ_S: (Needs, NeedsFloat) = (t, (ushort)s); break;
                case XtensaOp.MOVF_S or XtensaOp.MOVT_S: (Needs, NeedsFloat) = (Booleans, (ushort)s); break;
                case XtensaOp.Pie:
                {
                    var operands = XtensaPie.Encodings[i.R].Operands;
                    var vector = VectorTimings[i.R];
                    int needs = vector.Needs, late = vector.Late;
                    for (int k = 0; operands.Length > k; ++k)
                    {
                        int register = operands[k].Value((uint)i.Imm);
                        switch (operands[k].Kind)
                        {
                            case PieOperandKind.Q:
                                if (0 != (vector.Uses[k] & VectorUse.Reads)) needs |= 1 << register;
                                if (0 != (vector.Uses[k] & VectorUse.WritesLate)) late |= 1 << register;
                                break;
                            // The first of SRS.ACCX's, and those of MOVI.32.A and GET_GPIO_IN, are written alone.
                            case PieOperandKind.A when PieOp.MOVI_32_A != (PieOp)i.R && PieOp.GET_GPIO_IN != (PieOp)i.R && (PieOp.SRS_ACCX != (PieOp)i.R || 0 != k):
                                Needs |= 1u << register;
                                break;
                            case PieOperandKind.F when vector.Stores: NeedsFloat |= (ushort)(1 << register); break;
                        }
                    }
                    (NeedsVector, LateVector) = ((ushort)needs, (ushort)late);
                    if (vector.Stores) Class = TimingClass.Store;
                    break;
                }
            }
            IsPlain = TimingClass.Plain == Class && 0 == Latency && 0 == (NeedsFloat | NeedsVector | LateVector);
        }
    }

    // The register an instruction left late, and the cycle at which the others can use it.
    uint lateRegisters;
    long lateReady;
    readonly long[] floatReady = new long[16];
    // The last store ends at this cycle, and the last write to a peripheral.
    long storeEnds, slowWriteEnds;
    // The next instruction waits for a fetch of its word: after a jump if it reaches into a second word, and after a literal's
    // load also if it begins one.
    [Flags]
    enum FetchWait : byte { None = 0, AfterLiteral = 1, AfterJump = 2 }

    FetchWait fetchWait;
    // What the instruction under way adds to its cycles: a division's steps, or an access's wait.
    int waited;
    // The instruction under way jumped, perhaps to the one after it.
    bool jumpTaken;

    void ForgetTiming()
    {
        lateRegisters = 0;
        lateReady = storeEnds = slowWriteEnds = vectorsReady = 0;
        lateVectors = 0;
        Array.Clear(floatReady);
        fetchWait = FetchWait.None;
        jumpTaken = false;
        waited = 0;
        dataLine = fetchedLine = NoLine;
    }

    /// <summary>The cycles that the instruction just executed took beyond its first. <paramref name="next"/> is the address of
    /// the one behind it.</summary>
    int ExtraCycles(in InstructionTiming timing, FetchWait wordFetch, uint next)
    {
        int extra = waited;
        waited = 0;
        if (0 != (timing.Needs & lateRegisters) && lateReady > cycles + extra) extra = (int)(lateReady - cycles);
        // The wait for a fetch is on top of that for a register.
        if (FetchWait.None != fetchWait)
        {
            if (0 != (fetchWait & wordFetch)) ++extra;
            fetchWait = FetchWait.None;
        }
        if (!timing.IsPlain) extra = SlowerCycles(in timing, extra);
        if (jumpTaken || (Pc != next && next != loopEnd))
        {
            jumpTaken = false;
            extra += JumpCycles;
            fetchWait = FetchWait.AfterJump;
        }
        return extra;
    }

    int SlowerCycles(in InstructionTiming timing, int extra)
    {
        for (uint needs = timing.NeedsFloat; 0 != needs; needs &= needs - 1)
        {
            long ready = floatReady[System.Numerics.BitOperations.TrailingZeroCount(needs)];
            if (ready > cycles + extra) extra = (int)(ready - cycles);
        }
        if (0 != (timing.NeedsVector & lateVectors) && vectorsReady > cycles + extra) extra = (int)(vectorsReady - cycles);
        long issued = cycles + extra;
        if (0 != timing.LateVector) (lateVectors, vectorsReady) = (timing.LateVector, issued + 2);
        if (0 != timing.Late) (lateRegisters, lateReady) = (timing.Late, issued + 1 + timing.Latency);
        else if (0 != timing.LateFloat)
            floatReady[System.Numerics.BitOperations.TrailingZeroCount((uint)timing.LateFloat)] = issued + 1 + timing.Latency;
        switch (timing.Class)
        {
            case TimingClass.LoadLiteral: fetchWait = FetchWait.AfterLiteral; break;
            case TimingClass.Isync: extra += IsyncCycles; fetchWait = FetchWait.AfterJump; break;
            case TimingClass.Store: storeEnds = Math.Max(storeEnds, issued + StoreCycles); break;
            case TimingClass.Memw:
                long ends = Math.Max(storeEnds, slowWriteEnds + SlowWriteAnswer);
                if (ends > issued) extra += (int)(ends - issued);
                break;
            case TimingClass.RaiseLevel: ++extra; break;
            case TimingClass.CompareAndSwap: extra += 5; break;
            case TimingClass.StoreRelease: extra += 3; break;
            case TimingClass.WriteSpecial: extra += 2; break;
        }
        return extra;
    }

    /// <summary>A division's steps, by how many bits its quotient can have.</summary>
    void Divided(uint dividend, uint divisor, bool signed, bool remainder)
    {
        if (null == Timing) return;
        if (signed)
        {
            if (0 > (int)dividend) dividend = 0 - dividend;
            if (0 > (int)divisor) divisor = 0 - divisor;
        }
        int bits = System.Numerics.BitOperations.LeadingZeroCount(divisor) - System.Numerics.BitOperations.LeadingZeroCount(dividend);
        waited += (2 > bits ? 1 : 7 > bits ? 3 : 17 > bits ? 6 : 11) + (remainder ? 1 : 0);
    }

    // The lines of external memory the core used last, which it uses again without a wait. A line is of LineSize bytes.
    const uint NoLine = 1;
    uint fetchedLine = NoLine, dataLine = NoLine, lineMask = ~31u;
    bool dataLineWritten;

    /// <summary>The caches changed what they hold, or their line size.</summary>
    public void ForgetLines()
    {
        fetchedLine = dataLine = NoLine;
        if (null != Timing) lineMask = ~((uint)Timing.LineSize - 1);
    }

    void UseDataLine(uint address, bool write)
    {
        uint line = address & lineMask;
        if (line == dataLine && (!write || dataLineWritten)) return;
        (dataLine, dataLineWritten) = (line, write);
        waited += Timing!.DataLine(line, write);
    }

    void SlowRead(uint address)
    {
        if (null == Timing) return;
        WaitForSlowWrite();
        waited += Timing.SlowRead(address);
    }

    void SlowWrite(uint address)
    {
        if (null == Timing) return;
        WaitForSlowWrite();
        waited += Timing.SlowWrite(address, out int busy);
        slowWriteEnds = cycles + waited + busy;
    }

    void WaitForSlowWrite()
    {
        long wait = slowWriteEnds - cycles - waited;
        if (0 < wait) waited += (int)wait;
    }
}
