// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;

namespace UBoardSim.Esp32;

/// <summary>The size and the measured delays of a RISC-V ESP32's cache.</summary>
/// <param name="Ways">The lines of a set.</param>
/// <param name="Sets">The number of sets: a power of 2.</param>
/// <param name="ToCore">The cycles of a miss beyond the flash's clocks before a word reaches the core.</param>
/// <param name="ToNextLine">The cycles of a miss beyond the flash's clocks before the next line can be asked for.</param>
public sealed record EspCacheShape(int Ways, int Sets, int ToCore, int ToNextLine);

/// <summary>
/// The cycles that a RISC-V ESP32's cache and peripheral bus make its core wait. The cache has sets of lines of 32 bytes, for
/// code and data alike. A miss reads the line from its first word, over the time that SPI0's settings give, and the core goes
/// on as soon as the word it needs is there; the next miss begins when the line is complete. The cache here knows which lines
/// it holds, not their bytes, which the core reads from the flash.
/// </summary>
public abstract class EspRiscVTiming(EspCacheShape shape) : IRiscVMemoryTiming
{
    const int LineShift = 5, Words = 8;

    /// <summary>The cache's SPI memory controller, whose settings say how fast the flash is read.</summary>
    protected abstract SpiMemory Spi0 { get; }

    /// <summary>The CPU clock's frequency.</summary>
    protected abstract ulong CpuHz { get; }

    /// <summary>Whether instructions at <paramref name="address"/> come through the cache.</summary>
    protected abstract bool IsCachedCode(uint address);

    public virtual bool IsSlowCode(uint address) => IsCachedCode(address);

    /// <summary>Whether data at <paramref name="address"/> come through the cache.</summary>
    protected abstract bool IsCachedData(uint address);

    /// <summary>The cycles beyond an internal memory's that a load at <paramref name="address"/>, which is not cached,
    /// takes.</summary>
    protected abstract int ReadTime(uint address);

    public abstract int Store(uint address);

    const uint Empty = uint.MaxValue;

    readonly uint[] lines = NewLines(shape);
    readonly byte[] oldest = new byte[shape.Sets];

    // The line on its way: when its first word arrives and how long each next one takes, and when another can begin.
    uint arriving = Empty;
    ulong firstWordAt, nextLineFrom;
    int wordCycles;

    /// <summary>The number of sets, and of lines in each.</summary>
    public int Sets => shape.Sets;

    public int Ways => shape.Ways;

    /// <summary>The address of the line that a way of a set holds, or null.</summary>
    public uint? LineAt(int set, int way) => lines[set * shape.Ways + way] is var line && Empty != line ? line << LineShift : null;

    /// <summary>Called with the address of each line that the cache reads from flash.</summary>
    public Action<uint>? Filled { get; set; }

    static uint[] NewLines(EspCacheShape shape)
    {
        var none = new uint[shape.Sets * shape.Ways];
        Array.Fill(none, Empty);
        return none;
    }

    public int LineSize => 1 << LineShift;

    /// <summary>The cache lost its lines, and nothing is on its way.</summary>
    public void Clear()
    {
        Array.Fill(lines, Empty);
        arriving = Empty;
        nextLineFrom = 0;
        Cleared?.Invoke();
    }

    /// <summary>The cache lost its lines from <paramref name="address"/> on, over <paramref name="size"/> bytes.</summary>
    public void Clear(uint address, uint size)
    {
        uint first = address >> LineShift, last = (address + size - 1) >> LineShift;
        for (int i = 0; lines.Length > i; ++i)
            if (first <= lines[i] && last >= lines[i]) lines[i] = Empty;
        if (first <= arriving && last >= arriving) arriving = Empty;
        Cleared?.Invoke();
    }

    /// <summary>Raised when the cache has lost its lines.</summary>
    public event Action? Cleared;

    int Wait(uint address, ulong now)
    {
        uint line = address >> LineShift;
        if (!Holds(line))
        {
            ulong begins = Math.Max(now, nextLineFrom);
            var (header, word) = FlashCycles();
            arriving = line;
            wordCycles = word;
            firstWordAt = begins + (ulong)(shape.ToCore + header + word);
            nextLineFrom = begins + (ulong)(shape.ToNextLine + header + Words * word);
            Filled?.Invoke(line << LineShift);
        }
        else if (line != arriving) return 0;
        ulong at = firstWordAt + (address >> 2 & Words - 1) * (ulong)wordCycles;
        return at > now ? (int)(at - now) : 0;
    }

    // Uses a line; if the cache did not hold it, it takes the place of the one that came first.
    bool Holds(uint line)
    {
        int set = (int)line & (shape.Sets - 1), first = set * shape.Ways;
        if (0 <= lines.AsSpan(first, shape.Ways).IndexOf(line)) return true;
        lines[first + oldest[set]] = line;
        oldest[set] = (byte)((oldest[set] + 1) & (shape.Ways - 1));
        return false;
    }

    // The core's cycles for the command, address, and dummy clocks of a flash read, and for each word: by SPI0's
    // SPI_MEM_CTRL, _CLOCK, _USER, _USER1, and _USER2.
    (int Header, int Word) FlashCycles()
    {
        var registers = Spi0.Registers;
        uint control = registers.Read(0x08), clock = registers.Read(0x14), user1 = registers.Read(0x1C);
        bool quadAddress = 0 != (control & 1 << 24), dualAddress = 0 != (control & 1 << 23);
        int dataLines = quadAddress || 0 != (control & 1 << 20) ? 4 : dualAddress || 0 != (control & 1 << 14) ? 2 : 1;
        int addressLines = quadAddress ? 4 : dualAddress ? 2 : 1;
        int header = (int)(registers.Read(0x20) >> 28) + 1 + ((int)(user1 >> 26) + 1) / addressLines
            + (0 != (registers.Read(0x18) & 1 << 29) ? (int)(user1 & 0x3F) + 1 : 0);
        // SPI_MEM_CLK_EQU_SYSCLK, or SPI_MEM_CLKCNT_N.
        ulong flashHz = 80_000_000ul / (0 != clock >> 31 ? 1 : (clock >> 16 & 0xFF) + 1), hz = CpuHz;
        return ((int)((ulong)header * hz / flashHz), (int)((ulong)(32 / dataLines) * hz / flashHz));
    }

    public virtual int Fetch(uint address, ulong now, bool jumped, out bool isArriving)
    {
        int wait = Wait(address, now);
        isArriving = address >> LineShift == arriving && nextLineFrom > now;
        return wait;
    }

    /// <summary>How many cycles before a slow read ends the core has its value.</summary>
    protected virtual int ValueBeforeEnd => 0;

    public virtual int Load(uint address, ulong now, out int busy, out int held)
    {
        busy = held = 0;
        if (IsCachedData(address)) return Wait(address, now);
        busy = ReadTime(address);
        return Math.Max(0, busy - ValueBeforeEnd);
    }
}
