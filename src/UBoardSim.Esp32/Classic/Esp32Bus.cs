// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32/src/bus.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using System.Buffers.Binary;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's memory map (ESP-IDF soc/esp32/include/soc/soc.h): internal data RAM (0x3FFAE000 to 0x3FFFFFFF,
/// with the bytes just below it that the rev 3 ROM's ELF file fills), instruction RAM (0x40080000 to 0x400BFFFF), the
/// instruction cache's memory (0x40070000 to 0x4007FFFF), the mask ROM (instruction bus 0x40000000, data bus
/// 0x3FF90000), the RTC fast memory (0x3FF80000, and 0x400C0000 for instructions) and slow memory (0x50000000), the
/// external flash through the PRO CPU's cache MMU (data bus 0x3F400000 to 0x3F7FFFFF, instruction bus 0x400D0000 to
/// 0x403FFFFF, 64 KB pages, the table at 0x3FF10000), and the peripherals (0x3FF00000 to 0x3FF7FFFF, also reached
/// at 0x60000000 to 0x6003FFFF for 0x3FF40000 on), which take 8-, 16-, and 32-bit accesses. Cache timing is not
/// modeled; the APP CPU's MMU table is kept but both CPUs read flash through the PRO CPU's.
/// </summary>
public sealed class Esp32Bus : IXtensaBus
{
    public const uint DramLow = 0x3FFA_E000, DramHigh = 0x4000_0000;
    /// <summary>The rev 3 ROM's ELF file holds data just below the documented data RAM.</summary>
    public const uint RomDramLow = 0x3FFA_DAFC;
    public const uint IramLow = 0x4008_0000, IramHigh = 0x400C_0000;
    public const uint CacheRamLow = 0x4007_0000, CacheRamHigh = 0x4008_0000;
    public const uint IromLow = 0x4000_0000, IromHigh = 0x4007_0000;
    public const uint DromLow = 0x3FF9_0000, DromHigh = 0x3FFA_0000;
    public const uint RtcFastData = 0x3FF8_0000, RtcFastCode = 0x400C_0000;
    public const uint RtcSlowLow = 0x5000_0000;
    public const uint DbusLow = 0x3F40_0000, DbusHigh = 0x3F80_0000;
    public const uint IbusLow = 0x400D_0000, IbusHigh = 0x4040_0000;
    public const uint MmuPro = 0x3FF1_0000, MmuApp = 0x3FF1_2000;
    public const uint MmuInvalid = 1u << 8;
    const int Page = 0x1_0000;

    public readonly byte[] Dram = new byte[DramHigh - RomDramLow];
    public readonly byte[] Iram = new byte[IramHigh - IramLow];
    public readonly byte[] CacheRam = new byte[CacheRamHigh - CacheRamLow];
    public readonly byte[] Irom = new byte[IromHigh - IromLow];
    public readonly byte[] Drom = new byte[DromHigh - DromLow];
    public readonly byte[] RtcFast = new byte[0x2000];
    public readonly byte[] RtcSlow = new byte[0x2000];
    public readonly byte[] Flash;
    public readonly uint[][] Mmu = [new uint[2048], new uint[2048]];
    public Esp32Peripherals Peripherals { get; private set; }

    ulong pendingCycles;
    readonly byte[] mac;

    /// <summary>The MAC address in eFuse.</summary>
    public byte[] Mac => [.. mac];

    /// <summary>Called for each peripheral register access with the address, the value, and true for a write (for
    /// debugging).</summary>
    public Action<uint, uint, bool>? PeripheralAccess { get; set; }

    /// <summary>Set by a peripheral access: the interrupt lines must be derived again before the next instruction.
    /// </summary>
    public bool InterruptsDirty { get; set; } = true;

    /// <summary>Raised when the cache MMU or the flash changes, so the cores drop the code they decoded.</summary>
    public event Action? CodeMapChanged;

    public Esp32Bus(int flashSize, byte[] mac)
    {
        Flash = new byte[flashSize];
        Array.Fill(Flash, (byte)0xFF);
        this.mac = mac;
        foreach (var table in Mmu) Array.Fill(table, MmuInvalid);
        Peripherals = new Esp32Peripherals(mac, flashSize);
        ConnectDma();
    }

    /// <summary>Gives the SPI controllers' and I2S0's DMA engines the memory.</summary>
    void ConnectDma()
    {
        foreach (var spi in Peripherals.Spi)
        {
            spi.ReadMemory = Read8;
            spi.WriteMemory = Write8;
        }
        Peripherals.I2s0.ReadMemory = Read8;
        Peripherals.I2s0.WriteMemory = Write8;
        Peripherals.Rtc.FastMemory = RtcFast;
    }

