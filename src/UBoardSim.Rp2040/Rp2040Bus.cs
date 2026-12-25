// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 Datasheet, section 2.2 (address map) and 2.1.2 (atomic register access).

using UBoardSim.Arm;
using UBoardSim.Rp2040.Peripherals;
using UBoardSim.Debug;

namespace UBoardSim.Rp2040;

/// <summary>
/// The RP2040's address map, shared by both cores: the 16 KB boot ROM at 0, the flash through the XIP window at
/// 0x10000000 (and its aliases to 0x13FFFFFF), XIP_CTRL and the cache's tags (<see cref="XipCache"/>), the 16 KB XIP
/// cache as SRAM at 0x15000000 (mirrored through 0x15FFFFFF), the SSI at 0x18000000, the 264 KB of SRAM (striped at 0x20000000, its four 64 KB banks
/// one after another at 0x21000000), the APB and AHB peripherals at 0x40000000 and 0x50000000 with their atomic aliases (+0x1000 XOR, +0x2000 set, +0x3000
/// clear), and SIO at 0xD0000000, which <see cref="CoreBus"/> gives each core its own view of. An 8 or 16-bit write
/// to a peripheral writes the byte or halfword to every lane of the word, as the hardware does. Writes to the ROM and
/// the XIP window are ignored (the boot ROM is read-only, and TinyUSB writes through a null endpoint control pointer
/// for endpoint 0); an address with nothing behind it faults.
/// </summary>
public sealed class Rp2040Bus
{
    public const uint RomSize = 0x4000, SramSize = 264 * 1024;
    public readonly byte[] Rom = new byte[RomSize];
    /// <summary>SRAM0 to SRAM3 (64 KB each) one after another, then SRAM4 and SRAM5 (4 KB each).</summary>
    public readonly byte[] Sram = new byte[SramSize];
    public readonly byte[] XipSram = new byte[0x4000];
    public readonly byte[] UsbRam = new byte[0x1000];
    public QspiFlash Flash { get; }
    public Sio Sio { get; }
    readonly Dictionary<uint, IRpDevice> devices = [];

    /// <summary>XIP_CTRL and the XIP cache's tags, which count the cores' and the DMA's XIP accesses.</summary>
    public XipCache XipCache { get; }

    /// <summary>BUSCTRL, whose performance counters count the cores' and the DMA's accesses.</summary>
    public BusControl Control { get; } = new();

    /// <summary>The crossbar's ports as the cores and the DMA share them.</summary>
    public BusArbiter Arbiter { get; }

    /// <summary>The crossbar's ports as the two cores compete for them.</summary>
    public CoreContest Contest { get; }

    /// <summary>Whether both cores run now, so that their accesses may meet (<see cref="Contest"/>).</summary>
    public bool CoresCompete { get; set; }

    /// <summary>A peripheral or SIO register was accessed since the chip last read the interrupt lines.</summary>
    public bool InterruptsDirty { get; set; } = true;

    /// <summary>Called with the address, and whether the access writes, before an access to SIO or to a peripheral's
    /// registers.</summary>
    public Action<uint, bool>? RegisterAccess { get; set; }

    public Rp2040Bus(QspiFlash flash, Ssi ssi, Sio sio)
    {
        Flash = flash;
        Sio = sio;
        XipCache = new XipCache(flash, ssi);
        Arbiter = new BusArbiter(false, (int)BusPort.Apb, (int)BusPort.FastPeripherals) { InterruptRaised = () => InterruptsDirty = true };
        Contest = new CoreContest(false, (port, _, first) =>
        {
            if (first) Control.CountContested((BusPort)port);
        });
        Control.PriorityChanged = value => Arbiter.Priority = Contest.Priority = value;
    }

    /// <summary>Places <paramref name="device"/> at <paramref name="baseAddress"/> (a 16 KB-aligned block).</summary>
    public void Map(uint baseAddress, IRpDevice device) => devices[baseAddress] = device;

    /// <summary>The offset in <see cref="Sram"/> of an SRAM address, or -1.</summary>
    static int SramOffset(uint address)
    {
        if (0x2000_0000 <= address && 0x2004_0000 > address)
        {
            // Striped: consecutive words rotate through the four banks.
            uint offset = address - 0x2000_0000;
            uint bank = (offset >> 2) & 3, word = offset >> 4;
            return (int)(bank * 0x10000 + word * 4 + (offset & 3));
        }
        if (0x2004_0000 <= address && 0x2004_2000 > address) return (int)(address - 0x2000_0000);
        if (0x2100_0000 <= address && 0x2104_2000 > address) return (int)(address - 0x2100_0000);
        return -1;
    }

