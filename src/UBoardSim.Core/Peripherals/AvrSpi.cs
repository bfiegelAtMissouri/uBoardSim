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
/// the SPI leaves master mode: MSTR is cleared and SPIF set.
/// In slave mode, MOSI, SCK, and SS are inputs. While SS is low, the SPI shifts one bit in from MOSI and one bit out
/// on MISO (an output if DDRx makes it one) for each SCK cycle that the master drives; after 8 bits it sets SPIF and
/// puts the received byte in SPDR. A byte written to SPDR is sent in the next transfer; without one, the shift register
/// still holds the byte just received, and that is sent. While SS is high, MISO is an input and the SPI ignores SCK,
/// and SS going high discards a partly received byte (datasheet section "SS Pin Functionality"). SCK high and low
/// periods of 2 CPU cycles or less are too short for the slave: the edge that ends one is missed and counted in
/// <see cref="MissedClockEdges"/>, as the sampling of SCK would miss it.
/// </summary>
public sealed class AvrSpi
{
    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.AddClockEvent(callback, cycles, ClockDomain.Spi);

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

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly AvrInterruptConfig spiInterrupt;

    private bool transmissionActive;

    /// <summary>The level MOSI holds after the last bit shifted out, or null before any transfer.</summary>
    private bool? lastMosiLevel;

    /// <summary>Counts transfers, so the edge events of a transfer cut short by a reset or mode change do nothing.</summary>
    private int transferGeneration;
    private readonly HashSet<AvrIoPort> portsListenedTo = [];

    /// <summary>True in slave mode while SS is low.</summary>
    private bool slaveSelected;

    /// <summary>The bits of the current byte shifted in so far in slave mode.</summary>
    private int slaveBitCount;

    /// <summary>The byte the slave sends: the last byte written to SPDR, or the last byte received.</summary>
    private byte slaveTransmit;

    /// <summary>The bits received so far in slave mode.</summary>
    private int slaveReceive;

    /// <summary>
    /// In slave mode, SCK is sampled with the CPU clock, so its high and low periods must each be longer than 2 CPU
    /// cycles (datasheet section "SPI Slave Mode"): the SCK level the SPI last took, and the cycle of the last edge.
    /// </summary>
    private bool slaveSckLevel;
    private long lastSckEdge = long.MinValue / 2;

    /// <summary>The SCK edges the SPI missed in slave mode because a high or low period was 2 cycles or shorter.</summary>
    public int MissedClockEdges { get; private set; }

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
        ClockHz = () => freqHz;
        OnByte = value =>
        {
            byte valueIn = OnTransfer(value);
            AddClockEvent(() => CompleteTransfer(valueIn), TransferCycles);
        };
        spiInterrupt = new AvrInterruptConfig
        {
            Address = config.SpiInterrupt, FlagRegister = (ushort)config.SPSR, FlagMask = SPIF,
            EnableRegister = (ushort)config.SPCR, EnableMask = SPIE,
        };

