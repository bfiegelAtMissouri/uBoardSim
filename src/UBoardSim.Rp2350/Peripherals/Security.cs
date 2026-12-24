// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 12.12 (TRNG) and 12.13 (SHA-256).

using System.Buffers.Binary;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The true random number generator, with its entropy taken from a seeded pseudorandom generator so that runs repeat.
/// Setting RND_SOURCE_ENABLE, or reading EHR_DATA5 while it is set, starts a sample of 192 bits; while it collects,
/// TRNG_BUSY reads 1, and when it is done TRNG_VALID and RNG_ISR.EHR_VALID set and EHR_DATA0 to EHR_DATA5 hold it.
/// A sample takes 41 cycles of clk_sys plus a number of sample periods of SAMPLE_CNT1 cycles each (at least 1): 192
/// with the von Neumann decorrelator bypassed (TRNG_DEBUG_CONTROL bit 1), 850 with it on. Both are fitted to a
/// Pico 2 W: 233 cycles with SAMPLE_CNT1 0 and the checks bypassed, as pico-sdk sets it, and 371.37 ms at 150 MHz with
/// the reset configuration. The decorrelator's output rate depends on the bits it receives (it keeps one bit of each
/// unequal pair, so 768 periods on average for unbiased bits); the simulator takes the one measured run as constant.
/// Without <see cref="SystemCycles"/> a sample is ready at once.
/// </summary>
public sealed class Trng(int seed = 2350) : IRpDevice
{
    Random random = new(seed);
    readonly uint[] sample = new uint[6];
    readonly int seed = seed;
    uint interruptMask = 0xF, interruptStatus, config, sourceEnable, sampleCount = 0xFFFF, debugControl;
    bool sampleReady, collecting;
    ulong readyCycle;

    /// <summary>The count of clk_sys cycles, which times the samples.</summary>
    public Func<ulong>? SystemCycles { get; init; }

    const ulong SampleLatencyCycles = 41, BypassedSamplePeriods = 192, DecorrelatedSamplePeriods = 850;

    public void Reset()
    {
        random = new Random(seed);
        interruptMask = 0xF;
        interruptStatus = config = sourceEnable = debugControl = 0;
        sampleCount = 0xFFFF;
        sampleReady = collecting = false;
        Array.Clear(sample);
    }

    /// <summary>Starts collecting a sample, if the source is enabled and none is held or under way.</summary>
    void StartSample()
    {
        if (0 == (sourceEnable & 1) || sampleReady || collecting) return;
        collecting = true;
        ulong periods = 0 != (debugControl & 2) ? BypassedSamplePeriods : DecorrelatedSamplePeriods;
        readyCycle = (SystemCycles?.Invoke() ?? 0) + SampleLatencyCycles + periods * Math.Max(1, sampleCount);
    }

    /// <summary>Finishes the sample under way if its time has come.</summary>
    void Sample()
    {
        StartSample();
        if (!collecting || (SystemCycles is { } now && now() < readyCycle)) return;
        for (int i = 0; sample.Length > i; ++i) sample[i] = (uint)random.NextInt64(0x1_0000_0000);
        collecting = false;
        sampleReady = true;
        interruptStatus |= 1;
    }

    public uint Read(uint offset)
    {
        switch (offset)
        {
            case 0x100: return interruptMask;
            case 0x104:
                Sample();
                return interruptStatus;
            case 0x10C: return config;
            case 0x110:
                Sample();
                return sampleReady ? 1u : 0;
            case >= 0x114 and <= 0x128:
            {
                uint value = sample[(offset - 0x114) / 4];
                if (0x128 == offset && sampleReady)
                {
                    sampleReady = false;
                    StartSample();
                }
                return value;
            }
            case 0x12C: return sourceEnable;
            case 0x130: return sampleCount;
            case 0x138: return debugControl;
            case 0x1B8:
                Sample();
                return collecting ? 1u : 0;
            // RNG_VERSION as a Pico 2 W reads it.
            case 0x1C0: return 0x0000_000F;
            default: return 0;
        }
    }

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x100: interruptMask = value & 0xF; break;
            case 0x108: interruptStatus &= ~value; break;
            case 0x10C: config = value & 3; break;
            case 0x12C:
                sourceEnable = value & 1;
                if (0 == sourceEnable) collecting = false;
                else StartSample();
                break;
            case 0x130: sampleCount = value; break;
            case 0x138: debugControl = value & 0xE; break;
            case 0x140:
                if (0 != (value & 1))
                {
                    interruptStatus = 0;
                    sampleReady = collecting = false;
                }
                break;
        }
    }
}

