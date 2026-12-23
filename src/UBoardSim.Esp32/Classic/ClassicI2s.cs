// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register layout from ESP-IDF v4.4.7 components/soc/esp32/include/soc/i2s_reg.h; the meaning of the transmit modes
// from the ESP32 Technical Reference Manual (chapter 22, I2S) and from how ESP-IDF's drivers (v4.4 driver/i2s.c and
// v5.1 driver/i2s) configure them, with the tables of sent and received data in ESP-IDF v5.1's I2S guide.

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// One I2S frame as it appears on the pins: for each BCK period k (bit k, from 0 to <see cref="Length"/> - 1), the
/// level of the serial data (I2S0O_DATA_OUT23) and of the word select (I2S0O_WS). Both change at the falling edge of
/// BCK that starts the period, and a receiver samples data at the rising edge in its middle.
/// </summary>
public readonly record struct I2sFrame(ulong Data, ulong Ws, int Length)
{
    public bool DataAt(int period) => 0 != ((Data >> period) & 1);

    public bool WsAt(int period) => 0 != ((Ws >> period) & 1);
}

/// <summary>
/// The classic ESP32's I2S0 (0x3FF4F000) or I2S1 (0x3FF6D000). This part is the transmitter: its 64-word FIFO, fed by the CPU
/// through I2S_FIFO_WR_REG or by its DMA engine, and the serial frames it sends as a master. ClassicI2s.Lines.cs has its lines and
/// the slave transmitter, and ClassicI2s.Receiver.cs the receiver.
///
/// Clock: BCK is the 160 MHz PLL_D2 clock, or with I2S_CLKA_ENA the audio PLL's, divided by I2S_CLKM_DIV_NUM + DIV_B / DIV_A and then by
/// I2S_TX_BCK_DIV_NUM. A frame has two channel slots of I2S_TX_BITS_MOD BCK periods each (16 when the field is 0).
///
/// Data: I2S_TX_FIFO_MOD says how FIFO words become samples. Mode 0 (16-bit, two channels): one word per frame, the
/// left sample in the low half when I2S_TX_MSB_RIGHT is set, else in the high half. Mode 1 (16-bit, one channel):
/// each word holds two samples, sent in turn, the high half first when I2S_TX_MSB_RIGHT is set (on the ESP32-S2 the low).
/// Mode 2 (32-bit, two channels): two words per frame, the left sample first unless I2S_TX_MSB_RIGHT is set. Mode 3 (32-bit, one
/// channel): one word per frame. Each slot sends its sample's top I2S_TX_BITS_MOD bits, most significant first. In the
/// one-channel modes, I2S_TX_CHAN_MOD 3 sends the sample on the right channel and I2S_CONF_SINGLE_DATA_REG on the left,
/// 4 the reverse, and other values the sample on both. In the two-channel modes, I2S_TX_CHAN_MOD 1 sends on both channels the
/// sample from the word's high half (the first word in mode 2), and 2 the other; 3 and 4 send I2S_CONF_SINGLE_DATA_REG on the
/// left or right. The orders are those of ESP-IDF's guide, whose tables show the data on the line for each setting; they have
/// not been checked against the hardware here.
///
/// Format: WS is low during the left slot and high during the right; I2S_TX_RIGHT_FIRST sends the right slot first.
/// I2S_TX_MSB_SHIFT (the Philips standard) delays the data one BCK period after WS, so each slot's last bit goes out
/// in the first period of the next. I2S_TX_SHORT_SYNC (PCM short frame) makes WS a one-period pulse at the start of
/// each frame instead.
///
/// FIFO: a frame sends the words that are in the FIFO as it begins, and they leave the FIFO as it ends. With the FIFO empty, the
/// transmitter repeats its last frame, or with I2S_TX_STOP_EN waits for a word. I2S_TX_PUT_DATA_INT
/// (bit 1) holds while the FIFO has I2S_TX_DATA_NUM words or fewer.
///
/// DMA (I2S_FIFO_CONF_REG's DSCR_EN, bit 12): setting I2S_OUT_LINK_REG's START (bit 29) reads the descriptor chain at
/// 0x3FF00000 + its address field (lldesc_t: size, length, EOF and owner bits, buffer address, next descriptor),
/// moving each buffer's 32-bit words into the FIFO as it has room. When a descriptor is used up, OUT_DONE (bit 11) is
/// set; if its EOF bit is set, OUT_EOF (bit 12) is set and I2S_OUT_EOF_DES_ADDR_REG and I2S_OUT_EOF_BFR_DES_ADDR_REG
/// hold its address and its buffer's, when its last word is sent (I2S_LC_CONF_REG's OUT_EOF_MODE, bit 8) or else
/// when its last word enters the FIFO. A descriptor whose next address is 0 ends the chain with OUT_TOTAL_EOF (bit
/// 16). With CHECK_OWNER (bit 12), a descriptor the CPU still owns stops the engine with OUT_DSCR_ERR (bit 14);
/// OUT_AUTO_WRBACK (bit 6) clears each used descriptor's owner bit. Descriptors in a ring (the ESP-IDF drivers' way)
/// are read round and round.
/// </summary>
public sealed partial class ClassicI2s : EspDevice
{
    public const int FifoLength = 64;
    const uint PutDataBit = 1u << 1, EmptyBit = 1u << 5;
    const uint OutDone = 1u << 11, OutEof = 1u << 12, OutDscrErr = 1u << 14, OutTotalEof = 1u << 16;
    const uint DramBase = 0x3FF0_0000;

