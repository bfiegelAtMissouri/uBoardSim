// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/spi.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "SPI - Serial
// Peripheral Interface".

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>An SPI peripheral's interrupt vector and register addresses.</summary>
public sealed record AvrSpiConfig
{
    /// <summary>The SPI serial transfer complete interrupt vector (word address).</summary>
    public required byte SpiInterrupt { get; init; }

    public required int SPCR { get; init; }
    public required int SPSR { get; init; }
    public required int SPDR { get; init; }

    // The SPI pins: the PORTx address of the port (0 means not connected), and the pin number.
    public int MosiPort { get; init; }
    public int MosiPin { get; init; }
    public int MisoPort { get; init; }
    public int MisoPin { get; init; }
    public int SckPort { get; init; }
    public int SckPin { get; init; }
    public int SsPort { get; init; }
    public int SsPin { get; init; }
}

/// <summary>The ATmega328P's SPI peripheral.</summary>
public static class AvrSpiConfigs
{
    /// <summary>SPI. MOSI is PB3 (D11), MISO PB4 (D12), SCK PB5 (D13), and SS PB2 (D10).</summary>
    public static readonly AvrSpiConfig Spi0 = new()
    {
        SpiInterrupt = 0x22,
        SPCR = 0x4C,
        SPSR = 0x4D,
        SPDR = 0x4E,
        MosiPort = AvrPortConfigs.PortB.PORT,
        MosiPin = 3,
        MisoPort = AvrPortConfigs.PortB.PORT,
        MisoPin = 4,
        SckPort = AvrPortConfigs.PortB.PORT,
        SckPin = 5,
        SsPort = AvrPortConfigs.PortB.PORT,
        SsPin = 2,
    };
}

/// <summary>The bit order of an SPI transfer (SPCR.DORD).</summary>
public enum SpiDataOrder { MsbFirst, LsbFirst }

/// <summary>
/// The SPI peripheral. Writing SPDR while SPI is enabled starts a transfer: <see cref="OnByte"/> receives the byte
/// sent on MOSI, and the transfer ends when <see cref="CompleteTransfer"/> is called with the byte received on MISO,
/// which sets SPIF and puts the received byte in SPDR.
/// In master mode, MISO is an input, and SCK and MOSI carry the clock and the data bits on the pins the program has
/// made outputs (datasheet table "SPI Pin Overrides"); SCK idles at the CPOL level. If SS is an input and goes low,
/// the SPI leaves master mode: MSTR is cleared and SPIF set. Slave mode is not modeled beyond making MOSI, SCK, and SS
/// inputs.
/// </summary>
public sealed class AvrSpi
{
    // SPCR bits
    private const byte SPIE = 0x80; // SPI Interrupt Enable
    private const byte SPE = 0x40; // SPI Enable
    private const byte DORD = 0x20; // Data Order
    private const byte MSTR = 0x10; // Master/Slave Select
    private const byte CPOL = 0x08; // Clock Polarity
    private const byte CPHA = 0x04; // Clock Phase
    private const byte SPR_MASK = 0x03; // SPI Clock Rate Select 1 and 0

    // SPSR bits
    private const byte SPIF = 0x80; // SPI Interrupt Flag (read only)
    private const byte WCOL = 0x40; // Write Collision Flag (read only)
    private const byte SPI2X = 0x01; // Double SPI Speed

    private const int BitsPerByte = 8;

    private readonly AvrCpu cpu;
    private readonly AvrSpiConfig config;
    private readonly long freqHz;
    private readonly AvrInterruptConfig spiInterrupt;

    private bool transmissionActive;

    /// <summary>The level MOSI holds after the last bit shifted out, or null before any transfer.</summary>
    private bool? lastMosiLevel;

    /// <summary>Counts transfers, so the edge events of a transfer cut short by a reset or mode change do nothing.</summary>
    private int transferGeneration;
    private bool ssListenerAttached;

    /// <summary>
    /// The SPSR flags (SPIF, WCOL) that were set when the program last read SPSR. The next access to SPDR clears them
    /// (datasheet SPSR description).
    /// </summary>
    private byte flagsSeenInStatusRead;

    /// <summary>
    /// Called when the program starts a transfer, with the byte sent on MOSI. It must call
    /// <see cref="CompleteTransfer"/> within <see cref="TransferCycles"/> CPU cycles. The default completes the transfer
    /// after <see cref="TransferCycles"/> cycles with the byte that <see cref="OnTransfer"/> returns.
    /// </summary>
    public Action<byte> OnByte { get; set; }

    /// <summary>Used by the default <see cref="OnByte"/>: returns the byte received on MISO for a byte sent on MOSI.</summary>
    public Func<byte, byte> OnTransfer { get; set; } = _ => 0;

