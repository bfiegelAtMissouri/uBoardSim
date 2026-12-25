// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 3 (System and Memory): Tables 3.3-1 to 3.3-3
// and section 3.3.3 (external memory and the MMU); ESP-IDF components/soc/esp32c3 (soc.h, ext_mem_defs.h, mmu.h).
// Also ported in part from esp32sim (esp32c3/src/bus.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

using System.Buffers.Binary;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;
using static UBoardSim.Esp32.C3.Esp32C3MemoryMap;

namespace UBoardSim.Esp32.C3;

/// <summary>
/// The ESP32-C3 memory map (<see cref="Esp32C3MemoryMap"/>): 400 KB of internal SRAM, of which SRAM0 (16 KB) is on
/// the instruction bus only (0x4037C000) and SRAM1 (384 KB) on both (instruction bus 0x40380000, data bus 0x3FC80000);
/// the 384 KB mask ROM on the instruction bus (0x40000000), whose upper 128 KB (ROM1) the data bus also sees
/// (0x3FF00000); the 8 KB RTC FAST memory (0x50000000); the external flash through the cache on the data bus
/// (0x3C000000, read-only) and the instruction bus (0x42000000), 8 MB each; and the peripherals. One MMU table of 128
/// entries at 0x600C5000 serves both cache buses: bits 12 to 22 of an address select the entry, whatever the bus, and
/// an entry holds a 64 KB flash page in bits 0 to 7, with bit 8 set when it maps nothing (ESP-IDF's SOC_MMU_INVALID).
/// The software keeps the two buses' pages apart. The chip has no PSRAM. The Permission Control
/// module is not modeled.
/// <para>
/// The peripherals take 8, 16, and 32-bit accesses: a narrow read returns its part of the register, and a narrow write
/// merges into the register's value (except at the UART FIFO registers, whose reads take a received byte: there the
/// written byte goes out as written). How the hardware handles narrow peripheral accesses is not verified.
/// </para>
/// </summary>
public sealed class Esp32C3Bus : IRiscVBus
{
    public const int SramSize = 400 * 1024;

    /// <summary>The offset of SRAM1 in <see cref="Sram"/>: SRAM0 comes first.</summary>
    const int Sram1Offset = (int)InternalSram0Size;

    public const uint IramLow = InternalSram0, IramHigh = InternalSram1Instruction + InternalSram1Size;
    public const uint DramLow = InternalSram1Data, DramHigh = InternalSram1Data + InternalSram1Size;
    public const uint IromLow = InternalRom0, IromHigh = InternalRom1Instruction + InternalRom1Size;
    public const uint DromLow = InternalRom1Data, DromHigh = InternalRom1Data + InternalRom1Size;
    public const uint RtcFastLow = RtcFastMemory, RtcFastHigh = RtcFastMemory + RtcFastMemorySize;
    public const uint DbusLow = CacheData, DbusHigh = CacheData + CacheSize;
    public const uint IbusLow = CacheInstruction, IbusHigh = CacheInstruction + CacheSize;
    public const uint MmuTable = 0x600C_5000;
    public const int MmuEntries = 128;
    public const uint MmuInvalid = 1u << 8;
    const int Page = (int)MmuPageSize;

    public readonly byte[] Sram = new byte[SramSize];
    public readonly byte[] Irom = new byte[IromHigh - IromLow];
    public readonly byte[] RtcFast = new byte[RtcFastMemorySize];
    public readonly byte[] Flash;
    public readonly uint[] Mmu = Enumerable.Repeat(MmuInvalid, MmuEntries).ToArray();
    public Esp32C3Peripherals Peripherals { get; private set; }

    /// <summary>Reference ticks not yet delivered to the peripherals; they see them before any register access.
    /// </summary>
    ulong pendingTicks;

    /// <summary>Called for each peripheral register access with the address, the value, and true for a write (for
    /// debugging).</summary>
    public Action<uint, uint, bool>? PeripheralAccess { get; set; }

    /// <summary>Set by a peripheral access: the interrupt lines must be derived again before the next instruction.
    /// </summary>
    public bool InterruptsDirty { get; set; } = true;

    readonly byte[] mac;

    /// <summary>The MAC address in eFuse.</summary>
    public byte[] Mac => [.. mac];

