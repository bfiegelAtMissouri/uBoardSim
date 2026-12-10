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
/// The SHA-256 accelerator: START loads the initial hash value; each 16 words written to WDATA (byte-swapped first
/// when BSWAP is set, so that bytes in memory order form the message) are compressed into the sum at once, and SUM0
/// to SUM7 read the hash words. Software adds the padding.
/// </summary>
public sealed class Sha256 : IRpDevice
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

    readonly uint[] sum = (uint[])Initial.Clone();
    readonly uint[] block = new uint[16];
    int words;
    uint control = 0x1200;

    public void Reset()
    {
        Initial.CopyTo(sum, 0);
        words = 0;
        control = 0x1200;
    }

    public uint Read(uint offset) => offset switch
    {
        // WDATA_RDY and SUM_VLD: each block is compressed at once.
        0x00 => control | 6,
        >= 0x08 and <= 0x24 => sum[(offset - 0x08) / 4],
        _ => 0,
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                control = value & 0x1300;
                if (0 != (value & 1))
                {
                    Initial.CopyTo(sum, 0);
                    words = 0;
                }
                break;
            case 0x04:
                block[words] = 0 != (control & 0x1000) ? BinaryPrimitives.ReverseEndianness(value) : value;
                if (16 == ++words)
                {
                    Compress(sum, block);
                    words = 0;
                }
                break;
        }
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
