// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2350;

namespace UBoardSim.Tests;

/// <summary>The RP2350's XIP cache, its maintenance, and the QMI's times, against a Pico 2 W's
/// (tools/measurements/rp2350_bus/measured_rp2350.txt, whose times are 2 cycles more for the reads of SysTick around
/// each).</summary>
public class Rp2350XipTests
{
    const uint Cached = 0x1000_0000, Uncached = 0x1400_0000, Maintenance = 0x1800_0000, Untranslated = 0x1C00_0000,
        WaySize = 0x2000;
    const uint Control = 0x400C_8000, Hits = Control + 0x0C, Accesses = Control + 0x10, StreamAddress = Control + 0x14,
        StreamCount = Control + 0x18, StreamFifo = Control + 0x1C;
    const uint Timing = 0x400D_000C, Format = 0x400D_0010;
    const uint InvalidateWay = 0, CleanWay = 1, InvalidateAddress = 2, CleanAddress = 3, Pin = 7;
    const uint WritableM0 = 0x400;

    /// <summary>A core's bus whose cycle the test sets.</summary>
    sealed class Bench
    {
        public readonly Rp2350Chip Chip = new();
        public readonly CoreBus Core;
        public ulong Cycle = 1_000_000;

        public Bench(uint divisor = 3)
        {
            for (uint i = 0; 0x10000 > i; ++i) Chip.Flash.Data[i] = (byte)(i * 7 + (i >> 8));
            Core = new CoreBus(Chip.Bus, 0) { Cycle = () => Cycle };
            // The boot ROM's setting for a Pico 2 W's flash.
            Chip.Bus.Write32(0, Timing, 0x6000_7200 | divisor);
            Chip.Bus.Write32(0, Format, 0x0004_92A8);
            Chip.Bus.Write32(0, Control, 0x83);
        }

        /// <summary>A read as a core makes it, <paramref name="later"/> cycles after the last one ended. Returns its
        /// value and stall.</summary>
        public (uint Value, int Stall) Read(uint address, int size = 4, int later = 1000)
        {
            Cycle += (ulong)later;
            int stall = Core.AccessWaitCycles(address, size, false);
            uint value = size switch { 1 => Core.Read8(address), 2 => Core.Read16(address), _ => Core.Read32(address) };
            Cycle += 1 + (ulong)stall;
            return (value, stall);
        }

        public void Write(uint address, uint value)
        {
            Core.AccessWaitCycles(address, 4, true);
            Core.Write32(address, value);
        }

        public (uint Hits, uint Accesses) Counters() => (Chip.Bus.Read32(0, Hits), Chip.Bus.Read32(0, Accesses));

        public uint FlashWord(uint offset) => BitConverter.ToUInt32(Chip.Flash.Data, (int)offset);
    }

    [Theory(DisplayName = "RP2350: a cache miss, uncached reads, and the reads that go on from them take a Pico 2 W's times")]
    [InlineData(3, 110, 50, 86, 74, 26)]
    [InlineData(4, 146, 66, 114, 98, 34)]
    public void ReadTimes(uint divisor, int miss, int nextLine, int word, int halfword, int nextWord)
    {
        var bench = new Bench(divisor);
        Assert.Equal((bench.FlashWord(0x104), miss), bench.Read(Cached + 0x104));
        Assert.Equal((bench.FlashWord(0x100), 0), bench.Read(Cached + 0x100, later: 0));
        Assert.Equal(nextLine, bench.Read(Cached + 0x108, later: 40).Stall);
        Assert.Equal(miss, bench.Read(Cached + 0x110).Stall);
        Assert.Equal(word, bench.Read(Uncached + 0x200).Stall);
        Assert.Equal(nextWord, bench.Read(Uncached + 0x204, later: 0).Stall);
        Assert.Equal(word + 10, bench.Read(Uncached + 0x20C, later: 0).Stall);
        Assert.Equal(halfword, bench.Read(Uncached + 0x300, 2).Stall);
        Assert.Equal((2u, 4u), (bench.Counters().Hits + 1, bench.Counters().Accesses));
    }

    [Fact(DisplayName = "RP2350: a burst ends at the QMI's page break")]
    public void PageBreak()
    {
        var bench = new Bench();
        bench.Read(Uncached + 0x3F8);
        Assert.Equal(26, bench.Read(Uncached + 0x3FC, later: 0).Stall);
        Assert.Equal(96, bench.Read(Uncached + 0x400, later: 0).Stall);
    }

    [Fact(DisplayName = "RP2350: a miss replaces a way at random, and two lines of a full set both stay")]
    public void Replacement()
    {
        var bench = new Bench();
        int lost = 0;
        for (int i = 0; 1000 > i; ++i)
        {
            bench.Write(Maintenance + 0x40 + InvalidateWay, 0);
            bench.Write(Maintenance + WaySize + 0x40 + InvalidateWay, 0);
            bench.Read(Cached + 0x40);
            bench.Read(Cached + WaySize + 0x40);
            if (0 != bench.Read(Cached + 0x40).Stall) ++lost;
        }
        Assert.InRange(lost, 430, 570);
    }

