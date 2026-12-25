// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.C6;

/// <summary>
/// The transmitter. Its clock runs while the PCR enables it, whether or not there is something to send, and a transaction begins at the next
/// clock. TX_EOF comes when the last data appear; they stay for their whole clock, and then the lines rest at TX_IDLE_VALUE. A clock after
/// the last whole word TX_READY falls, and TX_FIFO_REMPTY follows another clock later. Only the module's first transaction gets the part of a
/// word that its data may end with: in the later ones those bytes never reach the FIFO, so that a transaction of 1 to 3 bytes does not
/// become ready, and a longer one sends in their place what the FIFO held before. On 16 lines the first transaction sends its first word
/// twice when another follows it.
/// </summary>
public sealed partial class ParallelIo
{
    const int WordBytes = 4, FifoBytes = 64;
    const int TxStart = 19, ValidEnable = 20, GatingEnable = 18, FallingEdge = 25;
    const uint FifoReset = 1u << 30;

    enum Sending { Nothing, Pending, Data, Ending, Emptying }

    // The FIFO's memory, and the bytes that have come and gone since its reset.
    readonly byte[] fifo = new byte[FifoBytes];
    int arrived, gone, emptyClocks;
    Sending sending;
    bool fresh = true, first, ready, repeats, clockShown, clockInput;
    int unitsLeft, unitBits, bitsLeft;
    uint current, shown;

    /// <summary>Takes up to so many bytes from the GDMA's OUT channel.</summary>
    public Func<int, byte[]>? PullDma { get; set; }

    void WriteTransmitter(uint value)
    {
        bool started = !Has(TxConfig0, TxStart) && 0 != (value & 1u << TxStart);
        registers.Write(TxConfig0, value & 0x3E1F_FFFC);
        if (0 != (value & FifoReset)) ResetTransmitter();
        if (0 == (value & 1u << TxStart) && Sending.Pending == sending) sending = Sending.Nothing;
        if (!started) return;
        first = fresh;
        (sending, fresh) = (Sending.Pending, false);
    }

    void ResetTransmitter()
    {
        arrived = gone = emptyClocks = 0;
        ready = false;
        sending = Sending.Nothing;
        bitsLeft = 0;
        Rest();
    }

    void Rest()
    {
        if (sending is Sending.Nothing or Sending.Pending or Sending.Emptying) Show(registers.Read(TxConfig1) >> 16, now);
    }

    void Fill()
    {
        if (FifoBytes / 2 < arrived - gone || null == PullDma) return;
        foreach (byte value in PullDma(FifoBytes - (arrived - gone))) fifo[arrived++ % FifoBytes] = value;
    }

    /// <summary>The bytes the transmitter can have: all in the module's first transaction, and later the whole words.</summary>
    int Waiting(bool all) => (all ? arrived : arrived / WordBytes * WordBytes) - gone;

    /// <summary>TX_READY: the FIFO holds data.</summary>
    bool Ready()
    {
        if (!ready && sending is Sending.Nothing or Sending.Pending)
        {
            Fill();
            ready = 0 < Waiting(fresh || (Sending.Pending == sending && first));
        }
        return ready;
    }

    void Show(uint value, double at)
    {
        uint changed = value ^ shown;
        if (0 == changed) return;
        shown = value;
        uint watched = pins?.WatchedFrom(FirstData, DataLines) ?? 0;
        for (int n = 0; DataLines > n; ++n)
            if (0 != (changed & watched & 1u << n)) pins!.Report(FirstData + (uint)n, Math.Max(0, now - at) / TicksPerSecond);
    }

    /// <summary>The transmitter's clock at its pin. With TX_GATING_EN it goes out while line 15 is high.</summary>
    bool ClockLevel()
    {
        if (Has(TxConfig0, GatingEnable) && 0 == (shown & 1u << ValidLine)) return false;
        uint conf = ClockRegisters().Tx;
        if (true == pins?.Watched(TxClockSignal) || 0 == (conf & ClockEnable) || FromPin(conf)) return clockShown;
        return 0 == Math.Floor(now * 2 / Period(conf)) % 2 != Has(TxConfig0, FallingEdge);
    }

    void ShowClock(bool level, double at)
    {
        if (level == clockShown) return;
        clockShown = level;
        if (true == pins?.Watched(TxClockSignal)) pins.Report(TxClockSignal, Math.Max(0, now - at) / TicksPerSecond);
    }