    /// <summary>The memory array and offset behind <paramref name="address"/>, or null for a device or nothing.
    /// </summary>
    byte[]? Memory(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = SramOffset(address);
        if (0 <= offset) return Sram;
        if (RomSize > address)
        {
            offset = (int)address;
            writable = false;
            return Rom;
        }
        if (0x1000_0000 <= address && 0x1400_0000 > address)
        {
            offset = (int)((address & 0xFF_FFFF) % (uint)Flash.Data.Length);
            writable = false;
            return Flash.Data;
        }
        if (0x1500_0000 == (address & 0xFF00_0000))
        {
            offset = (int)(address & 0x3FFF);
            return XipSram;
        }
        if (0x5010_0000 <= address && 0x5010_1000 > address)
        {
            offset = (int)(address - 0x5010_0000);
            return UsbRam;
        }
        return null;
    }

    IRpDevice? Device(uint address, out uint offset, out int alias)
    {
        offset = address & 0xFFF;
        alias = (int)((address >> 12) & 3);
        if (0x1400_0000 == (address & 0xFFFF_C000))
        {
            alias = 0;
            return XipCache;
        }
        return devices.GetValueOrDefault(address & 0xFFFF_C000);
    }

    public uint Read32(int core, uint address)
    {
        if (0xD000_0000 == (address & 0xFFFF_F000))
        {
            InterruptsDirty = true;
            RegisterAccess?.Invoke(address, false);
            return Sio.Read(core, address & 0xFFF);
        }
        var memory = Memory(address, out int offset, out _);
        if (null != memory)
        {
            if (memory.Length < offset + 4) throw new ArmBusException(address);
            return BitConverter.ToUInt32(memory, offset);
        }
        if (Device(address, out uint deviceOffset, out _) is { } device)
        {
            RegisterAccess?.Invoke(address, false);
            if (device is not IRpReadEffects effects || effects.ReadHasEffects(deviceOffset)) InterruptsDirty = true;
            return device.Read(deviceOffset);
        }
        if (0xE000_0000 <= address) return 0;
        throw new ArmBusException(address);
    }

    public void Write32(int core, uint address, uint value)
    {
        if (0xD000_0000 == (address & 0xFFFF_F000))
        {
            InterruptsDirty = true;
            RegisterAccess?.Invoke(address, true);
            Sio.Write(core, address & 0xFFF, value);
            return;
        }
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (RomSize > address) return;
            if (!writable) return;
            if (memory.Length < offset + 4) throw new ArmBusException(address, true);
            BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
            return;
        }
        if (Device(address, out uint deviceOffset, out int alias) is { } device)
        {
            RegisterAccess?.Invoke(address, true);
            InterruptsDirty = true;
            if (0 != alias && device is IRpAtomicDevice atomic)
            {
                atomic.WriteAtomic(deviceOffset, value, alias);
                return;
            }
            switch (alias)
            {
                case 0: device.Write(deviceOffset, value); break;
                case 1: device.Write(deviceOffset, device.Read(deviceOffset) ^ value); break;
                case 2: device.Write(deviceOffset, device.Read(deviceOffset) | value); break;
                default: device.Write(deviceOffset, device.Read(deviceOffset) & ~value); break;
            }
            return;
        }
        if (0xE000_0000 <= address) return;
        throw new ArmBusException(address, true);
    }

    public byte Read8(int core, uint address)
    {
        var memory = Memory(address, out int offset, out _);
        if (null != memory) return memory[offset];
        return (byte)(Read32(core, address & ~3u) >> (int)(8 * (address & 3)));
    }

    public ushort Read16(int core, uint address)
    {
        var memory = Memory(address, out int offset, out _);
        if (null != memory) return BitConverter.ToUInt16(memory, offset);
        return (ushort)(Read32(core, address & ~3u) >> (int)(8 * (address & 2)));
    }

    public void Write8(int core, uint address, byte value)
    {
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (RomSize > address) return;
            if (writable) memory[offset] = value;
            return;
        }
        Write32(core, address & ~3u, value * 0x0101_0101u);
    }

    public void Write16(int core, uint address, ushort value)
    {
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (RomSize > address) return;
            if (writable) BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
            return;
        }
        Write32(core, address & ~3u, value * 0x0001_0001u);
    }
}

