// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), sections "USART0"
// (synchronous operation, the XCK pin, UCPOL) and "USARTSPI - USART in SPI Mode" (MSPIM).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The USART's synchronous mode (UMSEL01:00 = 01) and master SPI mode (MSPIM, UMSEL01:00 = 11), which use the XCK pin
/// (PD4) as the clock.
/// In synchronous mode, frames have the asynchronous format; TxD changes on the rising XCK edge and RxD is sampled
/// on the falling edge (the other way round with UCPOL set), one sample per bit, and the receiver takes a 0 sampled
/// while idle as a start bit. With XCK an output (DDRD4 set) the USART is the master: XCK runs continuously at
/// f/(2(UBRR+1)) while the transmitter or receiver is enabled. With XCK an input it is the slave, clocked by the
/// edges applied to XCK, which reach it through a 2-cycle synchronizer (so XCK must stay below f/4).
/// In master SPI mode, a byte written to UDR is shifted out on TxD (MOSI) while RxD (MISO) is shifted in, with 8
/// pulses on XCK at f/(2(UBRR+1)); XCK idles at the UCPOL level; UCPHA selects whether the data is sampled on the
/// leading or the trailing edge, and UDORD sends the least significant bit first. UDR is double buffered: a second
/// byte written during a transfer follows it at once. With RXEN set, each byte received enters the receive buffer;
/// the error flags read 0. In both modes, UDRE is set when the transmit buffer moves to the shift register, and TXC
/// when the shift register is empty and no byte waits.
/// </summary>
public sealed partial class AvrUsart
{
    // UCSRC bits in master SPI mode
    private const byte UDORD = 0x04; // Data Order
    private const byte UCPHA = 0x02; // Clock Phase
    private const byte UCPOL = 0x01; // Clock Polarity (and the XCK edges in synchronous mode)

    /// <summary>UMSEL01:00: 0 asynchronous, 1 synchronous, 3 master SPI.</summary>
    private int Umsel => (cpu.Data[config.UCSRC] >> 6) & 0x03;

    /// <summary>True in synchronous mode.</summary>
    public bool SynchronousMode => 1 == Umsel;

    /// <summary>True in master SPI mode (MSPIM).</summary>
    public bool MasterSpiMode => 3 == Umsel;

    private AvrIoPort? XckPort => cpu.GpioByPort.GetValueOrDefault(config.XckPort);

    /// <summary>True when DDRx makes XCK an output.</summary>
    private bool XckOutput => XckPort is { } port && 0 != (cpu.Data[port.PortConfig.DDR] & (1 << config.XckPin));

    /// <summary>CPU cycles between XCK edges: UBRR + 1 (a bit takes 2(UBRR + 1)).</summary>
    private long HalfBitCycles => Ubrr + 1;

    private bool xckListenerAttached;

    /// <summary>The synchronizer of an external XCK, once the slave watches it.</summary>
    private AvrInputSynchronizer? xckSync;
    private bool ddrListenerAttached;
    private bool xckLevel;
    private bool clockRunning;
    private int clockGeneration;

    /// <summary>The byte waiting in the transmit buffer, or null.</summary>
    private byte? txBuffer;

    /// <summary>True while the shift register holds a frame or byte being sent.</summary>
    private bool txShifting;

    // Synchronous mode: the bit levels of the frame being sent, and the frame being received.
    private readonly Queue<bool> txBits = new();
    private bool syncReceiving;
    private int syncBitIndex;
    private int syncValue;
    private int syncOnes;
    private bool syncParityError;

    // Master SPI mode: the transfer in progress.
    private int mspimGeneration;
    private int mspimReceived;

    /// <summary>A write to UDR in synchronous or master SPI mode.</summary>
    private void WriteSynchronous(byte value)
    {
        if (!TxEnable || null != txBuffer)
        {
            return; // with the buffer full (UDRE clear), the write is ignored
        }
        cpu.ClearInterrupt(txcInterrupt);
        txBuffer = value;
        cpu.ClearInterrupt(udreInterrupt);
        if (MasterSpiMode && !txShifting)
        {
            StartMspimTransfer();
        }
    }

    /// <summary>
    /// After a write to UCSRB, UCSRC, UBRR, or DDRD: drives or releases XCK, and starts or stops the synchronous
    /// master clock.
    /// </summary>
    private void UpdateSynchronousClock()
    {
        var xck = XckPort;
        if (null == xck)
        {
            return;
        }
        if (!ddrListenerAttached)
        {
            ddrListenerAttached = true;
            cpu.AddWriteListener(xck.PortConfig.DDR, UpdateSynchronousClock);
        }
        bool enabled = TxEnable || RxEnable;
        bool master = enabled && (MasterSpiMode || (SynchronousMode && XckOutput));
        if (master)
        {
            if (MasterSpiMode && !txShifting)
            {
                xckLevel = 0 != (cpu.Data[config.UCSRC] & UCPOL); // the idle level
            }
            xck.PeripheralOverridePin(config.XckPin, null, xckLevel);
        }
        else
        {
            xck.PeripheralOverridePin(config.XckPin, null, null);
        }
        if (SynchronousMode && enabled && !XckOutput && !xckListenerAttached)
        {
            xckListenerAttached = true;
            // An external XCK passes through a synchronization register and an edge detector: an edge reaches the
            // transmitter and receiver two CPU cycles after the pin changes, and each level must last a cycle to be
            // seen (datasheet "External Clock": fXCK < fOSC/4).
            xckSync = new AvrInputSynchronizer(cpu, config.Domain, 1, 1, () => xck.PinLevel(config.XckPin), high =>
            {
                if (SynchronousMode && !XckOutput && (TxEnable || RxEnable))
                {
                    SynchronousEdge(high);
                }
            });
            xckSync.Reset();
            xck.PinChanged += (pin, _) =>
            {
                if (config.XckPin == pin)
                {
                    xckSync.InputChanged();
                }
            };
        }
        bool run = SynchronousMode && enabled && XckOutput;
        if (run && !clockRunning)
        {
            clockRunning = true;
            int generation = ++clockGeneration;
            void Toggle()
            {
                if (generation != clockGeneration)
                {
                    return;
                }
                xckLevel = !xckLevel;
                XckPort?.PeripheralOverridePin(config.XckPin, null, xckLevel);
                SynchronousEdge(xckLevel);
                AddClockEvent(Toggle, HalfBitCycles);
            }
            AddClockEvent(Toggle, HalfBitCycles);
        }
        else if (!run && clockRunning)
        {
            clockRunning = false;
            ++clockGeneration;
        }
    }

