// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 28 (I2S Controller), its PDM modes; fields from ESP-IDF
// soc/esp32s3/register/soc/i2s_reg.h; the filters and levels as a Feather ESP32-S3 TFT's I2S0 showed them
// (tools/measurements/s3_pdm).

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The lines of the PDM modes and the master clock. The PDM clock is on the word select's signal, high for 3 of its 8 master clocks.
/// The transmitter's data changes to the first slot's bit 3 master clocks after the clock falls, so it is there at the rise; in stereo on
/// one line it changes 2 after the rise to the second slot's, which is there at the fall. In mono the ESP32-C3 and ESP32-C6 send silence as
/// the second slot (<see cref="MonoSendsSilence"/>), and the ESP32-S3 keeps the first slot's bit. In the converter mode a line has one slot's
/// bits alone. The receiver takes the first slot's bit as its clock falls and the second's as it rises. Without the converters (PCM2PDM_CONV_EN,
/// PDM2PCM_EN) memory holds the bits themselves, most significant first, the clock is the bit clock over 2, high for half of it, and the
/// transmitter sends the first slot's word alone, or low in mono, changing at the clock's rise.
/// </summary>
public sealed partial class I2s
{
    const uint TxPcm2PdmConf = 0x40;
    const uint HighPassBypass = 1u << 0, TwoLines = 1u << 23, ConverterMode = 1u << 24;
    /// <summary>The mean of the bits, from -1 to 1, that a full-scale sample gives with every IN_SHIFT at 1, and the sample that
    /// bits all high would give.</summary>
    const double PdmGain = 0.944, PdmHigh = 30935;
    const double PdmClockHigh = 3.0 / 8;
    /// <summary>The bits of a slot's word in a raw PDM mode.</summary>
    const int RawBits = 16;
    const uint TxConverterEnable = 1u << 25, RxConverterEnable = 1u << 21;

    /// <summary>A slot's transmitter: its high-pass filter's two stages, its modulator, and its bit.</summary>
    struct PdmSlot
    {
        double firstIn, firstOut, secondOut;
        public PdmModulator Modulator;

        /// <summary>Two first-order stages with their poles at (504 + IIR_HP_MULT12) / 512.</summary>
        public double HighPass(double sample, uint conf1)
        {
            double first = (504 + (conf1 >> 23 & 7)) / 512.0 * (firstOut + sample - firstIn);
            double second = (504 + (conf1 >> 20 & 7)) / 512.0 * (secondOut + first - firstOut);
            (firstIn, firstOut, secondOut) = (sample, first, second);
            return second;
        }
    }

    /// <summary>
    /// A slot's receiver. A fourth-order sinc filter takes 8 bits, or 16, for each of its outputs, and wraps to 0 at its full scale,
    /// so bits that stay high read as bits that stay low do. Three half-band stages, of two all-pass sections each, make a sample
    /// of 8 outputs. The board's samples after a step fix the last stage's sections; the first two are taken to be the same.
    /// </summary>
    sealed class PdmFilter
    {
        const int Order = 4, Stages = 3;
        const double Even = 0.12, Odd = 0.56;

        readonly ulong[] sums = new ulong[Order], before = new ulong[Order];
        readonly double[] held = new double[Stages];
        readonly double[,] sectionIn = new double[Stages, 2], sectionOut = new double[Stages, 2];
        int bits, outputs = 4; // the first sample comes after half of its outputs, and is close to 0

        /// <summary>Takes a bit; gives a sample when it completes one.</summary>
        public int? Take(bool bit, int each)
        {
            ulong value = bit ? 1u : 0;
            for (int n = 0; Order > n; ++n) value = sums[n] += value;
            if (each > ++bits) return null;
            bits = 0;
            for (int n = 0; Order > n; ++n) (value, before[n]) = (value - before[n], value);
            uint scale = (uint)(each * each * each * each);
            double level = 2.0 * (value % scale) / scale - 1;
            int position = outputs++;
            for (int stage = 0; Stages > stage; ++stage, position >>= 1)
            {
                if (0 == (position & 1))
                {
                    held[stage] = level;
                    return null;
                }
                level = (Section(stage, 0, Even, level) + Section(stage, 1, Odd, held[stage])) / 2;
            }
            return (int)Math.Clamp(Math.Round(level * PdmHigh), short.MinValue, short.MaxValue);
        }

