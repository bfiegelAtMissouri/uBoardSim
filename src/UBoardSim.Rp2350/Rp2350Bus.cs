// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 2.2 (address map) and 2.1.3 (atomic register access).

using UBoardSim.Arm;
using BusArbiter = UBoardSim.Rp2040.Peripherals.BusArbiter;
using IBusPorts = UBoardSim.Rp2040.Peripherals.IBusPorts;
using CoreContest = UBoardSim.Rp2040.Peripherals.CoreContest;
using IRpDevice = UBoardSim.Rp2040.Peripherals.IRpDevice;
using IRpReadEffects = UBoardSim.Rp2040.Peripherals.IRpReadEffects;
using IRpAtomicDevice = UBoardSim.Rp2040.Peripherals.IRpAtomicDevice;
using ISecurityLevelDevice = UBoardSim.Rp2040.Peripherals.ISecurityLevelDevice;
using IRpNarrowWriteDevice = UBoardSim.Rp2040.Peripherals.IRpNarrowWriteDevice;
using QspiFlash = UBoardSim.Rp2040.Peripherals.QspiFlash;
using Uart = UBoardSim.Rp2040.Peripherals.Uart;
using UBoardSim.Rp2350.Peripherals;
using UBoardSim.Debug;

namespace UBoardSim.Rp2350;

/// <summary>
/// The RP2350's address map, shared by both cores: the 32 KB boot ROM at 0 (writes are ignored, which the boot ROM
/// relies on); the XIP subsystem's windows at 0x10000000 (<see cref="Peripherals.Xip"/>); 520 KB of SRAM at 0x20000000; the APB and AHB peripherals at 0x40000000 and 0x50000000 with
/// their atomic aliases (+0x1000 XOR, +0x2000 set, +0x3000 clear), including the boot RAM and its registers, the
/// OTP data windows, and the USB RAM; and SIO at 0xD0000000 (and, for the Secure state, the Non-secure bank at 0xD0020000), which
/// <see cref="CoreBus"/> gives each core its own view of. The private peripheral bus beyond what the core handles
/// itself has the core's EPPB registers, and otherwise reads as 0 and ignores writes. An 8 or 16-bit write to a peripheral writes the byte or
/// halfword to every lane of the word. An address with nothing behind it faults.
/// </summary>
public sealed class Rp2350Bus
{
    public const uint RomSize = 0x8000, SramSize = 520 * 1024, BootRamSize = 0x400;
    public readonly byte[] Rom = new byte[RomSize];
    public readonly byte[] Sram = new byte[SramSize];
    public readonly byte[] BootRam = new byte[BootRamSize];
    public readonly byte[] UsbRam = new byte[0x1000];
    public Xip Xip { get; }
    public Otp Otp { get; }
    public Sio Sio { get; }

    /// <summary>The cores' exclusive reservations.</summary>
    public ExclusiveMonitor Exclusives { get; } = new();

    /// <summary>BUSCTRL.</summary>
    public BusControl Control { get; } = new();

    /// <summary>The crossbar's ports as the cores and the DMA share them.</summary>
    public BusArbiter Arbiter { get; }

    /// <summary>The crossbar's ports as the two cores compete for them.</summary>
    public CoreContest Contest { get; }

    /// <summary>Whether both cores run now, so that their accesses may meet (<see cref="Contest"/>).</summary>
    public bool CoresCompete { get; set; }

    /// <summary>ACCESSCTRL.</summary>
    public Accessctrl AccessControl { get; } = new();

    /// <summary>Each Cortex-M33's EPPB registers.</summary>
    public ExternalPrivateBus[] PrivateBuses { get; } = [new(), new()];
    readonly Dictionary<uint, IRpDevice> devices = [];

    /// <summary>Called with the address, and whether the access writes, before an access to SIO or to a peripheral's
    /// registers.</summary>
    public Action<uint, bool>? RegisterAccess { get; set; }

    /// <summary>A peripheral or SIO register was accessed since the chip last read the interrupt lines.</summary>
    public bool InterruptsDirty { get; set; } = true;

    public Rp2350Bus(Xip xip, Otp otp, Sio sio)
    {
        Xip = xip;
        Otp = otp;
        Sio = sio;
        Arbiter = new BusArbiter(true, (int)BusPort.Apb, (int)BusPort.FastPeripherals) { InterruptRaised = () => InterruptsDirty = true };
        Contest = new CoreContest(true, (port, accesses, first) => Control.CountContested((BusPort)port, accesses, first), (int)BusPort.Apb);
        Control.PriorityChanged = value => Arbiter.Priority = Contest.Priority = value;
    }

