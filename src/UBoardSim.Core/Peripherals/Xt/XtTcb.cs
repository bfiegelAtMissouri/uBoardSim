// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "TCB - 16-Bit Timer/Counter Type B".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The 16-bit timer/counter type B (TCBn): one compare or capture register, and eight modes. Its event input starts, stops,
/// restarts, or captures the count.
/// </summary>
public sealed class XtTcb : XtPeripheral
{
    private const byte RunStandby = 0x40, SynchronizeUpdate = 0x10, Enable = 0x01;
    private const byte Asynchronous = 0x40, InitialOutput = 0x20, OutputEnable = 0x10;
    private const byte Filter = 0x40, Edge = 0x10, CaptureInput = 0x01;
    private const byte Capture = 0x01;
    private const int ClockTca = 2;

    // CNTMODE
    private const int Timeout = 1, CaptureOnEvent = 2, Frequency = 3, PulseWidth = 4, FrequencyPulseWidth = 5, SingleShot = 6, Pwm8 = 7;

    /// <summary>The equal samples that the noise canceler wants of its input.</summary>
    private const int FilterSamples = 4;

    /// <summary>The cycles from an event to the start of a single shot.</summary>
    private const int StartCycles = 2;

    private readonly AvrRegister controlA, controlB, eventControl, flags;
    private readonly XtWordRegister compare;
    private readonly XtCounter counter;
    private readonly XtTca partner;
    private readonly XtSignal pin;
    private readonly Action acceptInput, startShot;
    private bool input, output, starting;

    /// <summary>Whether the counter counts, in the modes where events start and stop it.</summary>
    private bool running;

    /// <summary>In the mode that measures both the frequency and the pulse width: what the timer waits for.</summary>
    private enum Measurement { FirstEdge, SecondEdge, ThirdEdge, Read }

    private Measurement measurement;

    /// <param name="partner">The TCA whose clock the timer can count.</param>
    public XtTcb(XtSystem system, int address, ClockDomain domain, int vector, XtTca partner, XtSignal pin)
        : base(system, address, domain)
    {
        this.partner = partner;
        this.pin = pin;
        controlA = Register(0x00, RunStandby | SynchronizeUpdate | 0x06 | Enable);
        controlB = Register(0x01, Asynchronous | InitialOutput | OutputEnable | 0x07);
        eventControl = Register(0x04, Filter | Edge | CaptureInput);
        var enables = Register(0x05, Capture);
        flags = Register(0x06, Capture);
        flags.AddFlags(Capture);
        var status = Register(0x07, 0);
        Register(0x08, 0x01);
        var temp = Register(0x09);
        var count = Word(0x0A, temp);
        compare = Word(0x0C, temp);
        counter = new XtCounter(Cpu, domain, 0xFFFF, LeaveMark);
        CaptureSignal = new XtEventSignal(Cpu, synchronous: true);
        acceptInput = () => TakeInput(!input);
        startShot = StartShot;
        system.Interrupts.Add(vector, flags, enables, Capture);

        controlA.OnWrite(value =>
        {
            bool starts = !controlA.Has(Enable) && 0 != (value & Enable);
            controlA.Value = value;
            if (starts)
            {
                Begin();
            }
            ApplyClock();
        });
        controlB.OnWrite(value =>
        {
            bool changesMode = Mode != (value & 7);
            controlB.Value = value;
            if (changesMode)
            {
                Begin();
            }
            ApplyMarks();
            ApplyClock();
            ShowOutput();
        });
        status.OnRead(() => (byte)(0 != counter.TickCycles ? 1 : 0));
        count.OnRead(() => (ushort)counter.Value);
        count.OnWrite(value =>
        {
            counter.Set(value);
            if (SingleShot == Mode && value == compare.Value && running)
            {
                Stop();
            }
        });
        compare.OnWrite(value => { compare.Value = value; ApplyMarks(); });
        compare.LowRead += () =>
        {
            if (Mode is CaptureOnEvent or Frequency or PulseWidth or FrequencyPulseWidth)
            {
                flags.Clear(Capture);
                if (Measurement.Read == measurement)
                {
                    measurement = Measurement.FirstEdge;
                }
            }
        };
        partner.ClockChanged += () =>
        {
            if (UsesPartnerClock)
            {
                counter.SetClock(0);
                ApplyClock();
            }
        };
        partner.Restarted += () =>
        {
            if (controlA.Has(SynchronizeUpdate) && controlA.Has(Enable))
            {
                counter.Set(0);
            }
        };
    }

    public XtEventSignal CaptureSignal { get; }

    /// <summary>The level of the waveform output, whether or not it is on the pin.</summary>
    public bool Output => controlA.Has(Enable) && Mode is SingleShot or Pwm8 ? output : controlB.Has(InitialOutput) && Mode is not (SingleShot or Pwm8);

    /// <summary>Raised when the waveform output may have changed.</summary>
    public event Action? OutputChanged;

    public override bool RunsInStandby => controlA.Has(Enable) && controlA.Has(RunStandby) && !UsesPartnerClock;

    /// <summary>The event system's signal for the timer, synchronized.</summary>
    public void TakeEvent(bool level)
    {
        if (!eventControl.Has(Filter))
        {
            TakeInput(level);
            return;
        }
        Cpu.Events.Remove(acceptInput);
        if (level != input)
        {
            After(FilterSamples, acceptInput);
        }
    }

