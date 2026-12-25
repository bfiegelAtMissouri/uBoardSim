// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// An I2S controller. As a master, each running half moves frames at its sample rate: the transmitter reads samples
/// from its GDMA OUT channel and reports each frame through <see cref="FrameSent"/>; the receiver takes samples from
/// <see cref="ReceiveSample"/> and writes them to its GDMA IN channel, ending a DMA frame every RX_EOF_NUM bytes. In
/// the PDM modes with the converters the memory side holds PCM samples, and the frames are reported or
/// supplied as PCM. The bit clock, word select, and data are on the pins (I2s.Lines.cs), as are the PDM modes' lines and
/// the master clock (I2s.Pdm.cs). I2s.Device.cs has the halves as slaves. The ESP32-C3 and ESP32-C6 have the same controller, but for a converter from
/// PDM to PCM.
/// </summary>
public sealed partial class I2s : EspDevice
{
    // Register offsets (ESP-IDF soc/esp32s3/include/soc/i2s_reg.h).
    const uint IntRaw = 0x0C, IntSt = 0x10, IntEna = 0x14, IntClr = 0x18;
    const uint RxConf = 0x20, TxConf = 0x24, RxConf1 = 0x28, TxConf1 = 0x2C;
    const uint RxClkm = 0x30, TxClkm = 0x34, RxClkmDiv = 0x38, TxClkmDiv = 0x3C, TxPcm2PdmConf1 = 0x44;
    const uint RxTdmCtrl = 0x50, TxTdmCtrl = 0x54, RxEofNum = 0x64, SingleData = 0x68, State = 0x6C, Date = 0x80;

    // CONF bits shared by the two halves.
    const uint ResetBit = 1u << 0, StartBit = 1u << 2, SlaveBit = 1u << 3, MonoBit = 1u << 5, UpdateBit = 1u << 8;
    const uint TxChannelEqual = 1u << 6, TxBigEndian = 1u << 7, TxStopEnable = 1u << 13, PdmEnable = 1u << 20;
    const uint RxPdmDownsample16 = 1u << 22;

    /// <summary>Interrupt bits: RX_DONE and TX_DONE.</summary>
    public const uint RxDone = 1u << 0, TxDone = 1u << 1;

    const double ApbHz = 80_000_000;
    /// <summary>Frames moved between deadlines, so the DMA interrupts come close to their time.</summary>
    const int FramesPerDeadline = 32;

    readonly RegRam registers = new();
    uint interruptRaw, interruptEnable;
    double txFramesOwed, rxFramesOwed;
    bool txStarved;

    /// <summary>Whether the transmitter's interrupt for having nothing left to send is raised after the module's reset, as on the ESP32-S3
    /// and ESP32-C3 but not on the ESP32-C6.</summary>
    public bool DoneAfterReset { get; init; } = true;

    /// <summary>I2S_DATE.</summary>
    public uint DateValue { get; init; } = 0x0200_9070;

    /// <summary>Asks the bound GDMA OUT channel for up to the given number of bytes; returns those it had.</summary>
    public Func<int, byte[]>? PullTx { get; set; }

    /// <summary>Hands received bytes to the bound GDMA IN channel, with the EOF interval in bytes.</summary>
    public Action<byte[], int>? PushRx { get; set; }

    /// <summary>Called as the receiver or its FIFO is reset: the bytes towards the EOF count from 0 again.</summary>
    public Action? ReceiverReset { get; set; }

    /// <summary>A transmitted frame: one sample per slot (TDM_TOT_CHAN_NUM + 1 slots).</summary>
    public Action<int[]>? FrameSent { get; set; }

    /// <summary>The sample the receiver reads for a slot; null reads silence (0).</summary>
    public Func<int, int>? ReceiveSample { get; set; }

