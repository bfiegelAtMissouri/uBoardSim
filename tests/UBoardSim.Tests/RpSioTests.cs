// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Rp2040;
using UBoardSim.Rp2350;

namespace UBoardSim.Tests;

/// <summary>
/// SIO's interpolators on both chips, and the RP2350's TMDS encoder and spinlock erratum. The RP2350's random settings
/// are those of tools/measurements/rp2350_sio, whose hashes a Pico 2 W printed (measured_rp2350.txt there); the RP2040's
/// values are the RP2040 Datasheet's own examples.
/// </summary>
public class RpSioTests
{
    const uint Sio = 0xD000_0000, Interp0 = Sio + 0x080, Interp1 = Sio + 0x0C0;
    const uint Accum0 = 0x00, Accum1 = 0x04, Base0 = 0x08, Base1 = 0x0C, Base2 = 0x10, Pop0 = 0x14, Pop1 = 0x18,
        Peek0 = 0x20, Peek1 = 0x24, Peek2 = 0x28, Control0 = 0x2C, Control1 = 0x30, Raw0 = 0x34, Raw1 = 0x38, Base1And0 = 0x3C;
    const uint FullMask = 31 << 10, Signed = 1 << 15, CrossResult = 1 << 17, Blend = 1 << 21, Clamp = 1 << 22;

    /// <summary>The measurement program's xorshift generator and FNV-1a hash.</summary>
    sealed class Vectors(uint seed)
    {
        uint state = seed;
        public uint Hash { get; private set; } = 2166136261;

        public uint Next()
        {
            state ^= state << 13;
            state ^= state >> 17;
            state ^= state << 5;
            return state;
        }

        public uint NextLane()
        {
            uint value = Next(), low = value >> 5 & 31, high = value >> 10 & 31;
            if (high < low) value = (value & ~0x7FE0u) | high << 5 | low << 10;
            return value & 0x1F_FFFF;
        }

        public void Add(uint word)
        {
            for (int i = 0; 4 > i; ++i) Hash = (Hash ^ (word >> (8 * i) & 0xFF)) * 16777619;
        }
    }

    [Theory(DisplayName = "RP2350: 2000 random settings of each interpolator read as on a Pico 2 W")]
    [InlineData(0, 0xDB5A_7ACFu)]
    [InlineData(1, 0xCB31_07FFu)]
    public void InterpolatorVectors(int index, uint measuredHash)
    {
        var bus = new Rp2350Chip().Bus;
        uint interpolator = 0 == index ? Interp0 : Interp1;
        uint Read(uint offset) => bus.Read32(0, interpolator + offset);
        void Write(uint offset, uint value) => bus.Write32(0, interpolator + offset, value);
        var vectors = new Vectors(0x1234_5678 + (uint)index);
        for (int n = 0; 2000 > n; ++n)
        {
            uint lane0 = vectors.NextLane(), lane1 = vectors.NextLane(), mode = vectors.Next();
            if (0 == (mode & 3)) lane0 |= 0 == index ? Blend : Clamp;
            Write(Control0, lane0);
            Write(Control1, lane1);
            for (int i = 0; 2 > i; ++i) Write(Accum0 + 4 * (uint)i, vectors.Next() >> (int)(mode >> (4 + 5 * i) & 31));
            for (int i = 0; 3 > i; ++i) Write(Base0 + 4 * (uint)i, vectors.Next() >> (int)(mode >> (14 + 5 * i) & 31));
            foreach (uint offset in new[] { Control0, Raw0, Raw1, Peek0, Peek1, Peek2, Pop0 + 4 * (uint)(n % 3), Accum0, Accum1 })
                vectors.Add(Read(offset));
            Write(Raw0 + 4 * (uint)(n & 1), vectors.Next());
            Write(Base1And0, vectors.Next());
            vectors.Add(Read(Base0));
            vectors.Add(Read(Base1));
            vectors.Add(Read(Accum0 + 4 * (uint)(n & 1)));
        }
        Assert.Equal(measuredHash, vectors.Hash);
    }

    [Fact(DisplayName = "RP2350: 2000 random reads of the TMDS encoder give the symbols a Pico 2 W gave")]
    public void TmdsVectors()
    {
        const uint control = Sio + 0x1C0, color = Sio + 0x1C4, outputs = Sio + 0x1C8;
        var bus = new Rp2350Chip().Bus;
        var vectors = new Vectors(0x2468_ACE1);
        for (int n = 0; 2000 > n; ++n)
        {
            if (0 == n % 16)
            {
                uint value = vectors.Next() & 0x0F9F_FFFF;
                if (5 < (value >> 24 & 7)) value &= ~(4u << 24);
                bus.Write32(0, control, value | 1u << 28);
            }
            if (0 == n % 4) bus.Write32(0, color, vectors.Next());
            vectors.Add(bus.Read32(0, outputs + 4 * (vectors.Next() >> 8 & 7)));
        }
        Assert.Equal(0x2504_E0C8u, vectors.Hash);
        // CLEAR_BALANCE clears itself, and TMDS_WDATA is write-only.
        Assert.Equal(0u, bus.Read32(0, control) >> 28);
        Assert.Equal(0u, bus.Read32(0, color));
    }

