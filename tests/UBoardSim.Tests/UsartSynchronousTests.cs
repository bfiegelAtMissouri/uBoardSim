// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The USART's master SPI mode (MSPIM) and synchronous mode on the Uno: TxD is D1, RxD is D0, and XCK is D4.
/// References: ATmega328P datasheet sections "USART0" (synchronous operation, UCPOL) and "USARTSPI - USART in SPI
/// Mode" (data modes, UDORD, UCPHA, double buffering).
/// </summary>
public class UsartSynchronousTests
{
    private const int UCSR0A = 0xC0, UCSR0B = 0xC1, UCSR0C = 0xC2, UBRR0L = 0xC4, UDR0 = 0xC6, DDRD = 0x2A;
    private const byte RXC = 0x80, TXC = 0x40, UDRE = 0x20, RXEN = 0x10, TXEN = 0x08;
    private const byte MSPIM = 0xC0, SYNCHRONOUS = 0x40, UDORD = 0x04, UCPHA = 0x02, UCPOL = 0x01;

    /// <summary>
    /// An SPI slave on the USART's pins, for the master SPI mode: it answers each byte with <see cref="Reply"/>,
    /// shifting it out on MISO (RxD) on the setup edges and sampling MOSI (TxD) on the sample edges of XCK.
    /// </summary>
    private sealed class Slave
    {
        private readonly IDigitalPin mosi;
        private readonly IDigitalPin miso;
        private readonly bool idle;
        private readonly bool phase;
        private readonly bool lsbFirst;
        private int bit;
        private int value;
        private bool lastXck;

        public List<byte> Received { get; } = [];
        public List<long> EdgeCycles { get; } = [];
        public byte Reply { get; set; }

        public Slave(ArduinoUno uno, int mode, bool lsbFirst)
        {
            IBoard board = uno;
            mosi = board.Pin("D1");
            miso = board.Pin("D0");
            var xck = board.Pin("D4");
            idle = 0 != (mode & 2);
            phase = 0 != (mode & 1);
            this.lsbFirst = lsbFirst;
            lastXck = idle;
            xck.DriveChanged += pin =>
            {
                bool level = PinDrive.High == pin.Drive;
                if (level == lastXck)
                {
                    return;
                }
                lastXck = level;
                EdgeCycles.Add(uno.Cpu.Cycles);
                bool leading = level != idle;
                if (phase == leading)
                {
                    PutBit(bit); // with CPHA = 0, bit counts the bit just sampled, so this is the next one
                }
                else
                {
                    if (PinDrive.High == mosi.Drive)
                    {
                        value |= 1 << Position(bit);
                    }
                    if (8 == ++bit)
                    {
                        Received.Add((byte)value);
                        bit = 0;
                        value = 0;
                    }
                }
            };
        }

        private int Position(int index) => lsbFirst ? index : 7 - index;

        private void PutBit(int index)
        {
            if (8 > index)
            {
                miso.Apply(0 != (Reply & (1 << Position(index))));
            }
        }

        /// <summary>Puts the first bit of the reply on MISO, before the first edge (for CPHA = 0).</summary>
        public void Prepare() => PutBit(0);
    }

    private static ArduinoUno Mspim(int mode, bool lsbFirst, int ubrr, bool receive = true)
    {
        var uno = new ArduinoUno();
        uno.Cpu.WriteData(DDRD, 0x10); // XCK (D4) an output: required in master SPI mode
        uno.Cpu.WriteData(UCSR0C, (byte)(MSPIM | (lsbFirst ? UDORD : 0) | ((mode & 1) != 0 ? UCPHA : 0) | ((mode & 2) != 0 ? UCPOL : 0)));
        uno.Cpu.WriteData(UCSR0B, (byte)(TXEN | (receive ? RXEN : 0)));
        uno.Cpu.WriteData(UBRR0L, (byte)ubrr);
        return uno;
    }

