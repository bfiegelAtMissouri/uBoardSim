// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "AC - Analog Comparator" and "AC Characteristics"
// (the typical values).

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The analog comparator (ACn): compares two of its pins, or a pin and its DACREF.</summary>
public sealed class XtComparator : XtPeripheral
{
    private const byte RunStandby = 0x80, OutputEnable = 0x40, LowPower = 0x08, Enable = 0x01, Invert = 0x80, Flag = 0x01, StateBit = 0x10;
    private const int NegativeEdge = 2, PositiveEdge = 3, DacReference = 3;

    /// <summary>The cycles that the synchronizer of STATE takes.</summary>
    private const int SynchronizerCycles = 3;

    private const double StartupNanos = 1_300, DelayNanos = 50, LowPowerDelayNanos = 150;

    private static readonly double[] HysteresisVolts = [0, 0.010, 0.030, 0.060], LowPowerHysteresisVolts = [0, 0.010, 0.025, 0.050];

    private readonly AvrRegister control, multiplexer, reference, status;
    private readonly XtPin[] positive, negative;
    private readonly XtVref references;
    private readonly Func<double> supplyVolts;
    private readonly XtSignal pin;
    private readonly XtAlarm response;

    /// <summary>The comparator's own output, before INVERT.</summary>
    private bool compared;

    /// <param name="positive">The pins of AINP0 to AINP3.</param>
    /// <param name="negative">The pins of AINN0 to AINN2.</param>
    /// <param name="pin">The pin of OUT.</param>
    public XtComparator(XtSystem system, int address, ClockDomain domain, int vector, XtPin[] positive, XtPin[] negative, XtSignal pin,
        XtVref references, Func<double> supplyVolts)
        : base(system, address, domain)
    {
        this.positive = positive;
        this.negative = negative;
        this.pin = pin;
        this.references = references;
        this.supplyVolts = supplyVolts;
        control = Register(0x00);
        multiplexer = Register(0x02, 0x9B);
        reference = Register(0x04, 0xFF, 0xFF);
        var enables = Register(0x06, Flag);
        status = Register(0x07, Flag);
        OutputSignal = new XtEventSignal(Cpu, synchronous: false);
        response = Alarm(Respond);
        status.OnWrite((value, mask) => status.Value &= (byte)~(value & mask));
        control.OnWrite(value =>
        {
            bool starts = !control.Has(Enable) && 0 != (value & Enable);
            control.Value = value;
            if (starts)
            {
                response.Set(System.Clock.TimeNanos + StartupNanos + (UsesReference && !references.ComparatorRuns ? XtVref.StartupNanos : 0));
            }
            else if (!control.Has(Enable))
            {
                response.Stop();
                compared = false;
            }
            Show();
        });
        multiplexer.OnWrite(value =>
        {
            multiplexer.Value = value;
            Show();
            Compare();
        });
        reference.Changed += Compare;
        references.Changed += Compare;
        foreach (var input in positive.Concat(negative))
        {
            input.VoltsChanged += Compare;
            input.InputChanged += Compare;
        }
        Cpu.Events.Resumed += (resumed, _) => { if (resumed == domain) { Compare(); } };
        system.Interrupts.Add(vector, status, enables, Flag);
    }

    /// <summary>OUT, for the event system.</summary>
    public XtEventSignal OutputSignal { get; }

    /// <summary>The voltage of DACREF, which the ADC can measure too.</summary>
    public double ReferenceVolts => references.ComparatorVolts(supplyVolts()) * reference.Value / 256;

    public override bool RunsInStandby => control.Has(Enable) && control.Has(RunStandby);

    /// <summary>The supply has changed.</summary>
    public void Compare()
    {
        if (control.Has(Enable) && !response.Pending && !Cpu.Events.IsFrozen(Domain) && Comparison != compared)
        {
            response.Set(System.Clock.TimeNanos + (control.Has(LowPower) ? LowPowerDelayNanos : DelayNanos));
        }
    }

    public override void Reset()
    {
        response.Stop();
        compared = false;
        OutputSignal.Level = false;
        pin.Release();
    }

    private bool UsesReference => DacReference == (multiplexer.Value & 3);

    private bool Output => control.Has(Enable) && compared != multiplexer.Has(Invert);

    private bool Comparison
    {
        get
        {
            double supply = supplyVolts();
            double above = positive[multiplexer.Value >> 3 & 3].AnalogVolts(supply)
                - (UsesReference ? ReferenceVolts : negative[multiplexer.Value & 3].AnalogVolts(supply));
            double half = (control.Has(LowPower) ? LowPowerHysteresisVolts : HysteresisVolts)[control.Value >> 1 & 3] / 2;
            return above > (compared ? -half : half);
        }
    }

    private void Respond()
    {
        compared = Comparison;
        Show();
    }

    private void Show()
    {
        bool level = Output;
        if (control.Has(OutputEnable) && control.Has(Enable))
        {
            pin.Drive(new XtPinDrive(level));
        }
        else
        {
            pin.Release();
        }
        if (level == OutputSignal.Level)
        {
            return;
        }
        OutputSignal.Level = level;
        After(SynchronizerCycles, () =>
        {
            if (level == status.Has(StateBit))
            {
                return;
            }
            status.Value ^= StateBit;
            int edge = control.Value >> 4 & 3;
            if (0 == edge || (level ? PositiveEdge : NegativeEdge) == edge)
            {
                status.Set(Flag);
            }
        });
    }
}
