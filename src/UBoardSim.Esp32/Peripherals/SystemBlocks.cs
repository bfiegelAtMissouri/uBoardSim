// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/efuse.rs, system.rs, regi2c.rs; esp32s3/src/periph.rs), Copyright (c) 2026
// Joakim Eriksson, Alice, and Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The eFuse controller (ESP-IDF soc/esp32s3/include/soc/efuse_reg.h): eleven blocks of fuses, BLOCK0 (6 words) and
/// BLOCK1 (6 words) to BLOCK10 (8 words each; BLOCK4 to BLOCK9 are KEY0 to KEY5). The read registers show the blocks
/// as of the last read command (EFUSE_CMD READ_CMD with CONF 0x5AA5) or reset. A program command (PGM_CMD with CONF
/// 0x5A5A) burns PGM_DATA's set bits into the block BLK_NUM names; bits only go from 0 to 1. The write-disable bits,
/// the Reed-Solomon check values, and the timing registers are not enforced. BLOCK1 holds the MAC address.
/// </summary>
public sealed class Efuse : EspDevice
{
    public readonly RegRam Ram = new();
    readonly uint[][] blocks = Enumerable.Range(0, 11).Select(b => new uint[2 > b ? 6 : 8]).ToArray();
    readonly uint[][] loaded = Enumerable.Range(0, 11).Select(b => new uint[2 > b ? 6 : 8]).ToArray();
    readonly uint[] programData = new uint[8];
    // The fuses are read at power-on, which leaves READ_DONE.
    uint interruptRaw = 1;

    // The read registers of each block.
    static readonly uint[] BlockRead = [0x2C, 0x44, 0x5C, 0x7C, 0x9C, 0xBC, 0xDC, 0xFC, 0x11C, 0x13C, 0x15C];

    /// <param name="mac">The MAC address in block 1.</param>
    /// <param name="registers">The control registers' values after power-on.</param>
    public Efuse(byte[] mac, (uint Offset, uint Value)[] registers)
    {
        blocks[1][0] = (uint)(mac[2] << 24 | mac[3] << 16 | mac[4] << 8 | mac[5]);
        blocks[1][1] = (uint)(mac[0] << 8 | mac[1]);
        blocks[2][4] = 1;
        foreach (var (offset, value) in registers) Ram.Set(offset, value);
        Load();
    }

    void Load()
    {
        for (int b = 0; blocks.Length > b; ++b) blocks[b].CopyTo(loaded[b], 0);
    }

    /// <summary>
    /// Sets word <paramref name="word"/> of block <paramref name="block"/> to the value the factory programmed, for a
    /// chip whose fuse layout differs from the ESP32-S3's, and updates the read registers. Unlike a program command, it
    /// can also clear bits.
    /// </summary>
    public void SetFactoryWord(int block, int word, uint value)
    {
        blocks[block][word] = value;
        Load();
    }

    /// <summary>A key block's 32 bytes (KEY0 to KEY5).</summary>
    public byte[] Key(int key)
    {
        var bytes = new byte[32];
        for (int i = 0; 8 > i; ++i) BitConverter.TryWriteBytes(bytes.AsSpan(4 * i), blocks[4 + key][i]);
        return bytes;
    }

    /// <summary>KEY_PURPOSE_n (BLOCK0: KEY0 and KEY1 in bits 24 to 31 of word 2, KEY2 to KEY5 in bits 0 to 15 of word
    /// 3): 4 XTS_AES_256_KEY_1, 5 HMAC_DOWN_ALL, 6 HMAC_DOWN_JTAG, 7 HMAC_DOWN_DIGITAL_SIGNATURE, 8 HMAC_UP, and so
    /// on.</summary>
    public int KeyPurpose(int key) => (int)(2 > key ? blocks[0][2] >> (24 + 4 * key) : blocks[0][3] >> (4 * (key - 2))) & 0xF;

    /// <summary>Burns a key and its purpose, as espefuse.py burn_key does (the bits already set stay set).</summary>
    public void BurnKey(int key, ReadOnlySpan<byte> bytes, int purpose)
    {
        for (int i = 0; 8 > i; ++i) blocks[4 + key][i] |= BitConverter.ToUInt32(bytes[(4 * i)..]);
        if (2 > key) blocks[0][2] |= (uint)(purpose & 0xF) << (24 + 4 * key);
        else blocks[0][3] |= (uint)(purpose & 0xF) << (4 * (key - 2));
        Load();
    }

