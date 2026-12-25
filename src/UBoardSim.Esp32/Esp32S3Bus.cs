// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp32s3/src/bus.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia Fiumara, MIT
// License.

using System.Buffers.Binary;
using UBoardSim.Esp32.Peripherals;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>
/// The ESP32-S3 memory map: 512 KB of internal SRAM seen as instruction RAM (0x40370000 to 0x403DFFFF) and data RAM
/// (0x3FC88000 to 0x3FCFFFFF), the mask ROM (instruction bus 0x40000000, data bus 0x3FF00000), the RTC fast and slow
/// memories, the external flash and PSRAM through the 512-entry cache MMU (data bus 0x3C000000, instruction bus
/// 0x42000000), and the peripherals, which take only 32-bit accesses.
/// </summary>
public sealed partial class Esp32S3Bus : IXtensaBus
{
    public const int SramSize = 512 * 1024;
    public const uint IramLow = 0x4037_0000, IramHigh = 0x403E_0000;
    public const uint DramLow = 0x3FC8_8000, DramHigh = 0x3FD0_0000;
    public const uint IromLow = 0x4000_0000, IromHigh = 0x4006_0000;
    public const uint DromLow = 0x3FF0_0000, DromHigh = 0x3FF2_0000;
    public const uint RtcFastLow = 0x600F_E000, RtcFastHigh = 0x6010_0000;
    public const uint RtcSlowLow = 0x5000_0000, RtcSlowHigh = 0x5000_2000;
    public const uint DbusLow = 0x3C00_0000, DbusHigh = 0x3E00_0000;
    /// <summary>The addresses above the flash's data window from which a fetch takes no exception (measured at 0x3FC00000; at
    /// 0x3E000000 it does).</summary>
    const uint UnmappedDataLow = 0x3F00_0000;
    const uint InstructionBusLow = 0x4000_0000, InstructionBusHigh = 0x4400_0000;
    public const uint IbusLow = 0x4200_0000, IbusHigh = 0x4400_0000;
    public const uint MmuTable = 0x600C_5000;
    public const int MmuEntries = 512;
    public const uint MmuInvalid = 1u << 14;
    public const uint MmuPsram = 1u << 15;
    const int Page = 0x1_0000;

    public readonly byte[] Sram = new byte[SramSize];
    public readonly byte[] Irom = new byte[IromHigh - IromLow];
    public readonly byte[] Drom = new byte[DromHigh - DromLow];
    public readonly byte[] RtcFast = new byte[RtcFastHigh - RtcFastLow];
    public readonly byte[] RtcSlow = new byte[RtcSlowHigh - RtcSlowLow];
    public readonly byte[] Flash;
    public readonly byte[] Psram;
    /// <summary>The time the caches and the peripheral bus make the cores wait.</summary>
    public Esp32S3Timing Timing { get; }

    public readonly uint[] Mmu = Enumerable.Repeat(MmuInvalid, MmuEntries).ToArray();
    public Esp32S3Peripherals Peripherals { get; private set; }

    /// <summary>Cycles not yet delivered to the peripherals; they see them before any register access.</summary>
    ulong pendingCycles;

    /// <summary>Called for each peripheral register access with the address, the value, and true for a write (for
    /// debugging).</summary>
    public Action<uint, uint, bool>? PeripheralAccess { get; set; }

    /// <summary>Set by a peripheral access: the interrupt lines must be derived again before the next instruction.
    /// </summary>
    public bool InterruptsDirty
    {
        get => interruptsDirty;
        set
        {
            interruptsDirty = Attention.Wanted = value;
            if (!value) return;
            QuietCycles = null;
            ++PadChanges;
        }
    }

    bool interruptsDirty = true;

    /// <summary>The cycles, after those the peripherals have received, in which none of them has anything due and no interrupt can
    /// change; null when that is not known.</summary>
    public ulong? QuietCycles { get; set; }

    /// <summary>Counts what can change what the pads drive: accesses that are not quiet, all writes, time the peripherals received,
    /// and the cores' own GPIO ports.</summary>
    public long PadChanges { get; internal set; }

