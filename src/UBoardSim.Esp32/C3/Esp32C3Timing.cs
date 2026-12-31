// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Peripherals;
using static UBoardSim.Esp32.C3.Esp32C3MemoryMap;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The cycles that an ESP32-C3's cache of 16 KB, in sets of eight lines, and its peripheral bus make its core wait, as measured on
/// a XIAO ESP32C3 (tools/measurements/c3_cycles). Its RTC memory gives instructions and data one 32-bit word at a time
/// (<see cref="RtcMemoryPort"/>).
/// </summary>
public sealed class Esp32C3Timing(Esp32C3Bus bus) : EspRiscVTiming(new EspCacheShape(8, 64, 24, 21))
{
    // Cycles beyond an internal memory's: a read of a peripheral behind the APB bridge, of RTC_CNTL, and of the blocks on the
    // core's own bus; and the writes.
    const int ApbRead = 5, RtcRead = 49, NearRead = 1, ApbWrite = 7, RtcWrite = 41, NearWrite = 2;

    private readonly RtcMemoryPort rtcMemory = new();

    protected override SpiMemory Spi0 => bus.Peripherals.Spi0;

    protected override ulong CpuHz => bus.Peripherals.CpuHz;

    protected override bool IsCachedCode(uint address) => Esp32C3Bus.IbusLow <= address && Esp32C3Bus.IbusHigh > address;

    protected override bool IsCachedData(uint address) =>
        (Esp32C3Bus.DbusLow <= address && Esp32C3Bus.DbusHigh > address) || IsCachedCode(address);

    protected override int ReadTime(uint address) => Esp32C3Peripherals.Base > address
        ? Esp32C3Bus.IramLow <= address && Esp32C3Bus.IramHigh > address ? NearRead : 0
        : IsNear(address) ? NearRead : IsRtc(address) ? RtcRead : ApbRead;

    public override bool IsSlowCode(uint address) => IsCachedCode(address) || IsRtcMemory(address);

    public override int Fetch(uint address, ulong now, bool jumped, out bool isArriving)
    {
        if (!IsRtcMemory(address)) return base.Fetch(address, now, jumped, out isArriving);
        isArriving = true;
        return rtcMemory.Fetch(address, now, jumped);
    }

    public override int Load(uint address, ulong now, out int busy, out int held)
    {
        if (!IsRtcMemory(address)) return base.Load(address, now, out busy, out held);
        busy = 0;
        held = rtcMemory.Load();
        return 0;
    }

    public override int Store(uint address) =>
        Esp32C3Peripherals.Base > address ? IsRtcMemory(address) ? rtcMemory.Store() : 0 : IsNear(address) ? NearWrite : IsRtc(address) ? RtcWrite : ApbWrite;

    static bool IsRtcMemory(uint address) => Esp32C3Bus.RtcFastLow <= address && Esp32C3Bus.RtcFastHigh > address;

    // RTC_CNTL runs on the RTC's fast clock.
    static bool IsRtc(uint address) => 0x6000_8000 <= address && 0x6000_9000 > address;

    // SYSTEM and the blocks beside it are on the core's own bus, not behind the APB bridge.
    static bool IsNear(uint address) => 0x600C_0000 <= address && Esp32C3Peripherals.End > address;
}
