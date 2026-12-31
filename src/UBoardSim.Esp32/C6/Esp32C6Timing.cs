// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Peripherals;
using static UBoardSim.Esp32.C6.Esp32C6MemoryMap;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The cycles that an ESP32-C6's cache of 32 KB, in sets of four lines, and its peripheral bus make its core wait, as measured on an
/// ESP32-C6 board at 160 MHz (tools/measurements/c6_cycles). A write to a peripheral takes as long as a read. The blocks that
/// were not measured take the time of those beside them.
/// </summary>
public sealed class Esp32C6Timing(Esp32C6Bus bus) : EspRiscVTiming(new EspCacheShape(4, 256, 41, 41))
{
    // Cycles beyond HP SRAM's: LP SRAM and the core's own registers; INTPRI; the cache controller's part of the CPU's bus; the
    // peripherals behind the bridge; the SPI memory controllers; GPIO and IO_MUX; and the low-power blocks, on their own clock.
    const int Near = 1, InterruptPriority = 2, CpuBus = 3, Bridge = 11, SpiMemoryBlock = 27, Pins = 35, LowPower = 48;

    protected override SpiMemory Spi0 => bus.Peripherals.Spi0;

    protected override int ValueBeforeEnd => 2;

    protected override ulong CpuHz => bus.Peripherals.CpuHz;

    protected override bool IsCachedCode(uint address) => Esp32C6Bus.CacheLow <= address && Esp32C6Bus.CacheHigh > address;

    protected override bool IsCachedData(uint address) => IsCachedCode(address);

    protected override int ReadTime(uint address) => address switch
    {
        >= Esp32C6Bus.LpSramLow and < Esp32C6Bus.LpSramHigh or >= InterruptControllerMachine and < CpuRegistersEnd => Near,
        < Uart0 => 0,
        >= 0x6000_2000 and < 0x6000_4000 => SpiMemoryBlock,
        >= 0x6009_0000 and < 0x6009_2000 => Pins,
        >= 0x600B_0000 and < 0x600C_0000 => LowPower,
        >= 0x600C_5000 and < 0x600C_6000 => InterruptPriority,
        >= 0x600C_0000 => CpuBus,
        _ => Bridge,
    };

    public override int Store(uint address) => IsCachedData(address) ? 0 : ReadTime(address);
}