    /// <summary>Stops a core between instructions when <see cref="InterruptsDirty"/> is set, or in a turn of its own when the
    /// peripherals received cycles.</summary>
    public XtensaAttention Attention { get; } = new();

    public Esp32S3Bus(int flashSize, int psramSize, byte[] mac)
    {
        Flash = new byte[flashSize];
        Array.Fill(Flash, (byte)0xFF);
        Psram = new byte[psramSize];
        this.mac = mac;
        Peripherals = new Esp32S3Peripherals(mac);
        Peripherals.System.RtcMemory = RtcFast;
        Timing = new Esp32S3Timing(this);
        Timing.Connect();
        Peripherals.Spi0.SetFlashSize(flashSize);
        Peripherals.Spi1.SetFlashSize(flashSize);
        ConnectStreams();
        ConnectCaches();
    }

    void ConnectCaches() => Peripherals.Extmem.AccessChanged = () => CodeMapChanged?.Invoke();

    /// <summary>The core that runs, whose accesses go through the caches; null for the debugger, the DMA controller, and the
    /// host, which reach the external memory with the caches off.</summary>
    internal int? RunningCore { get; set; }

    static bool IsData(uint address) => 3 == address >> 28;

    static bool IsCode(uint address) => IbusLow <= address && IbusHigh > address;

    static bool IsExternal(uint address) => IsCode(address) || (DbusLow <= address && DbusHigh > address);

    uint MmuEntry(uint address) => Mmu[(address & 0x1FF_FFFF) >> 16];

    /// <summary>The running core cannot read external memory at <paramref name="address"/>: the cache is off, or the MMU has
    /// no page there.</summary>
    internal bool IsRefused(uint address) => RunningCore is int core && IsExternal(address)
        && (Peripherals.Extmem.IsOff(core, IsCode(address)) || 0 != (MmuEntry(address) & MmuInvalid));

    /// <summary>Raises the cache controller's interrupt for an access it refuses, and returns true. The core goes on with
    /// whatever its bus holds, until it takes the interrupt.</summary>
    bool Refuse(uint address)
    {
        if (!IsRefused(address)) return false;
        bool code = IsCode(address);
        int core = RunningCore!.Value;
        if (Peripherals.Extmem.IsOff(core, code)) Peripherals.Extmem.AccessWhileOff(core, code);
        else Peripherals.Extmem.EntryFault(address, MmuEntry(address), code);
        InterruptsDirty = true;
        return true;
    }

    // SYSCON_FLASH_ACEn_ATTR, _ADDR, and _SIZE: what the caches may do in four areas of the flash, whose sizes count 64 KB.
    const uint FlashAccessControl = 0x6002_6028;
    const uint CacheMayWrite = 1 << 2;

    bool MayWriteFlash(uint physical)
    {
        for (uint area = 0; 4 > area; ++area)
        {
            uint start = Peripherals.Read32(FlashAccessControl + 0x10 + 4 * area), pages = Peripherals.Read32(FlashAccessControl + 0x20 + 4 * area);
            if (physical >= start && physical - start < (ulong)pages * Page)
                return 0 != (Peripherals.Read32(FlashAccessControl + 4 * area) & CacheMayWrite);
        }
        return false;
    }

    /// <summary>As <see cref="Refuse"/>, for a store, which the flash refuses too.</summary>
    bool RefuseWrite(uint address)
    {
        if (Refuse(address)) return true;
        if (RunningCore is not int core || !IsExternal(address)) return false;
        uint entry = MmuEntry(address);
        bool code = IsCode(address);
        if (!code && 0 != (entry & MmuPsram)) return false;
        Peripherals.Extmem.WriteToFlash(core, address, code, MayWriteFlash((entry & 0x3FFF) * Page + (address & 0xFFFF)));
        InterruptsDirty = true;
        return true;
    }

    readonly byte[] mac;

    /// <summary>The MAC address in eFuse.</summary>
    public byte[] Mac => [.. mac];

