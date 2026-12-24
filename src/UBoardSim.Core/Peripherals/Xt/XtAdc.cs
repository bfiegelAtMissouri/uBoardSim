// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "ADC - Analog-to-Digital Converter".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>The analog-to-digital converter (ADCn) of 10 bits, with accumulation and a window comparator.</summary>
public sealed class XtAdc : XtPeripheral
{
    private const byte RunStandby = 0x80, EightBits = 0x04, FreeRunning = 0x02, Enable = 0x01, VaryDelay = 0x10, Start = 0x01;
    private const byte ResultReady = 0x01, WindowMatch = 0x02;
    private const int InternalReference = 0, SupplyReference = 1, ExternalReference = 2;
    private const int DacInput = 0x1C, TemperatureInput = 0x1E;

    /// <summary>The clocks of a conversion, and those of the sample at its beginning.</summary>
    private const int ConversionClocks = 13, SampleClocks = 2;

    private const int FullScale = 1023;

    /// <summary>The voltage of the temperature sensor for each kelvin: two steps of the converter with the 1.1 V reference.
    /// </summary>
    private const double SensorVoltsPerKelvin = 2 * 1.1 / FullScale;

    private static readonly int[] InitialDelays = [0, 16, 32, 64, 128, 256, 0, 0];

    private readonly AvrRegister controlA, controlB, controlC, controlD, controlE, sampleControl, input, command, eventControl, flags;
    private readonly XtWordRegister result, lowThreshold, highThreshold;
    private readonly XtPin?[] pins;
    private readonly XtPin externalReference;
    private readonly XtVref references;
    private readonly XtComparator comparator;
    private readonly Func<double> supplyVolts;
    private readonly Action sample, finish;
    private int samplesLeft, sum, taken, inputNow, referenceNow;
    private bool freshlyEnabled;

    /// <param name="firstVector">The vector of RESRDY, which WCMP's follows.</param>
    /// <param name="pins">The pins of AIN0 and so on.</param>
    public XtAdc(XtSystem system, int address, ClockDomain domain, int firstVector, XtPin?[] pins, XtPin externalReference, XtVref references,
        XtComparator comparator, Func<double> supplyVolts)
        : base(system, address, domain)
    {
        this.pins = pins;
        this.externalReference = externalReference;
        this.references = references;
        this.comparator = comparator;
        this.supplyVolts = supplyVolts;
        sample = Sample;
        finish = Finish;
        controlA = Register(0x00, RunStandby | EightBits | FreeRunning | Enable);
        controlB = Register(0x01, 0x07);
        controlC = Register(0x02, 0x77);
        controlD = Register(0x03);
        controlE = Register(0x04, 0x07);
        sampleControl = Register(0x05, 0x1F);
        input = Register(0x06, 0x1F);
        command = Register(0x08, Start);
        eventControl = Register(0x09, 0x01);
        var enables = Register(0x0A, WindowMatch | ResultReady);
        flags = Register(0x0B, WindowMatch | ResultReady);
        flags.AddFlags(WindowMatch | ResultReady);
        Register(0x0C, 0x01);
        var temp = Register(0x0D);
        result = Word(0x10, temp, writable: 0);
        lowThreshold = Word(0x12, temp);
        highThreshold = Word(0x14, temp);
        Register(0x16, 0x01, 0x01);
        ReadySignal = new XtEventSignal(Cpu, synchronous: true);
        result.LowRead += () => flags.Clear(WindowMatch | ResultReady);
        controlA.OnWrite(value =>
        {
            bool wasEnabled = controlA.Has(Enable);
            controlA.Value = value;
            if (!wasEnabled && controlA.Has(Enable))
            {
                freshlyEnabled = true;
            }
            else if (wasEnabled && !controlA.Has(Enable))
            {
                Stop();
            }
        });
        controlC.OnWrite(value =>
        {
            freshlyEnabled |= InternalReference == (value >> 4 & 3) && 0 != (controlC.Value & 0x30);
            controlC.Value = value;
        });
        command.OnWrite(value =>
        {
            if (0 != value)
            {
                Begin();
            }
        });
        system.Interrupts.Add(firstVector, flags, enables, ResultReady);
        system.Interrupts.Add(firstVector + 1, flags, enables, WindowMatch);
    }