    /// <summary>The reset values of ESP-IDF's i2s_reg.h: CONF (TX_RIGHT_FIRST, RX_RIGHT_FIRST, TX_MSB_RIGHT,
    /// RX_MSB_RIGHT), FIFO_CONF (DSCR_EN; TX_DATA_NUM and RX_DATA_NUM 32), RXEOF_NUM, LC_CONF (OUT_EOF_MODE), LC_HUNG_CONF,
    /// the CVSD and PLC registers, CONF1 (the PCM bypasses), PD_CONF, CLKM_CONF (CLKM_DIV_NUM 4), SAMPLE_RATE_CONF (16-bit
    /// slots, BCK dividers 6), the PDM registers, and DATE.</summary>
    static readonly (uint, uint)[] Esp32ResetValues =
    [
        (0x08, 0x0003_0300), (0x20, 0x1820), (0x24, 0x40), (0x60, 0x100), (0x74, 0x810), (0x80, 0x8000_7FFF), (0x84, 0x000A_0500),
        (0x88, 0x0005_02A4), (0x8C, 0x08A8_0339), (0x90, 0xA017_8A05), (0x94, 0x28), (0xA0, 0x89), (0xA4, 0xA), (0xAC, 4),
        (0xB0, 0x0041_0186), (0xB4, 0x0155_0020), (0xB8, 0x000F_01E0), (0xFC, 0x0160_4201),
    ];

    /// <summary>The ESP32-S2's, which lacks the CVSD, PLC, and PDM registers.</summary>
    static readonly (uint, uint)[] Esp32S2ResetValues =
    [
        (0x08, 0x000C_0300), (0x20, 0x1820), (0x24, 0x40), (0x60, 0x100), (0x74, 0x810), (0xA4, 0x2A), (0xAC, 4), (0xB0, 0x0041_0186),
        (0xBC, 1), (0xFC, 0x1905_2500),
    ];

    readonly RegRam ram;
    readonly Queue<uint> fifo = new();

    /// <summary>The ESP32-S2's I2S0 (ESP-IDF soc/esp32s2/register/soc/i2s_reg.h) has the classic chip's registers and
    /// fields for what this model does, apart from its reset values; CLKM_CONF's CLK_SEL 2, which ESP-IDF sets for
    /// the 160 MHz PLL clock, leaves bit 21 clear as the classic CLKA_ENA does. CONF's TX_BIG_ENDIAN,
    /// TX_LSB_FIRST_DMA, and TX_DMA_EQUAL are not modeled.</summary>
    public static ClassicI2s ForEsp32S2() => new(Esp32S2ResetValues);

    public ClassicI2s() : this(Esp32ResetValues) => hasResetState = sendsHighHalfFirst = true;

    ClassicI2s((uint, uint)[] resetValues)
    {
        ram = new RegRam { ResetValues = resetValues };
        ram.ModuleReset();
    }

