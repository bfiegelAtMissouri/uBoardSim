// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF components/soc/esp32s2 (soc.h, ext_mem_defs.h, mmu.h, reg_base.h) and ESP32-S2 Technical
// Reference Manual, chapter "System and Memory".

using System.Buffers.Binary;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.Esp32.Usb;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// The ESP32-S2 memory map: 320 KB of internal SRAM seen as instruction RAM (0x40020000 to 0x4006FFFF) and data RAM
/// (0x3FFB0000 to 0x3FFFFFFF), the 128 KB mask ROM (instruction bus 0x40000000; its upper 64 KB also on the data bus
/// at 0x3FFA0000), the RTC fast memory (data 0x3FF9E000, instruction 0x40070000) and slow memory (0x50000000), the
/// external flash and PSRAM through the 384-entry cache MMU, and the peripherals, which take only 32-bit accesses
/// (the radio's analog blocks also take 8 and 16-bit ones). The MMU has six 4 MB regions of 64 pages of 64 KB, in
/// this order: IRAM0 (0x40000000), IRAM1 (0x40400000), DROM0 (0x3F000000), DRAM0 (0x3FC00000), DRAM1 (0x3F800000),
/// and DPORT (0x3F400000). The cache reaches IRAM0 only from 0x40080000, DRAM0 only below 0x3FF80000, and DPORT only
/// from 0x3F500000; the internal memories and the peripherals are there instead. Cache timing is not modeled.
/// </summary>
public sealed class Esp32S2Bus : IXtensaBus, IUsbDmaMemory
{
    public const int SramSize = 320 * 1024;
    public const uint IramLow = 0x4002_0000, IramHigh = 0x4007_0000;
    public const uint DramLow = 0x3FFB_0000, DramHigh = 0x4000_0000;
    public const uint IromLow = 0x4000_0000, IromHigh = 0x4002_0000;
    public const uint DromLow = 0x3FFA_0000, DromHigh = 0x3FFB_0000;
    public const uint RtcFastDataLow = 0x3FF9_E000, RtcFastDataHigh = 0x3FFA_0000;
    public const uint RtcFastCodeLow = 0x4007_0000, RtcFastCodeHigh = 0x4007_2000;
    public const uint RtcSlowLow = 0x5000_0000, RtcSlowHigh = 0x5000_2000;
    public const uint MmuTable = 0x6180_1000;
    public const int MmuEntries = 384;
    public const uint MmuInvalid = 1u << 14;
    public const uint MmuFlash = 1u << 15;
    public const uint MmuPsram = 1u << 16;
    const int Page = 0x1_0000;

    /// <summary>The bases of the MMU's six regions, in the order of its table.</summary>
    static readonly uint[] RegionBases = [0x4000_0000, 0x4040_0000, 0x3F00_0000, 0x3FC0_0000, 0x3F80_0000, 0x3F40_0000];

    public readonly byte[] Sram = new byte[SramSize];
    public readonly byte[] Irom = new byte[IromHigh - IromLow];
    public readonly byte[] RtcFast = new byte[RtcFastDataHigh - RtcFastDataLow];
    public readonly byte[] RtcSlow = new byte[RtcSlowHigh - RtcSlowLow];
    public readonly byte[] Flash;
    public readonly byte[] Psram;
    public readonly uint[] Mmu = Enumerable.Repeat(MmuInvalid, MmuEntries).ToArray();
    public Esp32S2Peripherals Peripherals { get; private set; }

    /// <summary>Cycles not yet delivered to the peripherals; they see them before any register access.</summary>
    ulong pendingCycles;

    /// <summary>Called for each peripheral register access with the address, the value, and true for a write (for
    /// debugging).</summary>
    public Action<uint, uint, bool>? PeripheralAccess { get; set; }

    /// <summary>Set by a peripheral access: the interrupt lines must be derived again before the next instruction.
    /// </summary>
    public bool InterruptsDirty { get; set; } = true;

    readonly byte[] mac;

    public Esp32S2Bus(int flashSize, int psramSize, byte[] mac)
    {
        Flash = new byte[flashSize];
        Array.Fill(Flash, (byte)0xFF);
        Psram = new byte[psramSize];
        this.mac = mac;
        Peripherals = new Esp32S2Peripherals(mac);
        Peripherals.Spi0.SetFlashSize(flashSize);
        Peripherals.Spi1.SetFlashSize(flashSize);
        ConnectDma();
    }

    /// <summary>Gives the DMA engines of SPI2, SPI3, and I2S0 the memory.</summary>
    void ConnectDma()
    {
        foreach (var spi in Peripherals.Spi)
        {
            spi.ReadMemory = Read8;
            spi.WriteMemory = Write8;
        }
        Peripherals.I2s0.ReadMemory = Read8;
        Peripherals.I2s0.WriteMemory = Write8;
    }