        cpu.SetRegisterDomain(ClockDomain.Spi, config.SPCR, config.SPSR, config.SPDR);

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
            if (!IsMaster)
            {
                if (0 < slaveBitCount)
                {
                    cpu.Data[config.SPSR] |= WCOL;
                    return true;
                }
                slaveTransmit = value;
                if (slaveSelected)
                {
                    SetMiso(SlaveBit(0));
                }
                return true;
            }
            transmissionActive = true;
            DriveTransfer(value);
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
        slaveSelected = false;
        slaveBitCount = 0;
        slaveTransmit = 0;
        slaveReceive = 0;
        lastSckEdge = long.MinValue / 2;
        MissedClockEdges = 0;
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
        if (!Enabled || IsMaster)
        {
            slaveSelected = false;
            slaveBitCount = 0;
            slaveReceive = 0;
        }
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
            sck?.PeripheralOverridePin(config.SckPin, false, null);
            ss?.PeripheralOverridePin(config.SsPin, false, null);
            UpdateSlaveSelect();
        }
        ListenTo(ss);
        ListenTo(sck);
    }

    /// <summary>Watches the pins of <paramref name="port"/> for changes of SS and SCK, once per port.</summary>
    private void ListenTo(AvrIoPort? port)
    {
        if (null == port || !portsListenedTo.Add(port))
        {
            return;
        }
        int address = port.PortConfig.PORT;
        port.PinChanged += (pin, high) =>
        {
            if (config.SsPort == address && config.SsPin == pin)
            {
                CheckSlaveSelect();
                UpdateSlaveSelect();
            }
            if (config.SckPort == address && config.SckPin == pin)
            {
                SlaveClockEdge(high);
            }
        };
    }

    /// <summary>
    /// In slave mode, SS low selects the SPI and SS high deselects it; either change discards a partly received byte.
    /// While selected, MISO follows DDRx and carries the first bit to send; while deselected, it is an input.
    /// </summary>
    private void UpdateSlaveSelect()
    {
        if (!Enabled || IsMaster)
        {
            return;
        }
        var ss = Port(config.SsPort);
        bool selected = null != ss && !ss.PinLevel(config.SsPin);
        if (selected != slaveSelected)
        {
            slaveSelected = selected;
            slaveBitCount = 0;
            slaveReceive = 0;
            slaveSckLevel = Port(config.SckPort)?.PinLevel(config.SckPin) ?? false;
        }
        if (slaveSelected)
        {
            SetMiso(SlaveBit(slaveBitCount));
        }
        else
        {
            Port(config.MisoPort)?.PeripheralOverridePin(config.MisoPin, false, null);
        }
    }

    /// <summary>
    /// An SCK edge from the master in slave mode. With CPHA = 0, MOSI is sampled on the leading edge and the next bit
    /// goes on MISO on the trailing edge; with CPHA = 1, the bit goes on MISO on the leading edge and MOSI is sampled on
    /// the trailing edge (datasheet section "Data Modes").
    /// </summary>
    private void SlaveClockEdge(bool high)
    {
        if (!slaveSelected || cpu.IsFrozen(ClockDomain.Spi))
        {
            return;
        }
        // An edge that ends a high or low period of 2 cycles or less is missed; the SPI keeps the level it had.
        bool tooShort = cpu.Cycles - lastSckEdge <= 2;
        lastSckEdge = cpu.Cycles;
        if (tooShort)
        {
            ++MissedClockEdges;
            return;
        }
        if (high == slaveSckLevel)
        {
            return; // the other edge of a missed pulse
        }
        slaveSckLevel = high;
        bool leading = high != ClockPolarityHigh;
        bool phase = 0 != (cpu.Data[config.SPCR] & CPHA);
        if (phase == leading)
        {
            SetMiso(SlaveBit(slaveBitCount));
            return;
        }
        var mosi = Port(config.MosiPort);
        if (null != mosi && mosi.PinLevel(config.MosiPin))
        {
            slaveReceive |= 1 << BitPosition(slaveBitCount);
        }
        ++slaveBitCount;
        if (BitsPerByte == slaveBitCount)
        {
            byte received = (byte)slaveReceive;
            slaveBitCount = 0;
            slaveReceive = 0;
            slaveTransmit = received; // the shift register now holds the received byte
            cpu.Data[config.SPDR] = received;
            cpu.SetInterruptFlag(spiInterrupt);
        }
    }

    /// <summary>The bit position in a byte of the bit sent or received <paramref name="index"/>th, for DORD.</summary>
    private int BitPosition(int index) => SpiDataOrder.LsbFirst == DataOrder ? index : 7 - index;

    /// <summary>The bit the slave sends <paramref name="index"/>th.</summary>
    private bool SlaveBit(int index) => 0 != (slaveTransmit & (1 << BitPosition(index)));

    private void SetMiso(bool level) => Port(config.MisoPort)?.PeripheralOverridePin(config.MisoPin, null, level);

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
            AddClockEvent(() =>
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
    public double SpiFrequency => ClockHz() / ClockDivider;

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