    protected override void Clear()
    {
        ram.ModuleReset();
        fifo.Clear();
        pendingEof.Clear();
        dmaActive = carry = sending = false;
        frameWords = 0;
        scaledTicks = pushed = popped = 0;
        secondHalf = null;
        left = right = 0;
        last = beforeLast = null;
        MoveLines(default, 0, 0);
        ResetReceiver();
        ResetSlave();
    }

    /// <summary>I2S_STATE on the classic chip (0xBC): TX_IDLE while the transmitter is stopped, and TX_FIFO_RESET_BACK and
    /// RX_FIFO_RESET_BACK, which are set at reset and which ESP-IDF v4's driver waits to see clear while it holds that FIFO in
    /// reset (CONF bits 2 and 3).</summary>
    uint State()
    {
        uint fifoResets = (ram.Read(0x08) >> 2) & 3;
        return (Started ? 0u : 1) | (~fifoResets & 3) << 1;
    }

    readonly bool hasResetState, sendsHighHalfFirst;

    ulong scaledTicks;

    // DMA: the descriptor being read, how far into its buffer, and the EOF descriptors waiting for their last word to
    // be sent, by the number of words pushed when it entered the FIFO.
    bool dmaActive;
    uint descriptor;
    int bufferOffset;
    ulong pushed, popped;
    readonly Queue<(ulong Word, uint Descriptor, uint Buffer)> pendingEof = new();

    // The serial side: the last frame's samples (for repeats and held channels), the Philips carry bit, and the
    // second sample of a one-channel 16-bit word.
    uint left, right;
    bool carry;
    uint? secondHalf;
    I2sFrame? last, beforeLast;

    // Whether a frame is under way, and the FIFO words it sends.
    bool sending;
    int frameWords;

    /// <summary>Called with each frame the transmitter sends, except a frame that repeats the two before it, which
    /// leaves a receiver as it was.</summary>
    public Action<I2sFrame>? FrameSent;

    /// <summary>Called with every frame the transmitter sends, repeats included, before <see cref="FrameSent"/>: the
    /// frame, how many APB ticks before the end of the current <see cref="Tick"/> it ended, and its length in APB
    /// ticks. A logic analyzer uses it to place each BCK period in time.</summary>
    public Action<I2sFrame, double, double>? FrameTimed;

    /// <summary>Reads a byte of memory, for DMA.</summary>
    public Func<uint, byte>? ReadMemory { get; set; }

    /// <summary>Writes a byte of memory, for DMA (descriptor write-back).</summary>
    public Action<uint, byte>? WriteMemory { get; set; }

