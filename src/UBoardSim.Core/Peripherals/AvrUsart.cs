// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/usart.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "USART0".

using System.Text;
using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>A USART's interrupt vectors and register addresses.</summary>
public sealed record AvrUsartConfig
{
    // Interrupt vectors (word addresses)
    public required byte RxCompleteInterrupt { get; init; }
    public required byte DataRegisterEmptyInterrupt { get; init; }
    public required byte TxCompleteInterrupt { get; init; }

    /// <summary>The clock domain of the USART, which the sleep modes and PRR can stop.</summary>
    public ClockDomain Domain { get; init; } = ClockDomain.Usart;

    public required int UCSRA { get; init; }
    public required int UCSRB { get; init; }
    public required int UCSRC { get; init; }
    public required int UBRRL { get; init; }
    public required int UBRRH { get; init; }
    public required int UDR { get; init; }

    // The TxD and RxD pins: the PORTx address of the port (0 means not connected), and the pin number.
    public int TxPort { get; init; }
    public int TxPin { get; init; }
    public int RxPort { get; init; }
    public int RxPin { get; init; }

    // The XCK pin, the clock of the synchronous and master SPI modes: the PORTx address of the port (0 means not
    // connected), and the pin number.
    public int XckPort { get; init; }
    public int XckPin { get; init; }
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
        TxPort = AvrPortConfigs.PortD.PORT,
        TxPin = 1,
        RxPort = AvrPortConfigs.PortD.PORT,
        RxPin = 0,
        XckPort = AvrPortConfigs.PortD.PORT,
        XckPin = 4,
    };
}

/// <summary>
/// The USART in asynchronous mode. A byte written to UDR goes to <see cref="OnByteTransmit"/> (and, collected into
/// lines, to <see cref="OnLineTransmit"/>); UDRE and TXC are set one character time later. <see cref="WriteByte"/>
/// delivers a received byte. With the transmitter enabled, the TxD pin is an output that idles high and carries
/// each frame bit by bit (start bit, data bits least significant first, parity, stop bits) at the baud rate; with
/// the receiver enabled, the RxD pin is an input (datasheet: TXEN and RXEN override the port). Received characters
/// go into a two-level receive buffer; a third waits in the receive shift register, and a start bit that arrives
/// while it waits loses it and sets DOR on the next character to enter the buffer.
/// </summary>
public sealed partial class AvrUsart
{
    /// <summary>Schedules a clock event in this peripheral's clock domain, which the sleep modes and PRR can stop.</summary>
    private void AddClockEvent(Action callback, long cycles) => cpu.Events.Add(callback, cycles, config.Domain);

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
    private const byte TXB8 = 0x01; // Transmit Data Bit 8
    private const byte RXB8 = 0x02; // Receive Data Bit 8
    private const byte UCSRB_CFG_MASK = UCSZ2 | RXEN | TXEN;

    // UCSRC bits
    private const byte UPM1 = 0x20; // Parity Mode 1
    private const byte UPM0 = 0x10; // Parity Mode 0
    private const byte USBS = 0x08; // Stop Bit Select
    private const byte UCSZ1 = 0x04; // Character Size 1
    private const byte UCSZ0 = 0x02; // Character Size 0

    private readonly AvrCpu cpu;
    private readonly AvrRegister UCSRA;
    private readonly AvrRegister UCSRB;
    private readonly AvrRegister UCSRC;
    private readonly AvrRegister UDR;
    private readonly AvrRegister UBRRH;
    private readonly AvrRegister UBRRL;
    private readonly AvrUsartConfig config;

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly AvrInterruptConfig rxcInterrupt;
    private readonly AvrInterruptConfig udreInterrupt;
    private readonly AvrInterruptConfig txcInterrupt;
    private readonly StringBuilder lineBuffer = new();

    private bool rxBusy;

    /// <summary>A received character with the status flags that belong to it.</summary>
    private readonly record struct RxFrame(int Data, bool FrameError, bool ParityError, bool Overrun);