    /// <summary>Places <paramref name="device"/> at <paramref name="baseAddress"/> (a 16 KB-aligned block).</summary>
    public void Map(uint baseAddress, IRpDevice device) => devices[baseAddress] = device;

    /// <summary>The memory array and offset behind <paramref name="address"/>, or null for a device, the XIP windows,
    /// or nothing.</summary>
    byte[]? Memory(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = 0;
        if (0x2000_0000 <= address && 0x2000_0000 + SramSize > address)
        {
            offset = (int)(address - 0x2000_0000);
            return Sram;
        }
        if (RomSize > address)
        {
            offset = (int)address;
            writable = false;
            return Rom;
        }
        if (0x5010_0000 <= address && 0x5010_1000 > address)
        {
            offset = (int)(address - 0x5010_0000);
            return UsbRam;
        }
        if (0x400E_0000 <= address && 0x400E_0000 + BootRamSize > address)
        {
            offset = (int)(address - 0x400E_0000);
            return BootRam;
        }
        return null;
    }

    static bool InXip(uint address) => 0x1000_0000 == (address & 0xF000_0000);

    /// <summary>Writes to the XIP windows. Returns false for an address outside them.</summary>
    bool WriteXip(uint address, uint value, int size)
    {
        if (!InXip(address)) return false;
        if (!Xip.Write(address, value, size)) throw new ArmBusException(address, true);
        return true;
    }

    IRpDevice? Device(uint address, out uint offset, out int alias)
    {
        offset = address & 0xFFF;
        alias = (int)((address >> 12) & 3);
        return devices.GetValueOrDefault(address & 0xFFFF_C000);
    }

    static bool IsSio(uint address) => 0xD000_0000 == (address & 0xFFFD_F000);

    /// <summary>An access to SIO, whose bank is the one of the access's security state, or at +0x20000 the Non-secure one, which only
    /// the Secure state reaches there.</summary>
    BusAccess SioView(BusAccess access, uint address, bool write)
    {
        const uint nonSecureMirror = 0x2_0000;
        bool mirror = 0 != (address & nonSecureMirror);
        if (mirror && access.NonSecure) throw new ArmBusException(address, write);
        var view = access with { NonSecure = access.NonSecure || mirror };
        if (Sio.Refuses(view.Core, address & 0xFFF, view.NonSecure)) throw new ArmBusException(address, write);
        return view;
    }

    static bool IsAccessControl(uint address) => Accessctrl.Base == (address & 0xFFFF_C000);

    static bool IsOtpData(uint address) => 0x4013_0000 <= address && 0x4014_0000 > address;

    /// <summary>The boot RAM's atomic aliases (0x400E1000 to 0x400E3FFF over its 1 KB).</summary>
    bool BootRamAlias(uint address, out int offset, out int alias)
    {
        offset = (int)(address & 0xFFF);
        alias = (int)((address >> 12) & 3);
        return 0x400E_0000 == (address & 0xFFFF_C000) && 0 != alias && BootRamSize > offset;
    }

    public uint Read32(BusAccess access, uint address)
    {
        if (IsSio(address))
        {
            InterruptsDirty = true;
            var view = SioView(access, address, false);
            RegisterAccess?.Invoke(address, false);
            return Sio.Read(view.Core, address & 0xFFF, view.NonSecure);
        }
        var memory = Memory(address, out int offset, out _);
        if (null != memory)
        {
            if (memory.Length < offset + 4) throw new ArmBusException(address);
            return BitConverter.ToUInt32(memory, offset);
        }
        if (InXip(address)) return Xip.Read(address, 4) ?? throw new ArmBusException(address);
        if (IsOtpData(address))
        {
            InterruptsDirty = true;
            return Otp.ReadWindow(address, access.NonSecure);
        }
        if (IsAccessControl(address)) return AccessControl.Read(address & 0xFFF);
        if (BootRamAlias(address, out int bootOffset, out _)) return BitConverter.ToUInt32(BootRam, bootOffset);
        if (Device(address, out uint deviceOffset, out _) is { } device)
        {
            RegisterAccess?.Invoke(address, false);
            if (device is not IRpReadEffects effects || effects.ReadHasEffects(deviceOffset)) InterruptsDirty = true;
            if (device is ISecurityLevelDevice graded)
                return graded.Refuses(deviceOffset, access.Level, false) ? throw new ArmBusException(address) : graded.Read(deviceOffset, access.Level);
            uint value = device.Read(deviceOffset);
            return access.NonSecure && device is ISecurityFilter filter ? value & filter.NonSecureBits(deviceOffset) : value;
        }
        // The private peripheral bus outside the core's own System Control Space (including its non-secure alias).
        if (0xE000_0000 == (address & 0xF000_0000))
            return ReachesPrivateBus(access, address, false) ? PrivateBuses[access.Core].Read(address & 0xFFC) : 0;
        throw new ArmBusException(address);
    }