    /// <summary>The number of frames sent since reset, repeats included.</summary>
    public ulong FramesSent { get; private set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    bool Started => 0 != (ram.Read(0x08) & (1u << 4));
    bool IsSlave => 0 != (ram.Read(0x08) & (1u << 6));

    /// <summary>I2S_SIG_LOOPBACK: the transmitter and the receiver share BCK and WS.</summary>
    bool SharesClocks => 0 != (ram.Read(0x08) & (1u << 18));
    bool StopWhenEmpty => 0 != (ram.Read(0xA0) & (1u << 8));
    uint Threshold => (ram.Read(0x20) >> 6) & 0x3F;
    bool DmaEnabled => 0 != (ram.Read(0x20) & (1u << 12));
    int FifoMode => (int)((ram.Read(0x20) >> 13) & 7);
    int ChannelMode => (int)(ram.Read(0x2C) & 7);
    bool MsbRight => 0 != (ram.Read(0x08) & (1u << 16));
    bool RightFirst => 0 != (ram.Read(0x08) & (1u << 8));
    bool MsbShift => 0 != (ram.Read(0x08) & (1u << 10));
    bool ShortSync => 0 != (ram.Read(0x08) & (1u << 12));

    /// <summary>BCK periods per channel slot.</summary>
    public int SlotBits
    {
        get
        {
            int bits = (int)((ram.Read(0xB0) >> 12) & 0x3F);
            return 0 == bits ? 16 : Math.Min(32, bits);
        }
    }

    /// <summary>The words waiting in the FIFO.</summary>
    public int Count => fifo.Count;

    /// <summary>The time one frame takes, in units of 1 / (2 * DIV_A) APB ticks (an 80 MHz APB clock, half the 160
    /// MHz I2S clock), and that unit's size.</summary>
    (ulong Period, ulong Scale) FrameTime() => FrameTime(SlotBits, ram.Read(0xB0) & 0x3F);

    (ulong Period, ulong Scale) FrameTime(int slotBits, ulong bck)
    {
        uint clkm = ram.Read(0xAC);
        ulong n = clkm & 0xFF, b = (clkm >> 8) & 0x3F, a = (clkm >> 14) & 0x3F;
        if (0 == a) (a, b) = (1, 0);
        if (2 > n) n = 2;
        if (2 > bck) bck = 2;
        ulong period = 2 * (ulong)slotBits * bck * (n * a + b);
        if (!OnAudioPll) return (period, 2 * a);
        // The audio PLL's clock is no simple fraction of the APB clock's.
        const ulong Fine = 1 << 20;
        return ((ulong)Math.Round(period * apbHz() / (a * AudioPllHz()) * Fine), Fine);
    }

    const uint AudioPllEnable = 1u << 21;

    bool OnAudioPll => hasResetState && 0 != (ram.Read(0xAC) & AudioPllEnable);

    /// <summary>The audio PLL's frequency, or 0 without power.</summary>
    public Func<double> AudioPllHz { get; set; } = () => 0;

    /// <summary>Whether I2S_CLK's source runs.</summary>
    bool HasClock => !OnAudioPll || 0 < AudioPllHz();

    uint Raw()
    {
        uint raw = ram.Read(0x0C) & ~(PutDataBit | EmptyBit | TakeDataBit | NothingReceivedBit) | ReceiverRaw();
        if (Started && Threshold >= fifo.Count) raw |= PutDataBit;
        if (0 == fifo.Count) raw |= EmptyBit;
        return raw;
    }

    public override ulong InterruptSources => 0 != (Raw() & ram.Read(0x14)) ? 1ul : 0;

    public override uint Read(uint offset) => offset switch
    {
        0x04 => TakeReceived(),
        0x0C => Raw(),
        0x10 => Raw() & ram.Read(0x14),
        0xBC when hasResetState => State(),
        _ => ram.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case 0x00:
                if (FifoLength > fifo.Count) fifo.Enqueue(value);
                BeginFrame(0);
                return WriteEffect.None;
            case 0x08:
                // TX_RESET (bit 0) and TX_FIFO_RESET (bit 2) empty the FIFO.
                if (0 != (value & 0b101))
                {
                    fifo.Clear();
                    scaledTicks = 0;
                    secondHalf = null;
                    sending = false;
                    frameWords = 0;
                    pendingEof.Clear();
                    popped = pushed;
                    ResetSlave();
                }
                var (sends, receives) = (Started, ReceiverStarted);
                ram.Set(offset, value);
                if (!sends && Started) ResetSlave();
                WriteReceiverControl(value, receives);
                Refill();
                BeginFrame(0);
                return WriteEffect.None;
            case 0x18:
                ram.Set(0x0C, ram.Read(0x0C) & ~value);
                return WriteEffect.None;
            case 0x30:
                ram.Set(offset, value & 0xFFFFF);
                if (0 != (value & (1u << 28))) dmaActive = false;
                if (0 != (value & (3u << 29)))
                {
                    descriptor = DramBase | (value & 0xFFFFF);
                    bufferOffset = 0;
                    dmaActive = true;
                    Refill();
                    BeginFrame(0);
                }
                return WriteEffect.None;
            case 0x34:
                WriteInLink(value);
                return WriteEffect.None;
            case 0x60:
                // IN_RST (bit 0) resets the receive DMA.
                if (0 != (value & 1)) inActive = false;
                // OUT_RST (bit 1) resets the transmit DMA.
                if (0 != (value & (1u << 1)))
                {
                    dmaActive = false;
                    pendingEof.Clear();
                }
                ram.Set(offset, value);
                return WriteEffect.None;
        }
        ram.Set(offset, value);
        if (0x20 == offset)
        {
            Refill();
            BeginFrame(0);
            StoreReceived();
        }
        return WriteEffect.None;
    }

    uint Word(uint address) => (uint)(ReadMemory!(address) | ReadMemory(address + 1) << 8 | ReadMemory(address + 2) << 16
        | ReadMemory(address + 3) << 24);