    public override uint Read(uint offset)
    {
        for (int b = 0; BlockRead.Length > b; ++b)
            if (BlockRead[b] <= offset && BlockRead[b] + 4 * loaded[b].Length > offset)
                return loaded[b][(offset - BlockRead[b]) / 4];
        if (0x20 > offset) return programData[offset / 4];
        return offset switch
        {
            0x1D0 => 0x191,                    // STATUS: idle, as an ESP32-C3's and an ESP32-C6's reads
            0x1D4 => 0,                        // CMD: done
            0x1D8 => interruptRaw,
            0x1DC => interruptRaw & Ram.Read(0x1E0),
            _ => Ram.Read(offset),
        };
    }

    public override ulong InterruptSources => 0 != (interruptRaw & Ram.Read(0x1E0)) ? 1ul : 0ul;

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0x20 > offset) programData[offset / 4] = value;
        else if (0x1D4 == offset)
        {
            uint opCode = Ram.Read(0x1CC) & 0xFFFF;
            if (0 != (value & 1) && 0x5AA5 == opCode)
            {
                Load();
                interruptRaw |= 1;
            }
            if (0 != (value & 2) && 0x5A5A == opCode)
            {
                int block = (int)((value >> 2) & 0xF);
                if (blocks.Length > block)
                    for (int i = 0; blocks[block].Length > i; ++i) blocks[block][i] |= programData[i];
                interruptRaw |= 2;
            }
        }
        else if (0x1E4 == offset) interruptRaw &= ~value;
        else Ram.Set(offset, value);
        return WriteEffect.None;
    }
}

/// <summary>The SYSTEM registers, including the four CPU-to-CPU software interrupt latches at 0x30 to 0x3C, which are
/// interrupt sources.</summary>
public sealed class SystemRegisters : EspDevice
{
    public readonly RegRam Ram = new();
    const uint SoftwareInterruptOffset = 0x30;
    uint softwareInterrupts;

    public SystemRegisters()
    {
        Ram.Set(CpuPeriodConfig, 0xC);
        Ram.Set(SystemClockConfig, CrystalFrequency | 1);
        // The other registers whose reset values are not 0 (ESP-IDF soc/esp32s3 system_reg.h): core 1 held in reset, the
        // peripheral clock enables and resets, the Bluetooth low-power clock's divider, the memories' and caches' clocks,
        // and the voltage and temperature monitors' path lengths.
        foreach (var (offset, value) in new (uint, uint)[]
        {
            (0x00, 0x4), (0x0C, 0xC0), (0x14, 1), (0x18, 0xF9C1_E06F), (0x1C, 0x600), (0x24, 0x1FE), (0x28, 0xFF),
            (0x2C, 0x0200_1001), (0x40, 1), (0x44, 1), (0x48, 5), (0x50, 0x7FF0_0000), (0x5C, 1), (0x64, 3), (0x68, 3),
            (0x6C, 3), (0x70, 3),
        })
        {
            Ram.Set(offset, value);
        }
    }

    const uint CpuPeriodConfig = 0x10, SystemClockConfig = 0x60;

    // SYSTEM_SYSCLK_CONF CLK_XTAL_FREQ (bits 12 to 18: 40 MHz) and CLK_DIV_EN (bit 19) are read-only.
    const uint CrystalFrequency = 40u << 12 | 1u << 19;

    // SYSTEM_SYSCLK_CONF SOC_CLK_SEL (bits 10 and 11): 0 the 40 MHz crystal, 1 the PLL, 2 the fast RC oscillator.
    uint ClockSource => (Ram.Read(SystemClockConfig) >> 10) & 3;

    /// <summary>The CPU clock's frequency: 80, 160, or 240 MHz from the PLL by SYSTEM_CPU_PER_CONF CPUPERIOD_SEL, else the
    /// crystal's or the fast RC oscillator's over PRE_DIV_CNT + 1. It is 20 MHz after a reset.</summary>
    public ulong CpuHz => 1 == ClockSource
        ? (Ram.Read(CpuPeriodConfig) & 3) switch { 0 => 80_000_000ul, 1 => 160_000_000ul, _ => 240_000_000ul }
        : (2 == ClockSource ? 17_500_000ul : 40_000_000ul) / ((Ram.Read(SystemClockConfig) & 0x3FF) + 1);