        double Section(int stage, int section, double factor, double value)
        {
            double result = factor * (value - sectionOut[stage, section]) + sectionIn[stage, section];
            (sectionIn[stage, section], sectionOut[stage, section]) = (value, result);
            return result;
        }
    }

    /// <summary>Whether mono PDM on one line has a silent second slot.</summary>
    public bool MonoSendsSilence { get; init; }

    readonly PdmSlot[] pdmSlots = new PdmSlot[2];
    PdmFilter[] pdmFilters = [new(), new()];
    readonly int[] pdmHeard = new int[2];
    double pdmPart;
    // The bits left of the raw word being sent, and those taken of the raw words being received.
    int rawSent, rawTaken;
    bool rawBegun;
    bool secondData;
    bool masterClock;
    double masterEdgeAt;

    /// <summary>Whether something follows the master clock.</summary>
    Func<bool>? masterClockWatched;
    Action<double>? masterClockChanged;

    bool IsPdm(bool receiver) => 0 != (registers.Read(receiver ? RxConf : TxConf) & PdmEnable);

    /// <summary>Whether a half runs in a PDM mode without its converter. On the ESP32-C3 and ESP32-C6 the receiver has none.</summary>
    bool IsRawPdm(bool receiver) => IsPdm(receiver)
        && 0 == (receiver ? registers.Read(RxConf) & RxConverterEnable : registers.Read(TxPcm2PdmConf) & TxConverterEnable);

    void BeginPdm(bool receiver)
    {
        if (receiver)
        {
            pdmFilters = [new(), new()];
            Array.Clear(pdmHeard);
            rawTaken = 0;
            return;
        }
        Array.Clear(pdmSlots);
        pdmPart = 1; // the first clock takes a frame
        rawSent = 0;
        rawBegun = false;
    }

    /// <summary>What part of the clock's period passes from one of the converted transmitter's four steps to the next: from the clock's
    /// fall to the first slot's bit, on to its rise, to the second slot's bit, and to the next fall.</summary>
    static double PdmStepLength(int step) => step switch { 0 => 3, 3 => 1, _ => 2 } / 8.0;

    /// <summary>The clock's next edge, or with the transmitter's converter one of its steps. Returns the part of the clock's period to
    /// the one after it.</summary>
    double PdmEdge(bool receiver, Lines half, double age)
    {
        if (!receiver && !IsRawPdm(false)) return PdmStep(half, age);
        if (receiver || (rawBegun && SharesClocks && IsRawPdm(true))) waiting.Add((age / ApbHz, half.Clock ? 0 : 1));
        TurnPdmClock(receiver, half, age);
        double high = IsRawPdm(receiver) ? 0.5 : PdmClockHigh;
        if (!half.Clock) return 1 - high;
        if (receiver) return high;
        if (0 == rawSent)
        {
            Transmit(1);
            if (!TxRunning) return high;
            (rawSent, rawBegun) = (RawBits, true);
        }
        --rawSent;
        SetData(half, 0 == (registers.Read(TxConf) & MonoBit) && 0 != (sent[0] >> rawSent & 1), age);
        return high;
    }

    void TurnPdmClock(bool receiver, Lines half, double age)
    {
        half.Clock = half.Select = !half.Clock;
        LineChanged?.Invoke(receiver, 1, age / ApbHz);
    }

