// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Arm;
using UBoardSim.Rp2040;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Tests;

/// <summary>The RP2040's bus fabric and XIP cache as its data sheet describes them (sections 2.1 and 2.6.3).</summary>
public class RpBusTests
{
    const uint Sram = 0x2000_0000, XipControl = 0x1400_0000, FlushRegister = XipControl + 0x04, Status = XipControl + 0x08,
        StreamAddress = XipControl + 0x14, StreamCount = XipControl + 0x18, StreamFifo = XipControl + 0x1C,
        XipAux = 0x5040_0000, BusControl = 0x4003_0000;

    static CoreBus Core(Rp2040Chip chip) => new(chip.Bus, 0) { StallsOnFlash = true };

    [Theory(DisplayName = "RP2040: a load or store takes the cycles of its bus: 1 on SIO, 2 on SRAM and AHB, 3 to read the USB RAM, 4 and 5 on the APB, and 7 for an atomic write to a UART")]
    [InlineData(0xD000_0004u, false, 1)]
    [InlineData(0x2000_1000u, false, 2)]
    [InlineData(0x2000_1000u, true, 2)]
    [InlineData(0x5020_0004u, false, 2)]                      // PIO0 FSTAT
    [InlineData(0x5010_0F00u, false, 3)]                      // the USB RAM
    [InlineData(0x5010_0F00u, true, 2)]
    [InlineData(0x1800_0028u, false, 4)]                      // SSI SR
    [InlineData(0x4005_800Cu, false, 4)]                      // WATCHDOG SCRATCH0
    [InlineData(0x4005_800Cu, true, 5)]
    [InlineData(0x4005_A00Cu, true, 5)]                       // its atomic set: native to the block
    [InlineData(0x4003_4024u, true, 5)]                       // UART0 UARTIBRD
    [InlineData(0x4003_6024u, true, 7)]                       // its atomic set: a read and a write
    public void AccessCycles(uint address, bool write, int cycles)
    {
        var chip = new Rp2040Chip();
        chip.Bus.Write16(0, Sram, write ? (ushort)0x6001 : (ushort)0x6801);   // str r1, [r0] or ldr r1, [r0]
        chip.Cores[0].SetRegister(0, address);
        chip.Cores[0].SetRegister(1, 0);
        chip.Cores[0].SetRegister(15, Sram);
        Assert.Equal(cycles, chip.Cores[0].Step());
    }

    [Fact(DisplayName = "RP2040: BUSCTRL's counters count the accesses to the port PERFSEL selects, fetches a word at a time, and a write clears them")]
    public void PerformanceCounters()
    {
        var chip = new Rp2040Chip();
        var bus = Core(chip);
        Assert.Equal(0x1Fu, bus.Read32(BusControl + 0x0C));   // PERFSEL0: no event
        bus.Write32(BusControl, 0x1000);
        Assert.Equal(1u, bus.Read32(BusControl + 0x04));      // BUS_PRIORITY_ACK
        bus.Write32(BusControl + 0x0C, 15);                   // SRAM0
        bus.Write32(BusControl + 0x14, 9);                    // SRAM3
        bus.Write32(BusControl + 0x1C, 3);                    // FASTPERI
        bus.Write32(BusControl + 0x24, 14);                   // SRAM0, contested
        for (uint i = 0; 16 > i; ++i) bus.Read32(Sram + 0x100 + 4 * i);
        bus.Read32(0x5020_0004);
        bus.Fetch16(Sram);
        bus.Fetch16(Sram + 2);
        Assert.Equal(5u, bus.Read32(BusControl + 0x08));
        Assert.Equal(4u, bus.Read32(BusControl + 0x10));
        Assert.Equal(1u, bus.Read32(BusControl + 0x18));
        Assert.Equal(0u, bus.Read32(BusControl + 0x20));
        bus.Write32(BusControl + 0x08, 123);
        Assert.Equal(0u, bus.Read32(BusControl + 0x08));
        // APB accesses count those to BUSCTRL itself, the read of the counter not yet complete.
        bus.Write32(BusControl + 0x0C, 1);
        bus.Write32(BusControl + 0x08, 0);
        bus.Read32(0x4005_800C);
        Assert.InRange(bus.Read32(BusControl + 0x08), 1u, 2u);
    }