    /// <summary>
    /// A chip reset with reset cause <paramref name="cause"/> (an <see cref="RtcControl"/> Reset value): the
    /// peripherals return to their reset state and the MMU maps nothing; memory keeps its contents. A reset other than
    /// power-on (or an RTC watchdog's RTC reset) keeps the RTC domain: its registers (among them RTC_CNTL_USB_CONF, and
    /// with it which controller has the USB PHY, and the wakeup cause after deep sleep), memory, and time. The USB-OTG
    /// controller is reset in place, so that a host on its cable sees the device disconnect and connect again.
    /// </summary>
    public void Reset(uint cause)
    {
        var old = Peripherals;
        old.UsbOtg.SetReset(true);
        old.UsbOtg.SetReset(false);
        // Power-on and an RTC watchdog's RTC reset reset the RTC domain; other resets keep it.
        bool rtcReset = RtcControl.ResetPowerOn == cause || RtcControl.ResetRtcWatchdogRtc == cause;
        if (!rtcReset) old.Rtc.ChipReset(cause);
        Peripherals = new Esp32S3Peripherals(mac, old.UsbOtg, rtcReset ? null : old.Rtc, old.Efuse);
        Peripherals.System.RtcMemory = RtcFast;
        Peripherals.Gpio.ContinueFrom(old.Gpio, rtcReset);
        Peripherals.Spi0.SetFlashSize(Flash.Length);
        Peripherals.Spi1.SetFlashSize(Flash.Length);
        if (rtcReset) Peripherals.Rtc.ChipReset(cause);
        Peripherals.RouteUsbPhy();
        ConnectStreams();
        ConnectCaches();
        Array.Fill(Mmu, MmuInvalid);
        if (RtcControl.ResetPowerOn == cause || RtcControl.ResetDeepSleep == cause) LoseSram();
        Timing.Connect();
        CodeMapChanged?.Invoke();
        InterruptsDirty = true;
    }

    /// <summary>A reset of the cores alone, with its cause.</summary>
    public void ResetCores(uint cause)
    {
        Peripherals.Rtc.ChipReset(cause);
        InterruptsDirty = true;
    }

    /// <summary>Gives the internal SRAM what it holds when its power comes on: no particular values, the same each time.
    /// </summary>
    internal void LoseSram() => new Random(SramSize).NextBytes(Sram);

    /// <summary>Adds CPU cycles to device time; the devices receive them at the next register access or flush.</summary>
    public void AddCycles(ulong cycles) => pendingCycles += cycles;

    // The core that runs, its cycle at which the round began, its clock, and the round's cycles that the devices were given already.
    XtensaCpu? roundCore;
    long roundStart;
    ulong roundHz = Esp32S3Peripherals.CpuHz, roundRemainder, roundGiven;

    /// <summary>Whether the round under way ends with the next access to a register, after which a device can be due sooner.</summary>
    internal bool EndsAtAccess { get; set; }

    /// <summary>A core goes on with the round, which began at its cycle <paramref name="start"/>.</summary>
    internal void RunInRound(XtensaCpu core, long start) => (roundCore, roundStart) = (core, start);

    /// <summary>The clock of the cores in the round under way.</summary>
    internal ulong RoundHz => roundHz;

    /// <summary>The cycles of the round under way up to the instruction that runs.</summary>
    internal ulong RoundCycles
    {
        get
        {
            if (null == roundCore) return 0;
            ulong passed = (ulong)Math.Max(0, roundCore.Cycles - roundStart);
            if (Esp32S3Peripherals.CpuHz == roundHz) return passed;
            // The last device cycle in the core's, which is in this round even when the core's began before it.
            return ((passed + 1) * Esp32S3Peripherals.CpuHz - roundRemainder - 1) / roundHz;
        }
    }

    /// <summary>The first <paramref name="cycles"/> of the round are over, and it goes on with another core, or not at all.</summary>
    internal void PassRound(ulong cycles)
    {
        roundCore = null;
        ulong given = Math.Min(roundGiven, cycles);
        roundGiven -= given;
        pendingCycles += cycles - given;
    }

