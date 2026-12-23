// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, chapter 22 (I2S Controller), sections 22.4.5 (the receiver), 22.4.6 (the slave mode),
// and 22.6 (the interrupts); the order of the samples in memory from the tables in ESP-IDF v5.1's I2S guide.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The receiver. As a master it drives BCK (I2S_CLK divided by I2S_RX_BCK_DIV_NUM) and WS as the transmitter does; as a slave
/// (I2S_RX_SLAVE_MOD) it takes them from its input signals, or with I2S_SIG_LOOPBACK from the transmitter if that is a master. It
/// takes the data (I2SnI_DATA_IN15) with WS as BCK rises. A slot begins as WS changes, or a period later with I2S_RX_MSB_SHIFT;
/// with I2S_RX_SHORT_SYNC a frame begins at WS's rise. Its first I2S_RX_BITS_MOD bits are the sample's highest, with zeros below
/// them, and a frame counts from its first slot (the right with I2S_RX_RIGHT_FIRST), so what comes before that is left out.
/// <para>
/// I2S_RX_FIFO_MOD says how a frame enters the 64-word FIFO. In the two-channel modes, the right sample is the high half (mode
/// 0, 16 bits) or the first word (mode 2, 32 bits) with I2S_RX_MSB_RIGHT, else the left. In the one-channel modes,
/// I2S_RX_CHAN_MOD 1 takes the sample that would come high or first, and 2 the other. Mode 1 puts two samples in a word: with
/// I2S_RX_MSB_RIGHT the earlier in the high half, and the first word holds only one sample, as ESP-IDF's guide shows; else the
/// earlier in the low half.
/// </para>
/// <para>
/// DMA (DSCR_EN): I2S_IN_LINK's START reads the descriptor chain, and the received words fill its buffers. A full buffer, or every
/// I2S_RXEOF_NUM words, ends a descriptor: its length is written, its owner bit cleared, and IN_DONE set. With I2S_RXEOF_NUM
/// reached, its EOF bit and IN_SUC_EOF are set and I2S_IN_EOF_DES_ADDR holds its address. A chain that ends sets IN_DSCR_EMPTY.
/// </para>
/// </summary>
public sealed partial class ClassicI2s
{
    const uint TakeDataBit = 1u << 0, ReceiverFull = 1u << 2, NothingReceivedBit = 1u << 3;
    const uint InDone = 1u << 8, InSucEof = 1u << 9, InDscrErr = 1u << 13, InDscrEmpty = 1u << 15;
    const uint DescriptorEof = 1u << 30, DescriptorOwner = 1u << 31;

    readonly Queue<uint> received = new();

    // DMA: the descriptor being filled, how far, and the words since the last EOF.
    bool inActive;
    uint inDescriptor;
    int inOffset;
    uint eofWords;

    // The master's lines: the half of a BCK period in the frame, and the time in it.
    int receiverClockSignal, receiverSelectSignal, receiverHalf;
    ulong receiverTicks;
    bool receiverClock, receiverSelect;

    // The data line, and the rises of BCK since it last changed: how long ago in seconds, and WS.
    bool dataInput;
    readonly List<(double Age, bool Select)> waiting = [];

    // The frame being received: WS in this slot, the slot (0 or 1, -1 before the first frame), the bits taken, and the samples.
    bool? heardSelect;
    int heardSlot = -1, heardBits;
    uint heard, firstHeard;
    uint? halfReceived;

    /// <summary>The words waiting in the receive FIFO.</summary>
    public int ReceivedCount => received.Count;

    bool ReceiverStarted => 0 != (ram.Read(0x08) & (1u << 5));
    bool ReceiverIsSlave => 0 != (ram.Read(0x08) & (1u << 7));
    bool ReceiverRightFirst => 0 != (ram.Read(0x08) & (1u << 9));
    bool ReceiverMsbShift => 0 != (ram.Read(0x08) & (1u << 11));
    bool ReceiverShortSync => 0 != (ram.Read(0x08) & (1u << 13));
    bool ReceiverMsbRight => 0 != (ram.Read(0x08) & (1u << 17));
    int ReceiverFifoMode => (int)(ram.Read(0x20) >> 16 & 7);
    int ReceiverChannelMode => (int)(ram.Read(0x2C) >> 3 & 3);

    int ReceiverSlotBits => (int)(ram.Read(0xB0) >> 18 & 0x3F) is var bits && 0 == bits ? 16 : Math.Min(32, bits);

    /// <summary>The receiver takes the transmitter's BCK and WS, which it drives as a master.</summary>
    bool ReceiverUsesOurClock => SharesClocks && ReceiverStarted && ReceiverIsSlave && !IsSlave;

    void ConnectReceiver(I2sSignals signals)
    {
        (receiverClockSignal, receiverSelectSignal) = ((int)signals.RxClock, (int)signals.RxSelect);
        gpio!.ConnectSignal(receiverClockSignal, () => receiverClock);
        gpio.ConnectSignal(receiverSelectSignal, () => receiverSelect);
        gpio.ListenOn(receiverClockSignal, level => ClockChanged(true, level));
        gpio.ListenOn(receiverSelectSignal, level => SelectChanged(true, level));
        gpio.ListenOn((int)signals.RxData, level =>
        {
            TakeBits(gpio.EdgeAge);
            dataInput = level;
        });
    }