    [Fact(DisplayName = "RP2040: a write through 0x10000000 invalidates its cache line, and a write through another alias faults while ERR_BADWRITE is set")]
    public void XipWrites()
    {
        var chip = new Rp2040Chip();
        var bus = Core(chip);
        var cache = chip.Bus.XipCache;
        // The data sheet's flash_cache_perfctr: miss, hit, write, miss, hit.
        bus.Read32(0x1000_0100);
        bus.Read32(0x1000_0100);
        Assert.Equal((1u, 2u), (cache.Hits, cache.Accesses));
        bus.Write32(0x1000_0100, 0);
        bus.Read32(0x1000_0100);
        Assert.Equal((1u, 3u), (cache.Hits, cache.Accesses));
        bus.Read32(0x1000_0100);
        Assert.Equal((2u, 4u), (cache.Hits, cache.Accesses));
        Assert.Equal(0xFFFF_FFFFu, bus.Read32(0x1000_0100));  // the flash itself is unchanged
        Assert.Throws<ArmBusException>(() => bus.Write32(0x1100_0100, 0));
        bus.Write32(XipControl, 1);                           // EN alone
        bus.Write32(0x1100_0100, 0);
        Assert.False(cache.Access(0x1000_0100));              // the write changed nothing
    }

    [Fact(DisplayName = "RP2040: the cache's memory is SRAM at 0x15000000 only with the cache off and powered")]
    public void CacheAsSram()
    {
        var bus = Core(new Rp2040Chip());
        Assert.Throws<ArmBusException>(() => bus.Read32(0x1500_0000));
        bus.Write32(XipControl, 0);
        bus.Write32(0x1500_0010, 0x1234_5678);
        Assert.Equal(0x1234_5678u, bus.Read32(0x1500_4010));  // mirrored
        bus.Write32(XipControl, 9);                           // POWER_DOWN clears EN
        Assert.Equal(8u, bus.Read32(XipControl));
        Assert.Throws<ArmBusException>(() => bus.Write32(0x1500_0000, 0));
        bus.Write32(XipControl, 0);
        Assert.Equal(0x1234_5678u, bus.Read32(0x1500_0010));
    }

    [Fact(DisplayName = "RP2040: a cache flush takes 1024 cycles, in which FLUSH_READY reads 0 and a read of FLUSH or the flash waits")]
    public void FlushTime()
    {
        var chip = new Rp2040Chip();
        var bus = Core(chip);
        ulong cycle = 5000;
        chip.Bus.XipCache.Cycle = () => cycle;
        bus.Write32(FlushRegister, 1);
        bus.TakeWaitCycles();
        cycle += 24;
        Assert.Equal(2u, bus.Read32(Status));
        Assert.Equal(0, bus.TakeWaitCycles());
        bus.Read32(FlushRegister);
        Assert.Equal(1000, bus.TakeWaitCycles());
        bus.Read32(0x1000_0000);
        Assert.Equal(1000 + 50, bus.TakeWaitCycles());        // then a word at the SSI's clock
        cycle += 1000;
        Assert.Equal(3u, bus.Read32(Status));
        bus.Read32(FlushRegister);
        Assert.Equal(0, bus.TakeWaitCycles());
    }

    [Fact(DisplayName = "RP2040: the XIP stream fills its 2-entry FIFO from the flash, and a DMA channel paced by DREQ 37 collects it from XIP_AUX")]
    public void XipStream()
    {
        var chip = new Rp2040Chip();
        var bus = Core(chip);
        chip.Bus.XipCache.Cycle = null;                       // each word at once
        for (uint i = 0; 64 > i; ++i) chip.Flash.Data[0x100 + i] = (byte)i;
        bus.Write32(0x4000_C000, 0);                          // every block out of reset
        bus.Write32(StreamAddress, 0x1000_0100);
        Assert.Equal(3u, bus.Read32(Status));
        bus.Write32(StreamCount, 3);
        Assert.Equal(5u, bus.Read32(Status));                 // FIFO_FULL
        Assert.Equal((1u, 0x1000_0108u), (bus.Read32(StreamCount), bus.Read32(StreamAddress)));
        Assert.Equal(0x0302_0100u, bus.Read32(StreamFifo));
        Assert.Equal(0x0706_0504u, bus.Read32(XipAux));
        Assert.Equal(0x0B0A_0908u, bus.Read32(StreamFifo));
        Assert.Equal(3u, bus.Read32(Status));
        // Channel 0: 16 words from XIP_AUX to SRAM, incrementing the write address, paced by DREQ_XIP_STREAM.
        bus.Write32(0x5000_0000, XipAux);
        bus.Write32(0x5000_0004, Sram + 0x200);
        bus.Write32(0x5000_0008, 16);
        bus.Write32(0x5000_000C, 1 | 2 << 2 | 1 << 5 | 37 << 15);
        chip.Peripherals.Dma.Tick(100);
        Assert.Equal(0u, bus.Read32(Sram + 0x200));           // nothing to collect yet
        bus.Write32(StreamAddress, 0x1000_0100);
        bus.Write32(StreamCount, 16);
        chip.Peripherals.Dma.Tick(100);
        Assert.False(chip.Peripherals.Dma.Busy(0));
        for (uint i = 0; 64 > i; ++i) Assert.Equal((byte)i, bus.Read8(Sram + 0x200 + i));
    }
}