    void SetRaw(uint bits) => ram.Set(0x0C, ram.Read(0x0C) | bits);

    /// <summary>Moves words from the descriptor chain into the FIFO while it has room.</summary>
    void Refill()
    {
        if (!dmaActive || !DmaEnabled || null == ReadMemory) return;
        uint lc = ram.Read(0x60);
        for (int guard = 0; FifoLength > fifo.Count && 4096 > guard; ++guard)
        {
            uint control = Word(descriptor);
            if (0 != (lc & (1u << 12)) && 0 == (control & (1u << 31)))
            {
                SetRaw(OutDscrErr);
                dmaActive = false;
                return;
            }
            int length = (int)((control >> 12) & 0xFFF);
            uint buffer = Word(descriptor + 4);
            if (bufferOffset < length)
            {
                fifo.Enqueue(Word(buffer + (uint)bufferOffset));
                ++pushed;
                bufferOffset += 4;
                if (bufferOffset < length) continue;
            }
            // The descriptor is used up.
            if (0 != (lc & (1u << 6)) && null != WriteMemory)
                WriteMemory(descriptor + 3, (byte)((control >> 24) & 0x7F));
            SetRaw(OutDone);
            if (0 != (control & (1u << 30)))
            {
                if (0 != (lc & (1u << 8))) pendingEof.Enqueue((pushed, descriptor, buffer));
                else Eof(descriptor, buffer);
            }
            uint next = Word(descriptor + 8);
            if (0 == next)
            {
                SetRaw(OutTotalEof);
                dmaActive = false;
                return;
            }
            descriptor = next;
            bufferOffset = 0;
        }
    }

    void Eof(uint finished, uint buffer)
    {
        ram.Set(0x38, finished);
        ram.Set(0x40, buffer);
        SetRaw(OutEof);
    }

    void Pop()
    {
        fifo.Dequeue();
        ++popped;
        while (0 < pendingEof.Count && pendingEof.Peek().Word <= popped)
        {
            var (_, finished, buffer) = pendingEof.Dequeue();
            Eof(finished, buffer);
        }
    }

    /// <summary>The FIFO word after the next.</summary>
    uint SecondWord()
    {
        var words = fifo.GetEnumerator();
        words.MoveNext();
        words.MoveNext();
        return words.Current;
    }

    /// <summary>Reads the next frame's samples from the FIFO into left and right, and counts its words in frameWords; false if the
    /// FIFO cannot supply a whole frame.</summary>
    bool TakeSamples()
    {
        int mode = FifoMode;
        bool oneChannel = 1 == mode || 3 == mode;
        uint sample, second = 0;
        frameWords = 0;
        switch (mode)
        {
            case 0:
                if (0 == fifo.Count) return false;
                uint packed = fifo.Peek();
                frameWords = 1;
                (sample, second) = MsbRight ? (packed << 16, packed & 0xFFFF_0000) : (packed & 0xFFFF_0000, packed << 16);
                break;
            case 1:
                if (secondHalf is uint half)
                {
                    sample = half;
                    secondHalf = null;
                    break;
                }
                if (0 == fifo.Count) return false;
                uint pair = fifo.Peek();
                frameWords = 1;
                (sample, secondHalf) = MsbRight == sendsHighHalfFirst ? (pair & 0xFFFF_0000, pair << 16) : (pair << 16, pair & 0xFFFF_0000);
                break;
            case 2:
                if (2 > fifo.Count) return false;
                uint earlier = fifo.Peek(), later = SecondWord();
                frameWords = 2;
                (sample, second) = MsbRight ? (later, earlier) : (earlier, later);
                break;
            default:
                if (0 == fifo.Count) return false;
                sample = fifo.Peek();
                frameWords = 1;
                break;
        }
        uint single = ram.Read(0x28);
        if (oneChannel)
        {
            (left, right) = ChannelMode switch
            {
                3 => (single, sample),
                4 => (sample, single),
                _ => (sample, sample),
            };
            return true;
        }
        // Two channels: sample is the left channel's data and second the right's.
        switch (ChannelMode)
        {
            case 1:
                left = right = MsbRight ? second : sample;
                break;
            case 2:
                left = right = MsbRight ? sample : second;
                break;
            case 3:
                (left, right) = (single, second);
                break;
            case 4:
                (left, right) = (sample, single);
                break;
            default:
                (left, right) = (sample, second);
                break;
        }
        return true;
    }