    /// <summary>The event system's signal as it comes, which an asynchronous single shot takes to its output.</summary>
    public void TakeDirectEvent(bool level)
    {
        if (SingleShot == Mode && controlB.Has(Asynchronous) && Triggers(level) && !running && !starting)
        {
            SetOutput(true);
            starting = true;
            After(StartCycles, startShot);
        }
    }

    public override void Reset()
    {
        counter.Reset();
        input = output = starting = running = false;
        measurement = Measurement.FirstEdge;
        ApplyMarks();
        ShowOutput();
    }

    private int Mode => controlB.Value & 7;

    private bool UsesPartnerClock => ClockTca == (controlA.Value >> 1 & 3);

    private int Top => Pwm8 == Mode ? compare.Value & 0xFF : compare.Value;

    /// <summary>Whether an edge is one that starts the timer, or any with EDGE in the single-shot mode.</summary>
    private bool Triggers(bool level) => controlA.Has(Enable) && eventControl.Has(CaptureInput)
        && (SingleShot == Mode ? level || eventControl.Has(Edge) : level != eventControl.Has(Edge));

    /// <summary>The state in which a mode begins. The modes that count by themselves run at once, and the single shot does
    /// too.</summary>
    private void Begin()
    {
        measurement = Measurement.FirstEdge;
        running = Mode is not (Timeout or FrequencyPulseWidth) && (SingleShot != Mode || counter.Value != compare.Value);
        output = running && (SingleShot == Mode || Pwm8 == Mode && counter.Value < compare.Value >> 8);
        ShowOutput();
    }

    private void ApplyMarks()
    {
        switch (Mode)
        {
            case CaptureOnEvent or Frequency or PulseWidth or FrequencyPulseWidth:
                counter.SetMarks();
                break;
            case SingleShot:
                counter.SetMarks(Math.Max(0, Top - 1));
                break;
            case Pwm8:
                counter.SetMarks(Top, Math.Max(0, (compare.Value >> 8) - 1));
                break;
            default:
                counter.SetMarks(Top);
                break;
        }
    }

    private void ApplyClock()
    {
        int cycles = !controlA.Has(Enable) || !running ? 0 : UsesPartnerClock ? partner.TickCycles : 1 << (controlA.Value >> 1 & 1);
        if (counter.TickCycles != cycles)
        {
            counter.SetClock(cycles, UsesPartnerClock && 0 != cycles ? partner.LastTick : null);
        }
    }

    /// <summary>The tick that leaves TOP, or in the modes with an output the value before the output changes.</summary>
    private void LeaveMark()
    {
        int value = counter.Value, top = Top;
        switch (Mode)
        {
            case CaptureOnEvent or Frequency or PulseWidth or FrequencyPulseWidth:
                counter.Set(value + 1);
                return;
            case SingleShot:
                counter.Set(value + 1);
                if (top == value + 1)
                {
                    Stop();
                    NoteCapture();
                }
                return;
            default:
                bool wraps = top == value;
                counter.Set(wraps ? 0 : value + 1);
                if (Pwm8 == Mode)
                {
                    SetOutput(wraps ? 0 < compare.Value >> 8 : output && value + 1 != compare.Value >> 8);
                }
                if (wraps)
                {
                    NoteCapture();
                }
                return;
        }
    }

    private void Stop()
    {
        running = false;
        ApplyClock();
        SetOutput(false);
    }

    private void NoteCapture()
    {
        flags.Set(Capture);
        CaptureSignal.Pulse();
    }

    private void TakeInput(bool level)
    {
        input = level;
        if (!controlA.Has(Enable) || !eventControl.Has(CaptureInput))
        {
            return;
        }
        bool first = Triggers(level);
        switch (Mode)
        {
            case Timeout:
                running = first;
                if (first)
                {
                    counter.Set(0);
                }
                ApplyClock();
                break;
            case CaptureOnEvent when first:
                CaptureCount();
                NoteCapture();
                break;
            case Frequency when first:
                CaptureCount();
                counter.Set(0);
                NoteCapture();
                break;
            case PulseWidth when first:
                counter.Set(0);
                break;
            case PulseWidth:
                CaptureCount();
                NoteCapture();
                break;
            case FrequencyPulseWidth:
                Measure(first);
                break;
            case SingleShot when first && !controlB.Has(Asynchronous) && !running && !starting:
                starting = true;
                After(StartCycles, startShot);
                break;
        }
    }

    private void Measure(bool first)
    {
        switch (measurement)
        {
            case Measurement.FirstEdge when first:
                counter.Set(0);
                running = true;
                measurement = Measurement.SecondEdge;
                break;
            case Measurement.SecondEdge when !first:
                CaptureCount();
                measurement = Measurement.ThirdEdge;
                break;
            case Measurement.ThirdEdge when first:
                running = false;
                measurement = Measurement.Read;
                NoteCapture();
                break;
        }
        ApplyClock();
    }

    private void CaptureCount() => compare.Value = (ushort)counter.Value;

    private void StartShot()
    {
        starting = false;
        counter.Set(0);
        if (0 == compare.Value)
        {
            SetOutput(false);
            NoteCapture();
            return;
        }
        running = true;
        SetOutput(true);
        ApplyClock();
    }

    private void SetOutput(bool level)
    {
        if (output != level)
        {
            output = level;
            ShowOutput();
        }
    }

    private void ShowOutput()
    {
        if (controlB.Has(OutputEnable))
        {
            pin.Drive(new XtPinDrive(Output));
        }
        else
        {
            pin.Release();
        }
        OutputChanged?.Invoke();
    }
}
