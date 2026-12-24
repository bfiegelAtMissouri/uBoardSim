// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 Technical Reference Manual, version 1.4, chapter 34 (On-Chip Sensor and Analog Signal
// Processing); ESP32-C6 Technical Reference Manual, version 1.2, chapter 39. Register offsets and fields from ESP-IDF
// components/soc/<chip>/register/soc/apb_saradc_reg.h and components/esp_hal_ana_conv/<chip>/include/hal/adc_ll.h.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>
/// The SAR ADC controller of the ESP32-C3 and ESP32-C6 (APB_SARADC). Its one-time sampling mode is what ESP-IDF's
/// one-shot driver and the Arduino core's analogRead use, and <see cref="AdcStream"/> its continuous conversions: ONETIME_SAMPLE (0x20) holds the attenuation (bits 23 and 24),
/// the channel (bits 25 to 28: the unit in bit 3, the channel in bits 0 to 2), START (bit 29), and the two units'
/// enables (bit 31 unit 1, bit 30 unit 2). A rising START takes the pin's voltage and starts a conversion: when it ends, the
/// result goes to SAR1DATA_STATUS (0x2C) or SAR2DATA_STATUS (0x30), the code in bits 0 to 11 and the channel in bits 13 to 16,
/// and INT_RAW (0x44) sets ADC1_DONE (bit 31) or ADC2_DONE (bit 30), which INT_CLR (0x4C) clears. The codes are those of
/// <see cref="AdcCalibration"/>, without noise.
///
/// A conversion takes a number of the controller clock's periods, as measured on a XIAO ESP32C3 and an ESP32-C6
/// (tools/measurements/c3_c6_analog_times): 18 of the SAR clock (CTRL SAR_CLK_DIV), FSM_WAIT's RSTB_WAIT, its XPD_WAIT unless the
/// ADC still has its power from a conversion less than STANDBY_WAIT before, and a fixed part.
///
/// The temperature sensor's TSENS_OUT (APB_TSENS_CTRL 0x58) gives the code for <see cref="DieTemperature"/> in the range that its DAC
/// selects.
/// </summary>
public sealed class SarAdcController : EspDevice
{
    const uint OneTimeSample = 0x20, Unit1Data = 0x2C, Unit2Data = 0x30, InterruptEnable = 0x40, InterruptRaw = 0x44,
        InterruptStatus = 0x48, InterruptClear = 0x4C;
    const uint Unit1Done = 1u << 31, Unit2Done = 1u << 30;

    const uint Control = 0x00, FsmWait = 0x0C, TemperatureControl = 0x58, TemperaturePower = 1u << 22;

    readonly RegRam registers = new();
    readonly Func<int, int, int> pinOf;
    readonly AdcCalibration calibration;
    readonly EngineTimer conversion = new();
    ulong now, powered;

    /// <summary>The controller clock's period in ticks of 80 MHz.</summary>
    public Func<double> ClockPeriod { get; init; } = static () => 1;

    /// <summary>The fixed part of a conversion: ticks of 80 MHz from the write to the controller's start, and controller clocks.</summary>
    public (double Ticks, double Clocks) FixedTime { get; init; }

    public override ClockDomain? Clock => ClockDomain.Apb;

    /// <summary>The die temperature in °C that the temperature sensor measures.</summary>
    public double DieTemperature { get; set; } = 30;

    /// <summary>The temperature sensor's range, from its DAC (I2C_SARADC_TSENS_DAC) on the analog I2C bus.</summary>
    public Func<uint>? TemperatureDac { get; set; }

    // ESP-IDF computes 0.4386 x code - 27.88 x offset - 20.52 °C (temperature_sensor_ll.h), with the offset its table gives for the DAC.
    uint TemperatureCode()
    {
        int offset = (TemperatureDac?.Invoke() & 0xF) switch { 5 => -2, 7 => -1, 11 => 1, 10 => 2, _ => 0 };
        return (uint)Math.Clamp(Math.Round((DieTemperature + 20.52 + 27.88 * offset) / 0.4386), 0, 255);
    }