    /// <summary>The APB clock's frequency: 80 MHz while the CPU runs from the PLL, else the CPU's.</summary>
    public ulong ApbHz => 1 == ClockSource ? 80_000_000 : CpuHz;

    static int? SoftwareBit(uint offset) =>
        SoftwareInterruptOffset <= offset && SoftwareInterruptOffset + 16 > offset ? (int)((offset - SoftwareInterruptOffset) / 4) : null;

    public override uint Read(uint offset)
    {
        if (SoftwareBit(offset) is int bit) return (softwareInterrupts >> bit) & 1;
        return 0xFFC == offset ? 0x0210_1220u : Ram.Read(offset);
    }

    /// <summary>SYSTEM_PERIP_RST_EN0 (0x20): called with the reset bits a write sets.</summary>
    public Action<uint>? PeripheralReset0 { get; set; }

    /// <summary>As <see cref="PeripheralReset0"/>, for SYSTEM_PERIP_RST_EN1 (0x24).</summary>
    public Action<uint>? PeripheralReset1 { get; set; }

    /// <summary>SYSTEM_PERIP_CLK_EN0 (0x18) or 1 (0x1C).</summary>
    public uint ClocksOn(int register) => Ram.Read(PeripheralClocks + 4 * (uint)register);

    /// <summary>Called after a write to SYSTEM_PERIP_CLK_EN0 or 1.</summary>
    public Action? ClocksChanged { get; set; }

    /// <summary>The RTC fast memory, for its checksum.</summary>
    public byte[] RtcMemory { get; set; } = new byte[8192];

    // SYSTEM_RTC_FASTMEM_CONFIG, followed by SYSTEM_RTC_FASTMEM_CRC.
    const uint RtcCrcConfig = 0x50;

    const uint PeripheralClocks = 0x18, RsaPower = 0x40;

    /// <summary>Whether RSA's memory has no power: SYSTEM_RSA_PD_CTRL's RSA_MEM_PD (bit 0, set after a reset) unless RSA_MEM_FORCE_PU
    /// (bit 1), or RSA_MEM_FORCE_PD (bit 2).</summary>
    public bool RsaPoweredDown => Ram.Read(RsaPower) is var power && (1 == (power & 3) || 0 != (power & 4));

    public override WriteEffect Write(uint offset, uint value)
    {
        if (SoftwareBit(offset) is int bit)
        {
            if (0 != (value & 1)) softwareInterrupts |= 1u << bit;
            else softwareInterrupts &= ~(1u << bit);
        }
        if (0x20 == offset && 0 != (value & ~Ram.Read(offset))) PeripheralReset0?.Invoke(value & ~Ram.Read(offset));
        if (0x24 == offset && 0 != (value & ~Ram.Read(offset))) PeripheralReset1?.Invoke(value & ~Ram.Read(offset));
        if (RtcCrcConfig == offset)
        {
            (uint config, uint? crc) = RtcMemoryCrc.Write(value, Ram.Read(offset), RtcMemory);
            Ram.Set(offset, config);
            if (crc is uint sum) Ram.Set(offset + 4, sum);
            return WriteEffect.None;
        }
        if (RtcCrcConfig + 4 == offset) return WriteEffect.None;
        Ram.Set(offset, SystemClockConfig == offset ? CrystalFrequency | value & 0xFFF : value);
        if (PeripheralClocks == offset || PeripheralClocks + 4 == offset) ClocksChanged?.Invoke();
        return WriteEffect.None;
    }

    public override ulong InterruptSources => softwareInterrupts & 0xF;

    /// <summary>SYSTEM_CORE_1_CONTROL_0: core 1's clock enable, reset, and run-stall bits.</summary>
    public (bool Clock, bool Reset, bool Stall) Core1Control
    {
        get
        {
            uint v = Ram.Read(0);
            return (0 != (v & 2), 0 != (v & 4), 0 != (v & 1));
        }
    }
}

/// <summary>
/// EXTMEM, the cache controller: what lets the cores through to the external memory, and what it reports of an access that it
/// refuses. Every operation reads as done at once. (The MMU table is in the bus.)
/// </summary>
public sealed class Extmem : EspDevice
{
    public readonly RegRam Ram = new();

