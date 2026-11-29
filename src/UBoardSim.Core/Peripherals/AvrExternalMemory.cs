// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega640/1280/1281/2560/2561 datasheet (Atmel document 2549Q), sections "SRAM Data Memory" (data memory
// access times) and "External Memory Interface" (XMCRA, XMCRB, sector limits, wait states, the bus keeper, and the
// release of port C pins).

using UBoardSim.Components;
using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The external memory interface's registers and pins.</summary>
public sealed record AvrExternalMemoryConfig
{
    public int XMCRA { get; init; }
    public int XMCRB { get; init; }

    /// <summary>The PORTx address of the port with AD7:0, the multiplexed low address byte and data.</summary>
    public int AddressDataPort { get; init; }

    /// <summary>The PORTx address of the port with A15:8, the high address byte.</summary>
    public int HighAddressPort { get; init; }

    /// <summary>The PORTx address of the port with the WR, RD, and ALE strobes.</summary>
    public int StrobePort { get; init; }

    public int WrPin { get; init; }
    public int RdPin { get; init; }
    public int AlePin { get; init; }
}

/// <summary>
/// The ATmega2560's external memory interface. With SRE set in XMCRA, data-space addresses from the end of internal
/// SRAM to 0xFFFF go to the memory on the bus (<see cref="Memory"/>), and the interface takes over its pins whatever
/// DDRx holds: AD7:0 on port A, A15:8 on port C (less the pins XMM2:0 in XMCRB releases to the port), and WR, RD, and
/// ALE on port G. Each access drives A15:8 and the low address on AD7:0, pulses ALE, then puts the data on AD7:0 with a
/// WR pulse, or releases AD7:0 for the memory with an RD pulse; AD7:0 is then released (tri-stated), and the bus keeper
/// (XMBK) holds its last level. A released address pin is the port's again, and the memory sees the level the port
/// gives it there. An access takes one cycle more than an internal one, plus the wait states of its sector (SRL2:0,
/// SRW11:10, and SRW01:00). The pin edges of an access happen at the cycle of the access: their timing within it is not
/// modeled, nor the address and ALE activity that internal accesses cause while SRE is set.
/// </summary>
public sealed class AvrExternalMemory : IExternalDataSpace
{
    private const byte SRE = 0x80;
    private const byte XMBK = 0x80;
    private const int SRL_SHIFT = 4;
    private const int XMM_MASK = 0x07;

    private readonly AvrCpu cpu;
    private readonly AvrExternalMemoryConfig config;

    /// <summary>The last level on AD7:0, which the bus keeper holds.</summary>
    private byte busLevel;

    /// <summary>True while the interface applies levels to AD7:0 (the bus keeper, or the memory's data), so it
    /// releases them when it stops; levels a part applies to port A are not touched otherwise.</summary>
    private bool busApplied;

    public AvrExternalMemory(AvrCpu cpu, AvrExternalMemoryConfig config)
    {
        this.cpu = cpu;
        this.config = config;
        cpu.WriteHooks[config.XMCRA] = (value, _, _, _) =>
        {
            cpu.Data[config.XMCRA] = value;
            ApplyPins();
            return true;
        };
        cpu.WriteHooks[config.XMCRB] = (value, _, _, _) =>
        {
            cpu.Data[config.XMCRB] = (byte)(value & (XMBK | XMM_MASK)); // bits 6:3 are reserved
            ApplyPins();
            return true;
        };
    }

    /// <summary>The memory on the bus, or null: a read then gets the level the bus keeper or the pull-ups leave on
    /// AD7:0.</summary>
    public IParallelMemory? Memory { get; set; }

    private AvrIoPort? AddressDataPort => cpu.GpioByPort.GetValueOrDefault(config.AddressDataPort);
    private AvrIoPort? HighAddressPort => cpu.GpioByPort.GetValueOrDefault(config.HighAddressPort);
    private AvrIoPort? StrobePort => cpu.GpioByPort.GetValueOrDefault(config.StrobePort);

    /// <summary>True while SRE is set.</summary>
    public bool Enabled => 0 != (cpu.Data[config.XMCRA] & SRE);

    private bool BusKeeper => 0 != (cpu.Data[config.XMCRB] & XMBK);

    /// <summary>The high address bits the interface drives, from XMM2:0: 8, 7 down to 2, or none.</summary>
    public int HighAddressBits => (cpu.Data[config.XMCRB] & XMM_MASK) switch
    {
        0 => 8,
        7 => 0,
        int xmm => 8 - xmm,
    };

    private byte DrivenHighMask => (byte)((1 << HighAddressBits) - 1);

    /// <summary>XMCRA and XMCRB at 0 after a reset: the interface is off and the pins are the ports' again.</summary>
    public void Reset()
    {
        cpu.Data[config.XMCRA] = 0;
        cpu.Data[config.XMCRB] = 0;
        busLevel = 0;
        ApplyPins();
    }