    [Fact(DisplayName = "RP2350: a write at +0x80 of a spinlock releases it (erratum E2)")]
    public void SpinlockMirror()
    {
        var bus = new Rp2350Chip().Bus;
        Assert.Equal(1u, bus.Read32(0, Sio + 0x100));
        Assert.Equal(1u, bus.Read32(0, Sio + 0x05C));
        bus.Write32(0, Sio + 0x180, 0);                       // DOORBELL_OUT_SET, at spinlock 0's +0x80
        Assert.Equal(0u, bus.Read32(0, Sio + 0x05C));
    }

    [Fact(DisplayName = "RP2040: the interpolators give the data sheet's hello_interp values, each core its own")]
    public void DatasheetExamples()
    {
        var bus = new Rp2040Chip().Bus;
        void Write(uint offset, uint value) => bus.Write32(0, Interp0 + offset, value);
        uint Read(uint offset) => bus.Read32(0, Interp0 + offset);
        // times_table: POP0 adds BASE0 to ACCUM0 at each read.
        Write(Control0, FullMask);
        Write(Control1, FullMask);
        Write(Base0, 9);
        for (uint i = 1; 10 >= i; ++i) Assert.Equal(9 * i, Read(Pop0));
        // The other core's interpolator is untouched.
        Assert.Equal(0u, bus.Read32(1, Interp0 + Accum0));
        // moving_mask with sign extension: nibble 1 of 0x1234ABCD.
        Write(Accum0, 0x1234_ABCD);
        Write(Control0, 4 << 5 | 7 << 10 | Signed);
        Assert.Equal(0xFFFF_FFC0u, Read(Raw0));
        // cross_lanes.
        Write(Control0, FullMask | CrossResult);
        Write(Control1, FullMask | CrossResult);
        Write(Accum0, 123);
        Write(Accum1, 456);
        Write(Base0, 1);
        Write(Base1, 0);
        Assert.Equal((124u, 456u), (Read(Peek0), Read(Pop1)));
        Assert.Equal((457u, 124u), (Read(Peek0), Read(Pop1)));
        Assert.Equal((125u, 457u), (Read(Peek0), Read(Pop1)));
        // simple_blend1.
        Write(Control0, FullMask | Blend);
        Write(Control1, FullMask);
        Write(Base0, 500);
        Write(Base1, 1000);
        uint[] blended = [500, 582, 666, 748, 832, 914, 998];
        for (uint i = 0; 6 >= i; ++i)
        {
            Write(Accum1, 255 * i / 6);
            Assert.Equal(blended[i], Read(Peek1));
        }
        // simple_blend2, unsigned and signed: from -1000 to 1000 with alpha 0x2A.
        Write(Accum1, 42);
        Write(Base0, unchecked((uint)-1000));
        Write(Base1, 1000);
        Assert.Equal(0xD5FF_FD60u, Read(Peek1));
        Write(Control1, FullMask | Signed);
        Assert.Equal(unchecked((uint)-672), Read(Peek1));
        // In blend mode lane 1's SIGNED extends both halves of BASE_1AND0.
        Write(Base1And0, 0xE800_C000);
        Assert.Equal((0xFFFF_C000u, 0xFFFF_E800u), (Read(Base0), Read(Base1)));
    }

    [Fact(DisplayName = "RP2040: the interpolator shifts zeros in, flags masked-off bits in OVERF, and clamps on INTERP1 only")]
    public void ShiftOverflowAndClamp()
    {
        var bus = new Rp2040Chip().Bus;
        void Write(uint offset, uint value) => bus.Write32(0, Interp1 + offset, value);
        uint Read(uint offset) => bus.Read32(0, Interp1 + offset);
        Write(Control0, 8 | 7 << 10);
        Write(Accum0, 0x0000_12FF);
        Assert.Equal(0x12u, Read(Raw0));
        Assert.Equal(0u, Read(Control0) >> 23);               // the bits shifted out do not come back at the top
        Write(Accum0, 0x0001_12FF);
        Assert.Equal(0b101u, Read(Control0) >> 23);           // OVERF and OVERF0
        // clamp: ACCUM0 / 4, signed, held between 0 and 255.
        Write(Control0, 2 | 29 << 10 | Signed | Clamp);
        Write(Base0, 0);
        Write(Base1, 255);
        Write(Accum0, unchecked((uint)-1024));
        Assert.Equal(0u, Read(Peek0));
        Write(Accum0, 512);
        Assert.Equal(128u, Read(Peek0));
        Write(Accum0, 4096);
        Assert.Equal(255u, Read(Peek0));
        // INTERP0 has no CLAMP bit and INTERP1 no BLEND bit.
        bus.Write32(0, Interp0 + Control0, Clamp | Blend);
        Assert.Equal(Blend, bus.Read32(0, Interp0 + Control0));
        Write(Control0, Clamp | Blend);
        Assert.Equal(Clamp, Read(Control0) & 0x7F_FFFF);
        // The full result adds both lanes to BASE2.
        Write(Control0, FullMask);
        Write(Control1, FullMask);
        Write(Accum0, 10);
        Write(Accum1, 20);
        Write(Base2, 100);
        Assert.Equal(130u, Read(Peek2));
    }
}
