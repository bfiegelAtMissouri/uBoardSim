// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual, sections 30.2.2 (RAM and its owner) and 30.2.5 (receiver); ESP-IDF's rmt_rx.c for the
// error that stays until the write address is reset.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The receivers. With RX_EN set, the first edge on a channel's input signal begins a frame, and each further edge writes the level
/// before it and its time in RMT ticks as half a symbol. No edge for IDLE_THRES RMT ticks ends the frame with a zero time and RX_END.
/// With RX_FILTER_EN, a level shorter than RX_FILTER_THRES APB ticks is no level. A symbol past the channel's memory, or with
/// MEM_OWNER giving the memory to the transmitter, is lost and raises CHn_ERR.
/// </summary>
public sealed partial class OlderRmt
{
    /// <summary>The GPIO matrix input signal of channel 0 (ESP-IDF gpio_sig_map.h RMT_SIG_IN0_IDX, the same on the S2 and the
    /// ESP32); the others follow.</summary>
    public const int RxSignal0 = 83;

    const double LongestTime = 0x7FFF;

    sealed class Receiver
    {
        /// <summary>The input signal's level, and that level past the filter.</summary>
        public bool Input, Level;
        /// <summary>When the input took its level, and when the last level past the filter began, in APB ticks.</summary>
        public double Changed, LastEdge;
        public bool Enabled, Receiving, Full, OwnerError;
        /// <summary>The first half of the symbol being received.</summary>
        public uint? FirstHalf;
        public int WriteIndex;

        public void ResetMemory()
        {
            WriteIndex = 0;
            Full = OwnerError = false;
        }
    }

    double FilterTicks(int n) => 0 != (Conf1(n) & (1u << 7)) ? Conf1(n) >> 8 & 0xFF : 0;

    /// <summary>When channel <paramref name="n"/>'s frame ends if no edge comes, in APB ticks, or null without a frame.</summary>
    double? IdleEnd(int n) =>
        channel[n].Receiver is { Receiving: true } receiver
            ? receiver.LastEdge + (Conf0(n) >> 8 & 0xFFFF) * ApbTicksPerRmtTick(n)
            : null;

    void EnableReceiver(int n, bool isEnabled)
    {
        var receiver = channel[n].Receiver;
        if (isEnabled == receiver.Enabled) return;
        receiver.Enabled = isEnabled;
        receiver.Receiving = false;
        receiver.FirstHalf = null;
        receiver.Level = receiver.Input;
    }

    /// <summary>Channel <paramref name="n"/>'s input signal took <paramref name="level"/>, <paramref name="age"/> APB ticks ago.</summary>
    public void InputChanged(int n, bool level, double age)
    {
        var receiver = channel[n].Receiver;
        double at = now - age;
        PassFilter(n, at);
        receiver.Input = level;
        receiver.Changed = at;
    }

    /// <summary>All edges until now have come: ends the frames whose line has been idle for IDLE_THRES.</summary>
    public void Settle()
    {
        for (int n = 0; Channels > n; ++n)
        {
            PassFilter(n, now);
            if (IdleEnd(n) <= now) EndFrame(n);
        }
    }

    /// <summary>The input's level has lasted until <paramref name="until"/>: the filter passes it if that is long enough.</summary>
    void PassFilter(int n, double until)
    {
        var receiver = channel[n].Receiver;
        if (receiver.Input == receiver.Level) return;
        double passes = receiver.Changed + FilterTicks(n);
        if (until < passes) return;
        if (IdleEnd(n) <= passes) EndFrame(n);
        if (receiver.Receiving)
            AddHalf(n, (uint)Math.Min(LongestTime, Math.Round((passes - receiver.LastEdge) / ApbTicksPerRmtTick(n))), receiver.Level);
        receiver.Receiving = receiver.Enabled;
        receiver.Level = receiver.Input;
        receiver.LastEdge = passes;
    }

    void AddHalf(int n, uint time, bool level)
    {
        var receiver = channel[n].Receiver;
        uint half = time | (level ? 0x8000u : 0);
        if (receiver.FirstHalf is not uint first)
        {
            receiver.FirstHalf = half;
            return;
        }
        receiver.FirstHalf = null;
        if (0 == (Conf1(n) & (1u << 5))) receiver.OwnerError = true;
        else if (BlockWords(n) <= receiver.WriteIndex) receiver.Full = true;
        else memory[(n * MemoryWords + receiver.WriteIndex++) % memory.Length] = first | half << 16;
        interruptRaw |= StandingErrors();
    }

    void EndFrame(int n)
    {
        var receiver = channel[n].Receiver;
        AddHalf(n, 0, receiver.Level);
        if (null != receiver.FirstHalf) AddHalf(n, 0, receiver.Level);
        receiver.Receiving = false;
        interruptRaw |= 1u << (3 * n + 1);
    }

    /// <summary>The CHn_ERR bits that hold until the receiver's write address is reset.</summary>
    uint StandingErrors()
    {
        uint errors = 0;
        for (int n = 0; Channels > n; ++n)
            if (channel[n].Receiver is { Full: true } or { OwnerError: true }) errors |= 1u << (3 * n + 2);
        return errors;
    }
}