    /// <summary>
    /// Takes the pins for the interface while SRE is set: the driven high address pins and the strobes become outputs
    /// (WR and RD high, ALE low), and AD7:0 is released, held by the bus keeper if XMBK is set. With SRE clear, every
    /// pin is the port's; the bus keeper works on AD7:0 whatever SRE holds.
    /// </summary>
    private void ApplyPins()
    {
        bool enabled = Enabled;
        var high = HighAddressPort;
        byte driven = DrivenHighMask;
        for (int pin = 0; 8 > pin; ++pin)
        {
            if (enabled && 0 != (driven & (1 << pin)))
            {
                high?.PeripheralOverridePin(pin, true, false);
            }
            else
            {
                high?.PeripheralOverridePin(pin, null, null);
            }
        }
        var strobes = StrobePort;
        strobes?.PeripheralOverridePin(config.WrPin, enabled ? true : null, enabled ? true : null);
        strobes?.PeripheralOverridePin(config.RdPin, enabled ? true : null, enabled ? true : null);
        strobes?.PeripheralOverridePin(config.AlePin, enabled ? true : null, enabled ? false : null);
        var ad = AddressDataPort;
        for (int pin = 0; 8 > pin; ++pin)
        {
            ad?.PeripheralOverridePin(pin, enabled ? false : null, null);
        }
        ApplyBusKeeper();
    }

    /// <summary>The bus keeper holds the last level on AD7:0 while it is released; without it the lines float (or the
    /// pull-ups hold them high).</summary>
    private void ApplyBusKeeper()
    {
        if (BusKeeper)
        {
            ApplyBus(busLevel);
        }
        else if (busApplied)
        {
            var ad = AddressDataPort;
            for (int pin = 0; 8 > pin; ++pin)
            {
                ad?.ReleasePin(pin);
            }
            busApplied = false;
        }
    }

    /// <summary>Applies <paramref name="value"/> to AD7:0 from outside the port, as the memory or the bus keeper
    /// drives it.</summary>
    private void ApplyBus(byte value)
    {
        var ad = AddressDataPort;
        for (int pin = 0; 8 > pin; ++pin)
        {
            ad?.SetPin(pin, 0 != (value & (1 << pin)));
        }
        busApplied = true;
    }

    /// <summary>The wait states of the sector of <paramref name="address"/>: 0 to 3, from SRW11:10 for the upper
    /// sector or SRW01:00 for the lower one.</summary>
    public int WaitStates(int address)
    {
        byte xmcra = cpu.Data[config.XMCRA];
        int srl = (xmcra >> SRL_SHIFT) & 0x07;
        bool lower = 2 <= srl && address < srl * 0x2000;
        return lower ? xmcra & 0x03 : (xmcra >> 2) & 0x03;
    }

    /// <summary>One cycle more than an internal access, and with wait states 2, 3, or 4 more.</summary>
    public int ByteAccessCycles(int address) => 1 + WaitStates(address);

    /// <summary>Three cycles more for the three bytes of a return address, and with wait states 5, 7, or 9 more.</summary>
    public int ReturnAddressCycles(int address) => 3 + 2 * WaitStates(address);

    public byte Read(int address)
    {
        int memoryAddress = StartAccess(address);
        var ad = AddressDataPort;
        for (int pin = 0; 8 > pin; ++pin)
        {
            ad?.PeripheralOverridePin(pin, false, null); // the memory drives the data
        }
        busLevel = (byte)address; // the bus keeper holds the low address the interface drove
        ApplyBusKeeper();
        Strobe(config.RdPin, false);
        byte value;
        if (null != Memory)
        {
            value = Memory.Read(memoryAddress);
            ApplyBus(value);
        }
        else
        {
            // Nothing drives the lines: the bus keeper's level, the pull-ups, or a floating line (0).
            value = ad is null ? (byte)0 : cpu.Data[ad.PortConfig.PIN];
        }
        Strobe(config.RdPin, true);
        EndAccess(value);
        return value;
    }

    public void Write(int address, byte value)
    {
        int memoryAddress = StartAccess(address);
        DriveAddressData(value);
        Strobe(config.WrPin, false);
        Memory?.Write(memoryAddress, value);
        Strobe(config.WrPin, true);
        EndAccess(value);
    }

    /// <summary>
    /// Drives A15:8 and the low address on AD7:0 and pulses ALE, which latches the low address. Returns the address the
    /// memory sees: the driven bits, with the levels of the released high address pins.
    /// </summary>
    private int StartAccess(int address)
    {
        var high = HighAddressPort;
        byte driven = DrivenHighMask;
        int highByte = (address >> 8) & 0xFF;
        for (int pin = 0; 8 > pin; ++pin)
        {
            if (0 != (driven & (1 << pin)))
            {
                high?.PeripheralOverridePin(pin, true, 0 != (highByte & (1 << pin)));
            }
        }
        byte releasedLevels = (byte)((high is null ? 0 : cpu.Data[high.PortConfig.PIN]) & ~driven);
        DriveAddressData((byte)address);
        Strobe(config.AlePin, true);
        Strobe(config.AlePin, false);
        return (((highByte & driven) | releasedLevels) << 8) | (address & 0xFF);
    }

    private void DriveAddressData(byte value)
    {
        var ad = AddressDataPort;
        for (int pin = 0; 8 > pin; ++pin)
        {
            ad?.PeripheralOverridePin(pin, true, 0 != (value & (1 << pin)));
        }
    }

    /// <summary>Releases AD7:0 after the access; the bus keeper holds <paramref name="lastLevel"/>.</summary>
    private void EndAccess(byte lastLevel)
    {
        busLevel = lastLevel;
        ApplyBusKeeper();
        var ad = AddressDataPort;
        for (int pin = 0; 8 > pin; ++pin)
        {
            ad?.PeripheralOverridePin(pin, false, null);
        }
    }

    private void Strobe(int pin, bool high) => StrobePort?.PeripheralOverridePin(pin, true, high);
}