    /// <summary>The two-level receive buffer that UDR reads from (datasheet: "Receive Buffer").</summary>
    private readonly Queue<RxFrame> rxBuffer = new();

    /// <summary>A complete character waiting in the receive shift register because the receive buffer is full.</summary>
    private RxFrame? rxShiftRegister;

    /// <summary>True when a character was lost: the next character to enter the receive buffer carries DOR.</summary>
    private bool rxCharacterLost;

    /// <summary>The cycle on which the TxD line finishes the frames scheduled on it.</summary>
    private long txLineFreeAt;

    /// <summary>Counts the bytes written to UDR, so only the last frame's end sets TXC.</summary>
    private int txGeneration;

    /// <summary>True when TXEN was cleared during a transmission: the pin is released when the line is idle.</summary>
    private bool txReleasePending;

    /// <summary>True while a character arriving on the RxD pin is being sampled.</summary>
    private bool rxFromPin;
    private bool rxPinListenerAttached;

    /// <summary>Counts characters started on RxD, so the sampling events of an abandoned one do nothing.</summary>
    private int rxGeneration;

    /// <summary>Called with each byte the program writes to UDR.</summary>
    public Action<byte>? OnByteTransmit { get; set; }

    /// <summary>Called with each line the program transmits, without the line feed that ends it.</summary>
    public Action<string>? OnLineTransmit { get; set; }

    /// <summary>Called when a character has been received, from <see cref="WriteByte"/> or the RxD pin.</summary>
    public Action? OnRxComplete { get; set; }

    /// <summary>Called when the baud rate, frame format, or enabled directions may have changed.</summary>
    public Action? OnConfigurationChange { get; set; }

