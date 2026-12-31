// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), "DC Characteristics" (input
// levels), "Analog-to-Digital Converter", and "Analog Comparator".

namespace UBoardSim.Ucsim.Processors;

/// <summary>The voltages on the ATmega328P's analog pins: ADC0 to ADC5 (PC0 to PC5), and the comparator's AIN0 and AIN1 (PD6
/// and PD7). Each pin has one voltage, which its digital input sees too.</summary>
public sealed partial class AvrProcessor
{
    private const double SupplyVolts = 5, HighFrom = 0.6 * SupplyVolts, LowTo = 0.3 * SupplyVolts;

    /// <summary>The pins, with the names the board class gives them.</summary>
    private static readonly (string ChipName, string BoardName, char Port, int Bit)[] AnalogPins =
        [.. Enumerable.Range(0, 6).Select(n => ($"ADC{n} (PC{n})", $"A{n}", 'C', n)), ("AIN0 (PD6)", "D6", 'D', 6), ("AIN1 (PD7)", "D7", 'D', 7)];

    public override IReadOnlyList<AnalogInput> AnalogInputs => InputList;

    private static readonly AnalogInput[] InputList = AnalogPins
        .Select(pin => new AnalogInput(pin.ChipName, 'C' == pin.Port ? "A/D converter" : "Analog comparator", SupplyVolts)).ToArray();

    /// <summary>Puts a voltage on a pin. Between the levels that surely read 0 and 1 the digital input keeps what it had.</summary>
    protected override void PutVoltage(int input, double value)
    {
        var (_, boardName, port, bit) = AnalogPins[input];
        chip.SetAnalogVoltage(boardName, value);
        if (HighFrom <= value) chip.Port(port).SetPin(bit, true);
        else if (LowTo >= value) chip.Port(port).SetPin(bit, false);
    }

    /// <summary>Drives a pin of the port with this PIN register high or low from outside: 5 V or 0 V where the pin is analog too.</summary>
    private void DrivePin(int pinRegister, int bit, bool high)
    {
        int port = Array.FindIndex(Chip.Ports.ToArray(), one => pinRegister == one.PIN);
        int input = Array.FindIndex(AnalogPins, pin => pin.Bit == bit && ReferenceEquals(chip.Port(pin.Port), chip.Ports[port]));
        if (0 <= input) ApplyVoltage(input, high ? SupplyVolts : 0);
        else chip.Ports[port].SetPin(bit, high);
    }
}
