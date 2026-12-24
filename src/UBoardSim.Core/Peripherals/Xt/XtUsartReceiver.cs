// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "USART", "Asynchronous Operation" and "Auto-Baud".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>A frame's bits, in the order they are on the line: the start bit, the data from the least significant bit, the
/// parity bit, and the stop bits.</summary>
/// <param name="DataBits">5 to 9.</param>
/// <param name="Parity">Whether there is a parity bit.</param>
/// <param name="Odd">Whether it makes the number of ones odd.</param>
/// <param name="StopBits">1 or 2.</param>
internal readonly record struct XtFrameFormat(int DataBits, bool Parity, bool Odd, int StopBits)
{
    public int Bits => 1 + DataBits + (Parity ? 1 : 0) + StopBits;

    /// <summary>The bits that a receiver takes: all but a second stop bit.</summary>
    public int ReceivedBits => 2 + DataBits + (Parity ? 1 : 0);

    public bool ParityOf(int data) => 0 != (int.PopCount(data) & 1) != Odd;

    /// <summary>The levels of a frame, the first in bit 0.</summary>
    public int Encode(int data)
    {
        data &= (1 << DataBits) - 1;
        int frame = data << 1 | 3 << Bits - StopBits;
        return Parity && ParityOf(data) ? frame | 1 << 1 + DataBits : frame;
    }
}

/// <summary>A frame that the receiver has taken.</summary>
internal readonly record struct XtReceivedFrame(int Data, bool FrameError, bool ParityError);

/// <summary>
/// The receiver of a USART: finds the start of a frame, samples each bit three times at its middle and takes the majority,
/// and in the auto-baud modes measures the bit time from a break and a synchronization field.
/// </summary>
/// <param name="usart">The settings, and where the frames go.</param>
internal sealed class XtUsartReceiver(XtUsart usart, AvrCpu cpu)
{
    private const int VotesPerBit = 3;

    /// <summary>The bit times of a low that is a break.</summary>
    private const int BreakBits = 12;

    /// <summary>The falling edges of the synchronization field 0x55, whose first and last are eight bits apart.</summary>
    private const int SyncEdges = 5;

    /// <summary>The settings of the baud rate that the measured one must have, at least.</summary>
    private const int LowestBaud = 0x64;

    private enum Search { None, SyncStart, SyncField, SyncEnd }

    private bool level = true;
    private bool receiving;
    private int bit, vote, lows;
    private long start, fellAt;
    private int frame;
    private Action? pending;
    private Search search;
    private readonly long[] syncEdges = new long[SyncEdges];
    private int syncCount;

    /// <summary>Whether a frame is on its way in.</summary>
    public bool Busy => receiving;

    public void Reset()
    {
        if (null != pending)
        {
            cpu.Events.Remove(pending);
            pending = null;
        }
        receiving = false;
        search = Search.None;
    }

    /// <summary>The line has a new level.</summary>
    public void Line(bool high)
    {
        if (level == high)
        {
            return;
        }
        level = high;
        if (!usart.Receives)
        {
            return;
        }
        if (!high)
        {
            fellAt = cpu.Cycles;
        }
        if (Search.None != search)
        {
            MeasureSync(high);
        }
        else if (high && usart.AutoBaud && (usart.WaitsForBreak || cpu.Cycles - fellAt >= BreakBits * usart.BitCycles))
        {
            Reset();
            search = Search.SyncStart;
            syncCount = 0;
        }
        else if (!high && !receiving && !usart.Synchronous)
        {
            receiving = true;
            start = cpu.Cycles;
            bit = vote = lows = frame = 0;
            ScheduleVote();
        }
    }

    /// <summary>An edge of the clock that samples, in the synchronous mode.</summary>
    public void SampleClocked(bool high)
    {
        if (!receiving)
        {
            if (high)
            {
                return;
            }
            receiving = true;
            bit = frame = 0;
            usart.NoteStart();
        }
        TakeBit(high);
    }

    private void ScheduleVote()
    {
        // The votes are the samples 8, 9, and 10 of 16, or 4, 5, and 6 of 8; the first sample is the one that reads the edge.
        int samples = usart.SamplesPerBit;
        double sample = bit * samples + samples / 2 - 1 + vote;
        long due = start + (long)Math.Ceiling(sample * usart.BitCycles / samples) + 1;
        pending ??= Vote;
        cpu.Events.Add(pending, due - cpu.Cycles, usart.Domain);
    }

    private void Vote()
    {
        lows += level ? 0 : 1;
        if (VotesPerBit > ++vote)
        {
            ScheduleVote();
            return;
        }
        bool high = 2 > lows;
        vote = lows = 0;
        if (0 == bit)
        {
            if (high)
            {
                receiving = false; // a false start
                return;
            }
            usart.NoteStart();
        }
        TakeBit(high);
        if (receiving)
        {
            ScheduleVote();
        }
    }

    private void TakeBit(bool high)
    {
        var format = usart.Format;
        frame |= high ? 1 << bit : 0;
        if (format.ReceivedBits > ++bit)
        {
            return;
        }
        receiving = false;
        int data = frame >> 1 & (1 << format.DataBits) - 1;
        bool frameError = !high;
        if (usart.AutoBaud && frameError && 0 == frame)
        {
            return; // the beginning of a break
        }
        bool parityBit = 0 != (frame & 1 << 1 + format.DataBits);
        usart.Take(new XtReceivedFrame(data, frameError, format.Parity && parityBit != format.ParityOf(data)));
    }

    /// <summary>An edge after a break. The falling edges of 0x55 are two bits apart.</summary>
    private void MeasureSync(bool high)
    {
        switch (search)
        {
            case Search.SyncStart or Search.SyncField when !high:
                search = Search.SyncField;
                syncEdges[syncCount] = cpu.Cycles;
                if (SyncEdges == ++syncCount)
                {
                    search = Search.SyncEnd;
                }
                break;
            case Search.SyncEnd when high:
                search = Search.None;
                long baud = (syncEdges[SyncEdges - 1] - syncEdges[0]) / 2;
                bool even = !usart.LinFormat || SyncIsEven();
                usart.TakeSync(LowestBaud <= baud && 0xFFFF >= baud && even ? (int)baud : null);
                break;
        }
    }

    /// <summary>Whether each pair of the field's bits lasts as long as the others, within the window of CTRLD.</summary>
    private bool SyncIsEven()
    {
        double pair = (syncEdges[SyncEdges - 1] - syncEdges[0]) / (SyncEdges - 1.0);
        double tolerance = usart.SyncWindow / 32.0;
        for (int index = 1; SyncEdges > index; ++index)
        {
            if (Math.Abs(syncEdges[index] - syncEdges[index - 1] - pair) > tolerance * pair)
            {
                return false;
            }
        }
        return true;
    }
}
