// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 2.2 (address map) and 2.1.3 (atomic register access).

using UBoardSim.Arm;
using IRpDevice = UBoardSim.Rp2040.Peripherals.IRpDevice;
using IRpReadEffects = UBoardSim.Rp2040.Peripherals.IRpReadEffects;
using IRpAtomicDevice = UBoardSim.Rp2040.Peripherals.IRpAtomicDevice;
using IRpNarrowWriteDevice = UBoardSim.Rp2040.Peripherals.IRpNarrowWriteDevice;
using QspiFlash = UBoardSim.Rp2040.Peripherals.QspiFlash;
using Uart = UBoardSim.Rp2040.Peripherals.Uart;
using UBoardSim.Rp2350.Peripherals;
using UBoardSim.Debug;

namespace UBoardSim.Rp2350;

/// <summary>
/// The RP2350's address map, shared by both cores: the 32 KB boot ROM at 0 (writes are ignored, which the boot ROM
/// relies on); the flash through the QMI's XIP windows at 0x10000000 (cached), 0x14000000 (uncached), and 0x1C000000
/// (uncached and untranslated), with cache maintenance writes at 0x18000000 ignored and the 16 KB cache usable as
/// SRAM at 0x13FFC000; 520 KB of SRAM at 0x20000000; the APB and AHB peripherals at 0x40000000 and 0x50000000 with
/// their atomic aliases (+0x1000 XOR, +0x2000 set, +0x3000 clear), including the boot RAM and its registers, the
/// OTP data windows, and the USB RAM; and SIO at 0xD0000000 (and its non-secure alias at 0xD0020000), which
/// <see cref="CoreBus"/> gives each core its own view of. The private peripheral bus beyond what the core handles
/// itself reads as 0 and ignores writes. An 8 or 16-bit write to a peripheral writes the byte or
/// halfword to every lane of the word. An address with nothing behind it faults.
/// </summary>
public sealed class Rp2350Bus
{
    public const uint RomSize = 0x8000, SramSize = 520 * 1024, BootRamSize = 0x400;
    public readonly byte[] Rom = new byte[RomSize];
    public readonly byte[] Sram = new byte[SramSize];
    public readonly byte[] XipSram = new byte[0x4000];
    public readonly byte[] BootRam = new byte[BootRamSize];
    public readonly byte[] UsbRam = new byte[0x1000];
    public Qmi Qmi { get; }
    public Otp Otp { get; }
    public Sio Sio { get; }

    /// <summary>BUSCTRL.</summary>
    public BusControl Control { get; } = new();
    readonly Dictionary<uint, IRpDevice> devices = [];

    /// <summary>A peripheral or SIO register was accessed since the chip last read the interrupt lines.</summary>
    public bool InterruptsDirty { get; set; } = true;

    public Rp2350Bus(Qmi qmi, Otp otp, Sio sio)
    {
        Qmi = qmi;
        Otp = otp;
        Sio = sio;
    }

    /// <summary>Places <paramref name="device"/> at <paramref name="baseAddress"/> (a 16 KB-aligned block).</summary>
    public void Map(uint baseAddress, IRpDevice device) => devices[baseAddress] = device;

