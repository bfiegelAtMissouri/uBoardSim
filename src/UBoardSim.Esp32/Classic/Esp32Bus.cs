// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32/src/bus.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using System.Buffers.Binary;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's memory map (ESP-IDF soc/esp32/include/soc/soc.h): internal data RAM (0x3FFAE000 to 0x3FFFFFFF,
/// with the bytes just below it that the rev 3 ROM's ELF file fills), instruction RAM (0x40080000 to 0x4009FFFF), the last
/// 128 KB of the data RAM, SRAM1, again on the instruction bus with its words in the reverse order (0x400A0000 to
/// 0x400BFFFF), the instruction cache's memory (0x40070000 to 0x4007FFFF), the mask ROM (instruction bus 0x40000000, data bus
/// 0x3FF90000), the RTC fast memory (0x3FF80000, and 0x400C0000 for instructions) and slow memory (0x50000000), the
/// external flash through each CPU's cache MMU (data bus 0x3F400000 to 0x3F7FFFFF, instruction bus 0x400D0000 to
/// 0x403FFFFF, 64 KB pages, the tables at 0x3FF10000 and 0x3FF12000), and the peripherals (0x3FF00000 to 0x3FF7FFFF, also reached
/// at 0x60000000 to 0x6003FFFF for 0x3FF40000 on), which take 8-, 16-, and 32-bit accesses. Cache timing is not
/// modeled. This is the bus as the PRO CPU sees it, and <see cref="AppCpu"/> as the APP CPU does.
/// </summary>
public sealed class Esp32Bus : IXtensaBus
{
    public const uint DramLow = 0x3FFA_E000, DramHigh = 0x4000_0000;
    /// <summary>The rev 3 ROM's ELF file holds data just below the documented data RAM.</summary>
    public const uint RomDramLow = 0x3FFA_DAFC;
    public const uint IramLow = 0x4008_0000, IramHigh = 0x400A_0000;
    /// <summary>SRAM1, on the data bus and on the instruction bus.</summary>
    public const uint Sram1Data = 0x3FFE_0000, Sram1Code = 0x400A_0000, Sram1CodeHigh = 0x400C_0000;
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
    readonly byte[] appIrom = new byte[IromHigh - IromLow];
    public readonly byte[] Drom = new byte[DromHigh - DromLow];
    public readonly byte[] RtcFast = new byte[0x2000];
    public readonly byte[] RtcSlow = new byte[0x2000];
    public readonly byte[] Flash;
    public readonly uint[][] Mmu = [new uint[2048], new uint[2048]];
    public Esp32Peripherals Peripherals { get; private set; }

    /// <summary>The APP CPU's bus: its own MMU table, and its own ROM code (see <see cref="MakeAppRom"/>).</summary>
    public IXtensaBus AppCpu { get; }

    const int Pro = 0, App = 1;

    ulong pendingCycles;
    readonly byte[] mac;

    /// <summary>The MAC address in eFuse.</summary>
    public byte[] Mac => [.. mac];

    /// <summary>Called for each peripheral register access with the address, the value, and true for a write (for
    /// debugging).</summary>
    public Action<uint, uint, bool>? PeripheralAccess { get; set; }

    /// <summary>Set by a peripheral access: the interrupt lines must be derived again before the next instruction.
    /// </summary>
    public bool InterruptsDirty
    {
        get => interruptsDirty;
        set => interruptsDirty = Attention.Wanted = value;
    }

    bool interruptsDirty = true;

    /// <summary>Stops a core between instructions when <see cref="InterruptsDirty"/> is set.</summary>
    public XtensaAttention Attention { get; } = new();

    /// <summary>Raised when the cache MMU or the flash changes, so the cores drop the code they decoded.</summary>
    public event Action? CodeMapChanged;

    public Esp32Bus(int flashSize, byte[] mac)
    {
        Flash = new byte[flashSize];
        Array.Fill(Flash, (byte)0xFF);
        this.mac = mac;
        AppCpu = new AppCpuBus(this);
        foreach (var table in Mmu) Array.Fill(table, MmuInvalid);
        Peripherals = new Esp32Peripherals(mac, flashSize);
        ConnectDma();
    }