    // DCACHE_CTRL, DCACHE_CTRL1, ICACHE_CTRL, and ICACHE_CTRL1: CACHE_ENABLE is bit 0 of the first of each pair, and
    // SHUT_CORE0_BUS and SHUT_CORE1_BUS bits 0 and 1 of the second.
    const uint DataControl = 0, DataControl1 = 4, CodeControl = 0x60, CodeControl1 = 0x64;
    // The enable register of each group of interrupts; its clear and status registers follow it.
    const uint IllegalEnable = 0xDC, Core0Enable = 0xE8, Core1Enable = 0xF4;
    const uint DataRejectStatus = 0x100, CoreRejects = 0x10;
    const uint FaultContent = 0x120, FaultAddress = 0x124;

    // CACHE_ILG_INT: MMU_ENTRY_FAULT and DCACHE_WRITE_FLASH.
    const uint EntryFaultBit = 1 << 5, WriteFlashBit = 1 << 4;
    // COREn_ACS_CACHE_INT: DBUS_REJECT, DBUS_ACS_MSK_DC, IBUS_WR_IC, and IBUS_ACS_MSK_IC.
    const uint DataRejectBit = 1 << 4, DataMaskedBit = 1 << 3, CodeWriteBit = 1 << 1, CodeMaskedBit = 1;

    // What happened, for the illegal operations and the accesses of core 0 and core 1.
    readonly uint[] raised = new uint[3];
    const uint SyncInterrupt = 0x144;
    uint syncEnded;

    public Extmem()
    {
        // The reset values of ESP-IDF's extmem_reg.h that are not 0.
        foreach (var (offset, value) in new (uint, uint)[]
        {
            (DataControl1, 3), (0x08, 5), (CodeControl1, 3), (0x68, 5), (0xB4, 0x4400_0000), (0xB8, 0x47FF_FFFF),
            (0x104, uint.MaxValue), (0x10C, uint.MaxValue), (0x114, uint.MaxValue), (0x11C, uint.MaxValue), (0x12C, 5),
            (0x138, 7), (0x14C, 7), (0x158, 1), (0x15C, 1), (0x164, 1),
        })
        {
            Ram.Set(offset, value);
        }
    }

    static int? Group(uint offset) => IllegalEnable <= offset && Core1Enable + 12 > offset ? (int)(offset - IllegalEnable) / 12 : null;

    uint Status(int group) => raised[group] & Ram.Read(IllegalEnable + 12 * (uint)group);

    /// <summary>CACHE_IA, CACHE_CORE0_ACS, and CACHE_CORE1_ACS.</summary>
    public override ulong InterruptSources =>
        (0 != Status(0) ? 1ul : 0) | (0 != Status(1) ? 2ul : 0) | (0 != Status(2) ? 4ul : 0);

    public override uint Read(uint offset)
    {
        if (Group(offset) is int group) return ((offset - IllegalEnable) % 12) switch { 0 => Ram.Read(offset), 4 => 0, _ => Status(group) };
        uint v = Ram.Read(offset);
        return offset switch
        {
            // The operations' enable bits clear themselves.
            0x28 => v & ~7u | 1u << 3,
            0x88 => v & ~1u | 1u << 1,
            0x40 or 0x94 => v | (1u << 1),
            0x4C or 0xA0 => v | (1u << 3),
            0x34 => v | (1u << 1),
            0x150 or 0x154 => 0 != (v & 1) ? v | (1u << 2) : v & ~(1u << 2),
            0x1C or 0x7C => v | (1u << 2),
            0x130 => 0x1001,
            SyncInterrupt => v | syncEnded,
            0x3FC => 0x0201_2310,
            _ => v,
        };
    }

    /// <summary>Called after a write that sets a cache up or starts its invalidation or write-back, with the register's
    /// offset.</summary>
    public Action<uint>? CacheControlled { get; set; }