/// <summary>
/// The SHA-256 accelerator (datasheet section 12.13): START loads the initial hash value and forces WDATA_RDY and
/// SUM_VLD high. WDATA takes words, halfwords, or bytes, assembled into message words in little-endian order (two
/// halfwords or four bytes to a word) and byte-swapped when BSWAP is set, so that bytes in memory order form the
/// message. The first write of a block clears SUM_VLD; after the 16th word WDATA_RDY is low for 57 cycles of clk_sys
/// while the block is compressed, and then WDATA_RDY and SUM_VLD rise. A write while WDATA_RDY is low sets
/// ERR_WDATA_NOT_RDY and is dropped. DREQ_SHA256 is asserted while WDATA_RDY is high. SUM0 to SUM7 read the hash words.
/// Software adds the padding. Time is counted in <see cref="SystemCycles"/>, which a chip advances a round at a time.
/// </summary>
public sealed class Sha256 : IRpNarrowWriteDevice
{
    static readonly uint[] Initial =
    [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19,
    ];

    static readonly uint[] K =
    [
        0x428A2F98, 0x71374491, 0xB5C0FBCF, 0xE9B5DBA5, 0x3956C25B, 0x59F111F1, 0x923F82A4, 0xAB1C5ED5,
        0xD807AA98, 0x12835B01, 0x243185BE, 0x550C7DC3, 0x72BE5D74, 0x80DEB1FE, 0x9BDC06A7, 0xC19BF174,
        0xE49B69C1, 0xEFBE4786, 0x0FC19DC6, 0x240CA1CC, 0x2DE92C6F, 0x4A7484AA, 0x5CB0A9DC, 0x76F988DA,
        0x983E5152, 0xA831C66D, 0xB00327C8, 0xBF597FC7, 0xC6E00BF3, 0xD5A79147, 0x06CA6351, 0x14292967,
        0x27B70A85, 0x2E1B2138, 0x4D2C6DFC, 0x53380D13, 0x650A7354, 0x766A0ABB, 0x81C2C92E, 0x92722C85,
        0xA2BFE8A1, 0xA81A664B, 0xC24B8B70, 0xC76C51A3, 0xD192E819, 0xD6990624, 0xF40E3585, 0x106AA070,
        0x19A4C116, 0x1E376C08, 0x2748774C, 0x34B0BCB5, 0x391C0CB3, 0x4ED8AA4A, 0x5B9CCA4F, 0x682E6FF3,
        0x748F82EE, 0x78A5636F, 0x84C87814, 0x8CC70208, 0x90BEFFFA, 0xA4506CEB, 0xBEF9A3F7, 0xC67178F2,
    ];

    const uint Start = 1u << 0, WdataReady = 1u << 1, SumValid = 1u << 2, ErrorNotReady = 1u << 4, Bswap = 1u << 12;

    /// <summary>The clk_sys cycles WDATA_RDY stays low after a block's 16th word (the header's CSR description).
    /// </summary>
    public const ulong CompressCycles = 57;

    readonly uint[] sum = (uint[])Initial.Clone();
    readonly uint[] block = new uint[16];
    int words, partialBytes;
    uint partial;
    uint control = 0x1200;
    bool sumValid = true, error;
    ulong readyCycle;

    /// <summary>The count of clk_sys cycles, which times the compression; without it a block is compressed at once.
    /// </summary>
    public Func<ulong>? SystemCycles { get; init; }

    bool Ready => null == SystemCycles || SystemCycles() >= readyCycle;

    /// <summary>The writes of the present block, which DREQ_SHA256 counts by DMA_SIZE (CSR bits 9:8: bytes, halfwords, or words):
    /// past those that fill a block, it waits for the block to end.</summary>
    int writes;

    int WritesPerBlock => 64 >> (int)Math.Min(2, (control >> 8) & 3);

    /// <summary>The cycles from the end of a compression to the DMA's next read: a Pico 2 W's blocks follow one another by DMA
    /// every 124 cycles (tools/measurements/rp_dma_bus).</summary>
    const ulong DreqReturnCycles = 5;

