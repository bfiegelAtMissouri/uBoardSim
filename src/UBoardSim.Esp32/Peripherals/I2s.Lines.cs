// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 28 (I2S Controller): the transmitted and received data formats;
// fields from ESP-IDF soc/esp32s3/register/soc/i2s_reg.h and signals from soc/gpio_sig_map.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The GPIO matrix's signals of an I2S controller: the transmitter's three, the receiver's clocks, and its data.
/// </summary>
public sealed record I2sSignals(uint TxClock, uint TxSelect, uint TxData, uint RxClock, uint RxSelect, uint RxData);

/// <summary>
/// The lines of the standard and TDM modes. Word select and the data change at the bit clock's falling edge, and the receiver
/// samples at its rising edge. A frame's first slot begins with word select at WS_IDLE_POL for WS_WIDTH + 1 clocks; with
/// MSB_SHIFT (the Philips format) the data comes a clock after word select.
/// </summary>
public sealed partial class I2s
{
    /// <summary>One half's lines: when the clock's next edge comes, in APB ticks, and the bit of the frame it is in.</summary>
    sealed class Lines
    {
        public bool Active, Clock, Select, Data;
        public double EdgeAt;
        public int Bit;
        public bool[] Bits = [];
        public bool Carried; // the last bit of the frame before
        public bool Synchronized;
    }

    readonly Lines tx = new(), rx = new();
    double now;
    int[] sent = [];

    /// <summary>Whether something follows the transmitter's or (true) the receiver's lines.</summary>
    public Func<bool, bool>? LinesWatched { get; set; }

    /// <summary>Called with the receiver's half or the transmitter's (false), a line (0 the bit clock, 1 word select, 2 the
    /// data), and how long ago, in seconds, it changed.</summary>
    public Action<bool, int, double>? LineChanged { get; set; }

    /// <summary>The level on the receiver's data pin, or null when nothing but <see cref="ReceiveSample"/> gives the data.
    /// </summary>
    public Func<bool?>? DataLine { get; set; }

    /// <summary>Puts the lines on the GPIO matrix.</summary>
    internal void Connect(Gpio gpio, I2sSignals signals)
    {
        gpio.ConnectSignal(signals.TxClock, () => tx.Clock);
        gpio.ConnectSignal(signals.TxSelect, () => tx.Select);
        gpio.ConnectSignal(signals.TxData, () => tx.Data);
        gpio.ConnectSignal(signals.RxClock, () => rx.Clock);
        gpio.ConnectSignal(signals.RxSelect, () => rx.Select);
        LinesWatched = receiver => receiver ? gpio.Watched(signals.RxClock) || gpio.Watched(signals.RxSelect)
            : gpio.Watched(signals.TxClock) || gpio.Watched(signals.TxSelect) || gpio.Watched(signals.TxData);
        LineChanged = (receiver, line, age) => gpio.Report(receiver ? 0 == line ? signals.RxClock : signals.RxSelect
            : 0 == line ? signals.TxClock : 1 == line ? signals.TxSelect : signals.TxData, age);
        // A pin that only the board model's audio input feeds has no level of its own.
        DataLine = () => (null != ReceiveSample && false != TakesSamples?.Invoke()) || gpio.Signal((int)signals.RxData) is not var (_, level) ? null : level;
    }

    /// <summary>I2S_SIG_LOOPBACK with the receiver a slave: it takes the transmitter's clocks, as ESP-IDF sets the two halves
    /// up when a program opens both.</summary>
    bool SharesClocks => 0 != (registers.Read(TxConf) & 1u << 27) && (StartBit | SlaveBit) == (registers.Read(RxConf) & (StartBit | SlaveBit));

    bool LinesFollowed(bool receiver) => (receiver ? RxRunning : TxRunning)
        && 0 == (registers.Read(receiver ? RxConf : TxConf) & PdmEnable)
        && (true == LinesWatched?.Invoke(receiver) || ((receiver || SharesClocks) && null != DataLine?.Invoke()));

    /// <summary>Half a period of the bit clock in APB ticks, or null without a clock.</summary>
    double? HalfPeriod(bool receiver)
    {
        double hz = receiver ? BitClock(RxClkm, RxClkmDiv, RxConf1) : BitClock(TxClkm, TxClkmDiv, TxConf1);
        return 0 < hz ? ApbHz / hz / 2 : null;
    }