    void MoveTransmitter()
    {
        uint conf = ClockRegisters().Tx;
        if (0 == (conf & ClockEnable) || FromPin(conf)) return;
        bool watched = true == pins?.Watched(TxClockSignal);
        if (!watched && Sending.Nothing == sending) return;
        double half = Period(conf) / 2;
        // The clock runs freely: a cycle begins at each whole period, with the data's change.
        for (double n = Math.Floor(settled / half) + 1; n * half <= now; ++n)
        {
            bool begins = 0 == n % 2;
            // An edge of the clock comes before the data that change with it, so that who takes the data there has those before.
            if (watched) ShowClock(begins != Has(TxConfig0, FallingEdge), n * half);
            if (begins) Step(n * half);
        }
    }

    /// <summary>The transmitter's clock comes from a pin.</summary>
    void FollowTransmitClock(double at)
    {
        uint conf = ClockRegisters().Tx;
        if (0 == (conf & ClockEnable) || !FromPin(conf)) return;
        bool level = pins!.InputSignal(TxClockSignal, false);
        if (level == clockInput) return;
        clockInput = level;
        ShowClock(level, at);
        if (level != Has(TxConfig0, FallingEdge)) Step(at);
    }

    /// <summary>One clock of the transmitter.</summary>
    void Step(double at)
    {
        if (sending is Sending.Data or Sending.Ending or Sending.Emptying) LookForEnd();
        switch (sending)
        {
            case Sending.Pending:
                unitBits = Width(Field(TxConfig0, 27, 3));
                unitsLeft = Field(TxConfig0, 2, 16) * 8 / unitBits;
                repeats = first && DataLines == unitBits && WordBytes / 2 < unitsLeft;
                if (repeats) unitsLeft += WordBytes / 2;
                sending = 0 == unitsLeft ? Sending.Nothing : Sending.Data;
                if (Sending.Data == sending) SendUnit(at);
                break;
            case Sending.Data:
                SendUnit(at);
                break;
            case Sending.Ending:
                sending = 1 == emptyClocks ? Sending.Emptying : Sending.Nothing;
                Show(registers.Read(TxConfig1) >> 16, at);
                break;
            case Sending.Emptying:
                sending = Sending.Nothing;
                break;
        }
    }

    /// <summary>The FIFO is empty: TX_READY falls, and a clock later the transmitter misses the next word.</summary>
    void LookForEnd()
    {
        if (0 < bitsLeft) return;
        Fill();
        if (0 < Waiting(first)) emptyClocks = 0;
        else if (0 == gone % WordBytes || 0 < emptyClocks)
        {
            ready = false;
            if (2 == ++emptyClocks) interruptRaw |= TxFifoEmpty;
        }
    }

    void SendUnit(double at)
    {
        uint value = NextUnit();
        if (Has(TxConfig0, ValidEnable) && DataLines > unitBits) value |= 1u << ValidLine;
        Show(value, at);
        if (0 < --unitsLeft) return;
        interruptRaw |= TxEof;
        sending = Sending.Ending;
    }

    uint NextUnit()
    {
        if (0 == bitsLeft)
        {
            int bytes = Math.Max(1, unitBits / 8);
            if (Waiting(first) < bytes) Fill();
            current = 0;
            for (int n = 0; bytes > n; ++n) current |= (uint)fifo[(gone + n) % FifoBytes] << 8 * n;
            gone += bytes;
            if (repeats && WordBytes == gone) (gone, repeats) = (0, false);
            bitsLeft = 8 * bytes;
        }
        bitsLeft -= unitBits;
        if (8 <= unitBits) return current;
        // TX_BIT_UNPACK_ORDER: the byte's high bits go first.
        int shift = Has(TxConfig0, 26) ? bitsLeft : 8 - unitBits - bitsLeft;
        return current >> shift & (1u << unitBits) - 1;
    }

    /// <summary>The ticks until the transmitter raises an interrupt.</summary>
    double TransmitterDeadline
    {
        get
        {
            uint conf = ClockRegisters().Tx;
            if (0 == (conf & ClockEnable) || FromPin(conf) || Sending.Nothing == sending) return double.PositiveInfinity;
            double period = Period(conf);
            int clocks = sending switch
            {
                Sending.Pending => Math.Max(1, Field(TxConfig0, 2, 16) * 8 / Width(Field(TxConfig0, 27, 3))),
                Sending.Data => unitsLeft,
                Sending.Ending => 2,
                _ => 1,
            };
            return (Math.Floor(now / period) + clocks) * period - now;
        }
    }
}