    /// <summary>DREQ_SHA256: the core takes data.</summary>
    public bool DreqReady => WritesPerBlock > writes && (null == SystemCycles || SystemCycles() >= DreqCycle);

    /// <summary>The cycle in which DREQ_SHA256 rises after the compression under way, or 0 when only a write can raise DREQ_SHA256.</summary>
    public ulong DreqCycle => WritesPerBlock > writes && 0 != readyCycle ? readyCycle + DreqReturnCycles : 0;

    public void Reset()
    {
        Initial.CopyTo(sum, 0);
        (words, writes, partialBytes, partial, readyCycle) = (0, 0, 0, 0, 0);
        control = 0x1200;
        (sumValid, error) = (true, false);
    }

    public uint Read(uint offset) => offset switch
    {
        0x00 => control | (Ready ? WdataReady : 0) | (sumValid && Ready ? SumValid : 0) | (error ? ErrorNotReady : 0),
        >= 0x08 and <= 0x24 => sum[(offset - 0x08) / 4],
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                control = value & (Bswap | 0x300);
                if (0 != (value & ErrorNotReady)) error = false;
                if (0 != (value & Start))
                {
                    Initial.CopyTo(sum, 0);
                    (words, writes, partialBytes, partial, readyCycle) = (0, 0, 0, 0, 0);
                    sumValid = true;
                }
                break;
            case 0x04: Take(value, 4); break;
        }
    }

    public void WriteNarrow(uint offset, uint value, int size)
    {
        if (0x04 == (offset & ~3u)) Take(value, size);
        else Write(offset & ~3u, value * (1 == size ? 0x0101_0101u : 0x0001_0001u));
    }

    /// <summary>Takes <paramref name="size"/> bytes of data for the message word being assembled.</summary>
    void Take(uint value, int size)
    {
        if (!Ready)
        {
            error = true;
            return;
        }
        if (0 == words && 0 == partialBytes) sumValid = false;
        uint mask = 4 == size ? 0xFFFF_FFFF : (1u << (8 * size)) - 1;
        // The bus interface fills the word in little-endian order, one write after another.
        partial |= (value & mask) << (8 * partialBytes);
        partialBytes += size;
        ++writes;
        if (4 > partialBytes) return;
        uint word = partial;
        (partial, partialBytes) = (0, 0);
        block[words] = 0 != (control & Bswap) ? BinaryPrimitives.ReverseEndianness(word) : word;
        if (16 > ++words) return;
        Compress(sum, block);
        words = writes = 0;
        sumValid = true;
        if (SystemCycles is { } now) readyCycle = now() + CompressCycles;
    }

    /// <summary>The SHA-256 compression function (FIPS 180-4) of one 16-word block into <paramref name="hash"/>.
    /// </summary>
    public static void Compress(uint[] hash, uint[] block)
    {
        Span<uint> w = stackalloc uint[64];
        block.CopyTo(w);
        for (int i = 16; 64 > i; ++i)
        {
            uint s0 = uint.RotateRight(w[i - 15], 7) ^ uint.RotateRight(w[i - 15], 18) ^ (w[i - 15] >> 3);
            uint s1 = uint.RotateRight(w[i - 2], 17) ^ uint.RotateRight(w[i - 2], 19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16] + s0 + w[i - 7] + s1;
        }
        uint a = hash[0], b = hash[1], c = hash[2], d = hash[3], e = hash[4], f = hash[5], g = hash[6], h = hash[7];
        for (int i = 0; 64 > i; ++i)
        {
            uint t1 = h + (uint.RotateRight(e, 6) ^ uint.RotateRight(e, 11) ^ uint.RotateRight(e, 25))
                + ((e & f) ^ (~e & g)) + K[i] + w[i];
            uint t2 = (uint.RotateRight(a, 2) ^ uint.RotateRight(a, 13) ^ uint.RotateRight(a, 22))
                + ((a & b) ^ (a & c) ^ (b & c));
            h = g;
            g = f;
            f = e;
            e = d + t1;
            d = c;
            c = b;
            b = a;
            a = t1 + t2;
        }
        hash[0] += a;
        hash[1] += b;
        hash[2] += c;
        hash[3] += d;
        hash[4] += e;
        hash[5] += f;
        hash[6] += g;
        hash[7] += h;
    }
}
