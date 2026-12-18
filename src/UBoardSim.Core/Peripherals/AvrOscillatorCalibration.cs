// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "OSCCAL - Oscillator
// Calibration Register"; the frequencies were measured on an ATmega328P (tools/measurements/g6_osccal).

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

    /// <summary>The frequency at <paramref name="osccal"/> from <see cref="EvenValueMegahertz"/>: an odd value lies
    /// halfway between its even neighbors, and 127 and 255, the tops of the two ranges, continue the slope below
    /// them.</summary>
    public double Megahertz(int osccal)
    {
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

    /// <summary>OSCCAL at 0x66 without measured frequencies: the ATmega48PA, 88PA, and 168PA, and the ATmega2560.</summary>
    public static readonly AvrOscillatorCalibrationConfig Unmeasured = new() { OSCCAL = 0x66 };
}