    public AvrUsart(AvrCpu cpu, AvrUsartConfig config, long freqHz)
    {
        this.cpu = cpu;
        this.config = config;
        var io = cpu.Io;
        UCSRA = io[config.UCSRA];
        UCSRB = io[config.UCSRB];
        UCSRC = io[config.UCSRC];
        UDR = io[config.UDR];
        UBRRH = io[config.UBRRH];
        UBRRL = io[config.UBRRL];
        ClockHz = () => freqHz;
        rxcInterrupt = cpu.Interrupts.Add(new AvrInterruptConfig
        {
            Address = config.RxCompleteInterrupt, FlagRegister = (ushort)config.UCSRA, FlagMask = RXC,
            EnableRegister = (ushort)config.UCSRB, EnableMask = RXCIE, KeepsFlag = true,
        });
        udreInterrupt = cpu.Interrupts.Add(new AvrInterruptConfig
        {
            Address = config.DataRegisterEmptyInterrupt, FlagRegister = (ushort)config.UCSRA, FlagMask = UDRE,
            EnableRegister = (ushort)config.UCSRB, EnableMask = UDRIE, KeepsFlag = true,
        });
        txcInterrupt = cpu.Interrupts.Add(new AvrInterruptConfig
        {
            Address = config.TxCompleteInterrupt, FlagRegister = (ushort)config.UCSRA, FlagMask = TXC,
            EnableRegister = (ushort)config.UCSRB, EnableMask = TXCIE,
        });
        Reset();
        cpu.Io.SetDomain(config.Domain, config.UCSRA, config.UCSRB, config.UCSRC, config.UBRRL, config.UBRRH,
            config.UDR);

        UCSRA.OnWrite(value =>
        {
            byte oldValue = UCSRA.Value;
            // RXC, UDRE, FE, DOR, and UPE are read only; TXC is cleared by writing 1 to it; U2X and MPCM are written.
            UCSRA.Value = (byte)((oldValue & (UCSRA_READ_ONLY | TXC)) | (value & (U2X | MPCM)));
            cpu.Interrupts.ClearWritten(txcInterrupt, value);
            if ((value & UCSRA_CFG_MASK) != (oldValue & UCSRA_CFG_MASK))
            {
                OnConfigurationChange?.Invoke();
            }
        });
        UCSRB.OnWrite(value =>
        {
            byte oldValue = UCSRB.Value;
            if (0 != (value & TXEN) && 0 == (oldValue & TXEN))
            {
                // Enabling the transmitter: UDR is empty.
                cpu.Interrupts.Raise(udreInterrupt);
            }
            // RXB8 is read only, but follows UCSZ2.
            UCSRB.Value = (byte)((value & ~RXB8) | ReceivedBit8(value));
            if (0 == (value & RXEN) && 0 != (oldValue & RXEN))
            {
                FlushReceiver();
            }
            UpdatePins(value, oldValue);
            UpdateSynchronousClock();
            if ((value & UCSRB_CFG_MASK) != (oldValue & UCSRB_CFG_MASK))
            {
                OnConfigurationChange?.Invoke();
            }
        });
        UCSRC.OnWrite(value =>
        {
            UCSRC.Value = value;
            UpdateSynchronousClock();
            OnConfigurationChange?.Invoke();
        });
        UDR.OnRead(() =>
        {
            if (0 == rxBuffer.Count)
            {
                return 0;
            }
            int mask = MasterSpiMode ? 0xFF : BitsPerChar switch { 5 => 0x1F, 6 => 0x3F, 7 => 0x7F, _ => 0xFF };
            byte result = (byte)(rxBuffer.Dequeue().Data & mask);
            if (null != rxShiftRegister)
            {
                rxBuffer.Enqueue(rxShiftRegister.Value);
                rxShiftRegister = null;
            }
            UpdateReceiveStatus();
            return result;
        });
        UDR.OnWrite(value =>
        {
            if (TxEnable && 0 == Umsel && !UCSRA.Has(UDRE))
            {
                return; // the transmit buffer is full: the write is lost
            }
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
            if (0 != Umsel)
            {
                WriteSynchronous(value);
                UDR.Value = value;
                return;
            }
            if (!TxEnable)
            {
                // No transmitter: the byte goes nowhere, and the flags come back after a character time.
                AddClockEvent(() =>
                {
                    cpu.Interrupts.Raise(udreInterrupt);
                    cpu.Interrupts.Raise(txcInterrupt);
                }, CyclesPerChar);
                cpu.Interrupts.Clear(udreInterrupt);
                UDR.Value = value;
                return;
            }
            // The transmit buffer passes the byte to the shift register when the shift register is free: at once when
            // it is idle, else after the frame in progress. UDRE is set again then. TXC is set when the last frame
            // ends with the buffer empty; writing UDR does not clear it.
            long load = Math.Max(cpu.Cycles, txLineFreeAt);
            TransmitFrame(value);
            cpu.Interrupts.Clear(udreInterrupt);
            AddClockEvent(() => cpu.Interrupts.Raise(udreInterrupt), Math.Max(1, load - cpu.Cycles));
            int generation = ++txGeneration;
            AddClockEvent(() =>
            {
                if (generation == txGeneration)
                {
                    cpu.Interrupts.Raise(txcInterrupt);
                }
            }, Math.Max(1, txLineFreeAt - cpu.Cycles));
            UDR.Value = value;
        });
        UBRRH.OnWrite(value =>
        {
            UBRRH.Value = value;
            UpdateSynchronousClock();
            OnConfigurationChange?.Invoke();
        });
        UBRRL.OnWrite(value =>
        {
            UBRRL.Value = value;
            UpdateSynchronousClock();
            OnConfigurationChange?.Invoke();
        });
    }

    /// <summary>Sets the USART registers to their reset values (UDRE set, 8 data bits) and clears the receiver.</summary>
    public void Reset()
    {
        UCSRA.Value = UDRE;
        UCSRB.Value = 0;
        UCSRC.Value = UCSZ1 | UCSZ0;
        rxBusy = false;
        rxBuffer.Clear();
        rxShiftRegister = null;
        rxCharacterLost = false;
        lineBuffer.Clear();
        txLineFreeAt = 0;
        ++txGeneration;
        txReleasePending = false;
        rxFromPin = false;
        ++rxGeneration;
        TxPort?.PeripheralOverridePin(config.TxPin, null, null);
        RxPort?.PeripheralOverridePin(config.RxPin, null, null);
        ResetSynchronous();
    }

