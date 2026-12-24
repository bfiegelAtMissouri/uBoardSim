// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-S3 Technical Reference Manual, chapter 28 (I2S Controller), its PDM modes; fields from ESP-IDF
// soc/esp32s3/register/soc/i2s_reg.h; the filters and levels as a Feather ESP32-S3 TFT's I2S0 showed them
// (tools/measurements/s3_pdm).

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The lines of the PDM modes and the master clock. The PDM clock is on the word select's signal, high for 3 of its 8 master clocks.
/// The transmitter's data changes as the clock falls, to the first slot's bit, which is there at the rise; in stereo on one line it
/// changes at the rise too, to the second slot's. In the converter mode with two lines each slot has its own. The receiver takes
/// the first slot's bit as its clock falls and the second's as it rises.
/// </summary>
public sealed partial class I2s
{
    const uint TxPcm2PdmConf = 0x40;
    const uint HighPassBypass = 1u << 0, TwoLines = 1u << 23, ConverterMode = 1u << 24;
    /// <summary>The mean of the bits, from -1 to 1, that a full-scale sample gives with every IN_SHIFT at 1, and the sample that
    /// bits all high would give.</summary>
    const double PdmGain = 0.944, PdmHigh = 30935;
    const double PdmClockHigh = 3.0 / 8;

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

    readonly PdmSlot[] pdmSlots = new PdmSlot[2];
    PdmFilter[] pdmFilters = [new(), new()];
    readonly int[] pdmHeard = new int[2];
    double pdmPart;
    bool secondData;
    bool masterClock;
    double masterEdgeAt;

    /// <summary>Whether something follows the master clock.</summary>
    Func<bool>? masterClockWatched;
    Action<double>? masterClockChanged;

    bool IsPdm(bool receiver) => 0 != (registers.Read(receiver ? RxConf : TxConf) & PdmEnable);

    void BeginPdm(bool receiver)
    {
        if (receiver)
        {
            pdmFilters = [new(), new()];
            Array.Clear(pdmHeard);
            return;
        }
        Array.Clear(pdmSlots);
        pdmPart = 1; // the first clock takes a frame
    }

    void PdmEdge(bool receiver, Lines half, double age)
    {
        if (receiver) waiting.Add((age / ApbHz, half.Clock ? 0 : 1));
        half.Clock = half.Select = !half.Clock;
        LineChanged?.Invoke(receiver, 1, age / ApbHz);
        if (receiver) return;
        uint conf = registers.Read(TxPcm2PdmConf);
        bool twoLines = 0 != (conf & ConverterMode) && 0 != (conf & TwoLines);
        if (!half.Clock)
        {
            if (1 <= pdmPart)
            {
                pdmPart -= 1;
                NextPdmFrame(conf);
                if (!TxRunning) return;
            }
            SetData(half, pdmSlots[0].Modulator.Next(pdmPart), age);
            if (twoLines && pdmSlots[1].Modulator.Next(pdmPart) is var second && second != secondData)
            {
                secondData = second;
                LineChanged?.Invoke(false, 3, age / ApbHz);
            }
            uint conf1 = registers.Read(TxPcm2PdmConf1);
            if (0 != (conf1 & 0x3FF)) pdmPart += (conf1 >> 10 & 0x3FF) / (64.0 * (conf1 & 0x3FF));
            return;
        }
        if (!twoLines && 0 == (registers.Read(TxConf) & MonoBit)) SetData(half, pdmSlots[1].Modulator.Next(pdmPart), age);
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
        double hz = 0 != (registers.Read(RxClkm) & 1u << 29) ? MasterClock(RxClkm, RxClkmDiv) : MasterClock(TxClkm, TxClkmDiv);
        if (0 >= hz) return;
        double length = ApbHz / hz / 2;
        for (masterEdgeAt = Math.Max(masterEdgeAt, from); masterEdgeAt <= now; masterEdgeAt += length)
        {
            masterClock = !masterClock;
            masterClockChanged?.Invoke((now - masterEdgeAt) / ApbHz);
        }
    }
}