    [Theory(DisplayName = "MSPIM: a byte is exchanged with an SPI slave in each data mode and bit order")]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(0, true)]
    [InlineData(3, true)]
    public void ExchangesByte(int mode, bool lsbFirst)
    {
        var uno = Mspim(mode, lsbFirst, 3);
        IBoard board = uno;
        Assert.Equal(0 != (mode & 2) ? PinDrive.High : PinDrive.Low, board.Pin("D4").Drive); // XCK idles at UCPOL
        var slave = new Slave(uno, mode, lsbFirst) { Reply = 0x6D };
        slave.Prepare();
        uno.Cpu.WriteData(UDR0, 0xB1);
        uno.RunCycles(200);
        Assert.Equal([0xB1], slave.Received);
        Assert.Equal(RXC | TXC | UDRE, uno.Cpu.Data[UCSR0A] & (RXC | TXC | UDRE));
        Assert.Equal(0x6D, uno.Cpu.ReadData(UDR0));
        Assert.Equal(0, uno.Cpu.Data[UCSR0A] & 0x1C); // FE, DOR, and UPE read 0
        Assert.Equal(16, slave.EdgeCycles.Count);
    }

    [Fact(DisplayName = "MSPIM: XCK runs at f/(2(UBRR+1)): an edge every UBRR+1 cycles")]
    public void ClockRate()
    {
        var uno = Mspim(0, false, 7);
        var slave = new Slave(uno, 0, false);
        uno.Cpu.WriteData(UDR0, 0x55);
        uno.RunCycles(300);
        Assert.Equal(16, slave.EdgeCycles.Count);
        for (int index = 1; slave.EdgeCycles.Count > index; ++index)
        {
            Assert.InRange(slave.EdgeCycles[index] - slave.EdgeCycles[index - 1], 7, 9);
        }
    }

    [Fact(DisplayName = "MSPIM: UDR is double buffered; UDRE is set when a byte moves to the shift register, TXC when both are sent")]
    public void DoubleBuffered()
    {
        var uno = Mspim(0, false, 3);
        var slave = new Slave(uno, 0, false);
        uno.Cpu.WriteData(UDR0, 0x12);
        Assert.Equal(UDRE, uno.Cpu.Data[UCSR0A] & (UDRE | TXC)); // the first byte is shifting, the buffer is empty
        uno.Cpu.WriteData(UDR0, 0x34);
        Assert.Equal(0, uno.Cpu.Data[UCSR0A] & UDRE);
        uno.Cpu.WriteData(UDR0, 0x56); // the buffer is full: ignored
        uno.RunCycles(80);
        Assert.Equal(UDRE, uno.Cpu.Data[UCSR0A] & (UDRE | TXC)); // the second byte moved to the shift register
        uno.RunCycles(100);
        Assert.Equal([0x12, 0x34], slave.Received);
        Assert.Equal(TXC, uno.Cpu.Data[UCSR0A] & TXC);
        // The two transfers follow each other: 32 edges, evenly spaced.
        Assert.Equal(32, slave.EdgeCycles.Count);
        Assert.InRange(slave.EdgeCycles[16] - slave.EdgeCycles[15], 3, 5);
    }

    [Fact(DisplayName = "MSPIM: without RXEN, nothing is received")]
    public void TransmitOnly()
    {
        var uno = Mspim(0, false, 3, receive: false);
        var slave = new Slave(uno, 0, false) { Reply = 0xFF };
        uno.Cpu.WriteData(UDR0, 0x81);
        uno.RunCycles(200);
        Assert.Equal([0x81], slave.Received);
        Assert.Equal(0, uno.Cpu.Data[UCSR0A] & RXC);
    }

    /// <summary>Records TxD (D1) at each sampling edge of XCK in synchronous mode, and decodes the frames.</summary>
    private static List<int> DecodeSynchronous(List<bool> samples, int dataBits)
    {
        var frames = new List<int>();
        for (int index = 0; samples.Count > index; ++index)
        {
            if (samples[index] || samples.Count < index + dataBits + 2)
            {
                continue;
            }
            int value = 0;
            for (int bit = 0; dataBits > bit; ++bit)
            {
                if (samples[index + 1 + bit])
                {
                    value |= 1 << bit;
                }
            }
            frames.Add(value);
            index += dataBits + 1;
        }
        return frames;
    }

    [Theory(DisplayName = "Synchronous master: XCK runs continuously, and TxD changes on one edge for sampling on the other")]
    [InlineData(false)]
    [InlineData(true)]
    public void SynchronousMasterTransmits(bool ucpol)
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        uno.Cpu.WriteData(DDRD, 0x10); // XCK an output: master
        uno.Cpu.WriteData(UBRR0L, 4); // an edge every 5 cycles
        uno.Cpu.WriteData(UCSR0C, (byte)(SYNCHRONOUS | 0x06 | (ucpol ? UCPOL : 0))); // 8 data bits
        uno.Cpu.WriteData(UCSR0B, TXEN);
        var tx = board.Pin("D1");
        var samples = new List<bool>();
        var edges = new List<long>();
        var changeEdges = new HashSet<long>();
        var txChanges = new List<long>();
        board.Pin("D4").DriveChanged += pin =>
        {
            bool rising = PinDrive.High == pin.Drive;
            edges.Add(uno.Cpu.Cycles);
            if (rising == ucpol) // the sampling edge: falling for UCPOL = 0
            {
                samples.Add(PinDrive.High == tx.Drive);
            }
            else
            {
                changeEdges.Add(uno.Cpu.Cycles);
            }
        };
        tx.DriveChanged += _ => txChanges.Add(uno.Cpu.Cycles);
        uno.RunCycles(100);
        Assert.True(15 < edges.Count); // the clock runs with nothing to send
        uno.Cpu.WriteData(UDR0, 0xA6);
        while (0 == (uno.Cpu.Data[UCSR0A] & UDRE))
        {
            uno.RunCycles(1); // until the byte moves to the shift register
        }
        uno.Cpu.WriteData(UDR0, 0x3C);
        uno.RunCycles(300);
        Assert.Equal([0xA6, 0x3C], DecodeSynchronous(samples, 8));
        Assert.NotEmpty(txChanges);
        Assert.All(txChanges, cycle => Assert.Contains(cycle, changeEdges)); // TxD changes only on the change edges
        for (int index = 1; edges.Count > index; ++index)
        {
            Assert.InRange(edges[index] - edges[index - 1], 5, 7);
        }
        Assert.Equal(TXC | UDRE, uno.Cpu.Data[UCSR0A] & (TXC | UDRE));
    }

    [Fact(DisplayName = "Synchronous master: a frame on RxD is received, sampled on the falling XCK edges")]
    public void SynchronousMasterReceives()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var rx = board.Pin("D0");
        rx.Apply(true);
        uno.Cpu.WriteData(DDRD, 0x10);
        uno.Cpu.WriteData(UBRR0L, 4);
        uno.Cpu.WriteData(UCSR0C, SYNCHRONOUS | 0x20 | 0x06); // even parity, 8 data bits
        uno.Cpu.WriteData(UCSR0B, RXEN);
        // The frame of 0x5A with even parity: start, 0 1 0 1 1 0 1 0, parity 0, stop.
        var frame = new Queue<bool>([false, false, true, false, true, true, false, true, false, false, true]);
        board.Pin("D4").DriveChanged += pin =>
        {
            if (PinDrive.High == pin.Drive && 0 < frame.Count)
            {
                rx.Apply(frame.Dequeue()); // the other side changes its data on the rising edge
            }
        };
        uno.RunCycles(300);
        Assert.Equal(RXC, uno.Cpu.Data[UCSR0A] & (RXC | 0x1C));
        Assert.Equal(0x5A, uno.Cpu.ReadData(UDR0));
    }

    [Fact(DisplayName = "Synchronous slave: with XCK an input, the USART sends and receives on the edges applied to XCK")]
    public void SynchronousSlave()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var xck = board.Pin("D4");
        var rx = board.Pin("D0");
        var tx = board.Pin("D1");
        xck.Apply(false);
        rx.Apply(true);
        uno.Cpu.WriteData(UCSR0C, SYNCHRONOUS | 0x06);
        uno.Cpu.WriteData(UCSR0B, TXEN | RXEN);
        uno.Cpu.WriteData(UDR0, 0xC3);
        Assert.Equal(PinDrive.Input, xck.Drive); // the USART does not drive XCK
        var sent = new List<bool>();
        // 0x81: start, 1 0 0 0 0 0 0 1, stop; then idle.
        var reply = new Queue<bool>([false, true, false, false, false, false, false, false, true, true, true, true]);
        for (int cycle = 0; 14 > cycle; ++cycle)
        {
            uno.RunCycles(10);
            xck.Apply(true); // rising: both sides change their data
            if (0 < reply.Count)
            {
                rx.Apply(reply.Dequeue());
            }
            uno.RunCycles(10);
            sent.Add(PinDrive.High == tx.Drive);
            xck.Apply(false); // falling: both sides sample
        }
        uno.RunCycles(10);
        Assert.Equal([0xC3], DecodeSynchronous(sent, 8));
        Assert.Equal(RXC, uno.Cpu.Data[UCSR0A] & RXC);
        Assert.Equal(0x81, uno.Cpu.ReadData(UDR0));
    }

    [Fact(DisplayName = "Synchronous slave: an XCK edge reaches the USART two cycles after the pin changes, and a level shorter than a cycle is not seen")]
    public void SynchronousSlaveXckSynchronizer()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var xck = board.Pin("D4");
        var tx = board.Pin("D1");
        xck.Apply(false);
        uno.Cpu.WriteData(UCSR0C, SYNCHRONOUS | 0x06);
        uno.Cpu.WriteData(UCSR0B, TXEN);
        uno.Cpu.WriteData(UDR0, 0x00);
        uno.RunCycles(10);
        Assert.Equal(PinDrive.High, tx.Drive); // idle

        // A pulse within one cycle: no edge, so TxD does not send the start bit.
        xck.Apply(true);
        xck.Apply(false);
        uno.RunCycles(10);
        Assert.Equal(PinDrive.High, tx.Drive);

        // A rising edge (UCPOL 0: TxD changes on it) reaches the transmitter two cycles later.
        long start = uno.Cpu.Cycles;
        xck.Apply(true);
        while (PinDrive.High == tx.Drive && uno.Cpu.Cycles < start + 20)
        {
            uno.Step();
        }
        Assert.Equal(PinDrive.Low, tx.Drive); // the start bit
        Assert.Equal(start + 2, uno.Cpu.Cycles);
    }

    [Fact(DisplayName = "Synchronous master: clearing TXEN and RXEN stops XCK and releases it")]
    public void ClockStops()
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        uno.Cpu.WriteData(DDRD, 0x10);
        uno.Cpu.WriteData(UBRR0L, 4);
        uno.Cpu.WriteData(UCSR0C, SYNCHRONOUS | 0x06);
        uno.Cpu.WriteData(UCSR0B, TXEN);
        int edges = 0;
        board.Pin("D4").DriveChanged += _ => ++edges;
        uno.RunCycles(100);
        Assert.True(10 < edges);
        uno.Cpu.WriteData(UCSR0B, 0);
        int stopped = edges;
        uno.RunCycles(100);
        Assert.InRange(edges, stopped, stopped + 1);
        uno.Cpu.WriteData(0x2B, 0x10); // PORTD4: the pin follows PORTD again
        Assert.Equal(PinDrive.High, board.Pin("D4").Drive);
    }

    [Theory(DisplayName = "Synchronous master: a wrong parity bit sets UPE and a stop bit of 0 sets FE")]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SynchronousReceiveErrors(bool parityError, bool frameError)
    {
        var uno = new ArduinoUno();
        IBoard board = uno;
        var rx = board.Pin("D0");
        rx.Apply(true);
        uno.Cpu.WriteData(DDRD, 0x10);
        uno.Cpu.WriteData(UBRR0L, 4);
        uno.Cpu.WriteData(UCSR0C, SYNCHRONOUS | 0x20 | 0x06); // even parity
        uno.Cpu.WriteData(UCSR0B, RXEN);
        // 0x5A has four ones: the even parity bit is 0.
        var frame = new Queue<bool>([false, false, true, false, true, true, false, true, false, parityError, !frameError, true]);
        board.Pin("D4").DriveChanged += pin =>
        {
            if (PinDrive.High == pin.Drive && 0 < frame.Count)
            {
                rx.Apply(frame.Dequeue());
            }
        };
        uno.RunCycles(300);
        Assert.Equal(RXC | (parityError ? 0x04 : 0) | (frameError ? 0x10 : 0), uno.Cpu.Data[UCSR0A] & (RXC | 0x1C));
    }
}
