// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "OSCCAL - Oscillator
// Calibration Register"; the frequencies were measured on an ATmega328P (tools/measurements/g6_osccal) and an
// ATtiny2313A (tools/measurements/t2313_audit).

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// OSCCAL, the calibrated RC oscillator's calibration register: its data address, and the oscillator's frequency at
/// each OSCCAL value where that was measured. A reset loads the chip's calibration byte into OSCCAL.
/// </summary>
public sealed record AvrOscillatorCalibrationConfig
{
    public required int OSCCAL { get; init; }

    /// <summary>
    /// The oscillator's frequency in megahertz at OSCCAL = 0, 2, 4, ..., 254, as one chip measured it; null where it was
    /// not measured, so that OSCCAL is stored without changing the clock.
    /// </summary>
    public IReadOnlyList<double>? EvenValueMegahertz { get; init; }

    /// <summary>
    /// The oscillator's frequency in megahertz at every OSCCAL value, as one chip measured it, where OSCCAL has 7 bits
    /// (the ATtiny2313A/4313); null where <see cref="EvenValueMegahertz"/> or nothing was measured.
    /// </summary>
    public IReadOnlyList<double>? ValueMegahertz { get; init; }

    /// <summary>The bits of OSCCAL a write sets: 0x7F where bit 7 reads 0 (the ATtiny2313A/4313).</summary>
    public byte WritableBits { get; init; } = 0xFF;

    /// <summary>
    /// The nominal frequency of a second calibrated oscillator that the fuses can select, with its own curve
    /// (<see cref="SecondOscillatorValueMegahertz"/>) and the calibration byte <see cref="AvrFuses.SecondCalibration"/>
    /// (the ATtiny2313A/4313's 4 MHz oscillator); 0 for none.
    /// </summary>
    public double SecondOscillatorHz { get; init; }

    /// <summary>The second oscillator's frequency in megahertz at every OSCCAL value, as one chip measured it.</summary>
    public IReadOnlyList<double>? SecondOscillatorValueMegahertz { get; init; }

    /// <summary>True when the curve of the oscillator at <paramref name="nominalHz"/> was measured.</summary>
    public bool Measured(double nominalHz) => nominalHz == SecondOscillatorHz
        ? null != SecondOscillatorValueMegahertz
        : null != EvenValueMegahertz || null != ValueMegahertz;

    /// <summary>The frequency at <paramref name="osccal"/> from <see cref="EvenValueMegahertz"/>: an odd value lies
    /// halfway between its even neighbors, and 127 and 255, the tops of the two ranges, continue the slope below
    /// them.</summary>
    public double Megahertz(int osccal)
    {
        if (ValueMegahertz is { } values)
        {
            return values[osccal & WritableBits];
        }
        var table = EvenValueMegahertz ?? throw new InvalidOperationException("OSCCAL's frequencies were not measured.");
        int index = osccal >> 1;
        if (0 == (osccal & 1))
        {
            return table[index];
        }
        return 0x7F == (osccal & 0x7F)
            ? table[index] + (table[index] - table[index - 1]) / 2
            : (table[index] + table[index + 1]) / 2;
    }

    /// <summary>The oscillator's frequency at <paramref name="osccal"/>, for a chip whose calibration byte
    /// <paramref name="calibration"/> gives <paramref name="nominalHz"/>: the measured curve's shape, scaled to that
    /// point.</summary>
    public double FrequencyHz(int osccal, byte calibration, double nominalHz) =>
        nominalHz * Megahertz(osccal) / Megahertz(calibration);

    /// <summary>The frequency of the oscillator at <paramref name="nominalHz"/> at <paramref name="osccal"/>: the second
    /// oscillator's curve scaled to <paramref name="fuses"/>' second calibration byte where it is that one, otherwise
    /// <see cref="FrequencyHz(int, byte, double)"/> with the first.</summary>
    public double FrequencyHz(int osccal, AvrFuses fuses, double nominalHz)
    {
        if (nominalHz != SecondOscillatorHz || SecondOscillatorValueMegahertz is not { } second)
        {
            return FrequencyHz(osccal, fuses.Calibration, nominalHz);
        }
        return nominalHz * second[osccal & WritableBits] / second[fuses.SecondCalibration & WritableBits];
    }
}