    /// <summary>A round begins, in which the cores run at <paramref name="coreHz"/>; their first cycle in it began
    /// <paramref name="remainder"/> / <paramref name="coreHz"/> of a device cycle before it.</summary>
    internal void BeginRound(ulong coreHz, ulong remainder) =>
        (roundCore, roundHz, roundRemainder, roundGiven) = (null, coreHz, remainder, 0);

    /// <summary>The cycles the devices have yet to receive.</summary>
    public ulong PendingCycles => pendingCycles;

    /// <summary>Delivers the pending cycles to the devices.</summary>
    public void FlushTicks()
    {
        ulong passed = RoundCycles;
        if (passed > roundGiven)
        {
            pendingCycles += passed - roundGiven;
            roundGiven = passed;
        }
        if (EndsAtAccess) Attention.Wanted = true;
        if (0 == pendingCycles) return;
        ulong cycles = pendingCycles;
        pendingCycles = 0;
        Peripherals.Tick(cycles);
        ++PadChanges;
        if (cycles < QuietCycles && !Peripherals.InputsMoved && !Peripherals.WorksFromOutside) QuietCycles -= cycles;
        else InterruptsDirty = true;
        Peripherals.InputsMoved = false;
        // A transaction that ended has data for the DMA controller to store before its interrupt is taken.
        foreach (var spi in Peripherals.GpSpi)
        {
            if (null == spi.DmaRx) continue;
            ServiceDma();
            break;
        }
        ServiceUsb();
    }

