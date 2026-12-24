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
    internal static uint Measure(uint previous, uint value, uint attenuations, bool adc2, Func<int, double> pinVolts,
        Func<double, uint, bool, uint>? code = null)
    {
        uint result = value & ~0x1_FFFFu;
        if (0 == (value & (1u << 17))) return result | (value & 0xFFFF);
        if (0 != (previous & (1u << 17))) return result | (previous & 0x1_FFFF);
        uint pads = (value >> 19) & 0xFFF;
        if (0 != pads)
        {
            int channel = System.Numerics.BitOperations.TrailingZeroCount(pads);
            uint attenuation = (attenuations >> (2 * channel)) & 3;
            if (10 > channel) result |= (code ?? Code)(pinVolts(channel + (adc2 ? 11 : 1)), attenuation, adc2);
        }
        return result | 1u << 16;
    }
}

/// <summary>
/// The ESP32-S2's RTC SAR ADCs, which give 13-bit codes (ESP-IDF soc/esp32s2/include/soc/soc_caps.h
/// SOC_ADC_RTC_MAX_BITWIDTH). The code for a pin's voltage is the one ESP-IDF's line-fitting calibration
/// (esp_adc/esp32s2/adc_cali_line_fitting.c) turns back into the nearest voltage, with the eFuse this chip model has:
/// calibration version 2 (BLK_VERSION_MINOR) and every calibration field 0, so each attenuation's reading at its high
/// reference voltage is the offset base of efuse/esp32s2/esp_efuse_rtc_table.c plus the base it depends on. Readings
/// above the top code saturate at 8191. As with the S3, noise and chip-to-chip spread are not modeled.
/// </summary>
public static class Esp32S2SarAdc
{
    public const uint MaximumCode = 8191;

    // RTCCALIB_V2IDX_AnmH with the fields 0: A12H = 126 + A21H, A10H = 169 + A12H, A11H = -26 + A12H,
    // A13H = 387 + A12H; A21H = 5815, A20H = 177 + A21H, A22H = 27 + A21H, A23H = 410 + A21H.
    static readonly int[] Adc1HighReading = [6110, 5915, 5941, 6328];
    static readonly int[] Adc2HighReading = [5992, 5815, 5842, 6225];
    // The voltages those readings were taken at (adc_cali_line_fitting.c, version 2), per attenuation 0 to 3.
    static readonly int[] HighMillivolts = [600, 800, 1000, 2000];

    /// <summary>The calibrated millivolts ESP-IDF gives for a 13-bit reading at an attenuation (0 to 3, 0 to 12 dB):
    /// coeff_a = 65536 * V_high / D_high, voltage = (raw * coeff_a / 64) / 1024, in ESP-IDF's integer arithmetic.
    /// </summary>
    public static int Millivolts(uint raw, uint attenuation, bool adc2)
    {
        int a = (int)(attenuation & 3);
        uint coeffA = (uint)(65536 * HighMillivolts[a] / (adc2 ? Adc2HighReading : Adc1HighReading)[a]);
        return (int)(raw * coeffA / (65536 / 1024) / 1024);
    }

    /// <summary>The 13-bit code whose calibrated reading is nearest <paramref name="volts"/>; 8191 at or above the top
    /// code's reading, where the converter saturates.</summary>
    public static uint Code(double volts, uint attenuation, bool adc2)
    {
        long want = (long)(Math.Max(0, volts) * 1000);
        if (Millivolts(MaximumCode, attenuation, adc2) <= want) return MaximumCode;
        uint best = 0;
        long bestError = long.MaxValue;
        for (uint raw = 0; MaximumCode >= raw; ++raw)
        {
            long error = Math.Abs(Millivolts(raw, attenuation, adc2) - want);
            if (error < bestError) (best, bestError) = (raw, error);
        }
        return best;
    }
}

/// <summary>
/// The SAR ADCs' digital controller of the ESP32-S3 (APB_SARADC; ESP-IDF soc/esp32s3/include/soc/apb_saradc_reg.h): <see cref="AdcStream"/>
/// on the controller clock, which is the source over CLKM_DIV_NUM + CLKM_DIV_B / CLKM_DIV_A + 1 (CLK_SEL 2 is the 80 MHz APB clock,
/// 1 is taken as 240 MHz). Codes are those <see cref="SarAdc.Code"/> gives for the pin's voltage.
/// </summary>
public sealed class DigitalAdc : EspDevice
{
    const uint FilterControl1 = 0x08, InterruptEnable = 0x5C, InterruptRaw = 0x60, InterruptStatus = 0x64, InterruptClear = 0x68, ClockConf = 0x70;

    readonly RegRam registers = new();

    public DigitalAdc() => Stream = new(registers, AdcStreamLayout.Esp32S3)
    {
        ClockPeriod = ClockPeriod,
        Code = (unit, channel, attenuation) => SarAdc.Code(PinVolts(channel + (0 == unit ? 1 : 11)), attenuation, 1 == unit),
    };

    public AdcStream Stream { get; }

    /// <summary>The voltage on a GPIO.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

    public override ClockDomain? Clock => ClockDomain.Apb;

    protected override void Clear()
    {
        registers.ModuleReset();
        Stream.Clear();
    }

    double ClockPeriod()
    {
        uint clock = registers.Read(ClockConf), a = clock >> 14 & 0x3F, b = clock >> 8 & 0x3F;
        double divider = (clock & 0xFF) + (0 == a ? 0 : (double)b / a) + 1;
        return (clock >> 21 & 3) switch { 2 => divider, 1 => divider / 3, _ => 0 };
    }

    public override ulong? NextDeadline => Stream.NextDeadline;

    public override void Tick(ulong ticks) => Stream.Tick(ticks);

    uint RaisedInterrupts => registers.Read(InterruptRaw) & registers.Read(InterruptEnable);

    public override ulong InterruptSources => 0 != RaisedInterrupts ? 1ul : 0ul;

    public override uint Read(uint offset) => offset switch
    {
        0x3FC => 0x0210_1180,
        InterruptStatus => RaisedInterrupts,
        _ => registers.Read(offset),
    };

    public override WriteEffect Write(uint offset, uint value)
    {
        switch (offset)
        {
            case InterruptClear:
                registers.Set(InterruptRaw, registers.Read(InterruptRaw) & ~value);
                break;
            case InterruptRaw or InterruptStatus:
                break;
            default:
                registers.Write(offset, FilterControl1 == offset ? value & 0xFC00_0000 : value);
                Stream.Written(offset, value);
                break;
        }
        return WriteEffect.None;
    }
}
