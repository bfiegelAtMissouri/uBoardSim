// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>A CAN frame: an 11-bit (standard) or 29-bit (extended) identifier, a remote request flag, the data length
/// code, and up to 8 data bytes.</summary>
public sealed record TwaiFrame(uint Id, bool Extended, bool Remote, byte[] Data, int Dlc = -1)
{
    /// <summary>The data length code: <see cref="Data"/>'s length unless given.</summary>
    public int LengthCode => 0 <= Dlc ? Dlc : Data.Length;

    public bool Equals(TwaiFrame? other) => other is not null && Id == other.Id && Extended == other.Extended
        && Remote == other.Remote && LengthCode == other.LengthCode && Data.AsSpan().SequenceEqual(other.Data);

    public override int GetHashCode() => HashCode.Combine(Id, Extended, Remote, LengthCode);
}

/// <summary>
/// The two-wire automotive interface (TWAI), a CAN 2.0 controller with the SJA1000's PeliCAN registers (ESP-IDF
/// soc/esp32s3/include/soc/twai_struct.h). The bus is modeled at the frame level: a transmission takes the frame's
/// time at the bit rate (stuff bits are not counted) and then goes to <see cref="FrameSent"/>; it is acknowledged when
/// <see cref="Acknowledged"/> says another node is on the bus, or in self-test mode. Without an acknowledgment the
/// controller counts an ACK error (transmit error counter +8, not past error passive, as CAN specifies) and tries
/// again, until the frame is aborted. <see cref="Receive"/> delivers a frame from the bus through the acceptance
/// filter into the 64-byte receive FIFO. Bus-off recovery takes 128 times 11 bit times after reset mode is left.
/// Arbitration is not modeled (the controller never loses it).
/// </summary>
public sealed class Twai : EspDevice
{
    const uint Mode = 0x00, Command = 0x04, Status = 0x08, Interrupt = 0x0C, InterruptEnable = 0x10;
    const uint BusTiming0 = 0x18, BusTiming1 = 0x1C, ArbitrationLost = 0x2C, ErrorCode = 0x30, ErrorWarningLimit = 0x34;
    const uint RxErrors = 0x38, TxErrors = 0x3C, FrameBase = 0x40, RxMessageCount = 0x74, ClockDivider = 0x7C;

    const uint ResetMode = 1, ListenOnly = 2, SelfTest = 4, SingleFilter = 8;
    // Interrupt bits.
    const uint ReceiveInterrupt = 1, TransmitInterrupt = 2, ErrorInterrupt = 4, OverrunInterrupt = 8;
    const uint ErrorPassiveInterrupt = 0x20, BusErrorInterrupt = 0x80;

    const double ApbHz = 80_000_000;
    const int FifoBytes = 64;

    readonly uint[] frameRegisters = new uint[13];
    readonly uint[] acceptanceCode = new uint[4], acceptanceMask = [0xFF, 0xFF, 0xFF, 0xFF];
    readonly Queue<TwaiFrame> fifo = new();
    uint mode = ResetMode, interrupt, interruptEnable, busTiming0, busTiming1, errorCode, warningLimit = 96;
    uint clockDivider;
    int rxErrors, txErrors, fifoBytes;
    bool overrun, missed, busOff, transmitComplete = true;
    TwaiFrame? transmitting;
    bool selfReception;
    double ticksLeft;
    bool recovering;

    /// <summary>A frame the controller put on the bus (and another node acknowledged).</summary>
    public Action<TwaiFrame>? FrameSent { get; set; }

