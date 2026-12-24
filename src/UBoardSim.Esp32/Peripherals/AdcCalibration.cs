// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The transfer curves of an ESP32-C3's or ESP32-C6's SAR ADC and the factory calibration in its eFuses, both of one chip (a XIAO ESP32C3 and
/// an ESP32-C6, tools/measurements/c3_c6_adc_stream): the curves are what ESP-IDF's curve fitting makes of that chip's eFuses, so a program
/// that reads calibrated millivolts reads the voltage on the pin.
/// </summary>
/// <param name="Millivolts">For each attenuation (0, 2.5, 6, and 12 dB), the calibrated millivolts at the codes of <see cref="Codes"/>.</param>
/// <param name="InitCodes">The eFuses' ADC1_INIT_CODE_ATTEN0 to 3.</param>
/// <param name="VoltageCodes">The eFuses' ADC1_CAL_VOL_ATTEN0 to 3: the code at 400, 550, 750, and 1370 mV less the chip's nominal one.</param>
/// <param name="FirstBit">The bit of eFuse block 2 at which those eight fields of 10 bits start.</param>
public sealed record AdcCalibration(int[][] Millivolts, int[] InitCodes, int[] VoltageCodes, int FirstBit)
{
    /// <summary>The codes at which the curves are known; they are close to straight in between.</summary>
    public static readonly int[] Codes = [0, 500, 1000, 1500, 2000, 2500, 3000, 3500, 4095];

    public static readonly AdcCalibration Esp32C3 = new(
        [
            [0, 109, 219, 327, 436, 544, 653, 761, 889],
            [0, 146, 292, 437, 581, 726, 870, 1013, 1184],
            [0, 204, 407, 609, 810, 1009, 1207, 1404, 1637],
            [0, 383, 763, 1138, 1511, 1881, 2245, 2594, 2984],
        ],
        [391, 531, 555, 672], [-175, -117, -152, -195], 148);

    public static readonly AdcCalibration Esp32C6 = new(
        [
            [0, 137, 274, 411, 549, 686, 823, 960, 1124],
            [0, 181, 363, 545, 726, 908, 1090, 1271, 1487],
            [0, 268, 536, 803, 1071, 1338, 1605, 1872, 2190],
            [0, 513, 1026, 1538, 2049, 2560, 3070, 3579, 4185],
        ],
        [552, 559, 560, 566], [-118, -98, -98, -116], 145);

    /// <summary>The 12-bit code for a voltage at an attenuation (0 to 3); 4095 at the end of the range and above.</summary>
    public uint Code(double volts, uint attenuation)
    {
        int[] curve = Millivolts[attenuation & 3];
        double millivolts = Math.Clamp(1000 * volts, 0, curve[^1]);
        int part = 1;
        while (curve[part] < millivolts) ++part;
        double fraction = (millivolts - curve[part - 1]) / (curve[part] - curve[part - 1]);
        return (uint)Math.Round(Codes[part - 1] + fraction * (Codes[part] - Codes[part - 1]));
    }

    /// <summary>Burns the calibration into the eFuses, as the factory does. A negative VoltageCode has its sign in the field's top bit.</summary>
    public void Burn(Efuse efuse)
    {
        var words = new uint[8];
        words[4] = 1; // BLK_VERSION_MAJOR: calibrated
        int at = FirstBit;
        foreach (int field in InitCodes.Concat(VoltageCodes.Select(code => 0 > code ? 1 << 9 | -code : code)))
            for (int bit = 0; 10 > bit; ++bit, ++at)
                words[at / 32] |= (uint)(field >> bit & 1) << at % 32;
        for (int word = 0; 8 > word; ++word)
            if (0 != words[word]) efuse.SetFactoryWord(2, word, words[word]);
    }
}
