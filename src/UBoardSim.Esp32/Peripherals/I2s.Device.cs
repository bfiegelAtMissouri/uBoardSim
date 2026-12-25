// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 28 (I2S Controller). What it does with each edge:
// tools/measurements/esp_i2s_device, on a XIAO ESP32C3 and an ESP32-C6, which did the same.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The halves as slaves in the standard and TDM modes: they follow the bit clock and word select on their pins, or both the transmitter's
/// with I2S_SIG_LOOPBACK. Each counts the clocks of a frame by itself, from its start on, and takes word select's start of a frame, which it
/// sees at the clock's rising edge, as the frame's first clock. If that comes early or late, the transmitter begins the word it is sending again as the
/// first slot's, and sends the second slot's next; the receiver keeps its unfinished word if a slot is left for it in the frame,
/// with the bits before it where no new ones came, and in the MSB format drops it.
/// </summary>
public sealed partial class I2s
{
    /// <summary>A half as a slave: the clock of the frame it is in and what it knows of the lines.</summary>
    sealed class Follower
    {
        public bool Active, Clock, Select;
        public int At;                        // the clock of the frame
        public bool Restarted, Began;         // word select has just moved the count; it has begun a frame at all
        public bool[] Frame = [], Word = [];  // the transmitter's frame and the word it sends
        public int[] Taken = [];              // the receiver's frame so far
        public int Slot, Value;
    }

    Follower txFollower = new(), rxFollower = new();
    Gpio? pins;
    int[] txInputs = [], rxInputs = [];

    bool Follows(bool receiver) => (StartBit | SlaveBit) == (registers.Read(receiver ? RxConf : TxConf) & (StartBit | SlaveBit)) && !IsPdm(receiver);

    bool Loopback => 0 != (registers.Read(TxConf) & 1u << 27);

    /// <summary>The bit clock's and word select's inputs of a half.</summary>
    int[] ClockInputs(bool receiver) => receiver && !Loopback ? rxInputs : txInputs;

    void ConnectFollowers(Gpio gpio, I2sSignals signals)
    {
        pins = gpio;
        txInputs = [(int)signals.TxClock, (int)signals.TxSelect];
        rxInputs = [(int)signals.RxClock, (int)signals.RxSelect];
    }

    /// <summary>A half's settings were written: it may begin or cease to be a slave at work.</summary>
    void UpdateFollowers()
    {
        if (null == pins) return;
        bool sends = Follows(false), takes = Follows(true) && !TxRunning;
        if (sends == txFollower.Active && takes == rxFollower.Active) return;
        int[] all = [.. txInputs, .. rxInputs, dataSignal];
        if (sends || takes) pins.AnswerOn(all);
        else
        {
            pins.StopAnswering(all);
            pins.ListenOn(dataSignal);
        }
        if (sends && !txFollower.Active)
        {
            Transmit(1);
            BeginFollowing(txFollower, false);
            LayFrame();
            txFollower.Word = SlotOf(txFollower.Frame, 0);
            txFollower.Restarted = true; // its first word is ready
            SendLevel();
        }
        if (takes && !rxFollower.Active) BeginFollowing(rxFollower, true);
        (txFollower.Active, rxFollower.Active) = (sends && Follows(false), takes);
    }

    void BeginFollowing(Follower half, bool receiver)
    {
        int[] inputs = ClockInputs(receiver);
        (half.Clock, half.Select) = (pins!.InputSignal((uint)inputs[0]), pins.InputSignal((uint)inputs[1]));
        (half.At, half.Slot, half.Value) = (0, 0, 0);
        half.Restarted = half.Began = false;
        half.Taken = new int[RxSlots];
    }

    /// <summary>A pin has changed, <paramref name="age"/> seconds ago.</summary>
    void FollowClocks(double age)
    {
        if (rxFollower.Active && Step(rxFollower, true) is bool rises && rises) TakeClock();
        if (txFollower.Active && Step(txFollower, false) is bool level) SendClock(level, age);
    }

    /// <summary>The bit clock's new level, or null if it has not changed.</summary>
    bool? Step(Follower half, bool receiver)
    {
        bool clock = pins!.InputSignal((uint)ClockInputs(receiver)[0]);
        if (clock == half.Clock) return null;
        half.Clock = clock;
        return clock;
    }