public static class AvrOscillatorCalibrationConfigs
{
    /// <summary>
    /// The ATmega328P's OSCCAL (0x66), as an ATmega328P with the calibration byte 0xB5 measured it at 5.1 V: 4.13 MHz
    /// at 0 rising to 9.34 MHz at 126, and 6.17 MHz at 128 rising to 13.42 MHz at 254. Bit 7 selects the upper of two
    /// overlapping ranges.
    /// </summary>
    public static readonly AvrOscillatorCalibrationConfig Atmega328P = new()
    {
        OSCCAL = 0x66,
        EvenValueMegahertz =
        [
            4.1301, 4.1692, 4.2097, 4.2557, 4.2786, 4.3245, 4.3623, 4.4123, 4.4554, 4.5054,
            4.5473, 4.6013, 4.6283, 4.6822, 4.7268, 4.7848, 4.8361, 4.8929, 4.9441, 5.0022,
            5.0346, 5.0980, 5.1521, 5.2168, 5.2790, 5.3518, 5.4099, 5.4868, 5.5260, 5.6002,
            5.6650, 5.7447, 5.8136, 5.8878, 5.9648, 6.0552, 6.1025, 6.1970, 6.2739, 6.3697,
            6.4521, 6.5507, 6.6411, 6.7504, 6.8058, 6.9192, 7.0178, 7.1365, 7.2351, 7.3606,
            7.4700, 7.6023, 7.6819, 7.8251, 7.9466, 8.1005, 8.2301, 8.3880, 8.5257, 8.7012,
            8.7971, 8.9820, 9.1440, 9.3411, 6.1700, 6.2253, 6.2806, 6.3468, 6.3846, 6.4467,
            6.5034, 6.5695, 6.6262, 6.6992, 6.7572, 6.8382, 6.8773, 6.9516, 7.0164, 7.0960,
            7.1649, 7.2500, 7.3228, 7.4093, 7.4578, 7.5483, 7.6239, 7.7157, 7.8021, 7.8993,
            7.9830, 8.0816, 8.1396, 8.2462, 8.3394, 8.4514, 8.5446, 8.6580, 8.7579, 8.8821,
            8.9510, 9.0724, 9.1818, 9.3262, 9.4356, 9.5841, 9.7083, 9.8541, 9.9391, 10.0917,
            10.2280, 10.3901, 10.5264, 10.7019, 10.8558, 11.0367, 11.1433, 11.3391, 11.5173, 11.7211,
            11.8886, 12.1194, 12.3125, 12.5419, 12.6851, 12.9443, 13.1589, 13.4208,
        ],
    };