    /// <summary>Whether another node on the bus acknowledges frames; null: none.</summary>
    public Func<bool>? Acknowledged { get; set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override ulong InterruptSources => 0 != (interrupt & interruptEnable) ? 1ul : 0ul;

    /// <summary>The classic ESP32's registers (ESP-IDF soc/esp32/register/soc/twai_struct.h): 6 bits of BRP in BUS_TIMING_0,
    /// under SJW, doubled by INTERRUPT_ENABLE's BRP_DIV (bit 4), and no miss status.</summary>
    public bool IsClassic { get; init; }

    /// <summary>Seconds a bit lasts: a time quantum is 2 (BRP + 1) APB cycles, and a bit is 1 + (TSEG1 + 1) +
    /// (TSEG2 + 1) quanta.</summary>
    public double BitSeconds =>
        2.0 * (IsClassic && 0 != (interruptEnable & 0x10) ? 2 : 1) * ((busTiming0 & (IsClassic ? 0x3Fu : 0x1FFF)) + 1) / ApbHz
            * (3 + (busTiming1 & 0xF) + ((busTiming1 >> 4) & 7));

    bool InReset => 0 != (mode & ResetMode);

    protected override void Clear()
    {
        Array.Clear(frameRegisters);
        Array.Clear(acceptanceCode);
        Array.Fill(acceptanceMask, 0xFFu);
        fifo.Clear();
        mode = ResetMode;
        interrupt = interruptEnable = busTiming0 = busTiming1 = errorCode = clockDivider = 0;
        warningLimit = 96;
        rxErrors = txErrors = fifoBytes = 0;
        overrun = missed = busOff = selfReception = recovering = false;
        transmitComplete = true;
        transmitting = null;
        ticksLeft = 0;
    }

    public override ulong? NextDeadline => null != transmitting || recovering ? (ulong)Math.Max(1, Math.Ceiling(ticksLeft)) : null;

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case Mode: return mode;
            case Status: return StatusBits();
            case Interrupt:
            {
                // Reading clears every interrupt but the receive interrupt, which follows the FIFO.
                uint value = interrupt;
                interrupt &= ReceiveInterrupt;
                return value;
            }
            case InterruptEnable: return interruptEnable;
            case BusTiming0: return busTiming0;
            case BusTiming1: return busTiming1;
            case ArbitrationLost: return 0;
            case ErrorCode: return errorCode;
            case ErrorWarningLimit: return warningLimit;
            case RxErrors: return (uint)rxErrors;
            case TxErrors: return (uint)txErrors;
            case >= FrameBase and < RxMessageCount:
            {
                int index = (int)(offset - FrameBase) / 4;
                if (InReset)
                    return 4 > index ? acceptanceCode[index] : 8 > index ? acceptanceMask[index - 4] : 0;
                return 0 < fifo.Count ? Encode(fifo.Peek())[index] : 0;
            }
            case RxMessageCount: return (uint)fifo.Count;
            case ClockDivider: return clockDivider;
            default: return 0;
        }
    }

    uint StatusBits()
    {
        uint status = 0;
        if (0 < fifo.Count) status |= 1;
        if (overrun) status |= 2;
        if (null == transmitting) status |= 4;
        if (transmitComplete) status |= 8;
        if (null != transmitting) status |= 0x20;
        if (warningLimit <= rxErrors || warningLimit <= txErrors) status |= 0x40;
        if (busOff) status |= 0x80;
        if (missed && !IsClassic) status |= 0x100;
        return status;
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case Mode: SetMode(value & 0xF); break;
            case Command: Execute(value); break;
            case InterruptEnable: interruptEnable = value & 0xFF; break;
            case BusTiming0 when InReset: busTiming0 = value & (IsClassic ? 0xFFu : 0xDFFF); break;
            case BusTiming1 when InReset: busTiming1 = value & 0xFF; break;
            case ErrorWarningLimit when InReset: warningLimit = value & 0xFF; break;
            case RxErrors when InReset: rxErrors = (int)(value & 0xFF); break;
            case TxErrors when InReset:
                txErrors = (int)(value & 0xFF);
                break;
            case >= FrameBase and < RxMessageCount:
            {
                int index = (int)(offset - FrameBase) / 4;
                if (InReset)
                {
                    if (4 > index) acceptanceCode[index] = value & 0xFF;
                    else if (8 > index) acceptanceMask[index - 4] = value & 0xFF;
                }
                else frameRegisters[index] = value & 0xFF;
                break;
            }
            case ClockDivider: clockDivider = value & 0x1FF; break;
        }
        return WriteEffect.None;
    }

    void SetMode(uint value)
    {
        bool leavingReset = InReset && 0 == (value & ResetMode);
        mode = value;
        if (InReset)
        {
            transmitting = null;
            recovering = false;
        }
        else if (leavingReset) LeaveReset();
    }

    /// <summary>Leaving reset mode while bus-off starts the recovery.</summary>
    void LeaveReset()
    {
        if (!busOff) return;
        recovering = true;
        ticksLeft = 128 * 11 * BitSeconds * ApbHz;
    }

    void Execute(uint command)
    {
        if (0 != (command & 4) && 0 < fifo.Count)
        {
            fifoBytes -= FrameBytes(fifo.Dequeue());
            if (0 == fifo.Count) interrupt &= ~ReceiveInterrupt;
        }
        if (0 != (command & 8)) overrun = false;
        if (0 != (command & 2) && null != transmitting)
        {
            transmitting = null;
            transmitComplete = false;
            interrupt |= TransmitInterrupt;
        }
        if (0 != (command & 0x11) && !InReset && !busOff && null == transmitting && 0 == (mode & ListenOnly))
        {
            transmitting = Decode(frameRegisters);
            selfReception = 0 != (command & 0x10);
            transmitComplete = false;
            ticksLeft = FrameBits(transmitting) * BitSeconds * ApbHz;
        }
    }

    public override void Tick(ulong ticks)
    {
        if (null != transmitting || recovering) ticksLeft -= ticks;
        if (0 < ticksLeft) return;
        if (recovering)
        {
            recovering = false;
            busOff = false;
            txErrors = rxErrors = 0;
            interrupt |= ErrorInterrupt;
            return;
        }
        if (null == transmitting) return;
        var frame = transmitting;
        bool acknowledged = 0 != (mode & SelfTest) || (Acknowledged?.Invoke() ?? false);
        if (!acknowledged)
        {
            // An ACK error: error code "other" (3) in the ACK slot (segment 0x19), transmitting.
            errorCode = 3u << 6 | 0x19;
            interrupt |= BusErrorInterrupt;
            if (128 > txErrors) AddTxErrors(8);
            ticksLeft = FrameBits(frame) * BitSeconds * ApbHz;
            return;
        }
        transmitting = null;
        transmitComplete = true;
        if (0 < txErrors) AddTxErrors(-1);
        interrupt |= TransmitInterrupt;
        FrameSent?.Invoke(frame);
        if (selfReception || 0 != (mode & SelfTest)) Accept(frame);
    }

    void AddTxErrors(int change)
    {
        bool wasWarning = warningLimit <= txErrors, wasPassive = 127 < txErrors;
        txErrors = Math.Max(0, txErrors + change);
        if (wasWarning != warningLimit <= txErrors) interrupt |= ErrorInterrupt;
        if (wasPassive != 127 < txErrors) interrupt |= ErrorPassiveInterrupt;
        if (255 < txErrors)
        {
            txErrors = 255;
            busOff = true;
            mode |= ResetMode;
            transmitting = null;
            interrupt |= ErrorInterrupt;
        }
    }

    /// <summary>A frame on the bus from another node: received if the controller is running and the acceptance filter
    /// passes it. Returns whether it was received.</summary>
    public bool Receive(TwaiFrame frame)
    {
        if (InReset) return false;
        return Accept(frame);
    }

    bool Accept(TwaiFrame frame)
    {
        if (!Passes(frame)) return false;
        int bytes = FrameBytes(frame);
        if (FifoBytes < fifoBytes + bytes)
        {
            overrun = true;
            missed = true;
            interrupt |= OverrunInterrupt;
            return false;
        }
        fifo.Enqueue(frame);
        fifoBytes += bytes;
        interrupt |= ReceiveInterrupt;
        return true;
    }

    static int FrameBytes(TwaiFrame frame) => (frame.Extended ? 5 : 3) + (frame.Remote ? 0 : Math.Min(8, frame.Data.Length));

    /// <summary>Bits in a frame from start of frame through end of frame (without stuff bits or the intermission).
    /// </summary>
    static int FrameBits(TwaiFrame frame) =>
        (frame.Extended ? 64 : 44) + (frame.Remote ? 0 : 8 * Math.Min(8, frame.Data.Length));

    /// <summary>
    /// The SJA1000 acceptance filter. Single filter: a standard frame's ID and RTR against ACR0 and the top of ACR1,
    /// its first two data bytes against ACR2 and ACR3; an extended frame's ID and RTR against all four. Dual filter:
    /// a standard frame passes filter 1 (ACR0, the top of ACR1, and its first data byte against the low nibbles of
    /// ACR1 and ACR3) or filter 2 (ACR2 and the top of ACR3); an extended frame's top 16 ID bits pass ACR0 and ACR1 or
    /// ACR2 and ACR3. A mask bit of 1 accepts either value.
    /// </summary>
    bool Passes(TwaiFrame frame)
    {
        bool Match(uint value, int register, uint bits = 0xFF) =>
            0 == ((value ^ acceptanceCode[register]) & ~acceptanceMask[register] & bits);
        uint rtr = frame.Remote ? 1u : 0;
        byte Data(int i) => frame.Data.Length > i && !frame.Remote ? frame.Data[i] : (byte)0;
        if (0 != (mode & SingleFilter))
        {
            if (frame.Extended)
            {
                uint id = frame.Id;
                return Match(id >> 21, 0) && Match(id >> 13, 1) && Match(id >> 5, 2) && Match((id & 0x1F) << 3 | rtr << 2, 3, 0xFC);
            }
            uint sid = frame.Id & 0x7FF;
            return Match(sid >> 3, 0) && Match((sid & 7) << 5 | rtr << 4, 1, 0xF0) && Match(Data(0), 2) && Match(Data(1), 3);
        }
        if (frame.Extended)
        {
            uint top = frame.Id >> 13;
            return (Match(top >> 8, 0) && Match(top, 1)) || (Match(top >> 8, 2) && Match(top, 3));
        }
        uint standard = frame.Id & 0x7FF;
        bool first = Match(standard >> 3, 0) && Match((standard & 7) << 5 | rtr << 4 | (uint)Data(0) >> 4, 1)
            && Match(Data(0) & 0xFu, 3, 0x0F);
        bool second = Match(standard >> 3, 2) && Match((standard & 7) << 5 | rtr << 4, 3, 0xF0);
        return first || second;
    }

    /// <summary>The frame registers' layout: frame information (FF bit 7, RTR bit 6, DLC bits 0 to 3), the
    /// identifier (2 bytes, standard; 4 bytes, extended; left-justified), then the data.</summary>
    static uint[] Encode(TwaiFrame frame)
    {
        var bytes = new uint[13];
        bytes[0] = (frame.Extended ? 0x80u : 0) | (frame.Remote ? 0x40u : 0) | (uint)(frame.LengthCode & 0xF);
        int at;
        if (frame.Extended)
        {
            uint id = frame.Id << 3;
            for (int i = 0; 4 > i; ++i) bytes[1 + i] = (id >> (24 - 8 * i)) & 0xFF;
            at = 5;
        }
        else
        {
            uint id = (frame.Id & 0x7FF) << 5;
            bytes[1] = id >> 8;
            bytes[2] = id & 0xE0;
            at = 3;
        }
        if (!frame.Remote)
            for (int i = 0; Math.Min(8, frame.Data.Length) > i; ++i) bytes[at + i] = frame.Data[i];
        return bytes;
    }

    static TwaiFrame Decode(uint[] bytes)
    {
        bool extended = 0 != (bytes[0] & 0x80), remote = 0 != (bytes[0] & 0x40);
        int dlc = (int)(bytes[0] & 0xF);
        uint id;
        int at;
        if (extended)
        {
            id = (bytes[1] << 24 | bytes[2] << 16 | bytes[3] << 8 | bytes[4]) >> 3;
            at = 5;
        }
        else
        {
            id = (bytes[1] << 8 | bytes[2]) >> 5;
            at = 3;
        }
        var data = remote ? [] : Enumerable.Range(0, Math.Min(8, dlc)).Select(i => (byte)bytes[at + i]).ToArray();
        return new TwaiFrame(id, extended, remote, data, dlc);
    }
}
