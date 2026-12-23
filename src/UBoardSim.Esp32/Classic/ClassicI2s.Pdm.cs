// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual section 22.4.7 (I2S PDM); fields from ESP-IDF soc/esp32/register/soc/i2s_reg.h, and
// the clocks and the order of the channels from ESP-IDF v5.1's i2s_pdm.c and I2S guide.

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// I2S0's pulse density modulation. WS carries the PDM clock, at BCK's frequency, and the data line a bit in each half of its period:
/// the left channel's while the clock is low and the right's while it is high. A receiver takes a bit as its half ends.
/// <para>
/// The transmitter (TX_PDM_EN with PCM2PDM_CONV_EN) takes a 16-bit sample of each channel every 64 * I2S_TX_PDM_FP / I2S_TX_PDM_FS
/// periods and sends bits whose mean is the sample's value, from -1 (all low) to 1. The four filter stages' IN_SHIFTs scale it by a
/// half, 1, 2, or 4 each. The receiver (RX_PDM_EN with PDM2PCM_CONV_EN), as a master or a slave, makes a sample from 64 periods, or
/// 128 with RX_PDM_SINC_DSR_16_EN. In the two-channel modes the left sample is a word's low half, or its high half with
/// I2S_TX_MSB_RIGHT or I2S_RX_MSB_RIGHT, as ESP-IDF's guide has it with those bits clear.
/// </para>
/// The manual names the filters but not their responses: here the transmitter goes in a straight line from one sample to the next and
/// has a second-order modulator, the receiver a third-order sinc filter, and neither the high-pass filter, TX_PDM_PRESCALE, nor
/// TX_PDM_SINC_OSR2 has an effect. Not modeled: the modes without the conversion, and the transmitter as a slave.
/// </summary>
public sealed partial class ClassicI2s
{
    const uint TransmitPdm = 0b0101, ReceivePdm = 0b1010, Decimate128 = 1u << 24;
    const int Order = 3;

    /// <summary>I2S0, which alone has PDM and the ADC and DAC mode.</summary>
    public bool IsI2s0 { get; init; }

    bool SendsPdm => IsI2s0 && TransmitPdm == (ram.Read(0xB4) & TransmitPdm);
    bool ReceivesPdm => IsI2s0 && ReceivePdm == (ram.Read(0xB4) & ReceivePdm);

    /// <summary>One channel's modulator: the sample before this one and this one, and the last two bits' errors.</summary>
    struct Modulator
    {
        public double From, To;
        double error, errorBefore;

        public bool Next(double part)
        {
            double wanted = From + (To - From) * part - 2 * error + errorBefore;
            bool bit = 0 <= wanted;
            (errorBefore, error) = (error, Math.Clamp((bit ? 1 : -1) - wanted, -2, 2));
            return bit;
        }
    }

    // The transmitter: the time since the clock's last edge, the part of the sample's time that has passed, and the lines.
    Modulator leftModulator, rightModulator;
    double pdmTicks, pdmPart;
    bool pdmClock, pdmData;

    // The receiver: the time since its clock's last edge, each channel's integrators and differences, and the bits taken.
    double receivedPdmTicks;
    readonly long[,] sums = new long[2, Order], differences = new long[2, Order];
    readonly uint[] filtered = new uint[2];
    int pdmBits;

    void ResetPdm(bool receiver)
    {
        if (receiver)
        {
            Array.Clear(sums);
            Array.Clear(differences);
            (receivedPdmTicks, pdmBits) = (0, 0);
            return;
        }
        (leftModulator, rightModulator, pdmTicks, pdmPart) = (default, default, 0, 0);
    }

    /// <summary>Half a period of BCK, in APB ticks.</summary>
    double HalfClock(uint divider)
    {
        var (period, scale) = FrameTime(1, divider);
        return period / 4.0 / scale;
    }

