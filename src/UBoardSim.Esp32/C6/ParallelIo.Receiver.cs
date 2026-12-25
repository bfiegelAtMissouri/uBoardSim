// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The receiver. At each clock it looks at the valid line (RX_EXT_EN_SEL) and, by its mode, takes the data: while the line has its level, or
/// from a pulse to another or for a length, or while the program says so. A frame ends after RX_DATA_BYTELEN bytes, or with
/// RX_EOF_GEN_SEL by the valid line. What comes after a frame waits for the program's next buffer, as far as there is room.
/// </summary>
public sealed partial class ParallelIo
{
    // How many bytes wait in the FIFO and the GDMA for a buffer; a board kept about 40.
    const int WaitingBytes = 36;

    const int LevelMode = 0, PulseMode = 1, RxStart = 1, SoftwareEnable = 18, EndByLine = 0;

    readonly Queue<(byte Value, bool EndOfFrame)> waiting = [];
    readonly List<byte> word = [];
    bool receiveClock, between, frameWaits;
    uint lines;
    int gathered, frameBytes, taken;
    uint gatheredBits;

    /// <summary>Whether the GDMA's IN channel has a buffer.</summary>
    public Func<bool>? DmaReady { get; set; }

    /// <summary>Stores bytes through the GDMA's IN channel, the end of a frame if the second argument is true.</summary>
    public Action<byte[], bool>? PushDma { get; set; }

    bool Receiving => Has(RxConfig0, RxStart) && 0 != (ClockRegisters().Rx & ClockEnable);

    void WriteReceiver(uint value)
    {
        bool started = !Has(RxConfig0, RxStart) && 0 != (value & 1u << RxStart);
        registers.Write(RxConfig0, value & 0x7FFF_FFFF);
        if (!started) return;
        BeginReceiving();
        receiveClock = pins?.InputSignal(RxClockSignal, false) ?? false;
        lines = ReadLines();
    }

    void ClearReceived()
    {
        waiting.Clear();
        frameWaits = false;
        BeginReceiving();
    }

    void BeginReceiving()
    {
        between = false;
        gathered = frameBytes = taken = 0;
        gatheredBits = 0;
    }

    /// <summary>PARL_RX_RST_EN ends a byte that is not whole yet. Like RX_FIFO_SRST it leaves what has gone on to the GDMA, and the counts.
    /// </summary>
    void RestartReceiver() => (gathered, gatheredBits) = (0, 0);

    uint ReadLines()
    {
        uint value = 0;
        for (int n = 0; DataLines > n; ++n)
            if (true == pins?.InputSignal(FirstData + (uint)n, false)) value |= 1u << n;
        return value;
    }

    /// <summary>The receiver on its own clock takes the lines at each clock up to a time.</summary>
    void SampleUntil(double until)
    {
        // A new buffer takes the frames that ended; what waits of another moves only with the next byte.
        if (frameWaits) MoveWaiting();
        uint conf = ClockRegisters().Rx;
        if (!Receiving || FromPin(conf)) return;
        double period = Period(conf);
        for (double n = Math.Floor(sampledTo / period) + 1; n * period <= until; ++n) Take(lines);
        sampledTo = Math.Max(sampledTo, until);
    }

    double sampledTo;

    /// <summary>A pin has changed: the receiver's clock, at whose edge it takes the lines, or a line.</summary>
    void FollowReceiver(double at)
    {
        if (!Receiving) return;
        if (!FromPin(ClockRegisters().Rx))
        {
            SampleUntil(at);
            lines = ReadLines();
            return;
        }
        bool level = pins!.InputSignal(RxClockSignal, false);
        if (level == receiveClock) return;
        receiveClock = level;
        // RX_CLK_EDGE_SEL: 0 takes the data where the clock rises, 1 where it falls.
        if (level != Has(RxConfig0, 26)) Take(ReadLines());
    }