    /// <summary>A core reset or a system reset (TRM section 7.1.1) with its cause: the peripherals return to their reset
    /// state and the MMU maps nothing. A system reset (power-on, brown-out, or the RTC watchdog's) resets the RTC domain
    /// too and samples the strapping pins. Memory keeps its contents but through a power-on and a deep sleep.</summary>
    public void Reset(uint cause)
    {
        var old = Peripherals;
        bool wholeChip = cause is PowerOn or 15 or 16;
        if (cause is PowerOn or DeepSleep) LoseSram();
        if (PowerOn == cause || old.Rtc.FastMemoryOffInSleep && DeepSleep == cause) Lose(RtcFast);
        if (PowerOn == cause || old.Rtc.SlowMemoryOffInSleep && DeepSleep == cause) Lose(RtcSlow);
        Peripherals = new Esp32Peripherals(mac, Flash.Length, wholeChip ? null : old.Rtc, old.Efuse);
        Peripherals.Rtc.SetResetCause(cause);
        Peripherals.Rtc.ReleaseStalls();
        Peripherals.Gpio.ContinueFrom(old.Gpio, wholeChip);
        ConnectDma();
        foreach (var table in Mmu) Array.Fill(table, MmuInvalid);
        CodeMapChanged?.Invoke();
        InterruptsDirty = true;
    }

    const uint PowerOn = 1, DeepSleep = 5;

    /// <summary>Contents after the power was off, which a program cannot count on: random, but the same in every run.
    /// </summary>
    static void Lose(byte[] memory) => new Random(memory.Length).NextBytes(memory);

    /// <summary>The internal SRAM's power was off, as before a power-on and during a deep sleep (TRM section 9.3.9).
    /// </summary>
    internal void LoseSram()
    {
        Lose(Dram);
        Lose(Iram);
        Lose(CacheRam);
    }

    public void AddCycles(ulong cycles) => pendingCycles += cycles;

    public void FlushTicks()
    {
        if (0 == pendingCycles) return;
        Peripherals.Tick(pendingCycles);
        pendingCycles = 0;
        InterruptsDirty = true;
    }

    /// <summary>The flash offset the PRO CPU's MMU maps <paramref name="address"/> to, or -1.</summary>
    public long FlashOffset(uint address)
    {
        int slot;
        if (DbusLow <= address && DbusHigh > address) slot = (int)((address - DbusLow) >> 16);
        else if (IbusLow <= address && IbusHigh > address) slot = 64 + (int)((address - 0x4000_0000) >> 16);
        else return -1;
        uint entry = Mmu[0][slot];
        if (0 != (entry & MmuInvalid)) return -1;
        long offset = (long)(entry & 0xFF) * Page + (address & 0xFFFF);
        return Flash.Length > offset ? offset : -1;
    }

    byte[]? Resolve(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = 0;
        if (RomDramLow <= address && DramHigh > address)
        {
            offset = (int)(address - RomDramLow);
            return Dram;
        }
        if (IramLow <= address && IramHigh > address)
        {
            offset = (int)(address - IramLow);
            return Iram;
        }
        if (CacheRamLow <= address && CacheRamHigh > address)
        {
            offset = (int)(address - CacheRamLow);
            return CacheRam;
        }
        if (RtcFastData <= address && RtcFastData + 0x2000 > address)
        {
            offset = (int)(address - RtcFastData);
            return RtcFast;
        }
        if (RtcFastCode <= address && RtcFastCode + 0x2000 > address)
        {
            offset = (int)(address - RtcFastCode);
            return RtcFast;
        }
        if (RtcSlowLow <= address && RtcSlowLow + 0x2000 > address)
        {
            offset = (int)(address - RtcSlowLow);
            return RtcSlow;
        }
        writable = false;
        if (IromLow <= address && IromHigh > address)
        {
            offset = (int)(address - IromLow);
            return Irom;
        }
        if (DromLow <= address && DromHigh > address)
        {
            offset = (int)(address - DromLow);
            return Drom;
        }
        long flash = FlashOffset(address);
        if (0 > flash) return null;
        offset = (int)flash;
        return Flash;
    }

    /// <summary>The peripheral register address for <paramref name="address"/>, or 0 for memory. The AHB window at
    /// 0x60000000 reaches the APB blocks at 0x3FF40000 on.</summary>
    static uint PeripheralAddress(uint address)
    {
        if (Esp32Peripherals.Base <= address && Esp32Peripherals.End > address) return address;
        if (0x6000_0000 <= address && 0x6004_0000 > address) return address - 0x6000_0000 + 0x3FF4_0000;
        return 0;
    }

    static int MmuSlot(uint address, out int cpu)
    {
        cpu = MmuApp <= address ? 1 : 0;
        uint base_ = 0 == cpu ? MmuPro : MmuApp;
        return base_ <= address && base_ + 0x2000 > address ? (int)((address - base_) >> 2) : -1;
    }

    uint PeripheralRead(uint address)
    {
        if (0 <= MmuSlot(address, out int cpu)) return Mmu[cpu][MmuSlot(address, out _)];
        FlushTicks();
        InterruptsDirty = true;
        uint value = Peripherals.Read32(address);
        PeripheralAccess?.Invoke(address, value, false);
        return value;
    }