    /// <summary>The buffer and offset that hold <paramref name="address"/>, or null for an address with no memory.
    /// <paramref name="writable"/> is false for ROM and flash.</summary>
    byte[]? Resolve(uint address, out int offset, out bool writable)
    {
        writable = true;
        offset = 0;
        if (DramLow <= address && DramHigh > address)
        {
            offset = (int)(address - DramLow) + 0x8000;
            return Sram;
        }
        if (IramLow <= address && IramHigh > address)
        {
            offset = (int)(address - IramLow);
            return Sram;
        }
        if ((DbusLow <= address && DbusHigh > address) || (IbusLow <= address && IbusHigh > address))
        {
            uint linear = address & 0x1FF_FFFF;
            uint entry = Mmu[linear >> 16];
            if (0 != (entry & MmuInvalid)) return null;
            long physical = (long)(entry & 0x3FFF) * Page + (linear & 0xFFFF);
            byte[] memory = 0 != (entry & MmuPsram) ? Psram : Flash;
            if (memory.Length <= physical) return null;
            writable = 0 != (entry & MmuPsram);
            offset = (int)physical;
            return memory;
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
        writable = true;
        if (RtcFastLow <= address && RtcFastHigh > address)
        {
            offset = (int)(address - RtcFastLow);
            return RtcFast;
        }
        if (RtcSlowLow <= address && RtcSlowHigh > address)
        {
            offset = (int)(address - RtcSlowLow);
            return RtcSlow;
        }
        return null;
    }

    /// <summary>What the bus does with a core's access where there is no memory and no register: a load gives 0, and a store
    /// nothing, as on a Feather (tools/measurements/s3_faults). For the debugger and the host such an access fails.</summary>
    void Nothing(uint address, bool write = false)
    {
        if (null == RunningCore) throw new XtensaBusException(address, write);
    }

    /// <summary>The instruction bus takes a core's loads and stores only as whole aligned words.</summary>
    void CheckInstructionBus(uint address, uint size, bool write = false)
    {
        if (InstructionBusLow > address || InstructionBusHigh <= address || null == RunningCore) return;
        if (0 != (address & (size - 1))) throw new XtensaBusException(address, write) { Cause = XtensaCpu.LoadStoreAlignmentCause };
        if (4 != size) throw new XtensaBusException(address, write) { Cause = XtensaCpu.LoadStoreErrorCause };
    }

    public void CheckExchange(uint address)
    {
        if (null == RunningCore) return;
        if (0 != (address & 3)) throw new XtensaBusException(address) { Cause = XtensaCpu.LoadStoreAlignmentCause };
        if (InstructionBusLow <= address && InstructionBusHigh > address) throw new XtensaBusException(address) { Cause = XtensaCpu.LoadStoreErrorCause };
    }

    /// <summary>A byte as the host reads it from a function it took over, while the core is still running: from any memory,
    /// whatever a core may reach.</summary>
    public byte HostRead8(uint address)
    {
        int? core = RunningCore;
        RunningCore = null;
        try
        {
            return Read8(address);
        }
        finally
        {
            RunningCore = core;
        }
    }

    /// <summary>As <see cref="HostRead8"/>, for a write.</summary>
    public void HostWrite8(uint address, byte value)
    {
        int? core = RunningCore;
        RunningCore = null;
        try
        {
            Write8(address, value);
        }
        finally
        {
            RunningCore = core;
        }
    }

    /// <summary>The registers' bus gives whole words: a load of part of an aligned word reads 0, and one that crosses the word's
    /// middle or end takes its bytes from the whole words that hold them.</summary>
    uint PeripheralPart(uint address, uint size)
    {
        uint offset = address & 3;
        if (4 != size && 0 == (address & (size - 1))) return 0;
        ulong words = PeripheralRead(address & ~3u);
        if (4 < offset + size) words |= (ulong)PeripheralRead((address & ~3u) + 4) << 32;
        return (uint)(words >> (int)(8 * offset)) & (4 == size ? uint.MaxValue : 0xFFFF);
    }

    static bool IsPeripheral(uint address) => Esp32S3Peripherals.Base <= address && Esp32S3Peripherals.End > address;

    /// <summary>The radio's analog blocks FE2, FE, NRX, and BB, whose registers are 8 bits wide.</summary>
    static bool IsNarrowRadio(uint address) =>
        IsPeripheral(address) && ((address - Esp32S3Peripherals.Base) >> 12) is 0x05 or 0x06 or 0x1C or 0x1D;

    uint PeripheralRead(uint address)
    {
        if (MmuTable <= address && MmuTable + MmuEntries * 4 > address) return Mmu[(address - MmuTable) >> 2];
        int? core = RunningCore;
        RunningCore = null;
        FlushTicks();
        RunningCore = core;
        uint value = Peripherals.Read32(address);
        if (!Peripherals.AccessWasQuiet) InterruptsDirty = true;
        PeripheralAccess?.Invoke(address, value, false);
        return value;
    }

    void PeripheralWrite(uint address, uint value)
    {
        if (MmuTable <= address && MmuTable + MmuEntries * 4 > address)
        {
            Mmu[(address - MmuTable) >> 2] = value & 0xFFFF;
            CodeMapChanged?.Invoke();
            return;
        }
        int? core = RunningCore;
        RunningCore = null;
        FlushTicks();
        PeripheralAccess?.Invoke(address, value, true);
        Peripherals.Write32(address & ~3u, value);
        ++PadChanges;
        if (!Peripherals.AccessWasQuiet) InterruptsDirty = true;
        if (Peripherals.SpiExecutePending)
        {
            Peripherals.SpiExecutePending = false;
            Peripherals.Spi1.Execute(Flash, Psram);
        }
        ServiceDma();
        ServiceUsb();
        RunningCore = core;
    }

    public byte Read8(uint address)
    {
        if (IsNarrowRadio(address)) return (byte)(PeripheralRead(address & ~3u) >> (int)(8 * (address & 3)));
        if (IsPeripheral(address)) return 0;
        CheckInstructionBus(address, 1);
        if (Refuse(address)) return 0;
        byte[]? memory = Resolve(address, out int offset, out _);
        if (null != memory) return memory[offset];
        Nothing(address);
        return 0;
    }

    public ushort Read16(uint address)
    {
        if (IsNarrowRadio(address) && 0 == (address & 1)) return (ushort)(PeripheralRead(address & ~3u) >> (int)(8 * (address & 2)));
        if (IsPeripheral(address)) return (ushort)PeripheralPart(address, 2);
        CheckInstructionBus(address, 2);
        if (Refuse(address)) return 0;
        byte[]? memory = Resolve(address, out int offset, out _);
        if (null == memory)
        {
            Nothing(address);
            return 0;
        }
        if (memory.Length - 2 >= offset && 0xFFFE >= (offset & 0xFFFF))
            return BinaryPrimitives.ReadUInt16LittleEndian(memory.AsSpan(offset));
        return (ushort)(Read8(address) | Read8(address + 1) << 8);
    }

    public uint Read32(uint address)
    {
        if (IsPeripheral(address)) return 0 == (address & 3) ? PeripheralRead(address) : PeripheralPart(address, 4);
        CheckInstructionBus(address, 4);
        if (Refuse(address)) return 0;
        byte[]? memory = Resolve(address, out int offset, out _);
        if (null == memory)
        {
            Nothing(address);
            return 0;
        }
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
        if (IsPeripheral(address)) return;
        CheckInstructionBus(address, 1, true);
        if (RefuseWrite(address)) return;
        byte[]? memory = Resolve(address, out int offset, out bool writable);
        if (null != memory && writable) memory[offset] = value;
        else Nothing(address, true);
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
        CheckInstructionBus(address, 2, true);
        Write8(address, (byte)value);
        Write8(address + 1, (byte)(value >> 8));
    }

    public void Write32(uint address, uint value)
    {
        if (IsPeripheral(address))
        {
            if (0 == (address & 3)) PeripheralWrite(address, value);
            return;
        }
        CheckInstructionBus(address, 4, true);
        if (RefuseWrite(address)) return;
        byte[]? memory = Resolve(address, out int offset, out bool writable);
        if (null == memory || !writable)
        {
            Nothing(address, true);
            return;
        }
        if (memory.Length - 4 >= offset && 0xFFFC >= (offset & 0xFFFF))
        {
            BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(offset), value);
            return;
        }
        for (int i = 0; 4 > i; ++i) Write8(address + (uint)i, (byte)(value >> (8 * i)));
    }

