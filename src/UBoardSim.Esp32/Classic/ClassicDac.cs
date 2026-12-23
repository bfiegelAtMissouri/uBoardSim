// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Register fields from ESP-IDF soc/esp32/register/soc/rtc_io_reg.h and sens_reg.h; ESP32 Technical Reference Manual section
// 31.4.

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's two 8-bit DACs, on GPIO25 and GPIO26. RTCIO_PAD_DACn's DAC_XPD_FORCE and XPD_DAC turn a channel on, and
/// its voltage is 3.3 V times the code over 255. The code is the register's PDACn_DAC, or with SENS_SAR_DAC_CTRL1's DAC_DIG_FORCE
/// the one I2S0's transmitter gives (ClassicI2s.Analog.cs), whatever DAC_CW_ENn is, since ESP-IDF's driver leaves that at its
/// reset value of 1; or with SENS_SAR_DAC_CTRL2's DAC_CW_ENn the
/// cosine generator's: SW_FSTEP / 65536 cycles of the wave in a cycle of the 8 MHz clock, from the wave's top when SW_TONE_EN is
/// set, scaled down by DAC_SCALEn, offset by DAC_DCn, held between -128 and 127, and with bits inverted by DAC_INVn (2, the top
/// bit, gives the code). The output's error near 0 V and 3.3 V, and turning a channel on by the
/// ADC's sampling are not modeled.
/// </summary>
/// <param name="readRtc">Reads the RTC block (RTC_IO at 0x400, SENS at 0x800).</param>
/// <param name="seconds">The time.</param>
public sealed class ClassicDac(Func<uint, uint> readRtc, Func<double> seconds)
{
    /// <summary>GPIO25 and GPIO26.</summary>
    public const int Pin0 = 25, Pin1 = 26;
    public const double SupplyVolts = 3.3;
    /// <summary>SENS_SAR_DAC_CTRL1, whose writes <see cref="ToneWritten"/> follows.</summary>
    public const uint ToneControl = 0x898;
    const uint PadDac0 = 0x484, WaveControl = 0x89C;
    const uint StreamEnable = 1u << 22;
    const uint PowerOn = 1u << 18 | 1u << 10, ToneEnable = 1u << 16;
    const double ClockHz = 8_000_000;

    // The wave's place in its cycle (0 to 1) at a time, and its frequency from then on.
    double phase, phaseAt, toneHz;

    /// <summary>The code I2S0 gives a DAC (0 or 1).</summary>
    public Func<int, byte> StreamCode { get; set; } = _ => 0;

    /// <summary>To be called after a write to SENS_SAR_DAC_CTRL1.</summary>
    public void ToneWritten()
    {
        uint control = readRtc(ToneControl);
        double now = seconds();
        phase = 0 == (control & ToneEnable) ? 0 : PhaseNow(now);
        phaseAt = now;
        toneHz = 0 == (control & ToneEnable) ? 0 : (control & 0xFFFF) * ClockHz / 65536;
    }

    double PhaseNow(double now) => (phase + (now - phaseAt) * toneHz) % 1;

    /// <summary>The voltage a DAC gives <paramref name="pin"/>, or null when none is on there.</summary>
    public double? Volts(int pin)
    {
        if (Pin0 != pin && Pin1 != pin) return null;
        int channel = pin - Pin0;
        uint pad = readRtc(PadDac0 + 4 * (uint)channel);
        if (PowerOn != (pad & PowerOn)) return null;
        if (0 != (readRtc(ToneControl) & StreamEnable)) return SupplyVolts * StreamCode(channel) / 255;
        uint wave = readRtc(WaveControl);
        int code = 0 == (wave & (1u << (24 + channel))) ? (int)(pad >> 19 & 0xFF) : WaveCode(wave, channel);
        return SupplyVolts * code / 255;
    }

    int WaveCode(uint wave, int channel)
    {
        int scale = (int)(wave >> (16 + 2 * channel)) & 3, offset = (sbyte)(wave >> (8 * channel));
        int cosine = (int)Math.Round(127 * Math.Cos(2 * Math.PI * PhaseNow(seconds())));
        int code = Math.Clamp((cosine >> scale) + offset, -128, 127) & 0xFF;
        return ((wave >> (20 + 2 * channel)) & 3) switch { 1 => code ^ 0xFF, 2 => code ^ 0x80, 3 => code ^ 0x7F, _ => code };
    }
}