    /// <summary>Whether <see cref="ReceiveSample"/> has something to give now; else the data pin's level counts.</summary>
    public Func<bool>? TakesSamples { get; set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    public override ulong InterruptSources => 0 != (interruptRaw & interruptEnable) ? 1u : 0;

    public bool TxRunning => 0 != (registers.Read(TxConf) & StartBit) && 0 == (registers.Read(TxConf) & SlaveBit);

    public bool RxRunning => 0 != (registers.Read(RxConf) & StartBit) && 0 == (registers.Read(RxConf) & SlaveBit);

    protected override void Clear()
    {
        registers.ModuleReset();
        (interruptRaw, interruptEnable) = (DoneAfterReset ? TxDone : 0, 0);
        txFramesOwed = rxFramesOwed = 0;
        txStarved = false;
        (tx, rx) = (new(), new());
        UpdateFollowers();
        sent = [];
        waiting.Clear();
        BeginPdm(false);
        BeginPdm(true);
    }

    public override ulong? NextDeadline
    {
        get
        {
            ulong? best = null;
            if (TxRunning && 0 < TxSampleRate) best = (ulong)Math.Ceiling(FramesPerDeadline * ApbHz / TxSampleRate);
            if (RxRunning && 0 < RxSampleRate)
            {
                ulong rx = (ulong)Math.Ceiling(FramesPerDeadline * ApbHz / RxSampleRate);
                best = null == best ? rx : Math.Min(best.Value, rx);
            }
            return best;
        }
    }

    /// <summary>Slots per frame: TDM_TOT_CHAN_NUM + 1, or the two (left and right) of PDM mode.</summary>
    public int TxSlots => 0 != (registers.Read(TxConf) & PdmEnable) ? 2 : (int)((registers.Read(TxTdmCtrl) >> 16) & 0xF) + 1;

    public int RxSlots => 0 != (registers.Read(RxConf) & PdmEnable) ? 2 : (int)((registers.Read(RxTdmCtrl) >> 16) & 0xF) + 1;

    /// <summary>Data bits per sample: BITS_MOD + 1.</summary>
    public int TxDataBits => (int)((registers.Read(TxConf1) >> 13) & 0x1F) + 1;

    public int RxDataBits => (int)((registers.Read(RxConf1) >> 13) & 0x1F) + 1;

    /// <summary>
    /// Frames a second: the MCLK (the source clock over the CLKM divider, integer and fraction) over the bit clock
    /// divider (BCK_DIV_NUM + 1) over the bits in a frame (slots times TDM_CHAN_BITS + 1). In PDM mode the bit clock
    /// runs at 64 times the PCM rate, scaled by the up-sampling ratio FP/FS for transmit.
    /// </summary>
    public double TxSampleRate
    {
        get
        {
            double bitClock = BitClock(TxClkm, TxClkmDiv, TxConf1);
            if (IsRawPdm(false)) return bitClock / (2 * RawBits);
            if (0 != (registers.Read(TxConf) & PdmEnable))
            {
                uint conf1 = registers.Read(TxPcm2PdmConf1);
                double fp = conf1 & 0x3FF, fs = (conf1 >> 10) & 0x3FF;
                return 0 == fp ? 0 : bitClock * fs / (64 * fp);
            }
            return bitClock / (TxSlots * (((registers.Read(TxConf1) >> 24) & 0x1F) + 1));
        }
    }

    public double RxSampleRate
    {
        get
        {
            double bitClock = BitClock(RxClkm, RxClkmDiv, RxConf1);
            if (IsRawPdm(true)) return bitClock / (2 * RawBits);
            if (0 != (registers.Read(RxConf) & PdmEnable))
                return bitClock / (64 * (0 != (registers.Read(RxConf) & RxPdmDownsample16) ? 2 : 1));
            return bitClock / (RxSlots * (((registers.Read(RxConf1) >> 24) & 0x1F) + 1));
        }
    }

    /// <summary>
    /// CLKM_CONF: DIV_NUM (bits 0 to 7), CLK_ACTIVE (bit 26), CLK_SEL (bits 27 and 28: 0 the 40 MHz crystal, 1
    /// 240 MHz, 2 160 MHz, and 3 the master clock's pin, taken as 160 MHz). CLKM_DIV_CONF holds the fraction as Z (bits 0 to 8), Y (9 to 17), X
    /// (18 to 26), and YN1 (27), the form ESP-IDF's i2s_ll_tx_set_mclk writes.
    /// </summary>
    double MasterClock(uint clkm, uint clkmDiv)
    {
        uint conf = ClockRegister(clkm);
        if (0 == (conf & (1u << 26))) return 0;
        double source = ((conf >> 27) & 3) switch { 0 => 40_000_000, 1 => 240_000_000, _ => 160_000_000 };
        uint integer = conf & 0xFF;
        uint div = ClockRegister(clkmDiv);
        uint z = div & 0x1FF, y = (div >> 9) & 0x1FF, x = (div >> 18) & 0x1FF;
        bool yn1 = 0 != (div & (1u << 27));
        double fraction = 0;
        if (0 != z)
        {
            double denominator = (x + 1.0) * z + y;
            fraction = (yn1 ? denominator - z : z) / denominator;
        }
        double divider = integer + fraction;
        return 0 == divider ? 0 : source / divider;
    }

    /// <summary>The clocks' registers where another block has them, as the ESP32-C6's PCR does: by RX_CLKM_CONF's, TX_CLKM_CONF's,
    /// RX_CLKM_DIV_CONF's, or TX_CLKM_DIV_CONF's offset here, in the layout they have here.</summary>
    public Func<uint, uint>? ClockRegisters { get; set; }

    uint ClockRegister(uint offset) => ClockRegisters?.Invoke(offset) ?? registers.Read(offset);

    double BitClock(uint clkm, uint clkmDiv, uint conf1) => MasterClock(clkm, clkmDiv) / (((registers.Read(conf1) >> 7) & 0x3F) + 1);

    public override uint Read(uint offset)
    {
        switch (offset)
        {
            case IntRaw: return interruptRaw;
            case IntSt: return interruptRaw & interruptEnable;
            case IntEna: return interruptEnable;
            case State: return TxRunning ? 0u : 1u;
            case Date: return DateValue;
            default: return registers.Read(offset);
        }
    }

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case IntEna: interruptEnable = value & 0xF; break;
            case IntClr: interruptRaw &= ~value; break;
            case RxConf:
                // UPDATE latches the configuration at once; RESET clears the half.
                registers.Write(offset, value & ~(UpdateBit | ResetBit | 1u << 1));
                if (0 != (value & ResetBit))
                {
                    rxFramesOwed = 0;
                    BeginPdm(true);
                }
                if (0 != (value & (ResetBit | 1u << 1))) ReceiverReset?.Invoke();
                UpdateFollowers();
                break;
            case TxConf:
                registers.Write(offset, value & ~(UpdateBit | ResetBit | 1u << 1));
                if (0 != (value & ResetBit))
                {
                    txFramesOwed = 0;
                    txStarved = false;
                }
                if (0 == (value & StartBit)) txStarved = false;
                UpdateFollowers();
                break;
            default: registers.Write(offset, value); break;
        }
        return WriteEffect.None;
    }

    public override void Tick(ulong ticks)
    {
        bool txLines = LinesFollowed(false), rxLines = LinesFollowed(true);
        MoveLines(ticks, txLines, rxLines);
        if (!txLines && TxRunning && TxSampleRate is var txRate and > 0)
        {
            txFramesOwed += ticks * txRate / ApbHz;
            int frames = (int)Math.Floor(txFramesOwed);
            if (0 < frames)
            {
                txFramesOwed -= frames;
                Transmit(frames);
            }
        }
        if (!rxLines && RxRunning && RxSampleRate is var rxRate and > 0)
        {
            rxFramesOwed += ticks * rxRate / ApbHz;
            int frames = (int)Math.Floor(rxFramesOwed);
            if (0 < frames)
            {
                rxFramesOwed -= frames;
                Receive(frames);
            }
        }
    }

    /// <summary>The slots that carry data from memory: TDM_CHAN_EN bits within the frame, or the first such slot in
    /// mono mode.</summary>
    static int[] ActiveSlots(uint tdmCtrl, int slots, bool mono)
    {
        var active = Enumerable.Range(0, slots).Where(s => 0 != (tdmCtrl & (1u << s))).ToArray();
        return mono && 1 < active.Length ? active[..1] : active;
    }

    static int BytesPerSample(int dataBits) => (dataBits + 7) / 8;

    /// <summary>
    /// Sends frames from memory. Samples are signed integers of the data width, little-endian unless BIG_ENDIAN is set.
    /// In mono mode with CHAN_EQUAL each frame's one sample goes to every slot, enabled or not; a slot with no data sends
    /// SINGLE_DATA. In the PDM modes a frame is a 16-bit sample, or two. When the DMA has no more data the frames carry SINGLE_DATA and TX_DONE is raised; with STOP_EN the
    /// transmitter then stops.
    /// </summary>
    void Transmit(int frames)
    {
        uint conf = registers.Read(TxConf);
        uint tdm = registers.Read(TxTdmCtrl);
        int slots = TxSlots, bits = TxDataBits, bytes = BytesPerSample(bits);
        bool mono = 0 != (conf & MonoBit);
        var active = ActiveSlots(tdm, slots, mono);
        if (IsPdm(false))
        {
            // A sample is 16 bits, and with BITS_MOD at 32 bits a word holds both slots', the first in its low half.
            active = 16 < bits ? [0, 1] : [0];
            (bits, bytes) = (16, 2);
        }
        int frameBytes = active.Length * bytes;
        byte[] data = 0 < frameBytes ? PullTx?.Invoke(frames * frameBytes) ?? [] : [];
        int single = (int)registers.Read(SingleData);
        bool equal = mono && 0 != (conf & TxChannelEqual);
        bool bigEndian = 0 != (conf & TxBigEndian);
        for (int f = 0; frames > f; ++f)
        {
            var frame = new int[slots];
            Array.Fill(frame, single);
            int at = f * frameBytes;
            if (data.Length >= at + frameBytes)
            {
                for (int a = 0; active.Length > a; ++a)
                    frame[active[a]] = Decode(data.AsSpan(at + a * bytes, bytes), bits, bigEndian);
                if (equal && 1 == active.Length)
                    Array.Fill(frame, frame[active[0]]);
            }
            else if (!txStarved)
            {
                txStarved = true;
                interruptRaw |= TxDone;
                if (0 != (conf & TxStopEnable))
                {
                    registers.Write(TxConf, conf & ~StartBit);
                    return;
                }
            }
            sent = frame;
            FrameSent?.Invoke(frame);
        }
        if (data.Length >= frames * frameBytes) txStarved = false;
    }

    static int Decode(ReadOnlySpan<byte> sample, int bits, bool bigEndian)
    {
        long value = 0;
        for (int i = 0; sample.Length > i; ++i)
            value |= (long)sample[bigEndian ? sample.Length - 1 - i : i] << (8 * i);
        int width = Math.Min(32, sample.Length * 8);
        long sign = 1L << (Math.Min(bits, width) - 1);
        value &= (sign << 1) - 1;
        return (int)((value ^ sign) - sign);
    }

    /// <summary>Takes frames from <see cref="ReceiveSample"/> into memory (little-endian, data width), raising
    /// RX_DONE. The enabled slots are kept in mono mode too.</summary>
    void Receive(int frames, Func<int, int>? heard = null)
    {
        uint conf = registers.Read(RxConf);
        int slots = RxSlots, bits = RxDataBits, bytes = BytesPerSample(bits);
        var active = ActiveSlots(registers.Read(RxTdmCtrl), slots, false);
        var data = new byte[frames * active.Length * bytes];
        int at = 0;
        for (int f = 0; frames > f; ++f)
            foreach (int slot in active)
            {
                int sample = heard?.Invoke(slot) ?? ReceiveSample?.Invoke(slot) ?? 0;
                for (int i = 0; bytes > i; ++i) data[at++] = (byte)(sample >> (8 * i));
            }
        interruptRaw |= RxDone;
        if (0 < data.Length) PushRx?.Invoke(data, (int)(registers.Read(RxEofNum) & 0xFFF));
    }
}