    void MoveLines(ulong ticks, bool txLines, bool rxLines)
    {
        double from = now;
        now += ticks;
        Begin(tx, txLines, from);
        Begin(rx, rxLines, from);
        if (!txLines && !rxLines) return;
        double? txHalf = txLines ? HalfPeriod(false) : null, rxHalf = rxLines ? HalfPeriod(true) : null;
        while (true)
        {
            // The older edge first; at the same time the receiver samples before the transmitter moves on.
            bool receiver = null != rxHalf && (null == txHalf || rx.EdgeAt <= tx.EdgeAt);
            var half = receiver ? rx : tx;
            if ((receiver ? rxHalf : txHalf) is not double length || half.EdgeAt > now) return;
            Edge(receiver, half, now - half.EdgeAt);
            half.EdgeAt += length;
            if (!receiver && !TxRunning) txHalf = null;
        }
    }

    void Begin(Lines half, bool on, double from)
    {
        if (on && !half.Active)
        {
            half.EdgeAt = from;
            half.Bit = -1;
            half.Clock = true; // the first edge falls, and begins the first bit
            half.Carried = half.Synchronized = false;
        }
        half.Active = on;
    }

    void Edge(bool receiver, Lines half, double age)
    {
        uint conf1 = registers.Read(receiver ? RxConf1 : TxConf1), conf = registers.Read(receiver ? RxConf : TxConf);
        int slotBits = (int)((conf1 >> 24) & 0x1F) + 1, frameBits = slotBits * (receiver ? RxSlots : TxSlots);
        int shift = (int)((conf1 >> 29) & 1);
        if (half.Clock)
        {
            half.Clock = false;
            half.Bit = (half.Bit + 1) % frameBits;
            if (!receiver && 0 == half.Bit)
            {
                if (0 < half.Bits.Length) half.Carried = half.Bits[^1];
                Transmit(1);
                if (!TxRunning) return;
                half.Bits = Laid(conf, conf1, slotBits);
            }
            LineChanged?.Invoke(receiver, 0, age / ApbHz);
            bool select = (0 != (conf & 1u << 17)) == ((conf1 & 0x7F) >= half.Bit);
            if (select != half.Select)
            {
                half.Select = select;
                LineChanged?.Invoke(receiver, 1, age / ApbHz);
            }
            if (receiver) return;
            bool data = half.Bit < shift ? half.Carried : half.Bits[half.Bit - shift];
            if (data == half.Data) return;
            half.Data = data;
            LineChanged?.Invoke(false, 2, age / ApbHz);
            return;
        }
        half.Clock = true;
        LineChanged?.Invoke(receiver, 0, age / ApbHz);
        if (!receiver && !SharesClocks) return;
        Sample(half.Bit);
    }

    /// <summary>The receiver takes a bit at the clock's rising edge.</summary>
    void Sample(int at)
    {
        var half = rx;
        uint conf1 = registers.Read(RxConf1), conf = registers.Read(RxConf);
        int slotBits = (int)((conf1 >> 24) & 0x1F) + 1, frameBits = slotBits * RxSlots;
        int bit = at - (int)((conf1 >> 29) & 1);
        if (0 > bit) bit += frameBits;
        if (0 == bit)
        {
            half.Bits = new bool[frameBits];
            half.Synchronized = true;
        }
        if (!half.Synchronized || half.Bits.Length != frameBits) return;
        half.Bits[bit] = DataLine?.Invoke() ?? false;
        if (frameBits - 1 != bit) return;
        if (null == DataLine?.Invoke()) Receive(1);
        else Receive(1, Heard(conf, conf1, slotBits, half.Bits));
    }

    /// <summary>Where data bit <paramref name="n"/>, the most significant 0, is in its slot: at the start with LEFT_ALIGN, else
    /// at the end; BIT_ORDER sends the least significant first.</summary>
    static int Place(uint conf, int slotBits, int dataBits, int n) =>
        (0 != (conf & 1u << 15) ? 0 : slotBits - dataBits) + (0 != (conf & 1u << 18) ? dataBits - 1 - n : n);

    bool[] Laid(uint conf, uint conf1, int slotBits)
    {
        int dataBits = Math.Min(TxDataBits, slotBits);
        var bits = new bool[slotBits * TxSlots];
        for (int slot = 0; sent.Length > slot && TxSlots > slot; ++slot)
            for (int n = 0; dataBits > n; ++n)
                bits[slot * slotBits + Place(conf, slotBits, dataBits, n)] = 0 != (sent[slot] >> (dataBits - 1 - n) & 1);
        return bits;
    }

    Func<int, int> Heard(uint conf, uint conf1, int slotBits, bool[] bits) => slot =>
    {
        int dataBits = Math.Min(RxDataBits, slotBits), value = 0;
        for (int n = 0; dataBits > n; ++n) value = value << 1 | (bits[slot * slotBits + Place(conf, slotBits, dataBits, n)] ? 1 : 0);
        return value;
    };
}
