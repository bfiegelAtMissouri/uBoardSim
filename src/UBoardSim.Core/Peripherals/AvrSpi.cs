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
}

/// <summary>The ATmega328P's SPI peripheral.</summary>
public static class AvrSpiConfigs
{
    public static readonly AvrSpiConfig Spi0 = new() { SpiInterrupt = 0x22, SPCR = 0x4C, SPSR = 0x4D, SPDR = 0x4E };
}

/// <summary>The bit order of an SPI transfer (SPCR.DORD).</summary>
public enum SpiDataOrder { MsbFirst, LsbFirst }

/// <summary>
/// The SPI peripheral. Writing SPDR while SPI is enabled starts a transfer: <see cref="OnByte"/> receives the byte
/// sent on MOSI, and the transfer ends when <see cref="CompleteTransfer"/> is called with the byte received on MISO,
/// which sets SPIF and puts the received byte in SPDR.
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
            OnByte(value);
            return true;
        };
        cpu.WriteHooks[config.SPCR] = (value, _, _, _) =>
        {
            cpu.UpdateInterruptEnable(spiInterrupt, value);
            return false;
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
