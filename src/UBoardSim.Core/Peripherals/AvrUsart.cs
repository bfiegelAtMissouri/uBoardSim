// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/usart.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "USART0".

using System.Text;
using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>A USART's interrupt vectors and register addresses.</summary>
public sealed record AvrUsartConfig
{
    // Interrupt vectors (word addresses)
    public required byte RxCompleteInterrupt { get; init; }
    public required byte DataRegisterEmptyInterrupt { get; init; }
    public required byte TxCompleteInterrupt { get; init; }

    public required int UCSRA { get; init; }
    public required int UCSRB { get; init; }
    public required int UCSRC { get; init; }
    public required int UBRRL { get; init; }
    public required int UBRRH { get; init; }
    public required int UDR { get; init; }
}

/// <summary>The ATmega328P's USART.</summary>
public static class AvrUsartConfigs
{
    public static readonly AvrUsartConfig Usart0 = new()
    {
        RxCompleteInterrupt = 0x24,
        DataRegisterEmptyInterrupt = 0x26,
        TxCompleteInterrupt = 0x28,
        UCSRA = 0xC0,
        UCSRB = 0xC1,
        UCSRC = 0xC2,
        UBRRL = 0xC4,
        UBRRH = 0xC5,
        UDR = 0xC6,
    };
}

/// <summary>
/// The USART in asynchronous mode. A byte written to UDR goes to <see cref="OnByteTransmit"/> (and, collected into
/// lines, to <see cref="OnLineTransmit"/>); UDRE and TXC are set one character time later. <see cref="WriteByte"/>
/// delivers a received byte.
/// </summary>
public sealed class AvrUsart
{
    // UCSRA bits
    private const byte RXC = 0x80; // USART Receive Complete (read only)
    private const byte TXC = 0x40; // USART Transmit Complete (cleared by writing 1)
    private const byte UDRE = 0x20; // USART Data Register Empty (read only)
    private const byte FE = 0x10; // Frame Error (read only)
    private const byte DOR = 0x08; // Data OverRun (read only)
    private const byte UPE = 0x04; // USART Parity Error (read only)
    private const byte U2X = 0x02; // Double the USART Transmission Speed
    private const byte MPCM = 0x01; // Multi-processor Communication Mode
    private const byte UCSRA_READ_ONLY = RXC | UDRE | FE | DOR | UPE;
    private const byte UCSRA_CFG_MASK = U2X;

    // UCSRB bits
    private const byte RXCIE = 0x80; // RX Complete Interrupt Enable
    private const byte TXCIE = 0x40; // TX Complete Interrupt Enable
    private const byte UDRIE = 0x20; // USART Data Register Empty Interrupt Enable
    private const byte RXEN = 0x10; // Receiver Enable
    private const byte TXEN = 0x08; // Transmitter Enable
    private const byte UCSZ2 = 0x04; // Character Size 2
    private const byte UCSRB_CFG_MASK = UCSZ2 | RXEN | TXEN;

    // UCSRC bits
    private const byte UPM1 = 0x20; // Parity Mode 1
    private const byte UPM0 = 0x10; // Parity Mode 0
    private const byte USBS = 0x08; // Stop Bit Select
    private const byte UCSZ1 = 0x04; // Character Size 1
    private const byte UCSZ0 = 0x02; // Character Size 0

    private readonly AvrCpu cpu;
    private readonly AvrUsartConfig config;
    private readonly long freqHz;
    private readonly AvrInterruptConfig rxcInterrupt;
    private readonly AvrInterruptConfig udreInterrupt;
    private readonly AvrInterruptConfig txcInterrupt;
    private readonly StringBuilder lineBuffer = new();

    private bool rxBusy;
    private int rxByte;

    /// <summary>Called with each byte the program writes to UDR.</summary>
    public Action<byte>? OnByteTransmit { get; set; }

    /// <summary>Called with each line the program transmits, without the line feed that ends it.</summary>
    public Action<string>? OnLineTransmit { get; set; }