    /// <summary>Gives the SPI and I2S controllers' DMA engines the memory.</summary>
    void ConnectDma()
    {
        foreach (var spi in Peripherals.Spi)
        {
            spi.ReadMemory = Read8;
            spi.WriteMemory = Write8;
        }
        foreach (var i2s in new[] { Peripherals.I2s0, Peripherals.I2s1 })
        {
            i2s.ReadMemory = Read8;
            i2s.WriteMemory = Write8;
        }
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

    /// <summary>The ROM's data of the PRO CPU, from the GPIO functions' to the stack, and how far above it the APP CPU's is.
    /// </summary>
    const uint RomData = 0x3FFE_0010, RomDataEnd = 0x3FFE_3F20, AppRomDataOffset = 0x3F10;

    /// <summary>
    /// Makes the APP CPU's ROM code from the PRO CPU's: the same, with its data (the UART functions' buffers, the CPU's clock
    /// that delays go by, the interrupt handlers' tables, and the stack) 0x3F10 further on. The ROM's ELF file has that data for
    /// both CPUs, as .data_etsc_pro and .data_etsc_app for example, but only the PRO CPU's code, and ESP-IDF sets both
    /// g_ticks_per_us_pro and g_ticks_per_us_app. How the chip gives each CPU its own is not documented.
    /// </summary>
    void MakeAppRom()
    {
        Irom.CopyTo(appIrom, 0);
        for (int at = 0; appIrom.Length > at; at += 4)
        {
            var word = appIrom.AsSpan(at, 4);
            uint value = BinaryPrimitives.ReadUInt32LittleEndian(word);
            if (RomData <= value && RomDataEnd >= value) BinaryPrimitives.WriteUInt32LittleEndian(word, value + AppRomDataOffset);
        }
    }

    /// <summary>The flash offset a CPU's MMU maps <paramref name="address"/> to, or -1.</summary>
    long FlashOffset(uint address, int cpu)
    {
        int slot;
        if (DbusLow <= address && DbusHigh > address) slot = (int)((address - DbusLow) >> 16);
        else if (IbusLow <= address && IbusHigh > address) slot = 64 + (int)((address - 0x4000_0000) >> 16);
        else return -1;
        uint entry = Mmu[cpu][slot];
        if (0 != (entry & MmuInvalid)) return -1;
        long offset = (long)(entry & 0xFF) * Page + (address & 0xFFFF);
        return Flash.Length > offset ? offset : -1;
    }

    byte[]? Resolve(uint address, int cpu, out int offset, out bool writable)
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
        if (Sram1Code <= address && Sram1CodeHigh > address)
        {
            // The first word here is SRAM1's last; the bytes in a word keep their order.
            uint mirrored = Sram1CodeHigh - 4 - (address & ~3u) | (address & 3);
            offset = (int)(Sram1Data - RomDramLow + mirrored);
            return Dram;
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
            return Pro == cpu ? Irom : appIrom;
        }
        if (DromLow <= address && DromHigh > address)
        {
            offset = (int)(address - DromLow);
            return Drom;
        }
        long flash = FlashOffset(address, cpu);
        if (0 > flash) return null;
        offset = (int)flash;
        return Flash;
    }

