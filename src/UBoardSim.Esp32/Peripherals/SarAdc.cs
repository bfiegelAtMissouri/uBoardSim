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
/// The SAR ADCs' digital controller (APB_SARADC; ESP-IDF soc/esp32s3/include/soc/apb_saradc_reg.h), which ESP-IDF's
/// continuous-mode driver uses. While CTRL2 TIMER_EN is set, a conversion falls due every 2 TIMER_TARGET cycles of the
/// controller clock (the source over CLKM_DIV_NUM + CLKM_DIV_B / CLKM_DIV_A + 1; CLK_SEL 2 is the 80 MHz APB clock,
/// 1 is taken as 240 MHz). Each conversion takes the next item of a unit's pattern table (6 bits: the attenuation in
/// bits 0 and 1, the channel in bits 2 to 5): unit 1 or 2 alone (WORK_MODE 0, SAR_SEL), both at once (1), or the two
/// in turn (2). With DMA_CONF APB_ADC_TRANS set, each result goes to the GDMA IN channel bound to the ADC (trigger
/// 8) as 4 bytes (the code in bits 0 to 11, the channel in bits 13 to 16, the unit in bit 17), with an EOF every
/// APB_ADC_EOF_NUM conversions. Codes are those <see cref="SarAdc.Code"/> gives for the pin's voltage. The filters
/// and the threshold monitors are not modeled.
/// </summary>
public sealed class DigitalAdc : EspDevice
{
    const uint Control = 0x00, Control2 = 0x04, FilterControl1 = 0x08, PatternTable1 = 0x18, PatternTable2 = 0x28, DmaConf = 0x6C, ClockConf = 0x70;

    readonly RegRam registers = new();
    readonly int[] pointer = new int[2];
    double owed;
    bool nextUnit2;

    /// <summary>The voltage on a GPIO.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

    /// <summary>Hands conversion results to the bound GDMA IN channel, with the EOF interval in bytes.</summary>
    public Action<byte[], int>? PushDma { get; set; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    protected override void Clear()
    {
        registers.ModuleReset();
        Array.Clear(pointer);
        (owed, nextUnit2) = (0, false);
    }

    bool Running => 0 != (registers.Read(Control2) & (1u << 24)) && 0 != (registers.Read(DmaConf) & (1u << 31));

    /// <summary>Conversions a second.</summary>
    public double SampleRate
    {
        get
        {
            uint clock = registers.Read(ClockConf);
            double source = ((clock >> 21) & 3) switch { 2 => 80_000_000, 1 => 240_000_000, _ => 0 };
            uint a = (clock >> 14) & 0x3F, b = (clock >> 8) & 0x3F;
            double divider = (clock & 0xFF) + (0 == a ? 0 : (double)b / a) + 1;
            uint target = (registers.Read(Control2) >> 12) & 0xFFF;
            return 0 == target ? 0 : source / divider / 2 / target;
        }
    }

    public override ulong? NextDeadline => Running && 0 < SampleRate ? (ulong)Math.Ceiling(80_000_000 / SampleRate) : null;

    public override uint Read(uint offset) => 0x3FC == offset ? 0x0210_1180 : registers.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        registers.Write(offset, FilterControl1 == offset ? value & 0xFC00_0000 : value);
        if (Control == offset)
        {
            // SARn_PATT_P_CLEAR (bits 23 and 24) restart the pattern tables.
            if (0 != (value & (1u << 23))) pointer[0] = 0;
            if (0 != (value & (1u << 24))) pointer[1] = 0;
        }
        if (DmaConf == offset && 0 != (value & (1u << 30))) pointer[0] = pointer[1] = 0;
        return WriteEffect.None;
    }

    public override void Tick(ulong ticks)
    {
        if (!Running || SampleRate is not (var rate and > 0)) return;
        owed += ticks * rate / 80_000_000;
        int count = (int)Math.Floor(owed);
        if (0 == count) return;
        owed -= count;
        var data = new List<byte>(8 * count);
        uint control = registers.Read(Control);
        int mode = (int)((control >> 3) & 3);
        for (int i = 0; count > i; ++i)
        {
            switch (mode)
            {
                case 1:
                    Convert(0, data);
                    Convert(1, data);
                    break;
                case 2:
                    Convert(nextUnit2 ? 1 : 0, data);
                    nextUnit2 = !nextUnit2;
                    break;
                default:
                    Convert(0 != (control & (1u << 5)) ? 1 : 0, data);
                    break;
            }
        }
        int eofEvery = 4 * (int)(registers.Read(DmaConf) & 0xFFFF);
        PushDma?.Invoke(data.ToArray(), eofEvery);
    }

    void Convert(int unit, List<byte> data)
    {
        uint control = registers.Read(Control);
        int length = (int)((control >> (0 == unit ? 15 : 19)) & 0xF) + 1;
        int index = pointer[unit] % length;
        pointer[unit] = (index + 1) % length;
        uint tableBase = 0 == unit ? PatternTable1 : PatternTable2;
        uint item = (registers.Read(tableBase + (uint)(index / 4) * 4) >> (18 - 6 * (index % 4))) & 0x3F;
        uint attenuation = item & 3, channel = (item >> 2) & 0xF;
        int gpio = (int)channel + (0 == unit ? 1 : 11);
        uint code = SarAdc.Code(PinVolts(gpio), attenuation, 1 == unit);
        uint word = code & 0xFFF | channel << 13 | (uint)unit << 17;
        data.AddRange(BitConverter.GetBytes(word));
    }
}