    /// <summary>RXB8 with <paramref name="control"/> in UCSRB: the ninth bit of the character at the head of the receive buffer.
    /// With none there it reads as UCSZ2, as an ATmega328P measured (tools/measurements/m328_audit): 1 with 9-bit characters
    /// selected.</summary>
    private byte ReceivedBit8(byte control)
    {
        bool set = 0 < rxBuffer.Count ? 0 != (rxBuffer.Peek().Data & 0x100) : 0 != (control & UCSZ2);
        return set ? RXB8 : (byte)0;
    }

    /// <summary>
    /// Shows the character at the head of the receive buffer: RXC is set while the buffer holds a character, and FE,
    /// DOR, UPE, and RXB8 are that character's.
    /// </summary>
    private void UpdateReceiveStatus()
    {
        bool any = 0 < rxBuffer.Count;
        var head = any ? rxBuffer.Peek() : default;
        byte flags = (byte)((head.FrameError ? FE : 0) | (head.Overrun ? DOR : 0) | (head.ParityError ? UPE : 0));
        UCSRA.Value = (byte)((UCSRA.Value & ~(FE | DOR | UPE)) | flags);
        UCSRB.Value = (byte)((UCSRB.Value & ~RXB8) | ReceivedBit8(UCSRB.Value));
        if (any)
        {
            cpu.Interrupts.Raise(rxcInterrupt);
        }
        else
        {
            cpu.Interrupts.Clear(rxcInterrupt);
        }
    }

    /// <summary>
    /// A start bit was detected. With the receive buffer full and a character waiting in the shift register, that
    /// character is lost (datasheet: "Data OverRun").
    /// </summary>
    private void StartOfCharacter()
    {
        if (2 == rxBuffer.Count && null != rxShiftRegister)
        {
            rxShiftRegister = null;
            rxCharacterLost = true;
        }
    }

    /// <summary>A character is complete: it enters the receive buffer, or waits in the shift register if the buffer is
    /// full; with MPCM set, a data frame is ignored.</summary>
    private void CharacterReceived(int data, bool frameError, bool parityError)
    {
        if (UCSRA.Has(MPCM))
        {
            // Multi-processor communication mode: the ninth bit, or with fewer data bits the first stop bit, marks an
            // address frame; the receiver ignores data frames (datasheet "Multi-processor Communication Mode").
            bool address = 9 == BitsPerChar ? 0 != (data & 0x100) : !frameError;
            if (!address)
            {
                return;
            }
        }
        var frame = new RxFrame(data, frameError, parityError, rxCharacterLost);
        rxCharacterLost = false;
        if (2 > rxBuffer.Count)
        {
            rxBuffer.Enqueue(frame);
            UpdateReceiveStatus();
        }
        else
        {
            rxShiftRegister = frame;
        }
        OnRxComplete?.Invoke();
    }

    /// <summary>Disabling the receiver empties the receive buffer and abandons a character being received.</summary>
    private void FlushReceiver()
    {
        rxBuffer.Clear();
        rxShiftRegister = null;
        rxCharacterLost = false;
        rxBusy = false;
        rxFromPin = false;
        ++rxGeneration;
        UpdateReceiveStatus();
    }

    private AvrIoPort? TxPort => cpu.GpioByPort.GetValueOrDefault(config.TxPort);

    private AvrIoPort? RxPort => cpu.GpioByPort.GetValueOrDefault(config.RxPort);