    public override void Tick(ulong ticks)
    {
        now += ticks;
        conversion.Tick(ticks);
        Stream.Tick(ticks);
    }

    public override ulong? NextDeadline => (conversion.Deadline, Stream.NextDeadline) switch
    {
        (ulong once, ulong next) => Math.Min(once, next),
        var (once, next) => once ?? next,
    };

    /// <param name="layout">The continuous conversions' registers and results.</param>
    /// <param name="calibration">The chip's transfer curves.</param>
    /// <param name="pinOf">The GPIO of a unit (1 or 2) and channel, or -1 if the chip has no such channel.</param>
    public SarAdcController(AdcStreamLayout layout, AdcCalibration calibration, Func<int, int, int> pinOf)
    {
        (this.calibration, this.pinOf) = (calibration, pinOf);
        Stream = new(registers, layout)
        {
            ClockPeriod = () => ClockPeriod(),
            Code = (unit, channel, attenuation) => PinCode(unit + 1, channel, attenuation),
        };
    }

    public AdcStream Stream { get; }

    uint PinCode(int unit, int channel, uint attenuation)
    {
        int pin = pinOf(unit, channel);
        return 0 > pin ? 0 : calibration.Code(PinVolts(pin), attenuation);
    }

    /// <summary>The voltage on a GPIO, in volts.</summary>
    public Func<int, double> PinVolts { get; set; } = _ => 0;

    /// <summary>The conversions done since reset.</summary>
    public int Conversions { get; private set; }

    protected override void Clear()
    {
        registers.ModuleReset();
        conversion.Cancel();
        Stream.Clear();
        powered = 0;
    }

    public override ulong InterruptSources => 0 != (registers.Read(InterruptRaw) & registers.Read(InterruptEnable)) ? 1ul : 0ul;

    public override uint Read(uint offset) => offset switch
    {
        InterruptStatus => registers.Read(InterruptRaw) & registers.Read(InterruptEnable),
        TemperatureControl when 0 != (registers.Read(offset) & TemperaturePower) => registers.Read(offset) & ~0xFFu | TemperatureCode(),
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
            case OneTimeSample:
            {
                bool rising = 0 != (value & (1u << 29)) && 0 == (registers.Read(offset) & (1u << 29));
                registers.Set(offset, value);
                if (rising) Convert(value);
                break;
            }
            default:
                registers.Set(offset, value);
                Stream.Written(offset, value);
                break;
        }
        return WriteEffect.None;
    }

    void Convert(uint sample)
    {
        uint selection = (sample >> 25) & 0xF;
        int unit = 0 != (selection & 8) ? 2 : 1, channel = (int)(selection & 7);
        if (0 == (sample & (1 == unit ? Unit1Done : Unit2Done))) return;
        uint code = PinCode(unit, channel, (sample >> 23) & 3);
        conversion.Start(ConversionTime(), () =>
        {
            registers.Set(1 == unit ? Unit1Data : Unit2Data, code | (uint)channel << 13);
            registers.Set(InterruptRaw, registers.Read(InterruptRaw) | (1 == unit ? Unit1Done : Unit2Done));
            powered = now + (ulong)(ClockPeriod() * (registers.Read(FsmWait) >> 16 & 0xFF));
            ++Conversions;
        });
    }

    ulong ConversionTime()
    {
        double period = ClockPeriod();
        uint waits = registers.Read(FsmWait), divider = Math.Max(1, registers.Read(Control) >> 7 & 0xFF);
        double clocks = FixedTime.Clocks + 18 * divider + Math.Max(2, waits >> 8 & 0xFF) + (now < powered ? 0 : 1 + (waits & 0xFF));
        // The controller starts at an edge of its clock.
        return (ulong)((Math.Ceiling((now + FixedTime.Ticks) / period) + clocks) * period - now);
    }
}