    [Fact(DisplayName = "RP2350: cache maintenance keeps, drops, and pins lines as a Pico 2 W's does")]
    public void MaintenanceOperations()
    {
        const uint line = 0x40, scratch = 0x03FF_C040;
        var bench = new Bench();
        bool Present() => 0 == bench.Read(Cached + line).Stall;
        bench.Read(Cached + line);
        bench.Write(Maintenance + line + CleanAddress, 0);
        bench.Write(Maintenance + line + CleanWay, 0);
        bench.Write(Maintenance + WaySize + line + CleanWay, 0);
        bench.Write(Maintenance + 3 * WaySize + line + InvalidateAddress, 0);
        Assert.True(Present());
        bench.Write(Maintenance + line + InvalidateAddress, 0);
        Assert.False(Present());
        bench.Write(Maintenance + line + InvalidateWay, 0);
        bench.Write(Maintenance + WaySize + line + InvalidateWay, 0);
        Assert.False(Present());

        Assert.Throws<ArmBusException>(() => bench.Read(Cached + scratch));
        bench.Write(Maintenance + scratch + Pin, 0);
        bench.Write(Cached + scratch, 0x1234_5678);
        bench.Write(Cached + scratch + 4, 0x9ABC_DEF0);
        for (uint i = 0; 128 > i; ++i) bench.Read(Cached + i * WaySize % 0x10000 + line);
        bench.Write(Maintenance + scratch + CleanAddress, 0);
        Assert.Equal((0x1234_5678u, 0), bench.Read(Cached + scratch));
        Assert.Equal(0x9ABC_DEF0u, bench.Read(Cached + scratch + 4).Value);
    }

    [Fact(DisplayName = "RP2350: a write to flash allocates and changes nothing, unless its window is writable")]
    public void Writes()
    {
        var bench = new Bench();
        uint word = bench.FlashWord(0x80);
        bench.Write(Cached + 0x80, 1);
        Assert.Equal((0u, 1u), bench.Counters());
        Assert.Equal((word, 0), bench.Read(Cached + 0x80));
        bench.Write(Uncached + 0x80, 1);
        Assert.Equal((1u, 2u), bench.Counters());
        bench.Chip.Bus.Write32(0, Control, 0x83 | WritableM0);
        bench.Write(Cached + 0x80, 1);
        Assert.Equal(1u, bench.Read(Cached + 0x80).Value);
        Assert.Equal(word, bench.Read(Uncached + 0x80).Value);
        bench.Write(Maintenance + 0x80 + InvalidateAddress, 0);
        Assert.Equal(word, bench.Read(Cached + 0x80).Value);
    }

    [Fact(DisplayName = "RP2350: with the cache off nothing is counted, and NO_UNCACHED and NO_UNTRANSLATED fault")]
    public void ControlBits()
    {
        var bench = new Bench();
        bench.Chip.Bus.Write32(0, Control, 0x82);
        Assert.Equal((bench.FlashWord(0x40), 86), bench.Read(Cached + 0x40));
        Assert.Equal((0u, 0u), bench.Counters());
        bench.Chip.Bus.Write32(0, Control, 0x83 | 0x50);
        Assert.Throws<ArmBusException>(() => bench.Read(Uncached));
        Assert.Throws<ArmBusException>(() => bench.Read(Untranslated));
        bench.Read(Cached);
    }

    [Fact(DisplayName = "RP2350: the cache keeps a line's data when the flash changes, until it is invalidated")]
    public void StaleLine()
    {
        var bench = new Bench();
        uint before = bench.Read(Cached + 0x40).Value;
        bench.Chip.Flash.Data[0x40] ^= 0xFF;
        Assert.Equal(before, bench.Read(Cached + 0x40).Value);
        Assert.Equal(before ^ 0xFF, bench.Read(Uncached + 0x40).Value);
        bench.Write(Maintenance + 0x40 + InvalidateAddress, 0);
        Assert.Equal(before ^ 0xFF, bench.Read(Cached + 0x40).Value);
    }

    /// <summary>64 adds in the flash, called from SRAM: a Pico 2 W ran them in 880 cycles from an empty cache and 64
    /// from a full one.</summary>
    [Fact(DisplayName = "RP2350: straight-line code in flash runs in a Pico 2 W's time, cold and warm")]
    public void Fetches()
    {
        const uint code = 0x400, line = 8;
        const ushort addOne = 0x3301;                        // adds r3, #1
        var bench = new Bench();
        for (uint i = 0; 256 > i; ++i) BitConverter.TryWriteBytes(bench.Chip.Flash.Data.AsSpan((int)(code + 2 * i)), addOne);
        ulong Run()
        {
            bench.Cycle += 1000;
            ulong start = 0;
            for (uint i = 0; 80 > i; ++i)
            {
                bench.Core.Fetch16(Cached + code + 2 * i);
                bench.Cycle += (ulong)bench.Core.TakeWaitCycles();
                if (line / 2 * 1 == i) start = bench.Cycle;
                if (line / 2 * 17 == i) break;
                ++bench.Cycle;
            }
            return bench.Cycle - start;
        }
        Assert.Equal(16 * 52UL, Run());
        Assert.Equal(64UL, Run());
    }

    [Fact(DisplayName = "RP2350: a stream's words arrive as the QMI reads them")]
    public void Stream()
    {
        var bench = new Bench();
        var chip = bench.Chip;
        chip.Bus.Write32(0, StreamAddress, Cached + 0x100);
        chip.Bus.Write32(0, StreamCount, 4);
        Assert.Equal(3u, chip.Bus.Read32(0, Control + 8));
        for (uint i = 0; 4 > i; ++i)
        {
            while (0 != (chip.Bus.Read32(0, Control + 8) & 2)) chip.RunRound();
            Assert.Equal(bench.FlashWord(0x100 + 4 * i), chip.Bus.Read32(0, StreamFifo));
        }
        Assert.Equal(0u, chip.Bus.Read32(0, StreamCount));
    }
}