/// <summary>One core's view of the bus: the same memory and peripherals, its own SIO. With
/// <see cref="Watcher"/> set, the core's data accesses (not its instruction fetches) are reported to a debugger's
/// watchpoints.</summary>
public sealed class CoreBus(Rp2040Bus bus, int core) : IArmBus, IBusPorts
{
    /// <summary>The debugger's control, for its watchpoints; null for a bus without them.</summary>
    public CoreExecutionControl? Watcher { get; init; }

    /// <summary>The address of the last instruction halfword fetched, and what it was.</summary>
    uint lastFetch = 1;
    ushort lastHalfword;

    /// <summary>B with a condition: 1101 cccc, but for conditions 14 (undefined) and 15 (SVC).</summary>
    static bool IsConditionalBranch(ushort instruction) => 0xD000 <= instruction && 0xDE00 > instruction;

    static bool InXipWindow(uint address) => 0x1000_0000 == (address & 0xFC00_0000);

    /// <summary>Whether this bus is a core's, which waits for the DMA.</summary>
    public bool IsCore { get; init; }

    /// <summary>The cycle of clk_sys the master's present access or instruction starts in, which times its accesses to the flash;
    /// null takes the chip's.</summary>
    public Func<ulong>? Cycle { get; init; }

    ulong Now => (Cycle?.Invoke() ?? bus.XipCache.Cycle?.Invoke() ?? 0) + (ulong)waitCycles;

    int waitCycles;

    /// <summary>
    /// What an access costs and counts beyond its own cycle, as measured on a Pico from SRAM (tools/measurements/rp_bus): an
    /// APB access waits 2 cycles to read and 3 to write, and a write to an atomic alias of the UARTs, the SPI and I2C
    /// controllers, or the SSI 2 more for the read-modify-write; a read of the USB RAM waits 1; and the ADC's registers are behind a
    /// crossing into clk_adc. The SSI's waits for a write are taken to be the APB's. An access to the XIP window is counted in
    /// the XIP cache, with its stall when it reads the flash or meets a flush.
    /// </summary>
    void Account(uint address, bool write)
    {
        switch (address >> 28)
        {
            case 0x4:
                waitCycles += ApbCycles(address, write) - 1;
                break;
            case 0x5:
                if (!write && 0x5010_0000 == (address & 0xFFFF_0000)) ++waitCycles;
                break;
            case 0x1:
                AccountXip(address, write);
                break;
        }
        if (bus.Control.Counting && Port(address) is BusPort port) bus.Control.Count(port);
    }

    const int ApbReadCycles = 3, ApbWriteCycles = 4, AtomicCycles = 2;

    /// <summary>The cycles an APB access holds the bus.</summary>
    int ApbCycles(uint address, bool write)
    {
        const uint uart0 = 0x4003_4000, adc = 0x4004_C000, blockMask = 0xFFFF_C000, aliases = 0x3000;
        if (adc == (address & blockMask)) return AdcCycles();
        if (!write) return ApbReadCycles;
        return ApbWriteCycles + (uart0 <= address && adc > address && 0 != (address & aliases) ? AtomicCycles : 0);
    }

    /// <summary>The clocks, for the ADC's crossing; null takes clk_adc to run at clk_sys.</summary>
    public Clocks? Clocks { get; init; }

    /// <summary>The time of an access to the ADC, fitted to a Pico's 21.6 cycles at 125 and 48 MHz.</summary>
    int AdcCycles()
    {
        const double adcCycles = 8.3;
        double ratio = Clocks is { AdcHz: not 0 } clocks ? (double)clocks.SysHz / clocks.AdcHz : 1;
        return (int)Math.Round(adcCycles * ratio);
    }