    public Esp32C3Bus(int flashSize, byte[] mac)
    {
        Flash = new byte[flashSize];
        Array.Fill(Flash, (byte)0xFF);
        this.mac = mac;
        Peripherals = new Esp32C3Peripherals(mac);
        Peripherals.System.RtcMemory = RtcFast;
        GdmaTransfers.Connect(Peripherals.Adc.Stream, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.I2s, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.GdmaClients, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.Spi2, Peripherals.Gdma, this);
        Peripherals.Spi0.SetFlashSize(flashSize);
        Peripherals.Spi1.SetFlashSize(flashSize);
    }

    /// <summary>
    /// A chip reset with reset cause <paramref name="cause"/> (an
    /// <see cref="UBoardSim.Esp32.Peripherals.RtcControl"/> Reset value): the peripherals return to their reset state
    /// and the MMU maps nothing; memory keeps its contents. A reset other than power-on (or an RTC watchdog's RTC
    /// reset) keeps the RTC domain: its registers, memory, and time. A deep sleep loses the SRAM. The eFuses are kept.
    /// </summary>
    public void Reset(uint cause)
    {
        var old = Peripherals;
        bool rtcReset = UBoardSim.Esp32.Peripherals.RtcControl.ResetPowerOn == cause
            || UBoardSim.Esp32.Peripherals.RtcControl.ResetRtcWatchdogRtc == cause;
        if (!rtcReset) old.Rtc.ChipReset(cause);
        Peripherals = new Esp32C3Peripherals(mac, rtcReset ? null : old.Rtc, old.Efuse);
        Peripherals.System.RtcMemory = RtcFast;
        GdmaTransfers.Connect(Peripherals.Adc.Stream, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.I2s, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.GdmaClients, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.Spi2, Peripherals.Gdma, this);
        Peripherals.Gpio.ContinueFrom(old.Gpio, rtcReset);
        Peripherals.Spi0.SetFlashSize(Flash.Length);
        Peripherals.Spi1.SetFlashSize(Flash.Length);
        if (rtcReset) Peripherals.Rtc.ChipReset(cause);
        if (UBoardSim.Esp32.Peripherals.RtcControl.ResetDeepSleep == cause) new Random(SramSize).NextBytes(Sram);
        Array.Fill(Mmu, MmuInvalid);
        CodeMapChanged?.Invoke();
        InterruptsDirty = true;
    }

    /// <summary>
    /// A CPU reset: the core alone starts again, and the peripherals go on as they are.
    /// </summary>
    public void ResetCore(uint cause)
    {
        Peripherals.Rtc.ChipReset(cause);
        Peripherals.UnlockPermissions();
        InterruptsDirty = true;
    }

    /// <summary>Adds reference ticks to device time; the devices receive them at the next register access or flush.
    /// </summary>
    public void AddTicks(ulong ticks) => pendingTicks += ticks;

    /// <summary>Brings the bus the ticks of the turn under way (<see cref="AddTicks"/>), up to the instruction that runs.</summary>
    public Action? CatchUp { get; set; }

    /// <summary>Delivers the pending ticks to the devices.</summary>
    public void FlushTicks()
    {
        CatchUp?.Invoke();
        if (0 == pendingTicks) return;
        Peripherals.Tick(pendingTicks);
        pendingTicks = 0;
        InterruptsDirty = true;
        // A transaction that ended has data for the DMA controller to store before its interrupt is taken.
        if (null != Peripherals.Spi2.DmaRx) GdmaTransfers.Service(Peripherals.Gdma, Peripherals.GdmaClients, this);
    }

    /// <summary>The flash offset an MMU-mapped address reaches, or -1.</summary>
    long FlashOffset(uint address)
    {
        uint entry = Mmu[(address & (CacheSize - 1)) >> 16];
        if (0 != (entry & MmuInvalid)) return -1;
        long physical = (long)(entry & 0xFF) * Page + (address & 0xFFFF);
        return Flash.Length > physical ? physical : -1;
    }

    /// <summary>The buffer and offset that hold <paramref name="address"/>, or null for an address with no memory.
    /// <paramref name="writable"/> is false for ROM and flash.</summary>
    byte[]? Resolve(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = 0;
        if (DramLow <= address && DramHigh > address)
        {
            offset = (int)(address - DramLow) + Sram1Offset;
            return Sram;
        }
        if (IramLow <= address && IramHigh > address)
        {
            offset = (int)(address - IramLow);
            return Sram;
        }
        if (RtcFastLow <= address && RtcFastHigh > address)
        {
            offset = (int)(address - RtcFastLow);
            return RtcFast;
        }
        writable = false;
        if (IromLow <= address && IromHigh > address)
        {
            offset = (int)(address - IromLow);
            return Irom;
        }
        if (DromLow <= address && DromHigh > address)
        {
            offset = (int)(address - DromLow + (InternalRom1Instruction - InternalRom0));
            return Irom;
        }
        if ((DbusLow <= address && DbusHigh > address) || (IbusLow <= address && IbusHigh > address))
        {
            long physical = FlashOffset(address);
            if (0 > physical) return null;
            offset = (int)physical;
            return Flash;
        }
        return null;
    }