    /// <summary>Whether the bytes from <paramref name="address"/> on follow one another in memory: those that cross words of
    /// SRAM1's instruction window do not.</summary>
    static bool InOrder(uint address) => 0 == (address & 3) || Sram1Code > address || Sram1CodeHigh <= address;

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
        cpu = MmuApp <= address ? App : Pro;
        uint base_ = Pro == cpu ? MmuPro : MmuApp;
        return base_ <= address && base_ + 0x2000 > address ? (int)((address - base_) >> 2) : -1;
    }

    uint PeripheralRead(uint address)
    {
        if (0 <= MmuSlot(address, out int cpu)) return Mmu[cpu][MmuSlot(address, out _)];
        FlushTicks();
        uint value = Peripherals.Read32(address, out bool interruptsChanged);
        InterruptsDirty |= interruptsChanged;
        PeripheralAccess?.Invoke(address, value, false);
        return value;
    }

    void PeripheralWrite(uint address, uint value)
    {
        int slot = MmuSlot(address, out int cpu);
        if (0 <= slot)
        {
            Mmu[cpu][slot] = value & 0x1FF;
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

    public byte Read8(uint address) => Read8(address, Pro);
    public ushort Read16(uint address) => Read16(address, Pro);
    public uint Read32(uint address) => Read32(address, Pro);
    public void Write8(uint address, byte value) => Write8(address, value, Pro);
    public void Write16(uint address, ushort value) => Write16(address, value, Pro);
    public void Write32(uint address, uint value) => Write32(address, value, Pro);
    public uint Fetch(uint address) => Fetch(address, Pro);
    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end) =>
        TryMapCode(address, Pro, out memory, out offset, out start, out end);

    sealed class AppCpuBus(Esp32Bus bus) : IXtensaBus
    {
        public byte Read8(uint address) => bus.Read8(address, App);
        public ushort Read16(uint address) => bus.Read16(address, App);
        public uint Read32(uint address) => bus.Read32(address, App);
        public void Write8(uint address, byte value) => bus.Write8(address, value, App);
        public void Write16(uint address, ushort value) => bus.Write16(address, value, App);
        public void Write32(uint address, uint value) => bus.Write32(address, value, App);
        public uint Fetch(uint address) => bus.Fetch(address, App);
        public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end) =>
            bus.TryMapCode(address, App, out memory, out offset, out start, out end);
    }

    byte Read8(uint address, int cpu)
    {
        uint register = PeripheralAddress(address);
        if (0 != register) return (byte)(PeripheralRead(register & ~3u) >> (int)(8 * (address & 3)));
        byte[] memory = Resolve(address, cpu, out int offset, out _) ?? throw new XtensaBusException(address);
        return memory[offset];
    }

    ushort Read16(uint address, int cpu)
    {
        uint register = PeripheralAddress(address);
        if (0 != register) return (ushort)(PeripheralRead(register & ~3u) >> (int)(8 * (address & 2)));
        byte[] memory = Resolve(address, cpu, out int offset, out _) ?? throw new XtensaBusException(address);
        if (InOrder(address) && memory.Length - 2 >= offset && 0xFFFE >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(offset));
        return (ushort)(Read8(address, cpu) | Read8(address + 1, cpu) << 8);
    }

    uint Read32(uint address, int cpu)
    {
        uint register = PeripheralAddress(address);
        if (0 != register) return PeripheralRead(register & ~3u);
        byte[] memory = Resolve(address, cpu, out int offset, out _) ?? throw new XtensaBusException(address);
        if (InOrder(address) && memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(offset));
        return (uint)(Read8(address, cpu) | Read8(address + 1, cpu) << 8 | Read8(address + 2, cpu) << 16 | Read8(address + 3, cpu) << 24);
    }

    void Write8(uint address, byte value, int cpu)
    {
        uint register = PeripheralAddress(address);
        if (0 != register)
        {
            PeripheralWriteNarrow(register & ~3u, address, value, 1);
            return;
        }
        byte[] memory = Resolve(address, cpu, out int offset, out bool writable);
        if (null == memory || !writable) throw new XtensaBusException(address, true);
        memory[offset] = value;
    }

    void Write16(uint address, ushort value, int cpu)
    {
        uint register = PeripheralAddress(address);
        if (0 != register)
        {
            PeripheralWriteNarrow(register & ~3u, address, value, 2);
            return;
        }
        Write8(address, (byte)value, cpu);
        Write8(address + 1, (byte)(value >> 8), cpu);
    }

    void Write32(uint address, uint value, int cpu)
    {
        uint register = PeripheralAddress(address);
        if (0 != register)
        {
            PeripheralWrite(register & ~3u, value);
            return;
        }
        byte[] memory = Resolve(address, cpu, out int offset, out bool writable);
        if (null == memory || !writable) throw new XtensaBusException(address, true);
        if (InOrder(address) && memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(offset), value);
            return;
        }
        for (int i = 0; 4 > i; ++i) Write8(address + (uint)i, (byte)(value >> (8 * i)), cpu);
    }

    uint Fetch(uint address, int cpu)
    {
        byte[] memory = Resolve(address, cpu, out int offset, out _) ?? throw new XtensaBusException(address);
        if (InOrder(address) && memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan(offset));
        uint word = 0;
        for (int i = 0; 4 > i; ++i)
        {
            byte[]? m = Resolve(address + (uint)i, cpu, out int o, out _);
            if (null != m) word |= (uint)m[o] << (8 * i);
        }
        return word;
    }

    bool TryMapCode(uint address, int cpu, out byte[] memory, out int offset, out uint start, out uint end)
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
            (memory, start, end) = (Pro == cpu ? Irom : appIrom, IromLow, IromHigh);
            return true;
        }
        if (IbusLow <= address && IbusHigh > address)
        {
            start = address & ~(uint)(Page - 1);
            byte[]? mapped = Resolve(start, cpu, out offset, out _);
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
            byte[]? memory = Resolve(address + (uint)i, Pro, out int offset, out _);
            if (null == memory) return false;
            memory[offset] = data[i];
        }
        if (IromLow < address + (ulong)data.Length && IromHigh > address) MakeAppRom();
        return true;
    }
}
