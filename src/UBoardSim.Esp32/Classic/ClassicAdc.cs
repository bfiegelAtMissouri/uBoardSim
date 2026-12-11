// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's SAR ADCs as their RTC controller converts (the SENS registers at 0x3FF48800, which ESP-IDF's
/// one-shot driver and Arduino's analogRead use). With MEAS1_START_FORCE (MEAS2 for ADC2) set, a rising
/// MEAS1_START_SAR converts the channel SAR1_EN_PAD selects at once: MEAS1_DONE_SAR sets and MEAS1_DATA_SAR holds the
/// code. The 12-bit code for a pin's voltage is the one that ESP-IDF's line-fitting calibration
/// (esp_adc/esp32/adc_cali_line_fitting.c, with this chip's eFuse Vref of 1100 mV and the lookup table ESP-IDF uses at
/// 12 dB by default) turns back into the nearest voltage. SAR1_BIT_WIDTH (SAR_START_FORCE bits 0 and 1; bits 2 and 3
/// for ADC2) keeps the top 9 to 12 bits, and with SAR1_DATA_INV clear (SAR2_DATA_INV for ADC2) the code reads
/// inverted, as ESP-IDF's ADC_LL_DATA_INVERT_DEFAULT implies. Noise, nonlinearity beyond Espressif's fit, chip-to-chip
/// spread, and the conversion time are not modeled.
/// </summary>
public static class ClassicAdc
{
    /// <summary>The GPIO of each ADC1 channel (ESP-IDF soc/esp32/include/soc/adc_channel.h).</summary>
    public static readonly int[] Adc1Pins = [36, 37, 38, 39, 32, 33, 34, 35];
    /// <summary>The GPIO of each ADC2 channel.</summary>
    public static readonly int[] Adc2Pins = [4, 0, 2, 15, 13, 12, 14, 27, 25, 26];

    const int Vref = 1100;
    static readonly uint[] Adc1Scale = [57431, 76236, 105481, 196602], Adc2Scale = [57236, 76175, 105678, 197170];
    static readonly uint[] Adc1Offset = [75, 78, 107, 142], Adc2Offset = [63, 66, 89, 128];
    const int LutLow = 2880, LutStep = 64, LutVrefLow = 1000, LutVrefHigh = 1200;
    static readonly int[] Adc1LutLow =
        [2240, 2297, 2352, 2405, 2457, 2512, 2564, 2616, 2664, 2709, 2754, 2795, 2832, 2868, 2903, 2937, 2969, 3000, 3030, 3060];
    static readonly int[] Adc1LutHigh =
        [2667, 2706, 2745, 2780, 2813, 2844, 2873, 2901, 2928, 2956, 2982, 3006, 3032, 3059, 3084, 3110, 3135, 3160, 3184, 3209];
    static readonly int[] Adc2LutLow =
        [2238, 2293, 2347, 2399, 2451, 2507, 2561, 2613, 2662, 2710, 2754, 2792, 2831, 2869, 2904, 2937, 2968, 2999, 3029, 3059];
    static readonly int[] Adc2LutHigh =
        [2657, 2698, 2738, 2774, 2807, 2838, 2867, 2894, 2921, 2946, 2971, 2996, 3020, 3043, 3067, 3092, 3116, 3139, 3162, 3185];

    static readonly int[]?[] tables = new int[]?[8];

    /// <summary>The calibrated millivolts ESP-IDF gives for a 12-bit code at an attenuation (0 to 3, 0 to 12 dB).
    /// </summary>
    public static int Millivolts(uint raw, uint attenuation, bool adc2)
    {
        int a = (int)(attenuation & 3);
        uint coeffA = (uint)(Vref * (adc2 ? Adc2Scale : Adc1Scale)[a] / 4096);
        uint coeffB = (adc2 ? Adc2Offset : Adc1Offset)[a];
        int linear = (int)((coeffA * raw + 32768) / 65536 + coeffB);
        if (3 != a || LutLow > raw) return linear;
        var low = adc2 ? Adc2LutLow : Adc1LutLow;
        var high = adc2 ? Adc2LutHigh : Adc1LutHigh;
        int i = ((int)raw - LutLow) / LutStep;
        int x2 = LutVrefHigh - Vref, x1 = Vref - LutVrefLow;
        int y2 = (i + 1) * LutStep + LutLow - (int)raw, y1 = (int)raw - (i * LutStep + LutLow);
        int lut = low[i] * x2 * y2 + high[i] * x1 * y2 + low[i + 1] * x2 * y1 + high[i + 1] * x1 * y1;
        lut = (lut + (LutVrefHigh - LutVrefLow) * LutStep / 2) / ((LutVrefHigh - LutVrefLow) * LutStep);
        if (LutLow + LutStep < raw) return lut;
        int x = (int)raw - LutLow;
        return (linear * LutStep + lut * x - linear * x + LutStep / 2) / LutStep;
    }

    /// <summary>The 12-bit code whose calibrated reading is nearest <paramref name="volts"/>.</summary>
    public static uint Code(double volts, uint attenuation, bool adc2)
    {
        int index = (int)(attenuation & 3) + (adc2 ? 4 : 0);
        var table = tables[index];
        if (null == table)
        {
            table = new int[4096];
            for (uint raw = 0; 4096 > raw; ++raw) table[raw] = Millivolts(raw, attenuation, adc2);
            tables[index] = table;
        }
        long want = (long)Math.Round(Math.Max(0, volts) * 1000);
        uint best = 0;
        long bestError = long.MaxValue;
        for (uint raw = 0; 4096 > raw; ++raw)
        {
            long error = Math.Abs(table[raw] - want);
            if (error < bestError) (best, bestError) = (raw, error);
        }
        return best;
    }

    /// <summary>
    /// A write to SENS_SAR_MEAS_START1 or SENS_SAR_MEAS_START2: SAR_EN_PAD (bits 19 to 30) picks the channel, a rising
    /// MEAS_START_SAR (bit 17) with MEAS_START_FORCE (bit 18) converts, and MEAS_DONE_SAR (bit 16) with MEAS_DATA_SAR
    /// (bits 0 to 15) carry the result. Returns the register value to store.
    /// </summary>
    internal static uint Measure(uint previous, uint value, uint attenuations, uint widthCode, bool invert, bool adc2,
        Func<int, double> pinVolts)
    {
        uint result = value & ~0x1_FFFFu;
        bool start = 0 != (value & (1u << 17));
        if (!start || 0 == (value & (1u << 18))) return result | (previous & 0x1_FFFF & (start ? ~0u : 0xFFFFu));
        if (0 != (previous & (1u << 17))) return result | (previous & 0x1_FFFF);
        uint pads = (value >> 19) & 0xFFF;
        var pins = adc2 ? Adc2Pins : Adc1Pins;
        uint code = 0;
        if (0 != pads)
        {
            int channel = System.Numerics.BitOperations.TrailingZeroCount(pads);
            if (pins.Length > channel)
                code = Code(pinVolts(pins[channel]), (attenuations >> (2 * channel)) & 3, adc2);
        }
        int bits = 9 + (int)(widthCode & 3);
        code >>= 12 - bits;
        if (!invert) code = ~code & ((1u << bits) - 1);
        return result | 1u << 16 | code;
    }
}
