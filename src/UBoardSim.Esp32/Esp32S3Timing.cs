// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Numerics;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// The cycles that an ESP32-S3's caches and peripheral bus make its cores wait, as measured on a Feather ESP32-S3 TFT, whose
/// flash and PSRAM have four data lines at 80 MHz (tools/measurements/s3_cycles). Both cores share the caches. A cache here
/// knows which lines it holds, not their bytes, which the cores read from the flash and the PSRAM.
/// </summary>
public sealed class Esp32S3Timing(Esp32S3Bus bus) : IXtensaTiming
{
    // The 240 MHz cycles that a miss takes beyond its bytes' (6 each: two clocks of 80 MHz).
    const int FlashFetch = 92, FlashNext = 52, FlashElsewhere = 110, PsramNext = 39, PsramElsewhere = 76, WriteBack = 236, CyclesPerByte = 6;

    // A set-associative cache's lines, by set and way.
    sealed class Cache
    {
        const uint Empty = uint.MaxValue;
        uint[] lines = [];
        bool[] written = [];
        byte[] oldest = [];
        int ways = 8, sets, lineShift = 5;

        public int LineSize { get; private set; } = 32;

        /// <summary>Counts the lines that left the cache.</summary>
        public int Changes { get; private set; }

        public void SetUp(int size, int wayCount, int lineSize)
        {
            (ways, LineSize, sets) = (wayCount, lineSize, size / wayCount / lineSize);
            lineShift = BitOperations.Log2((uint)lineSize);
            lines = new uint[sets * ways];
            written = new bool[sets * ways];
            oldest = new byte[sets];
            Clear();
        }

        public void Clear()
        {
            ++Changes;
            Array.Fill(lines, Empty);
            Array.Clear(written);
        }

        public void CleanAll() => Array.Clear(written);

        /// <summary>Uses a line; true if the cache held it. If not, it takes the place of the line that came first, and
        /// <paramref name="writesBack"/> tells whether that one has to be written back.</summary>
        public bool Use(uint address, bool write, out bool writesBack)
        {
            // The number of sets is a power of 2.
            uint line = address >> lineShift;
            int set = (int)line & (sets - 1), first = set * ways;
            writesBack = false;
            for (int way = first; first + ways > way; ++way)
            {
                if (line != lines[way]) continue;
                written[way] |= write;
                return true;
            }
            int taken = first + oldest[set];
            oldest[set] = (byte)((oldest[set] + 1) & (ways - 1));
            ++Changes;
            writesBack = written[taken];
            (lines[taken], written[taken]) = (line, write);
            return false;
        }
    }

    readonly Cache code = new(), data = new();
    uint lastMiss;
    bool longWrite;

    /// <summary>The caches lost their lines or changed their size.</summary>
    public event Action? Changed;

    /// <summary>Follows the present peripherals' cache controller.</summary>
    internal void Connect()
    {
        bus.Peripherals.Extmem.CacheControlled = CacheControlled;
        SetUp();
    }

    void SetUp()
    {
        uint dataControl = bus.Peripherals.Extmem.Ram.Read(0), codeControl = bus.Peripherals.Extmem.Ram.Read(0x60);
        // DCACHE_SIZE_MODE and DCACHE_BLOCKSIZE_MODE; ICACHE_WAY_MODE, ICACHE_SIZE_MODE, and ICACHE_BLOCKSIZE_MODE.
        data.SetUp(0 == (dataControl & 4) ? 0x8000 : 0x1_0000, 8, 16 << (int)Math.Min(2, (dataControl >> 3) & 3));
        code.SetUp(0 == (codeControl & 4) ? 0x4000 : 0x8000, 0 == (codeControl & 2) ? 4 : 8, 0 == (codeControl & 8) ? 16 : 32);
        dataSetUp = dataControl & 0x1C;
        codeSetUp = codeControl & 0xE;
        Changed?.Invoke();
    }