    public void Write32(BusAccess access, uint address, uint value)
    {
        if (IsSio(address))
        {
            InterruptsDirty = true;
            var view = SioView(access, address, true);
            RegisterAccess?.Invoke(address, true);
            Sio.Write(view.Core, address & 0xFFF, value, view.NonSecure);
            return;
        }
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (!writable) return;
            if (memory.Length < offset + 4) throw new ArmBusException(address, true);
            BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
            return;
        }
        if (WriteXip(address, value, 4)) return;
        if (BootRamAlias(address, out int bootOffset, out int bootAlias))
        {
            uint current = BitConverter.ToUInt32(BootRam, bootOffset);
            uint result = bootAlias switch { 1 => current ^ value, 2 => current | value, _ => current & ~value };
            BitConverter.TryWriteBytes(BootRam.AsSpan(bootOffset), result);
            return;
        }
        if (IsAccessControl(address))
        {
            InterruptsDirty = true;
            AccessControl.Write(access, address & 0xFFF, value, (int)((address >> 12) & 3));
            return;
        }
        if (Device(address, out uint deviceOffset, out int alias) is { } device)
        {
            RegisterAccess?.Invoke(address, true);
            InterruptsDirty = true;
            if (device is ISecurityLevelDevice graded)
            {
                if (graded.Refuses(deviceOffset, access.Level, true)) throw new ArmBusException(address, true);
                graded.WriteAtomic(deviceOffset, value, alias, access.Level);
                return;
            }
            if (access.NonSecure && device is ISecurityFilter filter)
            {
                // The bits of the Secure state keep their value; a write of 1 to clear must not reach them either.
                uint reached = filter.NonSecureBits(deviceOffset), before = device.Read(deviceOffset);
                uint result = alias switch { 0 => value, 1 => before ^ value, 2 => before | value, _ => before & ~value };
                device.Write(deviceOffset, (result & reached) | (filter.WriteClears(deviceOffset) ? 0 : before & ~reached));
                return;
            }
            if (device is IRpAtomicDevice atomic)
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
        if (0xE000_0000 == (address & 0xF000_0000))
        {
            if (!ReachesPrivateBus(access, address, true)) return;
            InterruptsDirty = true;
            PrivateBuses[access.Core].Write(address & 0xFFC, value);
            return;
        }
        throw new ArmBusException(address, true);
    }

    /// <summary>Whether an access is a core's to its own EPPB registers, which unprivileged code may not make.</summary>
    static bool ReachesPrivateBus(BusAccess access, uint address, bool write)
    {
        if (access.Dma || !ExternalPrivateBus.Contains(address)) return false;
        return access.Privileged ? true : throw new ArmBusException(address, write);
    }

    public byte Read8(BusAccess access, uint address)
    {
        var memory = Memory(address, out int offset, out _);
        if (null != memory) return memory[offset];
        if (InXip(address)) return (byte)(Xip.Read(address, 1) ?? throw new ArmBusException(address));
        return (byte)(Read32(access, address & ~3u) >> (int)(8 * (address & 3)));
    }

    public ushort Read16(BusAccess access, uint address)
    {
        var memory = Memory(address, out int offset, out _);
        if (null != memory) return BitConverter.ToUInt16(memory, offset);
        if (InXip(address)) return (ushort)(Xip.Read(address, 2) ?? throw new ArmBusException(address));
        return (ushort)(Read32(access, address & ~3u) >> (int)(8 * (address & 2)));
    }