    /// <summary>Called when a byte from <see cref="WriteByte"/> has been received (RXC set).</summary>
    public Action? OnRxComplete { get; set; }

    /// <summary>Called when the baud rate, frame format, or enabled directions may have changed.</summary>
    public Action? OnConfigurationChange { get; set; }

    public AvrUsart(AvrCpu cpu, AvrUsartConfig config, long freqHz)
    {
        this.cpu = cpu;
        this.config = config;
        this.freqHz = freqHz;
        rxcInterrupt = new AvrInterruptConfig
        {
            Address = config.RxCompleteInterrupt, FlagRegister = (ushort)config.UCSRA, FlagMask = RXC,
            EnableRegister = (ushort)config.UCSRB, EnableMask = RXCIE, Constant = true,
        };
        udreInterrupt = new AvrInterruptConfig
        {
            Address = config.DataRegisterEmptyInterrupt, FlagRegister = (ushort)config.UCSRA, FlagMask = UDRE,
            EnableRegister = (ushort)config.UCSRB, EnableMask = UDRIE,
        };
        txcInterrupt = new AvrInterruptConfig
        {
            Address = config.TxCompleteInterrupt, FlagRegister = (ushort)config.UCSRA, FlagMask = TXC,
            EnableRegister = (ushort)config.UCSRB, EnableMask = TXCIE,
        };
        Reset();

        // Hooks that return false let the CPU store the written value too.
        cpu.WriteHooks[config.UCSRA] = (value, oldValue, _, _) =>
        {
            // RXC, UDRE, FE, DOR, and UPE are read only; TXC is cleared by writing 1 to it; U2X and MPCM are written.
            cpu.Data[config.UCSRA] = (byte)((oldValue & (UCSRA_READ_ONLY | TXC)) | (value & (U2X | MPCM)));
            cpu.ClearInterruptByFlag(txcInterrupt, value);
            if ((value & UCSRA_CFG_MASK) != (oldValue & UCSRA_CFG_MASK))
            {
                OnConfigurationChange?.Invoke();
            }
            return true;
        };
        cpu.WriteHooks[config.UCSRB] = (value, oldValue, _, _) =>
        {
            cpu.UpdateInterruptEnable(rxcInterrupt, value);
            cpu.UpdateInterruptEnable(udreInterrupt, value);
            cpu.UpdateInterruptEnable(txcInterrupt, value);
            if (0 != (value & RXEN) && 0 != (oldValue & RXEN))
            {
                cpu.ClearInterrupt(rxcInterrupt);
            }
            if (0 != (value & TXEN) && 0 == (oldValue & TXEN))
            {
                // Enabling the transmitter: UDR is empty.
                cpu.SetInterruptFlag(udreInterrupt);
            }
            cpu.Data[config.UCSRB] = value;
            if ((value & UCSRB_CFG_MASK) != (oldValue & UCSRB_CFG_MASK))
            {
                OnConfigurationChange?.Invoke();
            }
            return true;
        };
        cpu.WriteHooks[config.UCSRC] = (value, _, _, _) =>
        {
            cpu.Data[config.UCSRC] = value;
            OnConfigurationChange?.Invoke();
            return true;
        };
        cpu.ReadHooks[config.UDR] = _ =>
        {
            int mask = BitsPerChar switch { 5 => 0x1F, 6 => 0x3F, 7 => 0x7F, _ => 0xFF };
            byte result = (byte)(rxByte & mask);
            rxByte = 0;
            cpu.ClearInterrupt(rxcInterrupt);
            return result;
        };
        cpu.WriteHooks[config.UDR] = (value, _, _, _) =>
        {
            OnByteTransmit?.Invoke(value);
            if (null != OnLineTransmit)
            {
                if ('\n' == value)
                {
                    OnLineTransmit(lineBuffer.ToString());
                    lineBuffer.Clear();
                }
                else
                {
                    lineBuffer.Append((char)value);
                }
            }
            cpu.AddClockEvent(() =>
            {
                cpu.SetInterruptFlag(udreInterrupt);
                cpu.SetInterruptFlag(txcInterrupt);
            }, CyclesPerChar);
            cpu.ClearInterrupt(txcInterrupt);
            cpu.ClearInterrupt(udreInterrupt);
            return false;
        };
        cpu.WriteHooks[config.UBRRH] = (value, _, _, _) =>
        {
            cpu.Data[config.UBRRH] = value;
            OnConfigurationChange?.Invoke();
            return true;
        };
        cpu.WriteHooks[config.UBRRL] = (value, _, _, _) =>
        {
            cpu.Data[config.UBRRL] = value;
            OnConfigurationChange?.Invoke();
            return true;
        };
    }