    void ResetReceiver()
    {
        received.Clear();
        waiting.Clear();
        inActive = false;
        eofWords = 0;
        DropFrame();
        MoveReceiverLines(false, false, 0);
    }

    /// <summary>The receiver waits for the start of a frame.</summary>
    void DropFrame()
    {
        (heardSelect, heardSlot) = (null, -1);
        // In mode 1 with I2S_RX_MSB_RIGHT, the first word's low half is the first to be filled.
        halfReceived = ReceiverMsbRight && !OnLcdBus && !ReceivesPdm ? 0 : null;
        ResetPdm(true);
        (receiverHalf, receiverTicks) = (0, 0);
    }

    /// <summary>I2S_CONF was written: RX_RESET (bit 1), RX_FIFO_RESET (bit 3), and RX_START.</summary>
    void WriteReceiverControl(uint value, bool wasStarted)
    {
        if (0 != (value & 1u << 3)) received.Clear();
        if (wasStarted && ReceiverStarted && 0 == (value & 1u << 1)) return;
        waiting.Clear();
        DropFrame();
        if (ReceiverStarted && !ReceiverIsSlave && !OnLcdBus && !ReceivesPdm) MoveReceiverLines(false, 0 != (WordSelect(ReceiverSlotBits, ReceiverRightFirst, ReceiverShortSync) & 1), 0);
    }

    uint ReceiverRaw() =>
        (ReceiverStarted && received.Count > (ram.Read(0x20) & 0x3F) ? TakeDataBit : 0) | (0 == received.Count ? NothingReceivedBit : 0);

    uint TakeReceived() => received.TryDequeue(out uint word) ? word : 0;

    void MoveReceiverLines(bool clock, bool select, double age)
    {
        bool clockMoved = clock != receiverClock, selectMoved = select != receiverSelect;
        (receiverClock, receiverSelect) = (clock, select);
        if (null == gpio) return;
        if (clockMoved && gpio.Watched(receiverClockSignal)) gpio.Report(receiverClockSignal, age);
        if (selectMoved && gpio.Watched(receiverSelectSignal)) gpio.Report(receiverSelectSignal, age);
    }

    (ulong Period, ulong Scale) ReceiverFrameTime() => FrameTime(ReceiverSlotBits, ram.Read(0xB0) >> 6 & 0x3F);

    /// <summary>The master receiver's clocks go on.</summary>
    void TickReceiver(ulong ticks)
    {
        Settle();
        if (!ReceiverStarted || ReceiverIsSlave || null == gpio || !HasClock) return;
        if (OnLcdBus)
        {
            TickScan(ticks);
            return;
        }
        if (ReceivesPdm)
        {
            TickReceivedPdm(ticks);
            return;
        }
        var (period, scale) = ReceiverFrameTime();
        ulong select = WordSelect(ReceiverSlotBits, ReceiverRightFirst, ReceiverShortSync);
        int halves = 4 * ReceiverSlotBits;
        double perSecond = scale * apbHz();
        receiverTicks += ticks * scale;
        while (true)
        {
            // The time of the next half period, rounded up as the transmitter's is.
            ulong at = ((ulong)(receiverHalf + 1) * period + (ulong)halves - 1) / (ulong)halves;
            if (at > receiverTicks) return;
            double age = (receiverTicks - (double)(receiverHalf + 1) * period / halves) / perSecond;
            if (halves == ++receiverHalf)
            {
                receiverHalf = 0;
                receiverTicks -= period;
            }
            bool clock = 0 != (receiverHalf & 1), level = 0 != (select >> (receiverHalf >> 1) & 1);
            MoveReceiverLines(clock, level, age);
            if (clock) waiting.Add((age, level));
        }
    }

    /// <summary>Ends a stretch of time, once the pads' edges in it are told: the receiver takes the bits up to now.</summary>
    public void Settle() => TakeBits(double.NegativeInfinity);

    /// <summary>Takes the data line's level at the rises of BCK that came before its change <paramref name="until"/> seconds ago, or
    /// with it.</summary>
    void TakeBits(double until)
    {
        if (0 == waiting.Count) return;
        int taken = 0;
        for (; waiting.Count > taken && waiting[taken].Age > until - 1e-12; ++taken)
            if (ReceiverStarted) TakeBit(waiting[taken].Select, dataInput);
        waiting.RemoveRange(0, taken);
    }