    /// <summary>RESRDY, for the event system.</summary>
    public XtEventSignal ReadySignal { get; }

    /// <summary>The chip's temperature, in degrees Celsius.</summary>
    public double Temperature { get; set; } = 25;

    public override bool RunsInStandby => controlA.Has(Enable) && controlA.Has(RunStandby);

    /// <summary>The event system's signal: a rising edge starts a conversion.</summary>
    public void TakeEvent(bool level)
    {
        if (level && eventControl.Has(1))
        {
            Begin();
        }
    }

    public override void Reset()
    {
        samplesLeft = 0;
        freshlyEnabled = false;
    }

    /// <summary>The cycles of a clock of the converter.</summary>
    private int Prescaler => 2 << (controlC.Value & 7);

    private void Begin()
    {
        if (!controlA.Has(Enable) || command.Has(Start))
        {
            return;
        }
        command.Set(Start);
        int delay = Prescaler / 2 + 2 + (freshlyEnabled ? InitialDelays[controlD.Value >> 5] * Prescaler : 0);
        freshlyEnabled = false;
        BeginAccumulation(delay);
    }

    private void BeginAccumulation(int delay)
    {
        samplesLeft = 1 << Math.Min(6, (int)controlB.Value);
        sum = 0;
        BeginSample(delay);
    }

    private void BeginSample(int delay)
    {
        inputNow = input.Value;
        referenceNow = controlC.Value >> 4 & 3;
        After(delay + (SampleClocks + (controlD.Value & 0x0F) + sampleControl.Value) * Prescaler, sample);
    }

    private void Sample()
    {
        double reference = Math.Max(1e-6, referenceNow switch
        {
            SupplyReference => supplyVolts(),
            ExternalReference => externalReference.AnalogVolts(supplyVolts()),
            _ => references.AdcVolts(supplyVolts()),
        });
        taken = (int)Math.Clamp(FullScale * InputVolts / reference + 0.5, 0, FullScale);
        if (controlD.Has(VaryDelay))
        {
            controlD.Value = (byte)(controlD.Value & 0xF0 | controlD.Value + 1 & 0x0F);
        }
        After((ConversionClocks - SampleClocks) * Prescaler, finish);
    }

    private double InputVolts => inputNow switch
    {
        DacInput => comparator.ReferenceVolts,
        TemperatureInput => (Temperature + 273.15) * SensorVoltsPerKelvin,
        _ => pins.Length > inputNow && pins[inputNow] is { } pin ? pin.AnalogVolts(supplyVolts()) : 0,
    };

    private void Finish()
    {
        sum += controlA.Has(EightBits) ? taken >> 2 : taken;
        if (0 < --samplesLeft)
        {
            BeginSample(0);
            return;
        }
        result.Value = (ushort)sum;
        bool matches = controlE.Value switch
        {
            1 => sum < lowThreshold.Value,
            2 => sum > highThreshold.Value,
            3 => sum > lowThreshold.Value && sum < highThreshold.Value,
            4 => sum < lowThreshold.Value || sum > highThreshold.Value,
            _ => false,
        };
        flags.Set(ResultReady | (matches ? WindowMatch : 0));
        ReadySignal.Pulse();
        if (controlA.Has(FreeRunning))
        {
            BeginAccumulation(0);
        }
        else
        {
            command.Clear(Start);
        }
    }

    private void Stop()
    {
        Cpu.Events.Remove(sample);
        Cpu.Events.Remove(finish);
        samplesLeft = 0;
        command.Clear(Start);
    }
}