    /// <summary>
    /// A chip reset with reset cause <paramref name="cause"/> (an <see cref="RtcControl"/> Reset value): the
    /// peripherals return to their reset state and the MMU maps nothing; memory keeps its contents. A reset other than
    /// power-on keeps the RTC domain.
    /// </summary>
    public void Reset(uint cause)
    {
        var old = Peripherals;
        // The USB controller is reset in place, so that a host on its cable sees the device disconnect and connect again.
        old.UsbOtg.SetReset(true);
        old.UsbOtg.SetReset(false);
        bool rtcReset = RtcControl.ResetPowerOn == cause || RtcControl.ResetRtcWatchdogRtc == cause;
        if (!rtcReset) old.Rtc.ChipReset(cause);
        Peripherals = new Esp32S2Peripherals(mac, rtcReset ? null : old.Rtc, old.Efuse, old.UsbOtg);
        Peripherals.Gpio.ContinueFrom(old.Gpio, rtcReset);
        Peripherals.Spi0.SetFlashSize(Flash.Length);
        Peripherals.Spi1.SetFlashSize(Flash.Length);
        ConnectDma();
        if (rtcReset) Peripherals.Rtc.Ram.Set(0x38, cause | cause << 6);
        Array.Fill(Mmu, MmuInvalid);
        CodeMapChanged?.Invoke();
        InterruptsDirty = true;
    }

    /// <summary>Adds CPU cycles to device time; the devices receive them at the next register access or flush.</summary>
    public void AddCycles(ulong cycles) => pendingCycles += cycles;

    /// <summary>Delivers the pending cycles to the devices.</summary>
    public void FlushTicks()
    {
        if (0 == pendingCycles) return;
        Peripherals.Tick(pendingCycles);
        pendingCycles = 0;
        InterruptsDirty = true;
        ServiceUsb();
    }

    /// <summary>Runs the USB link and host when they have work.</summary>
    void ServiceUsb()
    {
        if (!Peripherals.UsbOtg.Pending) return;
        Peripherals.UsbOtg.Run(this);
        InterruptsDirty = true;
    }

    /// <summary>Internal SRAM, the only memory the USB controller's DMA reaches here: its offset, or -1.</summary>
    static int SramOffset(uint address, int length)
    {
        uint end = address + (uint)length;
        if (DramLow <= address && DramHigh >= end) return (int)(address - DramLow);
        if (IramLow <= address && IramHigh >= end) return (int)(address - IramLow);
        return -1;
    }

    bool IUsbDmaMemory.Read(uint address, Span<byte> data)
    {
        int offset = SramOffset(address, data.Length);
        if (0 > offset) return false;
        Sram.AsSpan(offset, data.Length).CopyTo(data);
        return true;
    }

    bool IUsbDmaMemory.Write(uint address, ReadOnlySpan<byte> data)
    {
        int offset = SramOffset(address, data.Length);
        if (0 > offset) return false;
        data.CopyTo(Sram.AsSpan(offset));
        return true;
    }

    /// <summary>The MMU region and page of a cached address, or -1.</summary>
    static int MmuEntry(uint address)
    {
        // The cache reaches IRAM0 only from 0x40080000, DRAM0 only below 0x3FF80000, and DPORT only from 0x3F500000:
        // the internal memories and the peripherals are below or above those.
        if ((0x3FF8_0000 <= address && 0x4008_0000 > address) || (0x3F40_0000 <= address && 0x3F50_0000 > address)) return -1;
        for (int region = 0; RegionBases.Length > region; ++region)
        {
            uint offset = address - RegionBases[region];
            if (0x40_0000 > offset) return region * 64 + (int)(offset >> 16);
        }
        return -1;
    }

