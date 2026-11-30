// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/sar_adc.rs, rtc_cntl.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and Mattia
// Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The ESP32-S3's SAR ADCs as their RTC controller converts (the SENS registers in the RTC_CNTL block, which ESP-IDF's
/// one-shot driver uses): a rising START converts the channel EN_PAD selects at once. The code for a pin's voltage is
/// the one that ESP-IDF's curve-fitting calibration, with the eFuse calibration this chip model has, turns back into the
/// nearest voltage; so a program that reads calibrated millivolts reads the voltage on the pin to within a code. Noise,
/// nonlinearity beyond Espressif's fitted curve, and chip-to-chip spread are not modeled. ADC1 channel n is GPIO n + 1;
/// ADC2 channel n is GPIO n + 11.
/// </summary>
public static class SarAdc
{
    // Espressif's curve-fitting error coefficients for the S3 (ESP-IDF esp_adc/esp32s3/curve_fitting_coefficients.c):
    // per attenuation, up to 5 terms of (numerator, denominator, sign) of a polynomial in the uncorrected millivolts.
    static readonly (ulong Numerator, ulong Denominator, int Sign)[][] Adc1Coefficients =
    [
        [(27856531419538344, 10000000000000000, -1), (50871540569528, 10000000000000000, -1), (9798249589, 1000000000000000, 1)],
        [(29831022915028695, 10000000000000000, -1), (49393185868806, 10000000000000000, -1), (101379430548, 10000000000000000, 1)],
        [(23285545746296417, 10000000000000000, -1), (147640181047414, 10000000000000000, -1), (208385525314, 10000000000000000, 1)],
        [(644403418269478, 1000000000000000, -1), (644334888647536, 10000000000000000, -1), (1297891447611, 10000000000000000, 1), (70769718, 1000000000000000, -1), (13515, 1000000000000000, 1)],
    ];
    static readonly (ulong Numerator, ulong Denominator, int Sign)[][] Adc2Coefficients =
    [
        [(25668651654328927, 10000000000000000, -1), (1353548869615, 10000000000000000, 1), (36615265189, 10000000000000000, 1)],
        [(23690184690298404, 10000000000000000, -1), (66319894226185, 10000000000000000, -1), (118964995959, 10000000000000000, 1)],
        [(9452499397020617, 10000000000000000, -1), (200996773954387, 10000000000000000, -1), (259011467956, 10000000000000000, 1)],
        [(12247719764336924, 10000000000000000, 1), (755717904943462, 10000000000000000, -1), (1478791187119, 10000000000000000, 1), (79672528, 1000000000000000, -1), (15038, 1000000000000000, 1)],
    ];

    /// <summary>The calibrated millivolts ESP-IDF gives for a 12-bit reading at an attenuation (0 to 3, 0 to 12 dB).
    /// </summary>
    public static int Millivolts(uint raw, uint attenuation, bool adc2)
    {
        int a = (int)(attenuation & 3);
        uint digital = adc2 ? new uint[] { 3240, 2410, 1720, 915 }[a] : new uint[] { 3200, 2400, 1700, 900 }[a];
        const uint calibrationMillivolts = 850;
        ulong voltage = adc2
            ? raw * (ulong)(65536 * calibrationMillivolts / digital) / 65536
            : (ulong)unchecked(raw * (1_000_000 * calibrationMillivolts / digital)) / 1_000_000;
        if (0 == voltage) return 0;
        ulong power = 1;
        int error = 0;
        foreach (var (numerator, denominator, sign) in (adc2 ? Adc2Coefficients : Adc1Coefficients)[a])
        {
            error = unchecked(error + (int)(power * numerator / denominator) * sign);
            power = unchecked(power * voltage);
        }
        return unchecked((int)voltage - error);
    }

    /// <summary>The 12-bit code whose calibrated reading is nearest <paramref name="volts"/>.</summary>
    public static uint Code(double volts, uint attenuation, bool adc2)
    {
        long want = (long)(Math.Max(0, volts) * 1000);
        uint best = 0;
        long bestError = long.MaxValue;
        for (uint raw = 0; 4096 > raw; ++raw)
        {
            long error = Math.Abs(Millivolts(raw, attenuation, adc2) - want);
            if (error < bestError) (best, bestError) = (raw, error);
        }
        return best;
    }

    /// <summary>
    /// A write to SENS_SAR_MEAS1_CTRL2 or SENS_SAR_MEAS2_CTRL2: EN_PAD (bits 19 to 30) picks the channel, a rising
    /// START (bit 17) converts, and DONE (bit 16) with DATA (bits 0 to 15) carry the result. Returns the register value
    /// to store.
    /// </summary>
    internal static uint Measure(uint previous, uint value, uint attenuations, bool adc2, Func<int, double> pinVolts)
    {
        uint result = value & ~0x1_FFFFu;
        if (0 == (value & (1u << 17))) return result | (value & 0xFFFF);
        if (0 != (previous & (1u << 17))) return result | (previous & 0x1_FFFF);
        uint pads = (value >> 19) & 0xFFF;
        uint code = 0;
        if (0 != pads)
        {
            int channel = System.Numerics.BitOperations.TrailingZeroCount(pads);
            uint attenuation = (attenuations >> (2 * channel)) & 3;
            if (10 > channel) code = Code(pinVolts(channel + (adc2 ? 11 : 1)), attenuation, adc2);
        }
        return result | 1u << 16 | code;
    }
}