    /// <summary>Whether word select begins a frame at this rising edge.</summary>
    bool FrameBegins(Follower half, bool receiver)
    {
        bool select = pins!.InputSignal((uint)ClockInputs(receiver)[1]), changed = select != half.Select;
        half.Select = select;
        return changed && select == (0 != (registers.Read(receiver ? RxConf : TxConf) & 1u << 17));
    }

    int SlotBits(bool receiver) => (int)(registers.Read(receiver ? RxConf1 : TxConf1) >> 24 & 0x1F) + 1;

    /// <summary>The clocks from word select to the data: MSB_SHIFT.</summary>
    int Shift(bool receiver) => (int)(registers.Read(receiver ? RxConf1 : TxConf1) >> 29 & 1);

    void LayFrame() => txFollower.Frame = Laid(registers.Read(TxConf), registers.Read(TxConf1), SlotBits(false));

    /// <summary>A slot's bits; zeros where the settings have changed since the frame was laid.</summary>
    bool[] SlotOf(bool[] frame, int slot)
    {
        var bits = new bool[SlotBits(false)];
        for (int b = 0; bits.Length > b; ++b) bits[b] = frame.Length > slot * bits.Length + b && frame[slot * bits.Length + b];
        return bits;
    }

    void SendClock(bool rises, double age)
    {
        var half = txFollower;
        if (rises)
        {
            if (!FrameBegins(half, false) || 0 == half.At) return;
            half.At = 0;
            half.Restarted = true;
            return;
        }
        int slotBits = SlotBits(false), shift = Shift(false);
        half.At = (half.At + 1) % (slotBits * TxSlots);
        int bit = half.At - shift;
        if (0 <= bit && 0 == bit % slotBits && !half.Restarted)
        {
            if (0 == bit)
            {
                Transmit(1);
                if (!Follows(false))
                {
                    UpdateFollowers(); // STOP_EN, without data
                    return;
                }
                LayFrame();
            }
            half.Word = SlotOf(half.Frame, bit / slotBits);
        }
        half.Restarted = false;
        if (SendLevel()) LineChanged?.Invoke(false, 2, age);
    }

    /// <summary>Puts the bit of the clock that has begun on the data line; true if that changes it.</summary>
    bool SendLevel()
    {
        var half = txFollower;
        int bit = half.At - Shift(false);
        bool level = half.Word[(bit + half.Word.Length) % half.Word.Length]; // clock 0 has the frame before's last bit when shifted
        if (level == tx.Data) return false;
        tx.Data = level;
        return true;
    }

    void TakeClock()
    {
        var half = rxFollower;
        uint conf = registers.Read(RxConf);
        int slotBits = SlotBits(true), slots = RxSlots, dataBits = Math.Min(RxDataBits, slotBits), shift = Shift(true);
        bool begins = FrameBegins(half, true);
        half.At = begins ? 0 : (half.At + 1) % (slotBits * slots);
        if (half.Taken.Length != slots) (half.Taken, half.Slot) = (new int[slots], 0);
        // The frame's first clock carries the last bit of the frame before unless the data comes with word select.
        int bit = 0 > half.At - shift ? slotBits - 1 : (half.At - shift) % slotBits;
        if (begins && 0 == shift) half.Slot = 0;
        int place = bit - (0 != (conf & 1u << 15) ? 0 : slotBits - dataBits);
        if (0 <= place && dataBits > place)
        {
            int one = 1 << (0 != (conf & 1u << 18) ? place : dataBits - 1 - place);
            half.Value = pins!.InputSignal((uint)dataSignal) ? half.Value | one : half.Value & ~one;
        }
        if (slotBits - 1 == bit)
        {
            half.Taken[half.Slot] = half.Value;
            if (slots == ++half.Slot)
            {
                half.Slot = 0;
                Receive(1, slot => half.Taken[slot]);
            }
        }
        if (!begins) return;
        // The first frame leaves the word before it in the first slot.
        if (half.Began) half.Slot = 0;
        half.Began = true;
    }
}