    double PdmStep(Lines half, double age)
    {
        int step = half.Step;
        half.Step = (step + 1) % 4;
        double length = PdmStepLength(step);
        if (0 == (step & 1))
        {
            TurnPdmClock(false, half, age);
            return length;
        }
        uint conf = registers.Read(TxPcm2PdmConf);
        if (3 == step)
        {
            if (0 == (conf & ConverterMode) && (MonoSendsSilence || 0 == (registers.Read(TxConf) & MonoBit))) SetData(half, pdmSlots[1].Modulator.Next(pdmPart), age);
            return length;
        }
        if (1 <= pdmPart)
        {
            pdmPart -= 1;
            NextPdmFrame(conf);
            if (!TxRunning) return length;
        }
        SetData(half, pdmSlots[0].Modulator.Next(pdmPart), age);
        if (0 != (conf & ConverterMode) && 0 != (conf & TwoLines) && pdmSlots[1].Modulator.Next(pdmPart) is var second && second != secondData)
        {
            secondData = second;
            LineChanged?.Invoke(false, 3, age / ApbHz);
        }
        uint conf1 = registers.Read(TxPcm2PdmConf1);
        if (0 != (conf1 & 0x3FF)) pdmPart += (conf1 >> 10 & 0x3FF) / (64.0 * (conf1 & 0x3FF));
        return length;
    }

    void SetData(Lines half, bool level, double age)
    {
        if (level == half.Data) return;
        half.Data = level;
        LineChanged?.Invoke(false, 2, age / ApbHz);
    }

    /// <summary>Takes a frame from memory through the high-pass filter to the modulators. Each stage's IN_SHIFT halves the
    /// value, leaves it, doubles it, or takes it four times.</summary>
    void NextPdmFrame(uint conf)
    {
        Transmit(1);
        double scale = PdmGain / 32768;
        for (int shift = 13; 21 > shift; shift += 2) scale *= (1 << (int)(conf >> shift & 3)) / 2.0;
        uint conf1 = registers.Read(TxPcm2PdmConf1);
        for (int slot = 0; pdmSlots.Length > slot && sent.Length > slot; ++slot)
        {
            ref PdmSlot to = ref pdmSlots[slot];
            double sample = sent[slot];
            if (0 == (conf & HighPassBypass)) sample = to.HighPass(sample, conf1);
            (to.Modulator.From, to.Modulator.To) = (to.Modulator.To, Math.Clamp(sample * scale, -1, 1));
        }
    }

    void TakePdmBit(int slot)
    {
        if (IsRawPdm(true))
        {
            pdmHeard[slot] = pdmHeard[slot] << 1 | (dataInput ? 1 : 0);
            if (0 == slot || RawBits > ++rawTaken) return;
            rawTaken = 0;
            if (null == DataLine?.Invoke()) Receive(1);
            else Receive(1, of => pdmHeard[of]);
            return;
        }
        if (pdmFilters[slot].Take(dataInput, 0 != (registers.Read(RxConf) & RxPdmDownsample16) ? 16 : 8) is not int sample) return;
        pdmHeard[slot] = sample;
        if (0 == slot) return;
        if (null == DataLine?.Invoke()) Receive(1);
        else Receive(1, of => pdmHeard[of]);
    }

    /// <summary>The master clock's edges: the transmitter's clock, or the receiver's with MCLK_SEL (RX_CLKM_CONF bit 29), divided
    /// from its source. It runs whether or not a half does.</summary>
    void MoveMasterClock(double from)
    {
        if (true != masterClockWatched?.Invoke())
        {
            masterEdgeAt = now;
            return;
        }
        double hz = 0 != (ClockRegister(RxClkm) & 1u << 29) ? MasterClock(RxClkm, RxClkmDiv) : MasterClock(TxClkm, TxClkmDiv);
        if (0 >= hz) return;
        double length = ApbHz / hz / 2;
        for (masterEdgeAt = Math.Max(masterEdgeAt, from); masterEdgeAt <= now; masterEdgeAt += length)
        {
            masterClock = !masterClock;
            masterClockChanged?.Invoke((now - masterEdgeAt) / ApbHz);
        }
    }
}