    public void Write8(BusAccess access, uint address, byte value)
    {
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (writable) memory[offset] = value;
            return;
        }
        if (WriteXip(address, value, 1) || WriteNarrow(address, value, 1)) return;
        Write32(access, address & ~3u, value * 0x0101_0101u);
    }

    public void Write16(BusAccess access, uint address, ushort value)
    {
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (writable) BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
            return;
        }
        if (WriteXip(address, value, 2) || WriteNarrow(address, value, 2)) return;
        Write32(access, address & ~3u, value * 0x0001_0001u);
    }

    /// <summary>A plain (not atomic-alias) byte or halfword write to a device that takes them as such.</summary>
    bool WriteNarrow(uint address, uint value, int size)
    {
        if (IsSio(address) || Device(address, out uint offset, out int alias) is not IRpNarrowWriteDevice device
            || 0 != alias) return false;
        RegisterAccess?.Invoke(address, true);
        InterruptsDirty = true;
        device.WriteNarrow(offset, value, size);
        return true;
    }
}

/// <summary>One core's view of the bus, or the DMA's: the same memory and peripherals, the core's own SIO. Each access has the
/// core's security state and privilege, and ACCESSCTRL refuses those without permission. With
/// <see cref="Watcher"/> set, the core's data accesses (not its instruction fetches) are reported to a debugger's
/// watchpoints.</summary>
public sealed class CoreBus : IArmBus, IBusPorts
{
    readonly Rp2350Bus bus;
    readonly int core;

    public CoreBus(Rp2350Bus bus, int core, bool dma = false)
    {
        this.bus = bus;
        this.core = core;
        present = access = new BusAccess(core, dma);
        bus.AccessControl.Changed += ApplyAccessControl;
        ApplyAccessControl();
    }

    // The accesses as the core makes them, and as they are on the bus, after FORCE_CORE_NS.
    BusAccess present, access;

    /// <summary>Whether ACCESSCTRL may refuse an access. The Secure state's privileged code needs no check while no register
    /// restricts it.</summary>
    bool filtered;

    /// <summary>Whether the Secure state accesses an address as Non-secure memory, by the core's SAU; null for a RISC-V core.
    /// </summary>
    public Func<uint, bool>? MemoryIsNonSecure { get; set; }

    public void SetSecurity(bool nonSecure, bool privileged)
    {
        present = present with { NonSecure = nonSecure, Privileged = privileged };
        ApplyAccessControl();
    }

    void ApplyAccessControl()
    {
        access = present with { NonSecure = present.NonSecure || (!present.Dma && bus.AccessControl.ForcesNonSecure(core)) };
        filtered = access.Dma || access.NonSecure || !access.Privileged || bus.AccessControl.RestrictsSecure;
    }

    void Check(uint address, bool write)
    {
        const uint memoryEnd = 0x3000_0000;
        var checkedAccess = memoryEnd > address && !access.NonSecure && true == MemoryIsNonSecure?.Invoke(address)
            ? access with { NonSecure = true } : access;
        if (!bus.AccessControl.Allows(checkedAccess, address)) throw new ArmBusException(address, write);
    }

    /// <summary>The debugger's control, for its watchpoints; null for a bus without them.</summary>
    public CoreExecutionControl? Watcher { get; init; }

    /// <summary>The clocks, for the wait states of the peripherals in another clock domain; null takes each at clk_sys.
    /// </summary>
    public Clocks? Clocks { get; init; }

    /// <summary>The cycle of clk_sys the core's present instruction, or the DMA's present access, starts at, which times the
    /// accesses to the flash; null for a bus without time, whose accesses only look up the cache.</summary>
    public Func<ulong>? Cycle { get; init; }

    /// <summary>The wait states of a core's access, as measured on a Pico 2 W from SRAM (tools/measurements/rp2350_bus):
    /// an APB read takes 3 cycles and a write 4, an atomic write to a UART, SPI, or I2C register 6, and a read of the USB
    /// RAM 2. ADC, HSTX_CTRL, POWMAN, and OTP registers and the OTP's data windows are behind asynchronous crossings
    /// whose time follows their clocks. An access to the flash takes what the cache and the QMI take. SRAM, SIO, and the other regions take none.
    /// </summary>
    public int AccessWaitCycles(uint address, int size, bool write)
    {
        int cycles = (address >> 28) switch
        {
            0x1 => FlashDataWait(address, size),
            0x4 => ApbCycles(address, write) - 1,
            0x5 => !write && 0x5010_0000 == (address & 0xFFFF_0000) ? 1 : 0,
            _ => 0,
        };
        if (access.Dma) return cycles;
        int waits = cycles;
        if (bus.CoresCompete && BusControl.Port(core, address) is BusPort shared) cycles += WaitForTurn((int)shared, 1 + cycles);
        if (bus.Arbiter.Runner is { } dma && null != Cycle)
        {
            int delay = dma.DelayCore(core, address, Now(), 1 + cycles);
            instructionWait += delay;
            cycles += delay;
            waits += delay;
        }
        if (bus.Control.Counting && BusControl.Port(core, address) is BusPort port) bus.Control.Count(port, waits);
        return cycles;
    }

