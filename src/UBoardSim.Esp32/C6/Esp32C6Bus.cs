// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C6 Technical Reference Manual, version 1.2, chapter 5 (System and Memory): Table 5.3-1 and section
// 5.3.3 (external memory and the cache); ESP-IDF components/soc/esp32c6 (ext_mem_defs.h, spi_mem_reg.h) and
// components/hal/esp32c6/include/hal/mmu_ll.h for the MMU's entries and registers.

using System.Buffers.Binary;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.RiscV;
using static UBoardSim.Esp32.C6.Esp32C6MemoryMap;

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The ESP32-C6 memory map as the HP core sees it (<see cref="Esp32C6MemoryMap"/>; the instruction and data buses see
/// the same addresses): the 512 KB HP SRAM (0x40800000), the 320 KB mask ROM (0x40000000), the 16 KB LP SRAM
/// (0x50000000), the external flash through the cache (0x42000000, 16 MB, read-only), the peripherals, and the
/// interrupt controller and CLINT registers of the CPU subsystem (0x20001000 to 0x20001FFF). The MMU has 256 entries,
/// which the program reaches through SPI0's SPI_MEM_MMU_ITEM_INDEX (0x60002380) and SPI_MEM_MMU_ITEM_CONTENT
/// (0x6000237C): an entry holds a flash page number in bits 0 to 8 and is valid while bit 9 is set (ESP-IDF's
/// SOC_MMU_VALID). SPI_MEM_MMU_POWER_CTRL (0x60002384) bits 3 and 4 set the page size: 0 64 KB, 1 32 KB, 2 16 KB, 3
/// 8 KB; bits 13 to 23 of an address (for 64 KB pages; one more low bit for each halving) select the entry. Bit 10
/// (SOC_MMU_SENSITIVE, flash encryption) is kept and has no effect. The chip has no PSRAM. <see cref="Esp32C6Timing"/> has the
/// cache's timing; the Permission Control module is not modeled.
/// <para>
/// The peripherals take 8, 16, and 32-bit accesses: a narrow read returns its part of the register, and a narrow write
/// merges into the register's value (except at the UART FIFO registers, whose reads take a received byte: there the
/// written byte goes out as written). How the hardware handles narrow peripheral accesses is not verified.
/// </para>
/// </summary>
public sealed class Esp32C6Bus : IRiscVBus
{
    public const uint SramLow = HpSram, SramHigh = HpSram + HpSramSize;
    public const uint RomLow = Rom, RomHigh = Rom + RomSize;
    public const uint LpSramLow = LpSram, LpSramHigh = LpSram + LpSramSize;
    public const uint CacheLow = Cache, CacheHigh = Cache + CacheSize;

    /// <summary>SPI_MEM_MMU_ITEM_CONTENT, SPI_MEM_MMU_ITEM_INDEX, and SPI_MEM_MMU_POWER_CTRL in SPI0.</summary>
    public const uint MmuContent = Spi0 + 0x37C, MmuIndex = Spi0 + 0x380, MmuPowerControl = Spi0 + 0x384;

    public const int MmuEntries = 256;

    /// <summary>The valid bit of an MMU entry.</summary>
    public const uint MmuValid = 1u << 9;

    public readonly byte[] Sram = new byte[HpSramSize];
    public readonly byte[] Irom = new byte[RomSize];
    public readonly byte[] LpRam = new byte[LpSramSize];
    public readonly byte[] Flash;
    public readonly uint[] Mmu = new uint[MmuEntries];
    uint mmuIndex, mmuPowerControl;
    public Esp32C6Peripherals Peripherals { get; private set; }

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

    public Esp32C6Bus(int flashSize, byte[] mac)
    {
        Flash = new byte[flashSize];
        Array.Fill(Flash, (byte)0xFF);
        this.mac = mac;
        Peripherals = new Esp32C6Peripherals(mac);
        GdmaTransfers.Connect(Peripherals.Adc.Stream, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.I2s, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.ParallelIo, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.GdmaClients, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.Spi2, Peripherals.Gdma, this);
        Peripherals.Ieee802154.Memory = this;
        Peripherals.Spi0.SetFlashSize(flashSize);
        Peripherals.Spi1.SetFlashSize(flashSize);
    }

    /// <summary>
    /// A chip reset with reset cause <paramref name="cause"/> (an <see cref="Esp32C6LowPower"/> Reset value): the
    /// peripherals return to their reset state and the MMU maps nothing; memory keeps its contents. A reset other than
    /// power-on (or an RTC watchdog's RTC reset) keeps the low-power blocks and records the cause there. The eFuses are
    /// kept.
    /// </summary>
    public void Reset(uint cause)
    {
        var old = Peripherals;
        bool lowPowerReset = Esp32C6LowPower.ResetPowerOn == cause || Esp32C6LowPower.ResetRtcWatchdogRtc == cause;
        Esp32C6LowPower? kept = null;
        if (!lowPowerReset)
        {
            old.LowPower.ChipReset(cause);
            kept = old.LowPower;
        }
        Peripherals = new Esp32C6Peripherals(mac, kept, old.Efuse);
        GdmaTransfers.Connect(Peripherals.Adc.Stream, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.I2s, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.ParallelIo, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.GdmaClients, Peripherals.Gdma, this);
        GdmaTransfers.Connect(Peripherals.Spi2, Peripherals.Gdma, this);
        Peripherals.Ieee802154.Memory = this;
        Peripherals.Ieee802154.Air = old.Ieee802154.Air;
        old.Ieee802154.Air.Remove(old.Ieee802154);
        Peripherals.Gpio.ContinueFrom(old.Gpio, lowPowerReset);
        Peripherals.Spi0.SetFlashSize(Flash.Length);
        Peripherals.Spi1.SetFlashSize(Flash.Length);
        if (lowPowerReset && Esp32C6LowPower.ResetPowerOn != cause) Peripherals.LowPower.ChipReset(cause);
        // A deep sleep loses the memory of the HP system.
        if (Esp32C6LowPower.ResetDeepSleep == cause) new Random((int)HpSramSize).NextBytes(Sram);
        Array.Clear(Mmu);
        mmuIndex = mmuPowerControl = 0;
        CodeMapChanged?.Invoke();
        InterruptsDirty = true;
    }

    /// <summary>
    /// A CPU reset: the core alone starts again, and the peripherals go on as they are.
    /// </summary>
    public void ResetCore(uint cause)
    {
        Peripherals.LowPower.ChipReset(cause);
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
    }

    /// <summary>The MMU's page size in bytes (SPI_MEM_MMU_PAGE_SIZE).</summary>
    public int PageSize => 0x10000 >> (int)((mmuPowerControl >> 3) & 3);

    /// <summary>The flash offset a cache address reaches, or -1.</summary>
    long FlashOffset(uint address)
    {
        int page = PageSize;
        uint virtualOffset = address - CacheLow;
        uint entryIndex = virtualOffset / (uint)page;
        if (MmuEntries <= entryIndex) return -1;
        uint entry = Mmu[entryIndex];
        if (0 == (entry & MmuValid)) return -1;
        long physical = (long)(entry & 0x1FF) * page + (virtualOffset & (uint)(page - 1));
        return Flash.Length > physical ? physical : -1;
    }

    /// <summary>The buffer and offset that hold <paramref name="address"/>, or null for an address with no memory.
    /// <paramref name="writable"/> is false for ROM and flash.</summary>
    byte[]? Resolve(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = 0;
        if (SramLow <= address && SramHigh > address)
        {
            offset = (int)(address - SramLow);
            return Sram;
        }
        if (LpSramLow <= address && LpSramHigh > address)
        {
            offset = (int)(address - LpSramLow);
            return LpRam;
        }
        writable = false;
        if (RomLow <= address && RomHigh > address)
        {
            offset = (int)(address - RomLow);
            return Irom;
        }
        if (CacheLow <= address && CacheHigh > address)
        {
            long physical = FlashOffset(address);
            if (0 > physical) return null;
            offset = (int)physical;
            return Flash;
        }
        return null;
    }

    static bool IsPeripheral(uint address) =>
        (Esp32C6Peripherals.Base <= address && Esp32C6Peripherals.End > address) || Esp32C6Peripherals.IsCpuRegister(address);

    static bool IsUartFifo(uint address) => Uart0 == address || Uart1 == address;

    uint PeripheralRead(uint address)
    {
        switch (address)
        {
            case MmuContent: return Mmu[mmuIndex];
            case MmuIndex: return mmuIndex;
            case MmuPowerControl: return mmuPowerControl;
        }
        FlushTicks();
        InterruptsDirty = true;
        uint value = Peripherals.Read32(address);
        PeripheralAccess?.Invoke(address, value, false);
        return value;
    }

    void PeripheralWrite(uint address, uint value)
    {
        switch (address)
        {
            case MmuContent:
                Mmu[mmuIndex] = value & 0x7FF;
                CodeMapChanged?.Invoke();
                return;
            case MmuIndex:
                mmuIndex = value % MmuEntries;
                return;
            case MmuPowerControl:
                mmuPowerControl = value;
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

    /// <summary>A narrow write to a peripheral register: merged into the register's value, except at a UART FIFO.
    /// </summary>
    void PeripheralWriteNarrow(uint address, uint value, uint mask)
    {
        uint word = address & ~3u;
        int shift = (int)(8 * (address & 3));
        uint merged = IsUartFifo(word) ? value : (PeripheralRead(word) & ~(mask << shift)) | ((value & mask) << shift);
        PeripheralWrite(word, merged);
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
        if (memory.Length - 2 >= offset && 0x1FFE >= (offset & 0x1FFF))
            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(offset));
        return (ushort)(Read8(address) | Read8(address + 1) << 8);
    }

    public uint Read32(uint address)
    {
        if (IsPeripheral(address)) return PeripheralRead(address & ~3u);
        byte[] memory = Resolve(address, out int offset, out _) ?? throw new RiscVBusException(address);
        if (memory.Length - 4 >= offset && 0x1FFC >= (offset & 0x1FFF))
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
        if (memory.Length - 4 >= offset && 0x1FFC >= (offset & 0x1FFF))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(offset), value);
            return;
        }
        for (int i = 0; 4 > i; ++i) Write8(address + (uint)i, (byte)(value >> (8 * i)));
    }

    /// <summary>Instructions come from HP SRAM, the ROM, LP SRAM, and the flash through the cache.</summary>
    public ushort Fetch16(uint address)
    {
        if (!IsCode(address)) throw new RiscVBusException(address);
        return Read16(address);
    }

    static bool IsCode(uint address) =>
        (SramLow <= address && SramHigh > address) || (RomLow <= address && RomHigh > address)
        || (LpSramLow <= address && LpSramHigh > address) || (CacheLow <= address && CacheHigh > address);

    /// <summary>Raised when the cache MMU changes, so the core drops the code regions it fetches from.</summary>
    public event Action? CodeMapChanged;

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end)
    {
        memory = Sram;
        offset = 0;
        start = end = 0;
        if (SramLow <= address && SramHigh > address)
        {
            (start, end) = (SramLow, SramHigh);
            return true;
        }
        if (RomLow <= address && RomHigh > address)
        {
            (memory, start, end) = (Irom, RomLow, RomHigh);
            return true;
        }
        if (LpSramLow <= address && LpSramHigh > address)
        {
            (memory, start, end) = (LpRam, LpSramLow, LpSramHigh);
            return true;
        }
        if (CacheLow <= address && CacheHigh > address)
        {
            // One MMU page.
            int page = PageSize;
            start = address & ~(uint)(page - 1);
            long physical = FlashOffset(start);
            if (0 > physical || Flash.Length < physical + page) return false;
            (memory, offset, end) = (Flash, (int)physical, start + (uint)page);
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