    void AccountXip(uint address, bool write)
    {
        const uint sram = 0x15, xipControl = 0x14, ssi = 0x18, flushOffset = 0x04;
        if (InXipWindow(address))
        {
            if (write)
            {
                if (!bus.XipCache.WriteAccess(address)) throw new ArmBusException(address, true);
                return;
            }
            waitCycles += bus.XipCache.FlushWaitCycles;
            if (bus.XipCache.Access(address)) waitCycles += bus.XipCache.TransferCycles(address, Now);
            return;
        }
        switch (address >> 24)
        {
            case sram when !bus.XipCache.SramAccessible: throw new ArmBusException(address, write);
            case xipControl when !write && flushOffset == (address & 0xFFF): waitCycles += bus.XipCache.FlushWaitCycles; break;
            case ssi:
                waitCycles += write ? ApbWriteCycles - 1 + (0 != (address & 0x3000) ? AtomicCycles : 0) : ApbReadCycles - 1;
                break;
        }
    }

    /// <summary>The crossbar port an address is behind, or null for SIO and addresses with nothing there.</summary>
    static BusPort? Port(uint address) => (address >> 24) switch
    {
        0x00 => BusPort.Rom,
        >= 0x10 and <= 0x18 => BusPort.Xip,
        0x20 when 0x2004_0000 > address => BusPort.Sram0 - (int)((address >> 2) & 3),
        0x20 => 0x2004_1000 > address ? BusPort.Sram4 : BusPort.Sram5,
        0x21 => 0x2104_0000 > address ? BusPort.Sram0 - (int)((address >> 16) & 3)
            : 0x2104_1000 > address ? BusPort.Sram4 : BusPort.Sram5,
        0x40 => BusPort.Apb,
        0x50 => BusPort.FastPeripherals,
        _ => null,
    };

    public int TakeWaitCycles()
    {
        int cycles = waitCycles;
        waitCycles = 0;
        return cycles;
    }

    /// <summary>A data access: what it costs, and on a core's bus its wait for the DMA and the other core.</summary>
    void AccountData(uint address, bool write)
    {
        int before = waitCycles;
        ulong cycle = IsCore && null != bus.Arbiter.Runner ? Now : 0;
        if (IsCore && bus.CoresCompete && Port(address) is BusPort port) CompeteForData(port, address, write);
        else Account(address, write);
        if (IsCore && bus.Arbiter.Runner is { } dma) waitCycles += dma.DelayCore(core, address, cycle, 1 + waitCycles - before);
    }

    public int PortOf(uint address) => (int?)Port(address) ?? -1;