    /// <summary>An XCK edge in synchronous mode: TxD changes on one edge and RxD is sampled on the other (UCPOL).</summary>
    private void SynchronousEdge(bool rising)
    {
        bool changeEdge = rising != (0 != (cpu.Data[config.UCSRC] & UCPOL));
        if (changeEdge)
        {
            ShiftOutSynchronous();
        }
        else
        {
            SampleSynchronous();
        }
    }

    private void ShiftOutSynchronous()
    {
        if (!TxEnable)
        {
            return;
        }
        if (0 == txBits.Count)
        {
            if (txShifting)
            {
                txShifting = false;
                if (null == txBuffer)
                {
                    cpu.SetInterruptFlag(txcInterrupt);
                }
            }
            if (null != txBuffer)
            {
                foreach (bool level in FrameLevels(txBuffer.Value))
                {
                    txBits.Enqueue(level);
                }
                txBuffer = null;
                txShifting = true;
                cpu.SetInterruptFlag(udreInterrupt);
            }
        }
        bool output = 0 == txBits.Count || txBits.Dequeue(); // the line idles high
        TxPort?.PeripheralOverridePin(config.TxPin, true, output);
    }

    private void SampleSynchronous()
    {
        var port = RxPort;
        if (!RxEnable || null == port)
        {
            return;
        }
        bool level = port.PinLevel(config.RxPin);
        if (!syncReceiving)
        {
            if (!level)
            {
                syncReceiving = true;
                syncBitIndex = 0;
                syncValue = 0;
                syncOnes = 0;
                syncParityError = false;
                StartOfCharacter();
            }
            return;
        }
        int dataBits = BitsPerChar;
        if (dataBits > syncBitIndex)
        {
            if (level)
            {
                syncValue |= 1 << syncBitIndex;
                ++syncOnes;
            }
            ++syncBitIndex;
            return;
        }
        if (ParityEnabled && dataBits == syncBitIndex)
        {
            int total = syncOnes + (level ? 1 : 0);
            syncParityError = ParityOdd ? 0 == (total & 1) : 1 == (total & 1);
            ++syncBitIndex;
            return;
        }
        syncReceiving = false;
        CharacterReceived(syncValue, !level, syncParityError);
    }

    /// <summary>Moves the transmit buffer to the shift register and schedules the 16 XCK edges of one MSPIM transfer.</summary>
    private void StartMspimTransfer()
    {
        if (null == txBuffer)
        {
            return;
        }
        byte value = txBuffer.Value;
        txBuffer = null;
        txShifting = true;
        cpu.SetInterruptFlag(udreInterrupt);
        mspimReceived = 0;
        int generation = ++mspimGeneration;
        byte ucsrc = cpu.Data[config.UCSRC];
        bool idle = 0 != (ucsrc & UCPOL);
        bool phase = 0 != (ucsrc & UCPHA);
        bool lsbFirst = 0 != (ucsrc & UDORD);
        int Position(int index) => lsbFirst ? index : 7 - index;
        void SetMosi(int index) => TxPort?.PeripheralOverridePin(config.TxPin, true, 0 != (value & (1 << Position(index))));

        if (!phase)
        {
            SetMosi(0);
        }
        long half = HalfBitCycles;
        for (int edge = 1; 16 >= edge; ++edge)
        {
            int edgeNumber = edge;
            AddClockEvent(() =>
            {
                if (generation != mspimGeneration)
                {
                    return;
                }
                bool leading = 1 == (edgeNumber & 1);
                xckLevel = leading ? !idle : idle;
                XckPort?.PeripheralOverridePin(config.XckPin, null, xckLevel);
                int bitIndex = (edgeNumber - 1) / 2;
                if (phase == leading)
                {
                    // The setup edge: the next bit goes on MOSI.
                    int next = phase ? bitIndex : bitIndex + 1;
                    if (8 > next)
                    {
                        SetMosi(next);
                    }
                }
                else if (null != RxPort && RxPort.PinLevel(config.RxPin))
                {
                    mspimReceived |= 1 << Position(bitIndex);
                }
                if (16 == edgeNumber)
                {
                    EndMspimTransfer();
                }
            }, edge * half);
        }
    }

    private void EndMspimTransfer()
    {
        txShifting = false;
        if (RxEnable)
        {
            CharacterReceived(mspimReceived, false, false);
        }
        if (null != txBuffer)
        {
            StartMspimTransfer();
        }
        else
        {
            cpu.SetInterruptFlag(txcInterrupt);
        }
    }

    private void ResetSynchronous()
    {
        ++clockGeneration;
        ++mspimGeneration;
        clockRunning = false;
        txBuffer = null;
        txShifting = false;
        txBits.Clear();
        syncReceiving = false;
        xckLevel = false;
        XckPort?.PeripheralOverridePin(config.XckPin, null, null);
        xckSync?.Reset();
    }
}