    /// <summary>One clock of the receiver.</summary>
    void Take(uint value)
    {
        bool valid = 0 != (value >> Field(RxConfig1, 12, 4) & 1), byLine = Has(RxConfig0, EndByLine);
        int width = Width(Field(RxConfig0, 28, 3));
        switch (Field(RxConfig0, 24, 2))
        {
            case LevelMode:
                // The end by the level comes with every byte, not where the level ends, and for narrower data never.
                if (valid != Has(RxConfig0, 23)) Capture(value, width, byLine && 8 <= width);
                break;
            case PulseMode:
                int submode = Field(RxConfig0, 19, 4);
                TakeByPulse(value, width, valid != (6 <= submode), submode % 6, byLine);
                break;
            default:
                if (Has(RxConfig0, SoftwareEnable)) Capture(value, width, false);
                break;
        }
    }

    /// <summary>
    /// The pulse modes, by RX_PULSE_SUBMODE_SEL: 0 to 3 from a pulse to the next, with both pulses' data, the first's, the second's, or
    /// neither's; 4 and 5 for a length, with the pulse's data or without. A line that stays high is a pulse at each clock.
    /// The length counts from the receiver's start, so that a pulse after its end brings one more unit each.
    /// </summary>
    void TakeByPulse(uint value, int width, bool pulse, int submode, bool byLine)
    {
        bool startIncluded = submode is 0 or 1 or 4, byLength = 4 <= submode;
        if (!between)
        {
            if (!pulse) return;
            between = true;
            // Without the second pulse's data the frame's end comes with the first's, and without either's never.
            if (startIncluded) Capture(value, width, byLine && 1 == submode);
        }
        else if (!byLength && pulse)
        {
            between = false;
            if (submode is 0 or 2) Capture(value, width, byLine);
            return;
        }
        else Capture(value, width, false);
        if (byLength && Field(RxConfig0, 2, 16) <= taken) between = false;
    }

    void Capture(uint value, int width, bool endOfFrame)
    {
        value &= (1u << width) - 1;
        if (8 <= width)
        {
            TakeByte((byte)value, endOfFrame && 8 == width);
            if (16 == width) TakeByte((byte)(value >> 8), endOfFrame);
            return;
        }
        gatheredBits |= value << (Has(RxConfig0, 27) ? 8 - width - gathered : gathered);
        gathered += width;
        if (8 > gathered) return;
        TakeByte((byte)gatheredBits, endOfFrame);
        gathered = 0;
        gatheredBits = 0;
    }

    void TakeByte(byte value, bool endOfFrame)
    {
        if (WaitingBytes <= waiting.Count)
        {
            MoveWaiting();
            if (WaitingBytes <= waiting.Count)
            {
                interruptRaw |= RxFifoFull;
                return;
            }
        }
        ++taken;
        ++frameBytes;
        if (!Has(RxConfig0, EndByLine) && Field(RxConfig0, 2, 16) <= frameBytes) endOfFrame = true;
        if (endOfFrame) frameBytes = 0;
        waiting.Enqueue((value, endOfFrame));
        frameWaits |= endOfFrame;
        if (endOfFrame || WordBytes <= waiting.Count) MoveWaiting();
    }

    /// <summary>Stores what waits in whole words, and in less at a frame's end, while there is a buffer.</summary>
    void MoveWaiting()
    {
        while (0 < waiting.Count && true == DmaReady?.Invoke())
        {
            word.Clear();
            bool end = false;
            foreach (var (value, endOfFrame) in waiting)
            {
                word.Add(value);
                end = endOfFrame;
                if (end || WordBytes == word.Count) break;
            }
            if (!end && WordBytes > word.Count) return;
            for (int n = 0; word.Count > n; ++n) waiting.Dequeue();
            frameWaits = waiting.Any(item => item.EndOfFrame);
            PushDma?.Invoke([.. word], end);
        }
    }

    /// <summary>The ticks until the receiver on its own clock may end a frame.</summary>
    double ReceiverDeadline
    {
        get
        {
            uint conf = ClockRegisters().Rx;
            if (!Receiving || FromPin(conf)) return double.PositiveInfinity;
            int units = Math.Max(1, (Field(RxConfig0, 2, 16) - frameBytes) * 8 / Width(Field(RxConfig0, 28, 3)));
            double end = (Math.Floor(sampledTo / Period(conf)) + units) * Period(conf);
            return Math.Max(1, end - now);
        }
    }
}