    /// <summary>Sets the USART registers to their reset values (UDRE set, 8 data bits) and clears the receiver.</summary>
    public void Reset()
    {
        cpu.Data[config.UCSRA] = UDRE;
        cpu.Data[config.UCSRB] = 0;
        cpu.Data[config.UCSRC] = UCSZ1 | UCSZ0;
        rxBusy = false;
        rxByte = 0;
        lineBuffer.Clear();
    }

    /// <summary>True while a byte from <see cref="WriteByte"/> is being received.</summary>
    public bool RxBusy => rxBusy;

    /// <summary>
    /// Delivers a byte to the receiver: after one character time, or at once when <paramref name="immediate"/> is
    /// true, the byte is in UDR and RXC is set. Returns false, and drops the byte, when the receiver is disabled or
    /// is still receiving the previous byte.
    /// </summary>
    public bool WriteByte(byte value, bool immediate = false)
    {
        if (rxBusy || !RxEnable)
        {
            return false;
        }
        if (immediate)
        {
            rxByte = value;
            cpu.SetInterruptFlag(rxcInterrupt);
            OnRxComplete?.Invoke();
        }
        else
        {
            rxBusy = true;
            cpu.AddClockEvent(() =>
            {
                rxBusy = false;
                WriteByte(value, true);
            }, CyclesPerChar);
        }
        return true;
    }

    /// <summary>CPU cycles per character: the start bit, data bits, parity bit, and stop bits.</summary>
    private int CyclesPerChar
    {
        get
        {
            int symbolsPerChar = 1 + BitsPerChar + StopBits + (ParityEnabled ? 1 : 0);
            return (Ubrr + 1) * Multiplier * symbolsPerChar;
        }
    }

    private int Ubrr => (cpu.Data[config.UBRRH] << 8) | cpu.Data[config.UBRRL];

    /// <summary>Clock cycles per bit for UBRR = 0: 16, or 8 with U2X.</summary>
    private int Multiplier => 0 != (cpu.Data[config.UCSRA] & U2X) ? 8 : 16;

    public bool RxEnable => 0 != (cpu.Data[config.UCSRB] & RXEN);

    public bool TxEnable => 0 != (cpu.Data[config.UCSRB] & TXEN);

    /// <summary>The baud rate, rounded down to a whole number (datasheet baud rate equations).</summary>
    public long BaudRate => freqHz / (Multiplier * (1 + Ubrr));

    /// <summary>Data bits per character from UCSZ2:0: 5 to 8, or 9 (the reserved values 4 to 6 also give 9).</summary>
    public int BitsPerChar
    {
        get
        {
            int ucsz = ((cpu.Data[config.UCSRC] & (UCSZ1 | UCSZ0)) >> 1) | (cpu.Data[config.UCSRB] & UCSZ2);
            return ucsz switch
            {
                0 => 5,
                1 => 6,
                2 => 7,
                3 => 8,
                _ => 9,
            };
        }
    }

    public int StopBits => 0 != (cpu.Data[config.UCSRC] & USBS) ? 2 : 1;

    public bool ParityEnabled => 0 != (cpu.Data[config.UCSRC] & UPM1);

    public bool ParityOdd => 0 != (cpu.Data[config.UCSRC] & UPM0);
}