    public AvrSpi(AvrCpu cpu, AvrSpiConfig config, long freqHz)
    {
        this.cpu = cpu;
        this.config = config;
        this.freqHz = freqHz;
        OnByte = value =>
        {
            byte valueIn = OnTransfer(value);
            cpu.AddClockEvent(() => CompleteTransfer(valueIn), TransferCycles);
        };
        spiInterrupt = new AvrInterruptConfig
        {
            Address = config.SpiInterrupt, FlagRegister = (ushort)config.SPSR, FlagMask = SPIF,
            EnableRegister = (ushort)config.SPCR, EnableMask = SPIE,
        };

        cpu.ReadHooks[config.SPSR] = address =>
        {
            byte value = cpu.Data[address];
            flagsSeenInStatusRead = (byte)(value & (SPIF | WCOL));
            return value;
        };
        cpu.ReadHooks[config.SPDR] = address =>
        {
            ClearFlagsAfterStatusRead();
            return cpu.Data[address];
        };

        // Hooks that return false let the CPU store the written value too.
        cpu.WriteHooks[config.SPDR] = (value, _, _, _) =>
        {
            if (0 == (cpu.Data[config.SPCR] & SPE))
            {
                // SPI not enabled: no transfer; the CPU stores the value in SPDR.
                return false;
            }
            ClearFlagsAfterStatusRead();
            if (transmissionActive)
            {
                cpu.Data[config.SPSR] |= WCOL;
                return true;
            }
            transmissionActive = true;
            if (IsMaster)
            {
                DriveTransfer(value);
            }
            OnByte(value);
            return true;
        };
        cpu.WriteHooks[config.SPCR] = (value, _, _, _) =>
        {
            cpu.Data[config.SPCR] = value;
            cpu.UpdateInterruptEnable(spiInterrupt, value);
            UpdatePins();
            CheckSlaveSelect();
            return true;
        };

        // SPIF and WCOL are read only; only SPI2X is written.
        cpu.WriteHooks[config.SPSR] = (value, oldValue, _, _) =>
        {
            cpu.Data[config.SPSR] = (byte)((oldValue & (SPIF | WCOL)) | (value & SPI2X));
            return true;
        };
    }

    public void Reset()
    {
        transmissionActive = false;
        flagsSeenInStatusRead = 0;
        lastMosiLevel = null;
        ++transferGeneration;
        Port(config.MosiPort)?.PeripheralOverridePin(config.MosiPin, null, null);
        Port(config.MisoPort)?.PeripheralOverridePin(config.MisoPin, null, null);
        Port(config.SckPort)?.PeripheralOverridePin(config.SckPin, null, null);
        Port(config.SsPort)?.PeripheralOverridePin(config.SsPin, null, null);
    }

    private AvrIoPort? Port(int portAddress) => cpu.GpioByPort.GetValueOrDefault(portAddress);

    private bool Enabled => 0 != (cpu.Data[config.SPCR] & SPE);

    private bool ClockPolarityHigh => 0 != (cpu.Data[config.SPCR] & CPOL);

    /// <summary>Sets the pin overrides for the mode in SPCR.</summary>
    private void UpdatePins()
    {
        var mosi = Port(config.MosiPort);
        var miso = Port(config.MisoPort);
        var sck = Port(config.SckPort);
        var ss = Port(config.SsPort);
        if (!Enabled)
        {
            ++transferGeneration;
            mosi?.PeripheralOverridePin(config.MosiPin, null, null);
            miso?.PeripheralOverridePin(config.MisoPin, null, null);
            sck?.PeripheralOverridePin(config.SckPin, null, null);
            ss?.PeripheralOverridePin(config.SsPin, null, null);
        }
        else if (IsMaster)
        {
            mosi?.PeripheralOverridePin(config.MosiPin, null, lastMosiLevel);
            miso?.PeripheralOverridePin(config.MisoPin, false, null);
            if (!transmissionActive)
            {
                sck?.PeripheralOverridePin(config.SckPin, null, ClockPolarityHigh);
            }
            ss?.PeripheralOverridePin(config.SsPin, null, null);
        }
        else
        {
            ++transferGeneration;
            mosi?.PeripheralOverridePin(config.MosiPin, false, null);
            miso?.PeripheralOverridePin(config.MisoPin, null, null);
            sck?.PeripheralOverridePin(config.SckPin, false, null);
            ss?.PeripheralOverridePin(config.SsPin, false, null);
        }
        if (null != ss && !ssListenerAttached)
        {
            ssListenerAttached = true;
            ss.PinChanged += (pin, _) =>
            {
                if (config.SsPin == pin)
                {
                    CheckSlaveSelect();
                }
            };
        }
    }