    /// <summary>Takes over or releases the TxD and RxD pins when TXEN or RXEN changes.</summary>
    private void UpdatePins(byte value, byte oldValue)
    {
        if (0 != (value & TXEN))
        {
            txReleasePending = false;
            if (0 == (oldValue & TXEN))
            {
                TxPort?.PeripheralOverridePin(config.TxPin, true, true);
            }
        }
        else if (0 != (oldValue & TXEN))
        {
            // Disabling the transmitter takes effect when the frames in progress are sent.
            if (cpu.Cycles < txLineFreeAt)
            {
                txReleasePending = true;
            }
            else
            {
                TxPort?.PeripheralOverridePin(config.TxPin, null, null);
            }
        }
        if ((value & RXEN) != (oldValue & RXEN))
        {
            RxPort?.PeripheralOverridePin(config.RxPin, 0 != (value & RXEN) ? false : null, null);
            if (0 != (value & RXEN) && !rxPinListenerAttached && null != RxPort)
            {
                rxPinListenerAttached = true;
                RxPort.PinChanged += (pin, high) =>
                {
                    if (config.RxPin == pin && !high)
                    {
                        StartBitOnPin();
                    }
                };
            }
        }
    }

    /// <summary>
    /// A falling edge on RxD: if the receiver is enabled and idle, samples the start bit at its middle (a false start
    /// bit is ignored), then each data bit, the parity bit, and the first stop bit at theirs, and puts the character
    /// in the receive buffer with FE (stop bit 0) and UPE (parity error) for it.
    /// </summary>
    private void StartBitOnPin()
    {
        var port = RxPort;
        if (null == port || !RxEnable || rxFromPin || rxBusy || cpu.Events.IsFrozen(config.Domain) || 0 != Umsel)
        {
            return;
        }
        rxFromPin = true;
        int generation = ++rxGeneration;
        bool Current() => rxFromPin && generation == rxGeneration;
        long bitCycles = (long)(Ubrr + 1) * Multiplier;
        int dataBits = BitsPerChar;
        bool parity = ParityEnabled;
        bool odd = ParityOdd;
        int value = 0;
        int ones = 0;
        bool parityError = false;
        bool Level() => port.PinLevel(config.RxPin);

        AddClockEvent(() =>
        {
            if (!Current())
            {
                return;
            }
            if (Level())
            {
                rxFromPin = false; // a glitch, not a start bit
            }
            else
            {
                StartOfCharacter();
            }
        }, bitCycles / 2);
        for (int bit = 0; dataBits > bit; ++bit)
        {
            int index = bit;
            AddClockEvent(() =>
            {
                if (Current() && Level())
                {
                    value |= 1 << index;
                    ++ones;
                }
            }, bitCycles / 2 + (index + 1) * bitCycles);
        }
        int next = dataBits + 1;
        if (parity)
        {
            AddClockEvent(() =>
            {
                bool parityBit = Level();
                int total = ones + (parityBit ? 1 : 0);
                parityError = odd ? 0 == (total & 1) : 1 == (total & 1);
            }, bitCycles / 2 + next * bitCycles);
            ++next;
        }
        AddClockEvent(() =>
        {
            if (!Current())
            {
                return;
            }
            bool frameError = !Level();
            rxFromPin = false;
            if (!RxEnable)
            {
                return;
            }
            CharacterReceived(value, frameError, parityError);
        }, bitCycles / 2 + next * bitCycles);
    }

    /// <summary>The levels of one frame: the start bit, the data bits least significant first (with TXB8 as the ninth),
    /// the parity bit, and the stop bits.</summary>
    private List<bool> FrameLevels(byte value)
    {
        int dataBits = BitsPerChar;
        int data = 9 == dataBits ? value | ((UCSRB.Value & TXB8) << 8) : value;
        var levels = new List<bool> { false }; // start bit
        int ones = 0;
        for (int bit = 0; dataBits > bit; ++bit)
        {
            bool one = 0 != (data & (1 << bit));
            levels.Add(one);
            if (one)
            {
                ++ones;
            }
        }
        if (ParityEnabled)
        {
            levels.Add(ParityOdd ? 0 == (ones & 1) : 1 == (ones & 1));
        }
        for (int stop = 0; StopBits > stop; ++stop)
        {
            levels.Add(true);
        }
        return levels;
    }