    public byte Read8(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 1, false);
        AccountData(address, false);
        return bus.Read8(core, address);
    }

    public ushort Read16(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 2, false);
        AccountData(address, false);
        return bus.Read16(core, address);
    }

    public uint Read32(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 4, false);
        AccountData(address, false);
        return bus.Read32(core, address);
    }

    public void Write8(uint address, byte value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 1, true);
        AccountData(address, true);
        bus.Write8(core, address, value);
    }

    public void Write16(uint address, ushort value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 2, true);
        AccountData(address, true);
        bus.Write16(core, address, value);
    }

    public void Write32(uint address, uint value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 4, true);
        AccountData(address, true);
        bus.Write32(core, address, value);
    }

    /// <summary>
    /// An instruction fetch. The Cortex-M0+ fetches a word at a time, so a halfword that follows the last one in the
    /// same word takes no new access; any other fetch reads its word, which the XIP cache counts. When a conditional
    /// branch in a word's upper halfword is taken, the core has already fetched the next word, which counts (and stalls on
    /// a miss) too: a Pico counted 3 accesses an iteration for a loop of two words whose branch ends the second, and 3 for
    /// a loop of three words whose branch starts the third (tools/measurements/rp_xip and rp_audit2). An unconditional
    /// branch or a POP of PC there fetched nothing more (rp_bus).
    /// </summary>
    public ushort Fetch16(uint address)
    {
        bool sequential = lastFetch + 2 == address;
        bool sameWord = sequential && 0 != (address & 2);
        if (IsCore && bus.CoresCompete) return CompeteForFetch(address, sequential);
        if (!sequential && 0 != (lastFetch & 2) && IsConditionalBranch(lastHalfword)) Account(lastFetch + 2, false);
        lastFetch = address;
        if (!sameWord) Account(address, false);
        return lastHalfword = bus.Read16(core, address);
    }

    // ------------------------------------------------------------------------------------------------ The other core
    //
    // While both cores run, each access has its own cycle. The core has one bus for instructions and data. It asks for the next
    // word of instructions when the lower halfword of the present one executes, or after that instruction's data accesses, and a
    // word may execute 2 cycles after it was asked for.

    const uint NoWord = uint.MaxValue;

    /// <summary>The cycle the core's present instruction starts in, on the chip's count for <see cref="CoreContest"/>.</summary>
    public ulong InstructionCycle
    {
        get => instructionCycle;
        set
        {
            instructionCycle = value;
            StalledCycles = 0;
        }
    }

    ulong instructionCycle;

    /// <summary>The cycles the present instruction has waited for its fetch and for the other core, by which its accesses come later.
    /// </summary>
    public int StalledCycles { get; private set; }

    /// <summary>The cycle from which the core's bus takes its next access, the instruction whose data accesses ended in it, and the
    /// cycle the last fetched instruction started in.</summary>
    ulong busFree, dataInstruction, lastFetchCycle;

    /// <summary>The word asked for last, and the cycle from which it may execute.</summary>
    uint requestedWord = NoWord;
    ulong wordReady;

    int DataMaster => 2 * core;
    int FetchMaster => 2 * core + 1;

    /// <summary>B, BX, BLX, and a POP that loads PC, after which the core fetches nothing more.</summary>
    static bool IsUnconditionalBranch(ushort instruction) =>
        0xE000 == (instruction & 0xF800) || 0x4700 == (instruction & 0xFF00) || 0xBD00 == (instruction & 0xFF00);

    /// <summary>What an access costs beyond its own cycle, without adding it to the instruction's.</summary>
    int CostOf(uint address, bool write)
    {
        int before = waitCycles;
        Account(address, write);
        int cost = waitCycles - before;
        waitCycles = before;
        return cost;
    }

    /// <summary>Takes up what the other core's accesses put off this core's last ones by. Returns the cycles the core stalls for.</summary>
    public int TakeOwedCycles()
    {
        int fetch = bus.Contest.TakeOwed(FetchMaster), data = bus.Contest.TakeOwed(DataMaster);
        wordReady += (ulong)fetch;
        busFree += (ulong)(fetch + data);
        return data;
    }

    void CompeteForData(BusPort port, uint address, bool write)
    {
        ulong now = InstructionCycle + (ulong)waitCycles;
        // The accesses of an LDM or STM follow one another; its cycles are the instruction's own.
        ulong due = dataInstruction == InstructionCycle && 0 != InstructionCycle ? busFree : now;
        int cost = CostOf(address, write);
        ulong start = bus.Contest.Take((int)port, DataMaster, Math.Max(due, busFree), 1 + cost);
        busFree = start + 1 + (ulong)cost;
        dataInstruction = InstructionCycle;
        waitCycles += (int)(start - due) + cost;
        StalledCycles += (int)(start - due);
    }

    /// <summary>A load or store of the core's own registers (SysTick, the NVIC) takes a turn of the core's bus too.</summary>
    public void PrivateAccess()
    {
        if (bus.CoresCompete) busFree = Math.Max(busFree, InstructionCycle + (ulong)waitCycles) + 1;
    }

    void RequestWord(uint word, ulong cycle)
    {
        uint address = word << 2;
        ulong start = Math.Max(cycle, busFree);
        int cost = CostOf(address, false);
        if (Port(address) is BusPort port) start = bus.Contest.Take((int)port, FetchMaster, start, 1 + cost);
        busFree = start + 1 + (ulong)cost;
        wordReady = busFree + 1;
        requestedWord = word;
    }

    ushort CompeteForFetch(uint address, bool sequential)
    {
        const ulong fetchCycles = 2;
        ushort halfword = bus.Read16(core, address);
        uint word = address >> 2;
        bool upper = 0 != (address & 2);
        ulong now = InstructionCycle + (ulong)waitCycles;
        if (!sequential || (!upper && word != requestedWord)) RequestWord(word, now - Math.Min(now, fetchCycles));
        if ((!sequential || !upper) && wordReady > now)
        {
            waitCycles += (int)(wordReady - now);
            StalledCycles += (int)(wordReady - now);
            now = wordReady;
        }
        // A branch to an upper halfword needs the next word at once.
        if (upper && !IsUnconditionalBranch(halfword)) RequestWord(word + 1, sequential ? lastFetchCycle : now - Math.Min(now, 1));
        lastFetch = address;
        lastFetchCycle = now;
        return lastHalfword = halfword;
    }
}