    /// <summary>
    /// The ATtiny2313A/4313's OSCCAL (0x51), as an ATtiny2313A with the calibration bytes 0x61 (8 MHz) and 0x64 (4 MHz)
    /// measured it at 5.0 V against its watchdog oscillator: bit 7 reads 0; the 8 MHz oscillator runs 3.27 MHz at 0 to
    /// 13.54 MHz at 0x7F, and the 4 MHz oscillator 1.47 to 6.57 MHz, each a little slower at every multiple of 8 than
    /// at the value before it. The frequencies are the measured counts scaled so that each calibration byte gives its
    /// oscillator's nominal frequency. A reset loads the 8 MHz calibration byte whichever oscillator the fuses select.
    /// </summary>
    public static readonly AvrOscillatorCalibrationConfig AttinyX313 = new()
    {
        OSCCAL = 0x51,
        WritableBits = 0x7F,
        ValueMegahertz =
        [
            3.2700, 3.2936, 3.3197, 3.3483, 3.3803, 3.4084, 3.4389, 3.4700, 3.4468, 3.4724,
            3.5069, 3.5374, 3.5675, 3.5946, 3.6281, 3.6680, 3.6532, 3.6842, 3.7182, 3.7542,
            3.7837, 3.8103, 3.8453, 3.8887, 3.8645, 3.9020, 3.9399, 3.9813, 4.0079, 4.0498,
            4.0867, 4.1281, 4.1049, 4.1448, 4.1892, 4.2305, 4.2665, 4.3138, 4.3576, 4.4064,
            4.3818, 4.4236, 4.4685, 4.5177, 4.5611, 4.6064, 4.6507, 4.7020, 4.6724, 4.7350,
            4.7828, 4.8360, 4.8882, 4.9438, 4.9975, 5.0483, 5.0281, 5.0862, 5.1424, 5.2069,
            5.2567, 5.3251, 5.3793, 5.4488, 5.4458, 5.4990, 5.5734, 5.6330, 5.6990, 5.7754,
            5.8419, 5.9182, 5.8970, 5.9759, 6.0414, 6.1286, 6.2005, 6.2901, 6.3552, 6.4621,
            6.4389, 6.5241, 6.6148, 6.7187, 6.7926, 6.9069, 7.0010, 7.1133, 7.0719, 7.1990,
            7.2956, 7.4148, 7.5138, 7.6443, 7.7463, 7.8749, 7.8478, 8.0000, 8.1177, 8.2542,
            8.3749, 8.5232, 8.6502, 8.7990, 8.7808, 8.9389, 9.0828, 9.2443, 9.3941, 9.5906,
            9.7502, 9.9537, 9.9443, 10.1473, 10.3241, 10.5483, 10.7552, 10.9916, 11.2079, 11.4793,
            11.4616, 11.7404, 11.9961, 12.2911, 12.5586, 12.8857, 13.1897, 13.5404,
        ],
        SecondOscillatorHz = 4e6,
        SecondOscillatorValueMegahertz =
        [
            1.4692, 1.4829, 1.4990, 1.5117, 1.5254, 1.5411, 1.5582, 1.5729, 1.5519, 1.5690,
            1.5886, 1.6032, 1.6179, 1.6350, 1.6546, 1.6722, 1.6517, 1.6683, 1.6888, 1.7040,
            1.7241, 1.7427, 1.7578, 1.7794, 1.7559, 1.7794, 1.7965, 1.8185, 1.8390, 1.8576,
            1.8796, 1.8992, 1.8767, 1.8958, 1.9203, 1.9374, 1.9569, 1.9804, 2.0020, 2.0254,
            2.0005, 2.0230, 2.0465, 2.0734, 2.0983, 2.1204, 2.1458, 2.1727, 2.1458, 2.1737,
            2.2050, 2.2324, 2.2549, 2.2842, 2.3131, 2.3449, 2.3156, 2.3449, 2.3762, 2.4110,
            2.4384, 2.4726, 2.5073, 2.5396, 2.5225, 2.5543, 2.5905, 2.6267, 2.6673, 2.7045,
            2.7436, 2.7833, 2.7495, 2.7931, 2.8307, 2.8792, 2.9129, 2.9569, 3.0044, 3.0514,
            3.0152, 3.0646, 3.1135, 3.1717, 3.2143, 3.2759, 3.3239, 3.3801, 3.3386, 3.4036,
            3.4584, 3.5122, 3.5690, 3.6336, 3.7040, 3.7764, 3.7275, 3.7891, 3.8650, 3.9335,
            4.0000, 4.0763, 4.1526, 4.2353, 4.1888, 4.2725, 4.3547, 4.4477, 4.5240, 4.6243,
            4.7158, 4.8185, 4.7735, 4.8933, 5.0010, 5.1106, 5.2060, 5.3376, 5.4325, 5.5773,
            5.5303, 5.6605, 5.7984, 5.9310, 6.0763, 6.2358, 6.4046, 6.5739,
        ],
    };

    /// <summary>OSCCAL at 0x66 without measured frequencies: the ATmega48PA, 88PA, and 168PA, and the ATmega2560.</summary>
    public static readonly AvrOscillatorCalibrationConfig Unmeasured = new() { OSCCAL = 0x66 };
}