    /// <summary>Called when a cache was switched on or off, or a core's bus to it.</summary>
    public Action? AccessChanged { get; set; }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (Group(offset) is int group)
        {
            uint register = (offset - IllegalEnable) % 12;
            if (0 == register) Ram.Set(offset, value);
            else if (4 == register) raised[group] &= ~value;
            return WriteEffect.None;
        }
        uint before = Ram.Read(offset);
        var effect = Ram.Write(offset, value);
        if (offset is DataControl or 0x28 or CodeControl or 0x88) CacheControlled?.Invoke(offset);
        // CACHE_SYNC_INT_CTRL: DCACHE_SYNC_INT_ST (bit 3) and ICACHE_SYNC_INT_ST (bit 0), and the bits that clear them (5 and 2).
        if (0x28 == offset && 0 != (value & 7)) syncEnded |= 1 << 3;
        else if (0x88 == offset && 0 != (value & 1)) syncEnded |= 1;
        else if (SyncInterrupt == offset)
        {
            syncEnded &= ~(value >> 2 & 9);
            Ram.Set(offset, value & (1u << 4 | 1u << 1));
        }
        uint access = offset is DataControl or CodeControl ? 1u : offset is DataControl1 or CodeControl1 ? 3u : 0;
        if (0 != ((before ^ Ram.Read(offset)) & access)) AccessChanged?.Invoke();
        return effect;
    }

    /// <summary>The instruction cache (<paramref name="code"/>) or the data cache is off for <paramref name="core"/>.</summary>
    public bool IsOff(int core, bool code) =>
        0 == (Ram.Read(code ? CodeControl : DataControl) & 1) || 0 != (Ram.Read(code ? CodeControl1 : DataControl1) & (1u << core));

    /// <summary><paramref name="core"/> used a cache that is off for it.</summary>
    public void AccessWhileOff(int core, bool code) => raised[1 + core] |= code ? CodeMaskedBit : DataMaskedBit;

    /// <summary><paramref name="core"/> stored to flash at <paramref name="address"/>. If the flash's access control allows it
    /// (<paramref name="permitted"/>), it is the write-back that fails.</summary>
    public void WriteToFlash(int core, uint address, bool code, bool permitted)
    {
        if (!code && permitted)
        {
            raised[0] |= WriteFlashBit;
            return;
        }
        raised[1 + core] |= code ? CodeWriteBit : DataRejectBit;
        if (code) return;
        // The access was a write (4) of what may be executed and read (3).
        Ram.Set(DataRejectStatus + CoreRejects * (uint)core, 4 << 3 | 3);
        Ram.Set(DataRejectStatus + 4 + CoreRejects * (uint)core, address);
    }

    /// <summary>A core used an address whose MMU entry, <paramref name="entry"/>, is invalid.</summary>
    public void EntryFault(uint address, uint entry, bool code)
    {
        raised[0] |= EntryFaultBit;
        // MMU_FAULT_CODE: a core's miss (1), in the instruction cache (8).
        Ram.Set(FaultContent, (code ? 9u : 1u) << 16 | entry);
        Ram.Set(FaultAddress, address);
    }
}

/// <summary>The WDEV (radio) block: only its random number register is modeled (xorshift64), at 0x7C on the
/// ESP32-S3 and 0x110 on the ESP32-S2.</summary>
public sealed class Wdev(uint randomOffset = 0x7C) : EspDevice
{
    readonly RegRam ram = new();
    ulong state = (ulong)Random.Shared.NextInt64() | 1;

    public override uint Read(uint offset)
    {
        if (randomOffset != offset) return ram.Read(offset);
        ulong x = state;
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        state = x;
        return (uint)(x >> 16);
    }

    public override WriteEffect Write(uint offset, uint value) => ram.Write(offset, value);
}

/// <summary>I2C_MST, the master of the analog "regi2c" bus (PLL and ADC trim registers). Bits 23 to 16 of the control
/// word carry data, bit 24 selects a write, and bit 25 is busy. The analog handshakes at 0x40 to 0x5C read as done.
/// <paramref name="doneBits"/> gives, by the control word's low 16 bits (register in bits 8 to 15, block in bits 0 to 7),
/// status bits of analog registers that always read 1, such as calibration done flags.
/// </summary>
public sealed class I2cMaster(IReadOnlyDictionary<uint, byte>? doneBits = null) : EspDevice
{
    readonly RegRam ram = new();
    readonly Dictionary<uint, byte> analog = [];
    readonly EngineTimer transaction = new();

    // I2C_MST_ANA control: BUSY (bit 25) while a transaction is on the bus, and WR (bit 24).
    const uint BusBusy = 1u << 25;

    /// <summary>The byte last written to a register of an analog block.</summary>
    public byte AnalogRegister(uint block, uint register) => analog.GetValueOrDefault(register << 8 | block);