    void TakeBit(bool select, bool data)
    {
        if (ReceivesPdm)
        {
            TakePdmBit(select, data);
            return;
        }
        // A master knows its first frame's start; a slave waits for WS to change.
        bool begins = null == heardSelect ? !ReceiverIsSlave : select != heardSelect && (select || !ReceiverShortSync);
        heardSelect = select;
        if (begins && !ReceiverMsbShift) BeginHeardSlot(select);
        if (0 <= heardSlot && ReceiverSlotBits > heardBits)
        {
            heard |= (data ? 1u : 0) << (31 - heardBits);
            if (ReceiverSlotBits == ++heardBits) EndHeardSlot();
        }
        if (begins && ReceiverMsbShift) BeginHeardSlot(select);
    }

    void BeginHeardSlot(bool select)
    {
        if (0 <= heardSlot && ReceiverSlotBits > heardBits)
        {
            heardBits = ReceiverSlotBits;
            EndHeardSlot();
        }
        if (ReceiverShortSync || select == ReceiverRightFirst) heardSlot = 0;
        else if (0 != heardSlot) return;
        else heardSlot = 1;
        (heard, heardBits) = (0, 0);
    }

    void EndHeardSlot()
    {
        if (0 == heardSlot)
        {
            firstHeard = heard;
            if (ReceiverShortSync) (heardSlot, heard, heardBits) = (1, 0, 0);
            return;
        }
        if (ReceiverRightFirst) KeepSamples(heard, firstHeard);
        else KeepSamples(firstHeard, heard);
    }

    /// <summary>A sample of each channel enters the FIFO.</summary>
    void KeepSamples(uint leftSample, uint rightSample)
    {
        var (high, low) = ReceiverMsbRight ? (rightSample, leftSample) : (leftSample, rightSample);
        uint chosen = 2 == ReceiverChannelMode ? low : high;
        switch (ReceiverFifoMode)
        {
            case 0:
                KeepReceived(high & 0xFFFF_0000 | low >> 16);
                break;
            case 1:
                PairReceived(chosen >> 16);
                break;
            case 2:
                KeepReceived(high);
                KeepReceived(low);
                break;
            default:
                KeepReceived(chosen);
                break;
        }
        StoreReceived();
    }

    /// <summary>Two 16-bit samples of one channel make a word.</summary>
    void PairReceived(uint sample)
    {
        if (halfReceived is not uint earlier)
        {
            halfReceived = sample;
            return;
        }
        KeepReceived(ReceiverMsbRight ? earlier << 16 | sample : sample << 16 | earlier);
        halfReceived = null;
    }

    void KeepReceived(uint word)
    {
        if (FifoLength > received.Count) received.Enqueue(word);
        else SetRaw(ReceiverFull);
    }

    /// <summary>I2S_IN_LINK: the address, STOP (bit 28), and START or RESTART (bits 29 and 30).</summary>
    void WriteInLink(uint value)
    {
        ram.Set(0x34, value & 0xFFFFF);
        if (0 != (value & (1u << 28))) inActive = false;
        if (0 == (value & (3u << 29))) return;
        (inActive, inDescriptor, inOffset, eofWords) = (true, DramBase | (value & 0xFFFFF), 0, 0);
        StoreReceived();
    }

    /// <summary>The receive DMA takes the FIFO's words.</summary>
    void StoreReceived()
    {
        while (0 < received.Count && inActive && DmaEnabled && null != ReadMemory && null != WriteMemory) StoreWord();
    }

    void StoreWord()
    {
        uint control = Word(inDescriptor);
        ram.Set(0x48, inDescriptor);
        if (0 != (ram.Read(0x60) & (1u << 12)) && 0 == (control & DescriptorOwner))
        {
            SetRaw(InDscrErr);
            inActive = false;
            return;
        }
        int size = (int)(control & 0xFFF);
        PutWord(Word(inDescriptor + 4) + (uint)inOffset, received.Dequeue());
        inOffset += 4;
        bool ends = ++eofWords == ram.Read(0x24);
        if (!ends && size > inOffset) return;
        PutWord(inDescriptor, control & 0x3F00_0FFF | (uint)inOffset << 12 | (ends ? DescriptorEof : 0));
        SetRaw(InDone);
        if (ends)
        {
            eofWords = 0;
            ram.Set(0x3C, inDescriptor);
            SetRaw(InSucEof);
        }
        inDescriptor = Word(inDescriptor + 8);
        inOffset = 0;
        if (0 != inDescriptor) return;
        SetRaw(InDscrEmpty);
        inActive = false;
    }

    void PutWord(uint address, uint value)
    {
        for (int n = 0; 4 > n; ++n) WriteMemory!(address + (uint)n, (byte)(value >> (8 * n)));
    }

    /// <summary>APB ticks until the master receiver's frame ends, while an interrupt of the receiver is on.</summary>
    ulong? ReceiverDeadline
    {
        get
        {
            if (!ReceiverStarted || ReceiverIsSlave || !HasClock || 0 == (ram.Read(0x14) & (TakeDataBit | ReceiverFull | InDone | InSucEof | InDscrEmpty))) return null;
            if (OnLcdBus) return ScanDeadline();
            if (ReceivesPdm) return ReceivedPdmDeadline();
            var (period, scale) = ReceiverFrameTime();
            return (period - receiverTicks + scale - 1) / scale;
        }
    }
}
