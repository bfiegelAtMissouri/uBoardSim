// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32 Technical Reference Manual section 31.3.5 (DIG SAR ADC Controllers); fields from ESP-IDF
// soc/esp32/register/soc/syscon_reg.h, and the order of the pattern table from hal/esp32/include/hal/adc_ll.h (v5.1).

using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Esp32.Classic;

/// <summary>
/// The classic ESP32's SYSCON block (0x3FF66000): the clocks' dividers, which are kept, and the ADCs' digital controller, whose
/// results go to I2S0 while SARADC_DATA_TO_I2S is set. WS of I2S0's receiver starts each conversion.
/// <para>
/// Each ADC has a table of up to 16 rules, SARADC_SARn_PATT_LEN + 1 of them in use, the first in the highest byte of the first word:
/// the channel (bits 4 to 7), the width (bits 2 and 3, 9 to 12 bits), and the attenuation (bits 0 and 1). SARn_PATT_P_CLEAR goes
/// back to the first. SARADC_WORK_MODE 0 converts by the ADC that SARADC_SAR_SEL names, 1 by both at once, and 2 by each in turn. A
/// result has the channel in bits 12 to 15 over 12 bits of data, or with SARADC_DATA_SAR_SEL the ADC in bit 15 and the channel in
/// bits 11 to 14 over 11 bits. With SARADC_SARn_INV clear the data is inverted, as in the RTC controller.
/// </para>
/// Not modeled: the scan that SARADC_START starts, the limit SARADC_MAX_MEAS_NUM, the time a conversion takes, and the ADCs'
/// noise.
/// </summary>
public sealed class ClassicSyscon : EspDevice
{
    const uint Control = 0x10, Control2 = 0x14, Patterns = 0x1C;
    const uint ToI2s = 1u << 26, WithUnit = 1u << 25;

    readonly RegRam ram = new() { ResetValues = ClassicResetValues.Syscon };
    readonly int[] place = new int[2];
    readonly Dictionary<(int Pin, uint Attenuation), (double Volts, uint Code)> converted = [];
    bool second;

    public ClassicSyscon() => ram.ModuleReset();

    /// <summary>The voltage on a GPIO.</summary>
    public Func<int, double> VoltsOn { get; set; } = _ => 0;

    /// <summary>SARADC_DATA_TO_I2S: I2S0's receiver takes the ADCs' results in place of its pads' data.</summary>
    public bool FeedsI2s => 0 != (ram.Read(Control) & ToI2s);

    protected override void Clear()
    {
        ram.ModuleReset();
        Array.Clear(place);
        second = false;
    }

    public override uint Read(uint offset) => ram.Read(offset);

    public override WriteEffect Write(uint offset, uint value)
    {
        ram.Set(offset, value);
        if (Control != offset) return WriteEffect.None;
        for (int unit = 0; 2 > unit; ++unit)
            if (0 != (value & 1u << (23 + unit))) place[unit] = 0;
        return WriteEffect.None;
    }

    /// <summary>One start of the digital controller: the results of its conversions, one or, in the double mode, two.</summary>
    public IEnumerable<ushort> Scan()
    {
        uint control = ram.Read(Control);
        switch (control >> 3 & 3)
        {
            case 0:
                yield return Convert(0 == (control & 1u << 5) ? 0 : 1);
                break;
            case 1:
                yield return Convert(0);
                yield return Convert(1);
                break;
            default:
                yield return Convert(second ? 1 : 0);
                second = !second;
                break;
        }
    }

    ushort Convert(int unit)
    {
        uint control = ram.Read(Control);
        int at = place[unit], length = (int)(control >> (15 + 4 * unit) & 0xF) + 1;
        place[unit] = (at + 1) % length;
        uint rule = ram.Read(Patterns + 0x10 * (uint)unit + (uint)(at & ~3)) >> (24 - 8 * (at & 3)) & 0xFF;
        int channel = (int)(rule >> 4), bits = 9 + (int)(rule >> 2 & 3);
        var pins = 0 == unit ? ClassicAdc.Adc1Pins : ClassicAdc.Adc2Pins;
        uint code = pins.Length > channel ? CodeAt(pins[channel], rule & 3, 1 == unit) : 0;
        bool typeTwo = 0 != (control & WithUnit);
        if (typeTwo) bits = Math.Min(bits, 11);
        code >>= 12 - bits;
        if (0 == (ram.Read(Control2) & 1u << (9 + unit))) code = ~code & ((1u << bits) - 1);
        return (ushort)(typeTwo ? (uint)unit << 15 | (uint)channel << 11 | code : (uint)channel << 12 | code);
    }

    uint CodeAt(int pin, uint attenuation, bool adc2)
    {
        double volts = VoltsOn(pin);
        if (converted.TryGetValue((pin, attenuation), out var last) && volts == last.Volts) return last.Code;
        uint code = ClassicAdc.Code(volts, attenuation, adc2);
        converted[(pin, attenuation)] = (volts, code);
        return code;
    }
}