    static bool IsPeripheral(uint address) => Esp32C3Peripherals.Base <= address && Esp32C3Peripherals.End > address;

    static bool IsUartFifo(uint address) => 0x6000_0000 == address || 0x6001_0000 == address;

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
            Mmu[(address - MmuTable) >> 2] = value & 0x1FF;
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
            Peripherals.Spi1.Execute(Flash, []);
        }
        GdmaTransfers.Service(Peripherals.Gdma, Peripherals.GdmaClients, this);
    }

    /// <summary>A narrow write to a peripheral register: dropped, as a XIAO ESP32C3 dropped byte and halfword writes to
    /// RTC_CNTL_STORE0 (tools/measurements/c3_audit; taken for every peripheral), except at a UART FIFO, which takes
    /// the byte (unverified).</summary>
    void PeripheralWriteNarrow(uint address, uint value, uint mask)
    {
        uint word = address & ~3u;
        if (IsUartFifo(word)) PeripheralWrite(word, value & mask);
    }

    public byte Read8(uint address)
    {
        if (IsPeripheral(address)) return (byte)(PeripheralRead(address & ~3u) >> (int)(8 * (address & 3)));
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new RiscVBusException(address);
        return memory[offset];
    }

    public ushort Read16(uint address)
    {
        if (IsPeripheral(address)) return (ushort)(PeripheralRead(address & ~3u) >> (int)(8 * (address & 2)));
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new RiscVBusException(address);
        if (memory.Length - 2 >= offset && 0xFFFE >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(offset));
        return (ushort)(Read8(address) | Read8(address + 1) << 8);
    }

    public uint Read32(uint address)
    {
        if (IsPeripheral(address)) return PeripheralRead(address & ~3u);
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new RiscVBusException(address);
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(offset));
        return (uint)(Read8(address) | Read8(address + 1) << 8 | Read8(address + 2) << 16 | Read8(address + 3) << 24);
    }

    public void Write8(uint address, byte value)
    {
        if (IsPeripheral(address))
        {
            PeripheralWriteNarrow(address, value, 0xFF);
            return;
        }
        byte[]? memory = Resolve(address, out int offset, out bool writable);
        if (null == memory || !writable) throw new RiscVBusException(address, true);
        memory[offset] = value;
    }

    public void Write16(uint address, ushort value)
    {
        if (IsPeripheral(address))
        {
            PeripheralWriteNarrow(address, value, 0xFFFF);
            return;
        }
        Write8(address, (byte)value);
        Write8(address + 1, (byte)(value >> 8));
    }

    public void Write32(uint address, uint value)
    {
        if (IsPeripheral(address))
        {
            PeripheralWrite(address & ~3u, value);
            return;
        }
        byte[]? memory = Resolve(address, out int offset, out bool writable);
        if (null == memory || !writable) throw new RiscVBusException(address, true);
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(offset), value);
            return;
        }
        for (int i = 0; 4 > i; ++i) Write8(address + (uint)i, (byte)(value >> (8 * i)));
    }

    /// <summary>Instructions come from the instruction bus only: SRAM0 and SRAM1, the ROM, the RTC FAST memory, and
    /// the flash through the cache.</summary>
    public ushort Fetch16(uint address)
    {
        if (!IsCode(address)) throw new RiscVBusException(address);
        return Read16(address);
    }

    static bool IsCode(uint address) =>
        (IramLow <= address && IramHigh > address) || (IromLow <= address && IromHigh > address)
        || (RtcFastLow <= address && RtcFastHigh > address) || (IbusLow <= address && IbusHigh > address);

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
        if (RtcFastLow <= address && RtcFastHigh > address)
        {
            (memory, start, end) = (RtcFast, RtcFastLow, RtcFastHigh);
            return true;
        }
        if (IbusLow <= address && IbusHigh > address)
        {
            // One MMU page.
            start = address & ~(uint)(Page - 1);
            long physical = FlashOffset(start);
            if (0 > physical || Flash.Length < physical + Page) return false;
            (memory, offset, end) = (Flash, (int)physical, start + (uint)Page);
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