    int DataMaster => 2 * core;
    int FetchMaster => 2 * core + 1;

    /// <summary>The instruction that made the last data access while both cores ran, and the cycle that access ended in.</summary>
    ulong dataInstruction, dataEnd;

    /// <summary>The cycles a data access waits for the other core's.</summary>
    int WaitForTurn(int port, int length)
    {
        ulong now = Now();
        // The accesses of an LDM or STM follow one another; its cycles are the instruction's own.
        ulong due = dataInstruction == instructionCycle && dataEnd > now ? dataEnd : now;
        ulong start = bus.Contest.Take(port, DataMaster, due, length);
        dataEnd = start + (ulong)length;
        dataInstruction = instructionCycle;
        instructionWait += (int)(start - due);
        return (int)(start - due);
    }

    /// <summary>Takes up what the other core's accesses put off this core's last ones by. Returns the cycles the core stalls for.</summary>
    public int TakeOwedCycles()
    {
        arrival += (ulong)bus.Contest.TakeOwed(FetchMaster);
        return bus.Contest.TakeOwed(DataMaster);
    }

    public int PortOf(uint address) => (int?)BusControl.Port(core, address) ?? -1;

    int ApbCycles(uint address, bool write)
    {
        const uint blockMask = 0xFFFF_8000, uart0 = 0x4007_0000, adc = 0x400A_0000, hstx = 0x400C_0000,
            powman = 0x4010_0000, otp = 0x4012_0000, otpData = 0x4013_0000, otpDataHigh = 0x4013_8000;
        const int readCycles = 3, writeCycles = 4, atomicCycles = 6;
        switch (address & blockMask)
        {
            case adc: return CrossingCycles(0, 8, Clocks?.AdcHz);
            case hstx: return CrossingCycles(write ? 11 : 10, 4, Clocks?.HstxHz);
            case powman: case otp: return CrossingCycles(0, 8, Clocks?.ReferenceHz);
            case otpData: case otpDataHigh: return CrossingCycles(0, 14, Clocks?.ReferenceHz);
        }
        if (!write) return readCycles;
        return uart0 <= address && adc > address && 0 != (address & 0x3000) ? atomicCycles : writeCycles;
    }

    /// <summary>The time of an access through a crossing into another clock domain, in cycles of clk_sys. A clock that
    /// does not run counts as clk_sys, where the chip's access would never end.</summary>
    int CrossingCycles(int systemCycles, int otherCycles, ulong? otherHz)
    {
        double ratio = otherHz is ulong hz and not 0 ? (double)Clocks!.SystemHz / hz : 1;
        return systemCycles + (int)Math.Round(otherCycles * ratio, MidpointRounding.AwayFromZero);
    }