    /// <summary>Schedules the bits of one frame on the TxD pin, after any frame already on the line.</summary>
    private void TransmitFrame(byte value)
    {
        var levels = FrameLevels(value);
        long bitCycles = (long)(Ubrr + 1) * Multiplier;
        long start = Math.Max(cpu.Cycles, txLineFreeAt);
        var port = TxPort;
        if (null == port)
        {
            // No pin: the frame still takes its time.
            txLineFreeAt = start + levels.Count * bitCycles;
            return;
        }
        for (int index = 0; levels.Count > index; ++index)
        {
            bool level = levels[index];
            long at = start + index * bitCycles;
            if (at <= cpu.Cycles)
            {
                port.PeripheralOverridePin(config.TxPin, true, level);
            }
            else
            {
                AddClockEvent(() => port.PeripheralOverridePin(config.TxPin, true, level), at - cpu.Cycles);
            }
        }
        txLineFreeAt = start + levels.Count * bitCycles;
        AddClockEvent(() =>
        {
            if (txReleasePending && cpu.Cycles >= txLineFreeAt)
            {
                txReleasePending = false;
                port.PeripheralOverridePin(config.TxPin, null, null);
            }
        }, txLineFreeAt - cpu.Cycles);
    }

    /// <summary>True while a byte from <see cref="WriteByte"/> is being received.</summary>
    public bool RxBusy => rxBusy;

    /// <summary>
    /// Delivers a byte to the receiver: after one character time, or at once when <paramref name="immediate"/> is
    /// true, the byte enters the receive buffer and RXC is set, as a character arriving on RxD would. Returns false,
    /// and drops the byte, when the receiver is disabled or is still receiving the previous byte.
    /// </summary>
    public bool WriteByte(byte value, bool immediate = false)
    {
        if (rxBusy || !RxEnable)
        {
            return false;
        }
        StartOfCharacter();
        if (immediate)
        {
            CharacterReceived(value, false, false);
        }
        else
        {
            rxBusy = true;
            int generation = rxGeneration;
            AddClockEvent(() =>
            {
                if (generation != rxGeneration)
                {
                    return; // the receiver was disabled or reset
                }
                rxBusy = false;
                CharacterReceived(value, false, false);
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
            return CyclesPerBit * symbolsPerChar;
        }
    }

    /// <summary>CPU cycles per bit at the baud rate set.</summary>
    public int CyclesPerBit => (Ubrr + 1) * Multiplier;

    /// <summary>True while a frame is on its way out of the TxD pin, or waits to follow one.</summary>
    public bool Transmitting => cpu.Cycles < txLineFreeAt;

    private int Ubrr => (UBRRH.Value << 8) | UBRRL.Value;

    /// <summary>Clock cycles per bit for UBRR = 0: 16, or 8 with U2X.</summary>
    private int Multiplier => UCSRA.Has(U2X) ? 8 : 16;

    public bool RxEnable => UCSRB.Has(RXEN);

    public bool TxEnable => UCSRB.Has(TXEN);

    /// <summary>The baud rate, rounded down to a whole number (datasheet baud rate equations).</summary>
    public long BaudRate => (long)(ClockHz() / (Multiplier * (1 + Ubrr)));

    /// <summary>Data bits per character from UCSZ2:0: 5 to 8, or 9 (the reserved values 4 to 6 also give 9).</summary>
    public int BitsPerChar
    {
        get
        {
            int ucsz = ((UCSRC.Value & (UCSZ1 | UCSZ0)) >> 1) | (UCSRB.Value & UCSZ2);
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

    public int StopBits => UCSRC.Has(USBS) ? 2 : 1;

    public bool ParityEnabled => UCSRC.Has(UPM1);

    public bool ParityOdd => UCSRC.Has(UPM0);
}
