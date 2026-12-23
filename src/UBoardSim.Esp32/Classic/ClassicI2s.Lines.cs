// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, chapter 22 (I2S Controller), sections 22.3 (the clock) and 22.4 (the transmitter
// and the slave mode); signals from ESP-IDF v4.4.7 components/soc/esp32/include/soc/gpio_sig_map.h.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The transmitter's lines: BCK falls as each of a frame's periods begins, with WS and the data changing then, and rises in its
/// middle. The lines keep their levels while the transmitter is stopped.
/// <para>
/// As a slave (I2S_TX_SLAVE_MOD), the transmitter takes BCK and WS from its input signals, or with I2S_SIG_LOOPBACK from the
/// receiver's, as ESP-IDF routes them for a slave that sends and receives. A frame begins at WS's change to its first slot's level,
/// and the data changes as BCK falls. A slot longer than I2S_TX_BITS_MOD ends in zeros, and a shorter one loses its last bits.
/// The time the chip takes to see a clock's edge, a few cycles of I2S_CLK, is not modeled.
/// </para>
/// </summary>
public sealed partial class ClassicI2s
{
    const uint InvertClockInput = 1u << 24;

    ClassicGpio? gpio;
    int clockSignal, selectSignal, dataSignal;
    Func<double> apbHz = () => 80_000_000;

    // The frame on the lines, and the half of a BCK period it is in: even while BCK is low.
    I2sFrame onLines;
    int half;

    // The slave transmitter: the levels on its inputs and on the receiver's, WS's in this slot, the slot (0 or 1, -1 before the first
    // frame), the BCK period in it, the data now, and the data a period later.
    readonly bool[] clockInput = new bool[2], selectInput = new bool[2];
    bool slotSelect, slaveData, nextSlaveData;
    int slaveSlot = -1, slavePeriod;

    bool ClockLevel => 0 != (half & 1);
    bool SelectLevel => SendsPdm ? pdmClock : onLines.WsAt(half >> 1);
    bool DataLevel => SendsPdm ? pdmData : IsSlave ? slaveData : onLines.DataAt(half >> 1);

    /// <summary>Puts the lines on the GPIO matrix's signals, and gives the receiver its data and the slaves their clocks.</summary>
    public void Connect(ClassicGpio gpio, I2sSignals signals, Func<double> apbHz)
    {
        (this.gpio, this.apbHz) = (gpio, apbHz);
        (clockSignal, selectSignal, dataSignal) = ((int)signals.TxClock, (int)signals.TxSelect, (int)signals.TxData);
        gpio.ConnectSignal(clockSignal, () => ClockLevel);
        gpio.ConnectSignal(selectSignal, () => SelectLevel);
        gpio.ConnectSignal(dataSignal, () => DataLevel);
        gpio.ListenOn(clockSignal, level => ClockChanged(false, level));
        gpio.ListenOn(selectSignal, level => SelectChanged(false, level));
        ConnectReceiver(signals);
    }

    bool Watched => null != gpio && (gpio.Watched(clockSignal) || gpio.Watched(selectSignal) || gpio.Watched(dataSignal));

    /// <summary>Moves the lines to a half period of a frame, <paramref name="age"/> APB ticks ago.</summary>
    void MoveLines(I2sFrame frame, int to, double age)
    {
        bool clock = ClockLevel, select = SelectLevel, data = DataLevel;
        (onLines, half) = (frame, to);
        if (null == gpio) return;
        double seconds = age / apbHz();
        if (clock != ClockLevel) gpio.Report(clockSignal, seconds);
        if (select != SelectLevel) gpio.Report(selectSignal, seconds);
        if (data != DataLevel) gpio.Report(dataSignal, seconds);
        if (!clock && ClockLevel && ReceiverUsesOurClock) waiting.Add((seconds, SelectLevel));
    }

