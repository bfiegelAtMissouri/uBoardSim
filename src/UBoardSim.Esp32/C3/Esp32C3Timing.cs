// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.RiscV;
using static UBoardSim.Esp32.C3.Esp32C3MemoryMap;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The cycles that an ESP32-C3's cache and peripheral bus make its core wait, as measured on a XIAO ESP32C3
/// (tools/measurements/c3_cycles). The cache is of 16 KB, in sets of eight lines of 32 bytes, for code and data alike. A miss reads
/// the line from its first word, over the time that SPI0's settings give, and the core goes on as soon as the word it needs is
/// there; the next miss begins when the line is complete. The cache here knows which lines it holds, not their
/// bytes, which the core reads from the flash.
/// </summary>
public sealed class Esp32C3Timing(Esp32C3Bus bus) : IRiscVMemoryTiming
{
    const int Ways = 8, Sets = 64, LineShift = 5, Words = 8;

    // Cycles of a miss beyond the flash's clocks: before a word reaches the core, and before the next line can be asked for.
    const int ToCore = 24, ToNextLine = 21;

    // Cycles beyond an internal memory's: a read of a peripheral behind the APB bridge, of RTC_CNTL, and of the blocks on the
    // core's own bus; and the writes.
    const int ApbRead = 5, RtcRead = 49, NearRead = 1, ApbWrite = 7, RtcWrite = 41, NearWrite = 2;

    const uint Empty = uint.MaxValue;

    readonly uint[] lines = NewLines();
    readonly byte[] oldest = new byte[Sets];

    // The line on its way: when its first word arrives and how long each next one takes, and when another can begin.
    uint arriving = Empty;
    ulong firstWordAt, nextLineFrom;
    int wordCycles;

    static uint[] NewLines()
    {
        var none = new uint[Sets * Ways];
        Array.Fill(none, Empty);
        return none;
    }

    public int LineSize => 1 << LineShift;

    /// <summary>The cache lost its lines.</summary>
    public void Clear()
    {
        Array.Fill(lines, Empty);
        arriving = Empty;
        Cleared?.Invoke();
    }

    /// <summary>Raised when the cache has lost its lines.</summary>
    public event Action? Cleared;

    /// <summary>A reset: nothing is on its way.</summary>
    public void Reset()
    {
        Clear();
        nextLineFrom = 0;
    }

    public bool IsCachedCode(uint address) => Esp32C3Bus.IbusLow <= address && Esp32C3Bus.IbusHigh > address;

    static bool IsCachedData(uint address) => Esp32C3Bus.DbusLow <= address && Esp32C3Bus.DbusHigh > address;

    int Wait(uint address, ulong now)
    {
        uint line = address >> LineShift;
        if (!Holds(line))
        {
            ulong begins = Math.Max(now, nextLineFrom);
            var (header, word) = FlashCycles();
            arriving = line;
            wordCycles = word;
            firstWordAt = begins + (ulong)(ToCore + header + word);
            nextLineFrom = begins + (ulong)(ToNextLine + header + Words * word);
        }
        else if (line != arriving) return 0;
        ulong at = firstWordAt + (address >> 2 & Words - 1) * (ulong)wordCycles;
        return at > now ? (int)(at - now) : 0;
    }

    // Uses a line; if the cache did not hold it, it takes the place of the one that came first.
    bool Holds(uint line)
    {
        int set = (int)line & (Sets - 1), first = set * Ways;
        if (0 <= lines.AsSpan(first, Ways).IndexOf(line)) return true;
        lines[first + oldest[set]] = line;
        oldest[set] = (byte)((oldest[set] + 1) & (Ways - 1));
        return false;
    }

    // The core's cycles for the command, address, and dummy clocks of a flash read, and for each word: by SPI0's
    // SPI_MEM_CTRL, _CLOCK, _USER, _USER1, and _USER2.
    (int Header, int Word) FlashCycles()
    {
        var registers = bus.Peripherals.Spi0.Registers;
        uint control = registers.Read(0x08), clock = registers.Read(0x14), user1 = registers.Read(0x1C);
        bool quadAddress = 0 != (control & 1 << 24), dualAddress = 0 != (control & 1 << 23);
        int dataLines = quadAddress || 0 != (control & 1 << 20) ? 4 : dualAddress || 0 != (control & 1 << 14) ? 2 : 1;
        int addressLines = quadAddress ? 4 : dualAddress ? 2 : 1;
        int header = (int)(registers.Read(0x20) >> 28) + 1 + ((int)(user1 >> 26) + 1) / addressLines
            + (0 != (registers.Read(0x18) & 1 << 29) ? (int)(user1 & 0x3F) + 1 : 0);
        // SPI_MEM_CLK_EQU_SYSCLK, or SPI_MEM_CLKCNT_N.
        ulong flashHz = 80_000_000ul / (0 != clock >> 31 ? 1 : (clock >> 16 & 0xFF) + 1), hz = bus.Peripherals.CpuHz;
        return ((int)((ulong)header * hz / flashHz), (int)((ulong)(32 / dataLines) * hz / flashHz));
    }

    public int Fetch(uint address, ulong now, out bool isArriving)
    {
        int wait = Wait(address, now);
        isArriving = address >> LineShift == arriving && nextLineFrom > now;
        return wait;
    }

    public int Load(uint address, ulong now, out int busy)
    {
        busy = 0;
        if (IsCachedData(address) || IsCachedCode(address)) return Wait(address, now);
        busy = ReadTime(address);
        return busy;
    }

    static int ReadTime(uint address) => Esp32C3Peripherals.Base > address
        ? (Esp32C3Bus.RtcFastLow <= address && Esp32C3Bus.RtcFastHigh > address) || (Esp32C3Bus.IramLow <= address && Esp32C3Bus.IramHigh > address) ? NearRead : 0
        : IsNear(address) ? NearRead : IsRtc(address) ? RtcRead : ApbRead;

    public int Store(uint address) =>
        Esp32C3Peripherals.Base > address ? 0 : IsNear(address) ? NearWrite : IsRtc(address) ? RtcWrite : ApbWrite;

    // RTC_CNTL runs on the RTC's fast clock.
    static bool IsRtc(uint address) => 0x6000_8000 <= address && 0x6000_9000 > address;

    // SYSTEM and the blocks beside it are on the core's own bus, not behind the APB bridge.
    static bool IsNear(uint address) => 0x600C_0000 <= address && Esp32C3Peripherals.End > address;
}