    double ScaledSample(uint sample)
    {
        double value = (int)sample / 2147483648.0;
        for (int shift = 16; 24 > shift; shift += 2) value *= (ram.Read(0xB4) >> shift & 3) switch { 0 => 0.5, 1 => 1, 2 => 2, _ => 4 };
        return Math.Clamp(value, -1, 1);
    }

    /// <summary>The next samples' values.</summary>
    void NextPdmSamples()
    {
        for (; 0 < frameWords; --frameWords) Pop();
        if (sending) ++FramesSent;
        Refill();
        sending = TakeSamples() || !StopWhenEmpty;
        var (toLeft, toRight) = OneChannel ? (left, right) : (right, left);
        (leftModulator.From, leftModulator.To) = (leftModulator.To, ScaledSample(toLeft));
        (rightModulator.From, rightModulator.To) = (rightModulator.To, ScaledSample(toRight));
    }

    /// <summary>The part of a sample's time that half a period is.</summary>
    double PdmStep => ram.Read(0xB8) is var config && 0 != (config >> 10 & 0x3FF) ? (config & 0x3FF) / (128.0 * (config >> 10 & 0x3FF)) : 0;

    void TickPdm(ulong ticks)
    {
        double length = HalfClock(ram.Read(0xB0) & 0x3F), step = PdmStep, perSecond = apbHz();
        bool watched = Watched;
        pdmTicks += ticks;
        for (; length <= pdmTicks; pdmTicks -= length)
        {
            if (!sending)
            {
                NextPdmSamples();
                if (!sending)
                {
                    pdmTicks %= length;
                    return;
                }
            }
            double age = (pdmTicks - length) / perSecond;
            pdmClock = !pdmClock;
            if (watched)
            {
                gpio!.Report(selectSignal, age);
                bool bit = pdmClock ? rightModulator.Next(pdmPart) : leftModulator.Next(pdmPart);
                if (bit != pdmData)
                {
                    pdmData = bit;
                    gpio.Report(dataSignal, age);
                }
            }
            pdmPart += step;
            if (1 > pdmPart) continue;
            pdmPart -= 1;
            NextPdmSamples();
        }
    }

    ulong PdmDeadline() => (ulong)Math.Max(0, Math.Ceiling(Math.Ceiling((1 - pdmPart) / Math.Max(PdmStep, 1e-6)) * HalfClock(ram.Read(0xB0) & 0x3F) - pdmTicks));

    void TickReceivedPdm(ulong ticks)
    {
        double length = HalfClock(ram.Read(0xB0) >> 6 & 0x3F);
        receivedPdmTicks += ticks;
        for (; length <= receivedPdmTicks; receivedPdmTicks -= length)
        {
            double age = (receivedPdmTicks - length) / apbHz();
            MoveReceiverLines(receiverClock, !receiverSelect, age);
            waiting.Add((age, receiverSelect));
        }
    }

    int Decimation => 0 != (ram.Read(0xB4) & Decimate128) ? 128 : 64;

    ulong ReceivedPdmDeadline() =>
        (ulong)Math.Max(0, Math.Ceiling((2 * Decimation - pdmBits) * HalfClock(ram.Read(0xB0) >> 6 & 0x3F) - receivedPdmTicks));

    /// <summary>The receiver takes a bit as its clock changes: the left channel's at a rise, the right's at a fall.</summary>
    void TakePdmBit(bool clock, bool data)
    {
        int channel = clock ? 0 : 1;
        long value = data ? 1 : -1;
        for (int n = 0; Order > n; ++n) value = sums[channel, n] += value;
        ++pdmBits;
        if (2 * Decimation - 2 >= pdmBits) return;
        for (int n = 0; Order > n; ++n)
        {
            long before = differences[channel, n];
            differences[channel, n] = value;
            value -= before;
        }
        double level = (double)value / ((long)Decimation * Decimation * Decimation);
        filtered[channel] = (uint)(short)Math.Clamp(Math.Round(level * 32768), short.MinValue, short.MaxValue) << 16;
        if (2 * Decimation > pdmBits) return;
        pdmBits = 0;
        KeepSamples(filtered[1], filtered[0]);
    }
}