    /// <summary>The APB ticks of a transaction, for which BUSY reads 1; none by default.</summary>
    public Func<ulong>? TransactionTicks { get; init; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override void Tick(ulong ticks) => transaction.Tick(ticks);

    public override ulong? NextDeadline => transaction.Deadline;

    public override uint Read(uint offset)
    {
        if (0 == offset)
        {
            uint control = ram.Read(0);
            uint busy = transaction.Busy ? BusBusy : 0;
            if (0 != (control & (1u << 24))) return control & ~BusBusy | busy;
            byte data = (byte)(analog.GetValueOrDefault(control & 0xFFFF) | (doneBits?.GetValueOrDefault(control & 0xFFFF) ?? 0));
            return control & ~(0xFFu << 16) & ~BusBusy | busy | (uint)data << 16;
        }
        if (0x40 <= offset && 0x5C >= offset) return (ram.Read(offset) & 0x3FFF_FFFF) | (7u << 24);
        return ram.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        if (0 == offset) transaction.Start(TransactionTicks?.Invoke() ?? 0, static () => { });
        if (0 == offset && 0 != (value & (1u << 24))) analog[value & 0xFFFF] = (byte)(value >> 16);
        return ram.Write(offset, value);
    }
}

/// <summary>The one register of the RF front end (FE) block that the WiFi library polls, at +0x174: bit 16 reads as
/// done.</summary>
public sealed class FrontEnd : EspDevice
{
    uint word;

    public override uint Read(uint offset) => word | (1u << 16);

    public override WriteEffect Write(uint offset, uint value)
    {
        word = value;
        return WriteEffect.None;
    }
}

/// <summary>The interrupt matrix: for each core, the CPU interrupt number each source is routed to, and the status
/// registers of the live sources. The defaults are the ESP32-S3's: 99 sources, two cores (core 1's map at 0x800), and
/// the status registers at 0x18C.</summary>
public sealed class InterruptMatrix(int sources = 99, int cores = 2, uint statusOffset = 0x18C, uint uninitializedRoute = 6,
    uint dateOffset = 0x7FC, uint date = 0x0200_7210) : EspDevice
{
    public readonly int Sources = sources;
    public readonly uint[][] Map = Enumerable.Range(0, cores).Select(_ => Enumerable.Repeat(uninitializedRoute, sources).ToArray()).ToArray();
    readonly RegRam ram = new();
    public uint[] Status = new uint[4];

    public override uint Read(uint offset)
    {
        int core = 0x800 <= offset && 1 < Map.Length ? 1 : 0;
        uint o = offset - 0x800 * (uint)core;
        int index = (int)(o >> 2);
        if (Sources > index) return Map[core][index];
        if (statusOffset <= o && statusOffset + 16 > o) return Status[(o - statusOffset) >> 2];
        return dateOffset == o ? date : ram.Read(offset);
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        int core = 0x800 <= offset && 1 < Map.Length ? 1 : 0;
        uint o = offset - 0x800 * (uint)core;
        int index = (int)(o >> 2);
        if (Sources > index) Map[core][index] = value & 0x1F;
        else ram.Set(offset, value);
        return WriteEffect.InterruptMap;
    }
}

/// <summary>
/// The Wi-Fi MAC (0x60033000 to 0x60034FFF), only as far as starting the Wi-Fi driver needs it, with no radio: its
/// registers are memory, and the hardware reads as ready (0xD14 bit 0).
/// </summary>
public sealed class WifiMac
{
    readonly RegRam[] ram = [new(), new()];

    public EspDevice Page(int page) => new PageView(this, (uint)page << 12);

    uint Get(uint offset) => ram[offset >> 12].Read(offset);

    void Set(uint offset, uint value) => ram[offset >> 12].Set(offset, value);

    public uint Read(uint offset) => offset switch
    {
        0xD14 => Get(offset) | 1,
        _ => Get(offset),
    };

    public void Write(uint offset, uint value) => Set(offset, value);

    sealed class PageView(WifiMac mac, uint start) : EspDevice
    {
        public override uint Read(uint offset) => mac.Read(start + (offset & 0xFFF));

        public override WriteEffect Write(uint offset, uint value)
        {
            mac.Write(start + (offset & 0xFFF), value);
            return WriteEffect.None;
        }
    }
}