    void PeripheralWrite(uint address, uint value)
    {
        int slot = MmuSlot(address, out int cpu);
        if (0 <= slot)
        {
            Mmu[cpu][slot] = value & 0x1FF;
            if (0 == cpu) CodeMapChanged?.Invoke();
            return;
        }
        FlushTicks();
        PeripheralAccess?.Invoke(address, value, true);
        Peripherals.Write32(address, value);
        InterruptsDirty = true;
        if (Peripherals.SpiExecutePending)
        {
            Peripherals.SpiExecutePending = false;
            if (Peripherals.Spi1.Execute(Flash)) CodeMapChanged?.Invoke();
        }
    }

    /// <summary>A byte or halfword store merges into the register; the UART FIFOs, which a read would pop, merge into
    /// 0.</summary>
    void PeripheralWriteNarrow(uint register, uint address, uint value, int bytes)
    {
        int shift = (int)(8 * (address & 3));
        uint mask = (1 == bytes ? 0xFFu : 0xFFFFu) << shift;
        uint old = Esp32Peripherals.IsUartFifo(register) ? 0 : PeripheralRead(register);
        PeripheralWrite(register, (old & ~mask) | ((value << shift) & mask));
    }

    public byte Read8(uint address)
    {
        uint register = PeripheralAddress(address);
        if (0 != register) return (byte)(PeripheralRead(register & ~3u) >> (int)(8 * (address & 3)));
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        return memory[offset];
    }

    public ushort Read16(uint address)
    {
        uint register = PeripheralAddress(address);
        if (0 != register) return (ushort)(PeripheralRead(register & ~3u) >> (int)(8 * (address & 2)));
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        if (memory.Length - 2 >= offset && 0xFFFE >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(offset));
        return (ushort)(Read8(address) | Read8(address + 1) << 8);
    }

    public uint Read32(uint address)
    {
        uint register = PeripheralAddress(address);
        if (0 != register) return PeripheralRead(register & ~3u);
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(offset));
        return (uint)(Read8(address) | Read8(address + 1) << 8 | Read8(address + 2) << 16 | Read8(address + 3) << 24);
    }

    public void Write8(uint address, byte value)
    {
        uint register = PeripheralAddress(address);
        if (0 != register)
        {
            PeripheralWriteNarrow(register & ~3u, address, value, 1);
            return;
        }
        byte[] memory = Resolve(address, out int offset, out bool writable);
        if (null == memory || !writable) throw new XtensaBusException(address, true);
        memory[offset] = value;
    }

    public void Write16(uint address, ushort value)
    {
        uint register = PeripheralAddress(address);
        if (0 != register)
        {
            PeripheralWriteNarrow(register & ~3u, address, value, 2);
            return;
        }
        Write8(address, (byte)value);
        Write8(address + 1, (byte)(value >> 8));
    }

    public void Write32(uint address, uint value)
    {
        uint register = PeripheralAddress(address);
        if (0 != register)
        {
            PeripheralWrite(register & ~3u, value);
            return;
        }
        byte[] memory = Resolve(address, out int offset, out bool writable);
        if (null == memory || !writable) throw new XtensaBusException(address, true);
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(offset), value);
            return;
        }
        for (int i = 0; 4 > i; ++i) Write8(address + (uint)i, (byte)(value >> (8 * i)));
    }

    public uint Fetch(uint address)
    {
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(offset));
        uint word = 0;
        for (int i = 0; 4 > i; ++i)
        {
            byte[]? m = Resolve(address + (uint)i, out int o, out _);
            if (null != m) word |= (uint)m[o] << (8 * i);
        }
        return word;
    }

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        memory = Iram;
        offset = 0;
        start = end = 0;
        if (IramLow <= address && IramHigh > address)
        {
            (start, end) = (IramLow, IramHigh);
            return true;
        }
        if (IromLow <= address && IromHigh > address)
        {
            (memory, start, end) = (Irom, IromLow, IromHigh);
            return true;
        }
        if (IbusLow <= address && IbusHigh > address)
        {
            start = address & ~(uint)(Page - 1);
            byte[]? mapped = Resolve(start, out offset, out _);
            if (null == mapped || mapped.Length < offset + Page) return false;
            (memory, end) = (mapped, start + Page);
            return true;
        }
        return false;
    }

    /// <summary>Writes bytes the way a loader does, ignoring read-only protection. Returns false if an address has no
    /// memory.</summary>
    public bool Load(uint address, ReadOnlySpan<byte> data)
    {
        for (int i = 0; data.Length > i; ++i)
        {
            byte[]? memory = Resolve(address + (uint)i, out int offset, out _);
            if (null == memory) return false;
            memory[offset] = data[i];
        }
        return true;
    }
}
