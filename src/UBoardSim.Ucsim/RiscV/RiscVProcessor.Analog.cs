// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP32-C3 datasheet, "Analog-to-Digital Converter (ADC)" and "DC Characteristics (3.3 V, 25 °C)" (input levels).

namespace UBoardSim.Ucsim.Processors;

/// <summary>The voltages on the ESP32-C3's analog pins, GPIO0 to GPIO4 (ADC1). Each pin has one voltage, which its digital input
/// sees too.</summary>
public sealed partial class RiscVProcessor
{
    private const double SupplyVolts = 3.3, HighFrom = 0.75 * SupplyVolts, LowTo = 0.25 * SupplyVolts;

    private static readonly AnalogInput[] InputList =
        [.. Enumerable.Range(0, 5).Select(n => new AnalogInput($"ADC1 {n} (GPIO{n})", RiscVPeripherals.AnalogName, SupplyVolts))];

    public override IReadOnlyList<AnalogInput> AnalogInputs => InputList;

    /// <summary>The voltage on GPIO0 to GPIO4, or null where only the digital level is known.</summary>
    private double?[] pinVolts = new double?[InputList.Length];

    /// <summary>Lets a new chip's A/D converter read the pins: an output's level, the voltage applied, or the digital level.</summary>
    private void ConnectAnalogPins()
    {
        var devices = Devices;
        double?[] applied = pinVolts = new double?[InputList.Length];
        devices.Adc.PinVolts = pin => devices.Gpio.DrivenLevel(pin) is { } driven ? driven ? SupplyVolts : 0
            : applied.ElementAtOrDefault(pin) ?? (devices.Gpio.Level(pin) ? SupplyVolts : 0);
    }

    /// <summary>Between the levels that surely read 0 and 1 the digital input keeps what it had.</summary>
    protected override void PutVoltage(int input, double value)
    {
        pinVolts[input] = value;
        if (HighFrom <= value) Devices.Gpio.SetInput(input, true);
        else if (LowTo >= value) Devices.Gpio.SetInput(input, false);
    }

    /// <summary>Drives a pin high or low from outside: 3.3 V or 0 V where the pin is analog too.</summary>
    private void DrivePin(int pin, bool high)
    {
        if (InputList.Length > pin) ApplyVoltage(pin, high ? SupplyVolts : 0);
        else Devices.Gpio.SetInput(pin, high);
    }
}