    /// <summary>The memory array and offset behind <paramref name="address"/>, or null for a device, the XIP window,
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
        if (0x13FF_C000 <= address && 0x1400_0000 > address)
        {
            offset = (int)(address - 0x13FF_C000);
            return XipSram;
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

    /// <summary>A byte read through an XIP window, or null when the address is not in one.</summary>
    byte? Xip(uint address)
    {
        uint window = address & 0xFC00_0000;
        if (0x1000_0000 == window || 0x1400_0000 == window)
        {
            uint offset = address & 0x03FF_FFFF;
            if (0x0100_0000 > offset) return Qmi.ReadXip(offset);
            // Chip select 1: no memory answers.
            return 0x0200_0000 > offset ? (byte)0xFF : null;
        }
        if (0x1C00_0000 == window)
        {
            uint offset = address & 0xFF_FFFF;
            return offset < (uint)Qmi.Flash.Data.Length ? Qmi.Flash.Data[offset] : (byte)0xFF;
        }
        return null;
    }

    IRpDevice? Device(uint address, out uint offset, out int alias)
    {
        offset = address & 0xFFF;
        alias = (int)((address >> 12) & 3);
        return devices.GetValueOrDefault(address & 0xFFFF_C000);
    }

    static bool IsSio(uint address) => 0xD000_0000 == (address & 0xFFFD_F000);

    static bool IsOtpData(uint address) => 0x4013_0000 <= address && 0x4014_0000 > address;

    uint ReadOtp(uint address)
    {
        uint offset = address & 0x3FFF;
        return 0 == (address & 0x4000) ? Otp.ReadData(offset, 0 != (address & 0x8000)) : Otp.ReadRaw(offset);
    }

    /// <summary>The boot RAM's atomic aliases (0x400E1000 to 0x400E3FFF over its 1 KB).</summary>
    bool BootRamAlias(uint address, out int offset, out int alias)
    {
        offset = (int)(address & 0xFFF);
        alias = (int)((address >> 12) & 3);
        return 0x400E_0000 == (address & 0xFFFF_C000) && 0 != alias && BootRamSize > offset;
    }

    public uint Read32(int core, uint address)
    {
        if (IsSio(address))
        {
            InterruptsDirty = true;
            return Sio.Read(core, address & 0xFFF);
        }
        var memory = Memory(address, out int offset, out _);
        if (null != memory)
        {
            if (memory.Length < offset + 4) throw new ArmBusException(address);
            return BitConverter.ToUInt32(memory, offset);
        }
        if (Xip(address) is byte first)
            return first | (uint)Xip(address + 1)!.Value << 8 | (uint)Xip(address + 2)!.Value << 16
                | (uint)Xip(address + 3)!.Value << 24;
        if (IsOtpData(address)) return ReadOtp(address);
        if (BootRamAlias(address, out int bootOffset, out _)) return BitConverter.ToUInt32(BootRam, bootOffset);
        if (Device(address, out uint deviceOffset, out _) is { } device)
        {
            if (device is not IRpReadEffects effects || effects.ReadHasEffects(deviceOffset)) InterruptsDirty = true;
            return device.Read(deviceOffset);
        }
        if (0x1800_0000 == (address & 0xFC00_0000)) return 0;
        // The private peripheral bus outside the core's own System Control Space (including its non-secure alias).
        if (0xE000_0000 == (address & 0xF000_0000)) return 0;
        throw new ArmBusException(address);
    }

    public void Write32(int core, uint address, uint value)
    {
        if (IsSio(address))
        {
            InterruptsDirty = true;
            Sio.Write(core, address & 0xFFF, value);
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
        if (null != Xip(address) || 0x1800_0000 == (address & 0xFC00_0000)) return;
        if (BootRamAlias(address, out int bootOffset, out int bootAlias))
        {
            uint current = BitConverter.ToUInt32(BootRam, bootOffset);
            uint result = bootAlias switch { 1 => current ^ value, 2 => current | value, _ => current & ~value };
            BitConverter.TryWriteBytes(BootRam.AsSpan(bootOffset), result);
            return;
        }
        if (Device(address, out uint deviceOffset, out int alias) is { } device)
        {
            InterruptsDirty = true;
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
        if (IsOtpData(address) || 0xE000_0000 == (address & 0xF000_0000)) return;
        throw new ArmBusException(address, true);
    }

    public byte Read8(int core, uint address)
    {
        var memory = Memory(address, out int offset, out _);
        if (null != memory) return memory[offset];
        if (Xip(address) is byte value) return value;
        return (byte)(Read32(core, address & ~3u) >> (int)(8 * (address & 3)));
    }

    public ushort Read16(int core, uint address)
    {
        var memory = Memory(address, out int offset, out _);
        if (null != memory) return BitConverter.ToUInt16(memory, offset);
        if (Xip(address) is byte low) return (ushort)(low | Xip(address + 1)!.Value << 8);
        return (ushort)(Read32(core, address & ~3u) >> (int)(8 * (address & 2)));
    }

    public void Write8(int core, uint address, byte value)
    {
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (writable) memory[offset] = value;
            return;
        }
        if (WriteNarrow(address, value, 1)) return;
        Write32(core, address & ~3u, value * 0x0101_0101u);
    }

    public void Write16(int core, uint address, ushort value)
    {
        var memory = Memory(address, out int offset, out bool writable);
        if (null != memory)
        {
            if (writable) BitConverter.TryWriteBytes(memory.AsSpan(offset), value);
            return;
        }
        if (WriteNarrow(address, value, 2)) return;
        Write32(core, address & ~3u, value * 0x0001_0001u);
    }

    /// <summary>A plain (not atomic-alias) byte or halfword write to a device that takes them as such.</summary>
    bool WriteNarrow(uint address, uint value, int size)
    {
        if (IsSio(address) || Device(address, out uint offset, out int alias) is not IRpNarrowWriteDevice device
            || 0 != alias) return false;
        InterruptsDirty = true;
        device.WriteNarrow(offset, value, size);
        return true;
    }
}

/// <summary>One core's view of the bus: the same memory and peripherals, its own SIO. With
/// <see cref="Watcher"/> set, the core's data accesses (not its instruction fetches) are reported to a debugger's
/// watchpoints.</summary>
public sealed class CoreBus(Rp2350Bus bus, int core) : IArmBus
{
    /// <summary>The debugger's control, for its watchpoints; null for a bus without them.</summary>
    public CoreExecutionControl? Watcher { get; init; }

    /// <summary>The clocks, for the wait states of the peripherals in another clock domain; null takes each at clk_sys.
    /// </summary>
    public Clocks? Clocks { get; init; }

    /// <summary>The wait states of a core's access, as measured on a Pico 2 W from SRAM (tools/measurements/rp2350_bus):
    /// an APB read takes 3 cycles and a write 4, an atomic write to a UART, SPI, or I2C register 6, and a read of the USB
    /// RAM 2. ADC, HSTX_CTRL, POWMAN, and OTP registers and the OTP's data windows are behind asynchronous crossings
    /// whose time follows their clocks. SRAM, SIO, and the other regions take none.</summary>
    public int AccessWaitCycles(uint address, bool write)
    {
        int cycles = (address >> 28) switch
        {
            0x4 => ApbCycles(address, write) - 1,
            0x5 => !write && 0x5010_0000 == (address & 0xFFFF_0000) ? 1 : 0,
            _ => 0,
        };
        if (bus.Control.Counting && BusControl.Port(core, address) is BusPort port) bus.Control.Count(port, cycles);
        return cycles;
    }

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
        return bus.Read8(core, address);
    }

    public ushort Read16(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 2, false);
        return bus.Read16(core, address);
    }

    public uint Read32(uint address)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 4, false);
        return bus.Read32(core, address);
    }

    public void Write8(uint address, byte value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 1, true);
        bus.Write8(core, address, value);
    }

    public void Write16(uint address, ushort value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 2, true);
        bus.Write16(core, address, value);
    }

    public void Write32(uint address, uint value)
    {
        if (Watcher is { HasWatches: true }) Watcher.Accessed(core, address, 4, true);
        bus.Write32(core, address, value);
    }

    uint countedWord = uint.MaxValue;

    public ushort Fetch16(uint address)
    {
        // The core fetches 32-bit words.
        if (bus.Control.Counting && countedWord != address >> 2)
        {
            countedWord = address >> 2;
            if (BusControl.Port(core, address) is BusPort port) bus.Control.Count(port, 0);
        }
        return bus.Read16(core, address);
    }
}
