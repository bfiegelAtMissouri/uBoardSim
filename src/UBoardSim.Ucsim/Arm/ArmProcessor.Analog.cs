// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2040 datasheet, "ADC and Temperature Sensor", and "Pin Specifications" (input levels at 3.3 V).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The voltages on the RP2040's analog pins, GPIO26 to GPIO29. Each pin has one voltage, which its digital input sees too.</summary>
public sealed partial class ArmProcessor
{
    private const double HighFrom = 2, LowTo = 0.8;
    private const int FirstAnalogPin = 26;

    private static readonly AnalogInput[] InputList =
        [.. Enumerable.Range(0, 4).Select(n => new AnalogInput($"ADC{n} (GPIO{FirstAnalogPin + n})", Rp2040Peripherals.AnalogName, Adc.ReferenceVolts))];

    public override IReadOnlyList<AnalogInput> AnalogInputs => InputList;

    /// <summary>Between the levels that surely read 0 and 1 the digital input keeps what it had.</summary>
    protected override void PutVoltage(int input, double value)
    {
        chip.Peripherals.Adc.SetVoltage(input, value);
        if (HighFrom <= value) chip.Gpio.Drive(FirstAnalogPin + input, true);
        else if (LowTo >= value) chip.Gpio.Drive(FirstAnalogPin + input, false);
    }

    /// <summary>Drives a pin high or low from outside: 3.3 V or 0 V where the pin is analog too.</summary>
    private void DrivePin(int pin, bool high)
    {
        int input = pin - FirstAnalogPin;
        if (0 <= input && InputList.Length > input) ApplyVoltage(input, high ? Adc.ReferenceVolts : 0);
        else chip.Gpio.Drive(pin, high);
    }
}