    public uint Fetch(uint address)
    {
        if (Refuse(address)) throw new XtensaBusException(address) { Interrupts = true };
        byte[]? memory = Resolve(address, out int offset, out _);
        if (IsData(address))
        {
            // The data bus holds no code: the core fetches zeros, which are ILL, and the cache reports an address that it does not
            // map; from the caches' own addresses the fetch fails.
            if (null == RunningCore || (DbusLow <= address && UnmappedDataLow > address)) throw new XtensaBusException(address);
            Peripherals.Extmem.EntryFault(address, MmuInvalid, true);
            InterruptsDirty = true;
            return 0;
        }
        if (null == memory)
        {
            Nothing(address);
            return 0;
        }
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

    /// <summary>Raised when the cache MMU changes, so the cores drop the code regions they fetch from.</summary>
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
        if (IbusLow <= address && IbusHigh > address)
        {
            // One MMU page.
            start = address & ~(uint)(Page - 1);
            if (IsRefused(address)) return false;
            byte[]? mapped = Resolve(start, out offset, out _);
            if (null == mapped || mapped.Length < offset + Page) return false;
            (memory, end) = (mapped, start + Page);
            return true;
        }
        return false;
    }

    public bool TryMapData(uint address, out byte[] memory, out int offset, out uint start, out uint end, out bool writable)
    {
        // The SRAM on its data bus; else the 64 KB page, which the flash and PSRAM map by and no other memory straddles. The
        // instruction bus is left to Read32 and the others, which check what it takes.
        bool sram = DramLow <= address && DramHigh > address;
        start = sram ? DramLow : address & ~(uint)(Page - 1);
        end = sram ? DramHigh : start + Page;
        bool mapped = DbusLow <= address && DbusHigh > address;
        memory = [];
        offset = 0;
        writable = false;
        if ((!sram && !mapped) || IsRefused(address) || Resolve(start, out offset, out writable) is not { } found || found.Length < offset + (long)(end - start)) return false;
        memory = found;
        return true;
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
