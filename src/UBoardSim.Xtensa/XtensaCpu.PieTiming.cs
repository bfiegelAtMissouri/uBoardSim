// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

// Which vector instructions wait for which, as measured on an ESP32-S3 (tools/measurements/s3_vector_times). Each takes 1 cycle. A
// loaded vector, a product, and a rectified vector can be used a cycle late; so can an accumulator after a load or a
// multiply-accumulate, but by another multiply-accumulate at once. SRCMB and the FFT's butterflies with a multiplication wait a cycle behind
// a vector addition or subtraction, whatever its registers.
public sealed partial class XtensaCpu
{
    /// <summary>What an instruction does with a QR register that it names.</summary>
    [Flags]
    public enum VectorUse : byte { None = 0, Reads = 1, Writes = 2, WritesLate = 4 }

    // The bits of a timing's vector masks after those of the eight QR registers.
    const int AccxBit = 1 << 8, QaccBit = 1 << 9, AdderBit = 1 << 10;

    readonly struct VectorTiming(VectorUse[] uses, int needs, int late, bool stores)
    {
        public readonly VectorUse[] Uses = uses;
        public readonly int Needs = needs, Late = late;
        public readonly bool Stores = stores;
    }

    static readonly VectorTiming[] VectorTimings = [.. XtensaPie.Encodings.Select(TimingOf)];

    /// <summary>What an instruction does with each of its operands that is a QR register.</summary>
    public static VectorUse[] VectorUses(PieOp op) => VectorTimings[(int)op].Uses;

    static VectorTiming TimingOf(PieEncoding encoding)
    {
        string name = encoding.Op.ToString();
        bool Begins(params string[] beginnings) => beginnings.Any(name.StartsWith);
        bool stores = Begins("VST", "ST", "SRCQ", "FFT_VST") || name.Contains("_ST_");
        bool multiplies = Begins("VMUL_", "CMUL", "FFT_CMUL", "FFT_AMS", "VPRELU"), accumulates = Begins("VMULAS", "VSMULAS");

        // The registers in the assembler's order: first what is loaded or stored along with the operation, then its results, then its sources.
        int loaded = Begins("VLDHBC") ? 2 : Begins("VLD", "LD_QR", "LD_128", "LDXQ") || name.Contains("_LD") ? 1 : 0;
        int results = Begins("FFT_AMS_S16_LD", "FFT_R2BF_S16") && !name.Contains("_ST_") ? 2
            : 0 < loaded ? Begins("VADDS", "VSUBS", "VMAX", "VMIN") || multiplies ? 1 : 0
            : Begins("VST", "ST", "SRCQ", "FFT_VST", "FFT_CMUL", "SLC", "SRCI", "SRCXXP", "VZIP", "VUNZIP", "MOV_", "MOVI_32_A") || accumulates ? 0 : 1;
        int first = name.Contains("_ST_") && !Begins("FFT_R2BF") ? 1 : loaded; // the vector stored comes before the result
        var uses = new VectorUse[encoding.Operands.Length];
        int n = 0;
        for (int k = 0; uses.Length > k; ++k)
        {
            if (PieOperandKind.Q != encoding.Operands[k].Kind) continue;
            uses[k] = loaded > n ? VectorUse.WritesLate
                : first > n || first + results <= n ? VectorUse.Reads
                : multiplies ? VectorUse.WritesLate : VectorUse.Writes;
            ++n;
        }
        if (Begins("VRELU")) uses[0] = VectorUse.Reads | VectorUse.WritesLate;

        int needs = 0, late = 0;
        if (Begins("SRS_ACCX", "ST_ACCX")) needs |= AccxBit;
        if (Begins("SRCMB", "ST_QACC", "LD_QACC")) needs |= QaccBit;
        if (Begins("LD_ACCX") || (accumulates && name.Contains("_ACCX"))) late |= AccxBit;
        if (Begins("LDQA", "LD_QACC") || (accumulates && name.Contains("_QACC"))) late |= QaccBit;
        if (Begins("SRCMB", "FFT_CMUL", "FFT_AMS")) needs |= AdderBit;
        if (Begins("VADDS", "VSUBS")) late |= AdderBit;
        return new(uses, needs, late, stores);
    }

    // What the last instruction with a late vector or accumulator left late, and the cycle at which the others can use it.
    int lateVectors;
    long vectorsReady;
}