    /// <summary>Moves the lines on within the frame, to <paramref name="upTo"/> of its <paramref name="period"/>.</summary>
    /// <param name="after">The time that has passed since, in the same units.</param>
    void MoveLinesTo(ulong upTo, ulong after, ulong period, ulong scale)
    {
        int halves = 2 * onLines.Length, to = (int)Math.Min((ulong)halves - 1, upTo * (ulong)halves / period);
        if (to <= half) return;
        if (!Watched && !ReceiverUsesOurClock)
        {
            half = to;
            return;
        }
        while (half < to) MoveLines(onLines, half + 1, (upTo + after - (double)(half + 1) * period / halves) / scale);
    }

    void ResetSlave()
    {
        ResetPdm(false);
        (slaveSlot, slavePeriod, nextSlaveData, slotSelect) = (-1, 0, false, selectInput[SharesClocks ? 1 : 0]);
        DriveSlave(false);
    }

    void DriveSlave(bool level)
    {
        if (level == slaveData) return;
        slaveData = level;
        if (IsSlave) gpio?.Report(dataSignal, gpio.EdgeAge);
    }

    /// <summary>Whether the slave transmitter follows the clocks on these inputs.</summary>
    bool SlaveFollows(bool receivers) => Started && IsSlave && receivers == SharesClocks;

    /// <summary>BCK changed on the transmitter's input signal, or the receiver's.</summary>
    void ClockChanged(bool receivers, bool level)
    {
        clockInput[receivers ? 1 : 0] = level;
        bool select = selectInput[receivers ? 1 : 0];
        if (SlaveFollows(receivers))
        {
            if (level != (0 != (ram.Read(0x1C) & InvertClockInput))) EndSlaveFrame(SlotBits - 1);
            else AdvanceSlave(select);
        }
        if (receivers && level && ReceiverIsSlave && !ReceivesPdm && !ReceiverUsesOurClock) waiting.Add((gpio!.EdgeAge, select));
    }

    void SelectChanged(bool receivers, bool level)
    {
        int input = receivers ? 1 : 0;
        selectInput[input] = level;
        if (receivers && ReceivesPdm && ReceiverStarted && ReceiverIsSlave) waiting.Add((gpio!.EdgeAge, level));
        // WS moves with BCK's fall, which may have come first.
        if (!SlaveFollows(receivers) || clockInput[input] != (0 != (ram.Read(0x1C) & InvertClockInput)) || !BeginsSlot(level)) return;
        BeginSlaveSlot(level);
        nextSlaveData = SlaveBit();
        if (!MsbShift) DriveSlave(nextSlaveData);
    }

    bool BeginsSlot(bool select) => select != slotSelect && (select || !ShortSync);

    /// <summary>BCK fell: the slave transmitter's next bit.</summary>
    void AdvanceSlave(bool select)
    {
        if (BeginsSlot(select)) BeginSlaveSlot(select);
        else
        {
            slotSelect = select;
            if (0 > slaveSlot) return;
            ++slavePeriod;
            // A short sync marks only a frame's first slot.
            if (ShortSync && 0 == slaveSlot && SlotBits <= slavePeriod) (slaveSlot, slavePeriod) = (1, 0);
        }
        bool bit = SlaveBit();
        DriveSlave(MsbShift ? nextSlaveData : bit);
        nextSlaveData = bit;
    }

    /// <summary>The bit of the slot's sample in this period.</summary>
    bool SlaveBit() => 0 <= slaveSlot && SlotBits > slavePeriod && 0 != ((RightFirst == (0 == slaveSlot) ? right : left) >> (31 - slavePeriod) & 1);

    void BeginSlaveSlot(bool select)
    {
        (slotSelect, slavePeriod) = (select, 0);
        if (!ShortSync && select != RightFirst)
        {
            if (0 == slaveSlot) slaveSlot = 1;
            return;
        }
        EndSlaveFrame(0);
        slaveSlot = 0;
        if (!TakeSamples() && StopWhenEmpty) left = right = 0;
        sending = true;
    }

    /// <summary>The slave transmitter's frame ends, once its second slot has reached a period: its words leave the FIFO.</summary>
    void EndSlaveFrame(int atPeriod)
    {
        if (!sending || 1 != slaveSlot || atPeriod > slavePeriod) return;
        sending = false;
        for (; 0 < frameWords; --frameWords) Pop();
        ++FramesSent;
        Refill();
    }
}