    public byte Read8(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 1, false);
        if (filtered) Check(address, false);
        LookUp(address, 1);
        return bus.Read8(access, address);
    }

    public ushort Read16(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 2, false);
        if (filtered) Check(address, false);
        LookUp(address, 2);
        return bus.Read16(access, address);
    }

    public uint Read32(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 4, false);
        if (filtered) Check(address, false);
        LookUp(address, 4);
        return bus.Read32(access, address);
    }

    public void Write8(uint address, byte value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 1, true);
        if (filtered) Check(address, true);
        LookUp(address, 1);
        bus.Write8(access, address, value);
        ReportWrite(address);
    }

    public void Write16(uint address, ushort value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 2, true);
        if (filtered) Check(address, true);
        LookUp(address, 2);
        bus.Write16(access, address, value);
        ReportWrite(address);
    }

    public void Write32(uint address, uint value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 4, true);
        if (filtered) Check(address, true);
        LookUp(address, 4);
        bus.Write32(access, address, value);
        ReportWrite(address);
    }

    /// <summary>Tells the exclusive monitor of a write.</summary>
    void ReportWrite(uint address)
    {
        if (bus.Exclusives.Reserved) bus.Exclusives.Written(access.Dma ? ExclusiveMonitor.Dma : core, address);
    }

    /// <summary>The cycle of the present instruction, and the waits its fetch and its data accesses have taken.</summary>
    ulong instructionCycle;
    int instructionWait, fetchWait;

    ulong Now()
    {
        ulong cycle = Cycle!();
        if (cycle != instructionCycle)
        {
            instructionCycle = cycle;
            instructionWait = 0;
        }
        return cycle + (ulong)instructionWait;
    }

    int FlashDataWait(uint address, int size)
    {
        if (null == Cycle) return 0;
        ulong now = Now();
        RequestUntil(now);
        int cycles = bus.Xip.Access(address, size, now);
        instructionWait += cycles;
        return cycles;
    }

    /// <summary>The access of a bus without time to the XIP windows, which the cache counts and allocates.</summary>
    void LookUp(uint address, int size)
    {
        if (null == Cycle && 0x1 == address >> 28) bus.Xip.Access(address, size, null);
    }

    public int TakeWaitCycles()
    {
        int cycles = fetchWait;
        fetchWait = 0;
        return cycles;
    }

    // The instruction fetch, in words. The core asks for a word when the word two before it enters the pipeline and the
    // word before it has arrived; a word arrives a cycle after its request, or later by the bus's stall. This gives the
    // measured time of straight-line code from a cold cache (52 cycles a line at a QMI divisor of 3, 68 at 4) and the
    // few words fetched past a branch.
    const uint NoWord = uint.MaxValue;
    uint enteredWord = NoWord, requestedWord = NoWord;
    ulong enteredCycle, arrival, arrivalBefore;

    void Request(uint word, ulong cycle)
    {
        uint address = word << 2;
        int stall = 0x1 == address >> 28 ? bus.Xip.Access(address, 4, cycle) : 0;
        if (BusControl.Port(core, address) is BusPort port)
        {
            if (bus.CoresCompete) cycle = bus.Contest.Take((int)port, FetchMaster, cycle, 1 + stall);
            if (bus.Control.Counting) bus.Control.Count(port, stall);
        }
        arrivalBefore = arrival;
        arrival = cycle + 1 + (ulong)stall;
        requestedWord = word;
    }

    /// <summary>Makes the requests that come before <paramref name="cycle"/>.</summary>
    void RequestUntil(ulong cycle)
    {
        const uint ahead = 2;
        while (NoWord != enteredWord && enteredWord + ahead > requestedWord)
        {
            ulong at = Math.Max(arrival, enteredCycle);
            if (at >= cycle) return;
            Request(requestedWord + 1, at);
        }
    }

    void Enter(uint word)
    {
        ulong now = Now();
        if (word == enteredWord + 1 && NoWord != enteredWord)
        {
            RequestUntil(now);
            if (word > requestedWord) Request(word, Math.Max(arrival, enteredCycle));
        }
        else
        {
            RequestUntil(now);
            // The time of the branch covers the target's own cycle; a request under way must end first.
            ulong start = NoWord == requestedWord ? now : Math.Max(now, arrival);
            Request(word, start - Math.Min(start, 1));
        }
        ulong ready = word == requestedWord ? arrival : arrivalBefore;
        if (ready > now)
        {
            int wait = (int)(ready - now);
            fetchWait += wait;
            instructionWait += wait;
            now = ready;
        }
        enteredWord = word;
        enteredCycle = now;
    }

    /// <summary>A branch from the flash to another memory, which waits for the requests made before it too.</summary>
    void Leave()
    {
        ulong now = Now();
        RequestUntil(now - Math.Min(now, 1));
        if (arrival > now)
        {
            int wait = (int)(arrival - now);
            fetchWait += wait;
            instructionWait += wait;
        }
        enteredWord = requestedWord = NoWord;
    }

    public ushort Fetch16(uint address)
    {
        // Only the flash and the other core stall a fetch, so only its fetches, counted ones, and those of two cores need the words' times.
        uint word = address >> 2;
        if (word != enteredWord && null != Cycle)
        {
            if (0x1 == address >> 28 || bus.Control.Counting || bus.CoresCompete) Enter(word);
            else if (NoWord != enteredWord) Leave();
        }
        if (filtered) Check(address, false);
        return bus.Read16(access, address);
    }
}
