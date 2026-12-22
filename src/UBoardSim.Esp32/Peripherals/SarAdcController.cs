// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 34 (On-Chip Sensor and Analog Signal
// Processing); ESP32-C6 Technical Reference Manual, version 1.2, chapter 39. Register offsets and fields from ESP-IDF
// components/soc/<chip>/register/soc/apb_saradc_reg.h and components/esp_hal_ana_conv/<chip>/include/hal/adc_ll.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The SAR ADC controller of the ESP32-C3 and ESP32-C6 (APB_SARADC) in its one-time sampling mode, which ESP-IDF's
/// one-shot driver and the Arduino core's analogRead use: ONETIME_SAMPLE (0x20) holds the attenuation (bits 23 and 24),
/// the channel (bits 25 to 28: the unit in bit 3, the channel in bits 0 to 2), START (bit 29), and the two units'
/// enables (bit 31 unit 1, bit 30 unit 2). A rising START converts at once: the result goes to SAR1DATA_STATUS (0x2C)
/// or SAR2DATA_STATUS (0x30), the code in bits 0 to 11 and the channel in bits 13 to 16, and INT_RAW (0x44) sets
/// ADC1_DONE (bit 31) or ADC2_DONE (bit 30), which INT_CLR (0x4C) clears. The code rises linearly from 0 at 0 V to 4095
/// at the top of the range ESP-IDF's documentation gives for the attenuation (750, 1050, 1300, and 2500 mV at 0, 2.5,
/// 6, and 12 dB); the chips' transfer curves, their eFuse calibration, noise, and conversion time are not modeled, so
/// a calibrated reading in millivolts is not checked against the pin's voltage. The other registers (the digital
/// controller's pattern tables, timer, DMA, filters, and thresholds) are storage.
/// </summary>
public sealed class SarAdcController : EspDevice
{
    const uint OneTimeSample = 0x20, Unit1Data = 0x2C, Unit2Data = 0x30, InterruptEnable = 0x40, InterruptRaw = 0x44,
        InterruptStatus = 0x48, InterruptClear = 0x4C;
    const uint Unit1Done = 1u << 31, Unit2Done = 1u << 30;

    /// <summary>The top of each attenuation's range in volts (0, 2.5, 6, and 12 dB).</summary>
    public static readonly double[] FullScaleVolts = [0.75, 1.05, 1.3, 2.5];

    readonly RegRam registers = new();
    readonly Func<int, int, int> pinOf;

    /// <param name="pinOf">The GPIO of a unit (1 or 2) and channel, or -1 if the chip has no such channel.</param>
    public SarAdcController(Func<int, int, int> pinOf) => this.pinOf = pinOf;

    /// <summary>The voltage on a GPIO, in volts; null reads 0 V.</summary>
    public Func<int, double>? PinVolts { get; set; }

    /// <summary>The conversions done since reset.</summary>
    public int Conversions { get; private set; }

    /// <summary>The 12-bit code for <paramref name="volts"/> at attenuation <paramref name="attenuation"/> (0 to 3).
    /// </summary>
    public static uint Code(double volts, uint attenuation) =>
        (uint)Math.Clamp(Math.Round(volts / FullScaleVolts[attenuation & 3] * 4095), 0, 4095);

    public override ulong InterruptSources => 0 != (registers.Read(InterruptRaw) & registers.Read(InterruptEnable)) ? 1ul : 0ul;

    public override uint Read(uint offset) => InterruptStatus == offset
        ? registers.Read(InterruptRaw) & registers.Read(InterruptEnable)
        : registers.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case InterruptClear:
                registers.Set(InterruptRaw, registers.Read(InterruptRaw) & ~value);
                break;
            case InterruptRaw or InterruptStatus:
                break;
            case OneTimeSample:
            {
                bool rising = 0 != (value & (1u << 29)) && 0 == (registers.Read(offset) & (1u << 29));
                registers.Set(offset, value);
                if (rising) Convert(value);
                break;
            }
            default:
                registers.Set(offset, value);
                break;
        }
        return WriteEffect.None;
    }

    void Convert(uint sample)
    {
        uint selection = (sample >> 25) & 0xF;
        int unit = 0 != (selection & 8) ? 2 : 1, channel = (int)(selection & 7);
        if (0 == (sample & (1 == unit ? Unit1Done : Unit2Done))) return;
        int pin = pinOf(unit, channel);
        uint code = 0 > pin ? 0 : Code(PinVolts?.Invoke(pin) ?? 0, (sample >> 23) & 3);
        registers.Set(1 == unit ? Unit1Data : Unit2Data, code | (uint)channel << 13);
        registers.Set(InterruptRaw, registers.Read(InterruptRaw) | (1 == unit ? Unit1Done : Unit2Done));
        ++Conversions;
    }
}
