// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "VREF - Voltage Reference".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The voltage references (VREF) of the ADC and of the analog comparator. The registers select them; a reference
/// starts when its peripheral needs it, or by its force-enable bit.</summary>
public sealed class XtVref : XtPeripheral
{
    /// <summary>The time a reference takes to start.</summary>
    public const double StartupNanos = 25_000;

    private const byte AdcForced = 0x02, ComparatorForced = 0x01;
    private const int Supply = 7;

    private static readonly double[] Volts = [0.55, 1.1, 2.5, 4.3, 1.5, 0, 0, 0];

    private readonly AvrRegister select, force;

    public XtVref(XtSystem system, int address)
        : base(system, address)
    {
        select = Register(0x00, 0x77);
        force = Register(0x01, AdcForced | ComparatorForced);
        select.Changed += () => Changed?.Invoke();
    }

    /// <summary>Raised when the program selects another reference.</summary>
    public event Action? Changed;

    public bool AdcRuns => force.Has(AdcForced);

    public bool ComparatorRuns => force.Has(ComparatorForced);

    /// <summary>The ADC's internal reference. It cannot be above the supply.</summary>
    public double AdcVolts(double supplyVolts) => Math.Min(Volts[select.Value >> 4], supplyVolts);

    /// <summary>The reference of the comparator's DACREF.</summary>
    public double ComparatorVolts(double supplyVolts) =>
        Supply == (select.Value & 7) ? supplyVolts : Math.Min(Volts[select.Value & 7], supplyVolts);
}