    /// <summary>
    /// In master mode with SS an input, a low level on SS clears MSTR and sets SPIF (datasheet section "SS Pin
    /// Functionality").
    /// </summary>
    private void CheckSlaveSelect()
    {
        var ss = Port(config.SsPort);
        if (null == ss || !Enabled || !IsMaster)
        {
            return;
        }
        var state = ss.GetPinState(config.SsPin);
        if ((PinState.Input == state || PinState.InputPullUp == state) && !ss.PinLevel(config.SsPin))
        {
            cpu.Data[config.SPCR] &= unchecked((byte)~MSTR);
            transmissionActive = false;
            cpu.SetInterruptFlag(spiInterrupt);
            UpdatePins();
        }
    }

    /// <summary>
    /// Schedules the 16 SCK edges of a transfer, half a bit apart, and the MOSI bit changes: with CPHA = 0 the first
    /// bit is on MOSI before the first edge and each next bit follows a trailing edge; with CPHA = 1 each bit follows
    /// a leading edge.
    /// </summary>
    private void DriveTransfer(byte value)
    {
        var mosi = Port(config.MosiPort);
        var sck = Port(config.SckPort);
        int generation = ++transferGeneration;
        bool idle = ClockPolarityHigh;
        bool phase = 0 != (cpu.Data[config.SPCR] & CPHA);
        bool lsbFirst = SpiDataOrder.LsbFirst == DataOrder;
        bool Bit(int index) => 0 != (value & (1 << (lsbFirst ? index : 7 - index)));
        void SetMosi(bool level)
        {
            lastMosiLevel = level;
            mosi?.PeripheralOverridePin(config.MosiPin, null, level);
        }

        if (!phase)
        {
            SetMosi(Bit(0));
        }
        int halfBit = Math.Max(1, ClockDivider / 2);
        for (int edge = 1; 16 >= edge; ++edge)
        {
            int edgeNumber = edge;
            cpu.AddClockEvent(() =>
            {
                if (generation != transferGeneration)
                {
                    return;
                }
                bool leading = 1 == (edgeNumber & 1);
                sck?.PeripheralOverridePin(config.SckPin, null, leading ? !idle : idle);
                int bitIndex = (edgeNumber - 1) / 2;
                if (phase && leading)
                {
                    SetMosi(Bit(bitIndex));
                }
                else if (!phase && !leading && 7 > bitIndex)
                {
                    SetMosi(Bit(bitIndex + 1));
                }
            }, (long)edge * halfBit);
        }
    }

    /// <summary>
    /// Ends the transfer that <see cref="OnByte"/> was called for: puts <paramref name="receivedByte"/> (the byte read
    /// on MISO) in SPDR and sets SPIF.
    /// </summary>
    public void CompleteTransfer(byte receivedByte)
    {
        cpu.Data[config.SPDR] = receivedByte;
        cpu.SetInterruptFlag(spiInterrupt);
        transmissionActive = false;
    }

    /// <summary>True while a transfer is in progress.</summary>
    public bool TransmissionActive => transmissionActive;

    public bool IsMaster => 0 != (cpu.Data[config.SPCR] & MSTR);

    public SpiDataOrder DataOrder => 0 != (cpu.Data[config.SPCR] & DORD) ? SpiDataOrder.LsbFirst : SpiDataOrder.MsbFirst;

    /// <summary>The SPI mode, 0 to 3: CPOL is bit 1 and CPHA is bit 0 (datasheet table "CPOL and CPHA Functionality").</summary>
    public int SpiMode
    {
        get
        {
            byte spcr = cpu.Data[config.SPCR];
            return (0 != (spcr & CPOL) ? 2 : 0) | (0 != (spcr & CPHA) ? 1 : 0);
        }
    }

    /// <summary>The SCK frequency divider from SPR1:0 and SPI2X. Only meaningful in master mode.</summary>
    public int ClockDivider
    {
        get
        {
            int baseDivider = 0 != (cpu.Data[config.SPSR] & SPI2X) ? 2 : 4;
            return (cpu.Data[config.SPCR] & SPR_MASK) switch
            {
                0b00 => baseDivider,
                0b01 => baseDivider * 4,
                0b10 => baseDivider * 16,
                _ => baseDivider * 32,
            };
        }
    }

    /// <summary>The number of CPU cycles to transfer one byte.</summary>
    public int TransferCycles => ClockDivider * BitsPerByte;

    /// <summary>The SCK frequency in hertz. Only meaningful in master mode.</summary>
    public double SpiFrequency => (double)freqHz / ClockDivider;

    /// <summary>Clears the SPSR flags seen by the last SPSR read; called on each access to SPDR.</summary>
    private void ClearFlagsAfterStatusRead()
    {
        if (0 != (flagsSeenInStatusRead & WCOL))
        {
            // Reading SPSR with WCOL set, then accessing SPDR, clears WCOL and SPIF.
            cpu.Data[config.SPSR] &= unchecked((byte)~WCOL);
            cpu.ClearInterrupt(spiInterrupt);
        }
        else if (0 != (flagsSeenInStatusRead & SPIF))
        {
            cpu.ClearInterrupt(spiInterrupt);
        }
        flagsSeenInStatusRead = 0;
    }
}