    /// <summary>The pins' levels for a frame of the current samples.</summary>
    I2sFrame BuildFrame()
    {
        int bits = SlotBits, length = 2 * bits;
        bool rightFirst = RightFirst, shift = MsbShift;
        uint first = rightFirst ? right : left, second = rightFirst ? left : right;
        // The stream before any delay: each slot's top bits, most significant first.
        ulong stream = 0;
        for (int k = 0; bits > k; ++k)
        {
            if (0 != ((first >> (31 - k)) & 1)) stream |= 1ul << k;
            if (0 != ((second >> (31 - k)) & 1)) stream |= 1ul << (bits + k);
        }
        ulong data = stream;
        if (shift)
        {
            data = (stream << 1) | (carry ? 1ul : 0);
            if (64 > length) data &= (1ul << length) - 1;
            carry = 0 != ((stream >> (length - 1)) & 1);
        }
        return new I2sFrame(data, WordSelect(bits, rightFirst, ShortSync), length);
    }

    /// <summary>WS in each period of a frame: high during the right slot, or with a short sync in the first period.</summary>
    static ulong WordSelect(int bits, bool rightFirst, bool shortSync)
    {
        if (shortSync) return 1;
        ulong firstSlot = (1ul << bits) - 1, all = 32 == bits ? ulong.MaxValue : (1ul << 2 * bits) - 1;
        return rightFirst ? firstSlot : all & ~firstSlot;
    }

    public override void Tick(ulong ticks)
    {
        TickReceiver(ticks);
        if (!Started || IsSlave || !HasClock) return;
        if (SendsPdm)
        {
            TickPdm(ticks);
            return;
        }
        var (period, scale) = TransmitTime();
        scaledTicks += ticks * scale;
        while (sending || BeginFrame((double)scaledTicks / scale))
        {
            ulong within = Math.Min(scaledTicks, period);
            bool onLcdBus = OnLcdBus;
            if (onLcdBus) EndValues(within, scaledTicks - within, period, scale);
            else MoveLinesTo(within, scaledTicks - within, period, scale);
            if (period > scaledTicks) return;
            scaledTicks -= period;
            sending = false;
            for (; 0 < frameWords; --frameWords) Pop();
            ++FramesSent;
            Refill();
            if (onLcdBus) continue;
            var frame = onLines;
            FrameTimed?.Invoke(frame, (double)scaledTicks / scale, (double)period / scale);
            if (last == frame && beforeLast == frame) continue;
            (beforeLast, last) = (last, frame);
            FrameSent?.Invoke(frame);
        }
        scaledTicks = 0;
    }

    /// <summary>A started transmitter that sends no frame begins the next, <paramref name="age"/> APB ticks ago; false if it waits for
    /// a word.</summary>
    bool BeginFrame(double age)
    {
        if (sending || !Started || IsSlave || SendsPdm || (!TakeSamples() && StopWhenEmpty)) return false;
        sending = true;
        if (OnLcdBus) BeginValues(age);
        else MoveLines(BuildFrame(), 0, age);
        return true;
    }

    public override ulong? NextDeadline => ReceiverDeadline is ulong receives && !(TransmitterDeadline <= receives) ? receives : TransmitterDeadline;

    ulong? TransmitterDeadline
    {
        get
        {
            uint enabled = ram.Read(0x14);
            if (!Started || IsSlave || !HasClock || 0 == (enabled & (PutDataBit | OutDone | OutEof | OutTotalEof))) return null;
            if (SendsPdm) return PdmDeadline();
            var (period, scale) = TransmitTime();
            if (PutDataBit == (enabled & (PutDataBit | OutDone | OutEof | OutTotalEof)))
            {
                if (Threshold >= fifo.Count) return 0;
                int frameWords = 2 == FifoMode ? 2 : 1;
                ulong frames = (ulong)((fifo.Count - (int)Threshold + frameWords - 1) / frameWords);
                return (frames * period - scaledTicks + scale - 1) / scale;
            }
            return (period - scaledTicks % period + scale - 1) / scale;
        }
    }
}