    /// <summary>The buffer and offset that hold <paramref name="address"/>, or null for an address with no memory.
    /// <paramref name="writable"/> is false for ROM and flash.</summary>
    byte[]? Resolve(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = 0;
        if (DramLow <= address && DramHigh > address)
        {
            offset = (int)(address - DramLow);
            return Sram;
        }
        if (IramLow <= address && IramHigh > address)
        {
            offset = (int)(address - IramLow);
            return Sram;
        }
        if (RtcFastDataLow <= address && RtcFastDataHigh > address)
        {
            offset = (int)(address - RtcFastDataLow);
            return RtcFast;
        }
        if (RtcFastCodeLow <= address && RtcFastCodeHigh > address)
        {
            offset = (int)(address - RtcFastCodeLow);
            return RtcFast;
        }
        if (RtcSlowLow <= address && RtcSlowHigh > address)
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
            offset = (int)(address - DromLow) + 0x1_0000;
            return Irom;
        }
        int entryIndex = MmuEntry(address);
        if (0 > entryIndex) return null;
        uint entry = Mmu[entryIndex];
        if (0 != (entry & MmuInvalid)) return null;
        long physical = (long)(entry & 0x3FFF) * Page + (address & 0xFFFF);
        byte[] memory = 0 != (entry & MmuPsram) ? Psram : Flash;
        if (memory.Length <= physical) return null;
        writable = 0 != (entry & MmuPsram);
        offset = (int)physical;
        return memory;
    }

    /// <summary>Whether <paramref name="address"/> is a peripheral register: PeriBus1 (0x3F400000) and PeriBus2
    /// (0x60000000) reach the same peripherals; EXTMEM and the MMU table are at 0x61800000.</summary>
    static bool IsPeripheral(uint address) =>
        (0x3F40_0000 <= address && 0x3F50_0000 > address) || (0x6000_0000 <= address && 0x600C_0000 > address)
        || (0x6180_0000 <= address && 0x6180_2000 > address);

    /// <summary>The radio's analog blocks FE2, FE, NRX, and BB, whose registers are 8 bits wide.</summary>
    static bool IsNarrowRadio(uint address) =>
        IsPeripheral(address) && (address & 0xF_F000) >> 12 is 0x05 or 0x06 or 0x1C or 0x1D && 0x6180_0000 > address;

    uint PeripheralRead(uint address)
    {
        if (MmuTable <= address && MmuTable + MmuEntries * 4 > address) return Mmu[(address - MmuTable) >> 2];
        FlushTicks();
        InterruptsDirty = true;
        uint value = Peripherals.Read32(address);
        PeripheralAccess?.Invoke(address, value, false);
        return value;
    }

    void PeripheralWrite(uint address, uint value)
    {
        if (MmuTable <= address && MmuTable + MmuEntries * 4 > address)
        {
            Mmu[(address - MmuTable) >> 2] = value & 0x1FFFF;
            CodeMapChanged?.Invoke();
            return;
        }
        FlushTicks();
        PeripheralAccess?.Invoke(address, value, true);
        Peripherals.Write32(address, value);
        InterruptsDirty = true;
        if (Peripherals.SpiExecutePending)
        {
            Peripherals.SpiExecutePending = false;
            Peripherals.Spi1.Execute(Flash, Psram);
        }
        ServiceUsb();
    }

    public byte Read8(uint address)
    {
        if (IsNarrowRadio(address)) return (byte)(PeripheralRead(address & ~3u) >> (int)(8 * (address & 3)));
        if (IsPeripheral(address)) throw new XtensaBusException(address);
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        return memory[offset];
    }

    public ushort Read16(uint address)
    {
        if (IsNarrowRadio(address) && 0 == (address & 1)) return (ushort)(PeripheralRead(address & ~3u) >> (int)(8 * (address & 2)));
        if (IsPeripheral(address)) throw new XtensaBusException(address);
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        if (memory.Length - 2 >= offset && 0xFFFE >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(offset));
        return (ushort)(Read8(address) | Read8(address + 1) << 8);
    }

    public uint Read32(uint address)
    {
        if (IsPeripheral(address))
        {
            if (0 != (address & 3)) throw new XtensaBusException(address);
            return PeripheralRead(address);
        }
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new XtensaBusException(address);
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(offset));
        return (uint)(Read8(address) | Read8(address + 1) << 8 | Read8(address + 2) << 16 | Read8(address + 3) << 24);
    }

    public void Write8(uint address, byte value)
    {
        if (IsNarrowRadio(address))
        {
            uint word = address & ~3u;
            int shift = (int)(8 * (address & 3));
            PeripheralWrite(word, (PeripheralRead(word) & ~(0xFFu << shift)) | ((uint)value << shift));
            return;
        }
        if (IsPeripheral(address)) throw new XtensaBusException(address, true);
        byte[]? memory = Resolve(address, out int offset, out bool writable);
        if (null == memory || !writable) throw new XtensaBusException(address, true);
        memory[offset] = value;
    }

    public void Write16(uint address, ushort value)
    {
        if (IsNarrowRadio(address) && 0 == (address & 1))
        {
            uint word = address & ~3u;
            int shift = (int)(8 * (address & 2));
            PeripheralWrite(word, (PeripheralRead(word) & ~(0xFFFFu << shift)) | ((uint)value << shift));
            return;
        }
        if (IsPeripheral(address)) throw new XtensaBusException(address, true);
        Write8(address, (byte)value);
        Write8(address + 1, (byte)(value >> 8));
    }

    public void Write32(uint address, uint value)
    {
        if (IsPeripheral(address))
        {
            if (0 != (address & 3)) throw new XtensaBusException(address, true);
            PeripheralWrite(address, value);
            return;
        }
        byte[]? memory = Resolve(address, out int offset, out bool writable);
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

    /// <summary>Raised when the cache MMU changes, so the core drops the code regions it fetches from.</summary>
    public event Action? CodeMapChanged;

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        memory = Sram;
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
        if (0 <= MmuEntry(address) && 0x4000_0000 <= address)
        {
            // One MMU page.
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