    uint dataSetUp, codeSetUp;

    void CacheControlled(uint offset)
    {
        uint value = bus.Peripherals.Extmem.Ram.Read(offset);
        switch (offset)
        {
            case 0 when dataSetUp != (value & 0x1C):
            case 0x60 when codeSetUp != (value & 0xE):
                SetUp();
                return;
            case 0x28:
                if (0 != (value & 1)) data.Clear(); // DCACHE_INVALIDATE_ENA
                else data.CleanAll();
                break;
            case 0x88:
                code.Clear();
                break;
            default: return;
        }
        Changed?.Invoke();
    }

    public int CodeCacheChanges => code.Changes;

    public int LineSize => Math.Min(code.LineSize, data.LineSize);

    static bool IsCode(uint address) => Esp32S3Bus.IbusLow <= address && Esp32S3Bus.IbusHigh > address;

    public bool IsCached(uint address) => IsCode(address) || (Esp32S3Bus.DbusLow <= address && Esp32S3Bus.DbusHigh > address);

    // The memories run at their own clock: a slower core waits fewer cycles.
    int CoreCycles(int cycles)
    {
        ulong hz = bus.Peripherals.System.CpuHz;
        return Esp32S3Peripherals.CpuHz == hz ? cycles : (int)((ulong)cycles * hz / Esp32S3Peripherals.CpuHz);
    }

    public int FetchLine(uint address)
    {
        if (code.Use(address, false, out _)) return 0;
        return CoreCycles((IsPsram(address) ? PsramNext : FlashFetch) + CyclesPerByte * code.LineSize);
    }

    bool IsPsram(uint address) => 0 != (bus.Mmu[(address & 0x1FF_FFFF) >> 16] & Esp32S3Bus.MmuPsram);

    public int DataLine(uint address, bool write)
    {
        if (IsCode(address)) return FetchLine(address);
        if (data.Use(address, write, out bool writesBack)) return 0;
        uint line = address / (uint)data.LineSize;
        bool next = lastMiss + 1 == line;
        lastMiss = line;
        int start = IsPsram(address) ? next ? PsramNext : PsramElsewhere : next ? FlashNext : FlashElsewhere;
        return CoreCycles(start + CyclesPerByte * data.LineSize + (writesBack ? WriteBack : 0));
    }

    public int SlowRead(uint address)
    {
        if (IsCached(address)) return bus.IsRefused(address) ? 0 : DataLine(address, false);
        if (Esp32S3Bus.IramLow <= address && Esp32S3Bus.IramHigh > address) return 5;
        if (Esp32S3Bus.RtcFastLow <= address && Esp32S3Bus.RtcFastHigh > address) return 8;
        if (IsRtc(address)) return 80;
        return IsNear(address) ? 8 : Esp32S3Peripherals.Base <= address ? 14 : 0;
    }

    public int SlowWrite(uint address, out int busy)
    {
        busy = 0;
        if (IsCached(address)) return bus.IsRefused(address) ? 0 : DataLine(address, true);
        if (Esp32S3Peripherals.Base > address && !IsRtc(address)) return 0;
        // 10.5 cycles.
        busy = 10 + (longWrite ? 1 : 0);
        longWrite = !longWrite;
        return 0;
    }

    // RTC_CNTL, RTC_IO, and SENS, and the RTC slow memory, run on the RTC's fast clock.
    static bool IsRtc(uint address) =>
        (Esp32S3Peripherals.Base + 0x8000 <= address && Esp32S3Peripherals.Base + 0x9000 > address)
        || (Esp32S3Bus.RtcSlowLow <= address && Esp32S3Bus.RtcSlowHigh > address);

    // SYSTEM and the blocks beside it are on the cores' own bus, not behind the APB bridge.
    static bool IsNear(uint address) => 0x600C_0000 <= address && Esp32S3Peripherals.End > address;
}
