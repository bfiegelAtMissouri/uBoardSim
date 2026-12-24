// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "CCL - Configurable Custom Logic".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>What a look-up table can take as an input, besides its own feedback, the next table, and events: the values of
/// INSELn from IO on.</summary>
/// <param name="table">The number of the look-up table.</param>
/// <param name="input">0 to 2.</param>
/// <param name="source">The value of INSELn.</param>
public delegate bool XtLogicInput(int table, int input, int source);

/// <summary>
/// The configurable custom logic (CCL): look-up tables of three inputs, each with a synchronizer or filter and an edge
/// detector, and a sequencer for each pair.
/// </summary>
public sealed class XtCcl : XtPeripheral
{
    private const byte RunStandby = 0x40, Enable = 0x01;
    private const byte EdgeDetector = 0x80, OutputEnable = 0x40;
    private const int Feedback = 1, Link = 2, EventA = 3, EventB = 4;
    private const int Synchronizer = 1, Filter = 2;
    private const int PeripheralClock = 0, InputClock = 1, FastClock = 4, SlowClock = 5, SlowestClock = 6;
    private const int FlipFlop = 1, ToggleFlop = 2, Latch = 3, SetReset = 4;

    private readonly AvrRegister control, interruptControl, flags;
    private readonly AvrRegister[] sequencers;
    private readonly Table[] tables;
    private readonly XtLogicInput inputs;
    private readonly XtSleepControl sleep;
    private bool updating, again;

    /// <param name="outputs">The pins of the tables' outputs, two tables for each sequencer.</param>
    public XtCcl(XtSystem system, int address, ClockDomain domain, int vector, XtSignal[] outputs, XtLogicInput inputs, XtSleepControl sleep)
        : base(system, address, domain)
    {
        this.inputs = inputs;
        this.sleep = sleep;
        control = Register(0x00, RunStandby | Enable);
        sequencers = [.. Enumerable.Range(0, outputs.Length / 2).Select(index => Register(0x01 + index, 0x0F))];
        interruptControl = Register(0x05);
        flags = Register(0x07, (byte)((1 << outputs.Length) - 1));
        flags.AddFlags((1 << outputs.Length) - 1);
        tables = [.. outputs.Select((pin, index) => new Table(Cpu, pin, Register(0x08 + 4 * index), Register(0x09 + 4 * index),
            Register(0x0A + 4 * index, 0x0F), Register(0x0B + 4 * index)))];
        control.Changed += Update;
        for (int index = 0; tables.Length > index; ++index)
        {
            var table = tables[index];
            table.Tick = () => { table.TickPending = false; TickClock(table); };
            table.Control.OnWrite(value =>
            {
                // The settings can be written with ENABLE, but not while it is 1, nor as it becomes 0.
                table.Control.Value = table.Enabled ? (byte)(table.Control.Value & ~Enable | value & Enable) : value;
                Update();
            });
            foreach (var register in (AvrRegister[])[table.FirstInputs, table.LastInput, table.Truth])
            {
                register.OnWrite(value =>
                {
                    if (!table.Enabled)
                    {
                        register.Value = value;
                        Update();
                    }
                });
            }
        }
        for (int index = 0; sequencers.Length > index; ++index)
        {
            var (sequencer, even) = (sequencers[index], tables[2 * index]);
            sequencer.OnWrite(value =>
            {
                if (!even.Enabled)
                {
                    sequencer.Value = value;
                    Update();
                }
            });
        }
        sleep.Changed += Update;
        system.Interrupts.Add(vector, () => 0 != flags.Value, flags);
    }

    /// <summary>The tables' outputs, for the event system.</summary>
    public IReadOnlyList<XtEventSignal> OutputSignals => [.. tables.Select(table => table.Output)];

    public override bool RunsInStandby => control.Has(Enable) && control.Has(RunStandby);

    /// <summary>The event system's signal for a table's input A (0) or B (1).</summary>
    public void TakeEvent(int table, int input, bool level)
    {
        tables[table].Events[input] = level;
        Update();
    }

    public override void Reset()
    {
        foreach (var table in tables)
        {
            table.Reset();
            table.Output.Level = false;
            table.Pin.Release();
        }
    }

    /// <summary>Takes up a change of an input or a setting, through all the tables that depend on one another.</summary>
    public void Update()
    {
        again = true;
        if (updating)
        {
            return;
        }
        updating = true;
        // Tables that feed one another back without a clock can oscillate; a real one does so faster than anything here sees.
        for (int pass = 0; again && 4 * tables.Length > pass; ++pass)
        {
            again = false;
            for (int index = 0; tables.Length > index; ++index)
            {
                Evaluate(index);
            }
            for (int index = 0; tables.Length > index; ++index)
            {
                Show(index);
            }
        }
        updating = false;
    }

    private void Evaluate(int index)
    {
        var table = tables[index];
        bool runs = control.Has(Enable) && table.Enabled;
        if (!runs)
        {
            table.Clear();
            return;
        }
        int selected = 0;
        for (int input = 0; 3 > input; ++input)
        {
            selected |= Input(index, input) ? 1 << input : 0;
        }
        bool clocked = 0 != (selected & 4);
        if (InputClock == table.ClockSource)
        {
            selected &= 3;
        }
        table.Raw = table.Truth.Has(1 << selected);
        if (!table.IsClocked)
        {
            table.Direct = table.Raw;
        }
        if (InputClock == table.ClockSource)
        {
            bool rises = clocked && !table.ClockLevel;
            table.ClockLevel = clocked;
            if (rises)
            {
                TickClock(table);
            }
        }
        else if (table.IsClocked && !table.Settled || 0 == (index & 1) && SequencerMoves(index))
        {
            RequestTick(table);
        }
        if (0 == (index & 1))
        {
            Follow(index);
        }
    }

    private bool Input(int index, int input)
    {
        var table = tables[index];
        int source = input switch
        {
            0 => table.FirstInputs.Value & 15,
            1 => table.FirstInputs.Value >> 4,
            _ => table.LastInput.Value,
        };
        return source switch
        {
            0 => false,
            Feedback => Final(index & ~1),
            Link => tables[(index + 1) % tables.Length].Direct,
            EventA or EventB => table.Events[source - EventA],
            _ => inputs(index, input, source),
        };
    }

    /// <summary>The output of a table: an even one's is its sequencer's while that is on.</summary>
    private bool Final(int index) => 0 == (index & 1) && 0 != sequencers[index / 2].Value ? tables[index].Sequenced : tables[index].Direct;

    /// <summary>The latches among the sequencers, which no clock times.</summary>
    private void Follow(int even)
    {
        var (first, second) = (tables[even], tables[even + 1]);
        switch (sequencers[even / 2].Value)
        {
            case Latch when second.Direct:
                first.Sequenced = first.Direct;
                break;
            case SetReset when first.Direct != second.Direct:
                first.Sequenced = first.Direct;
                break;
        }
    }

    /// <summary>What a clocked sequencer holds after the next edge.</summary>
    private bool NextState(int even)
    {
        var (first, second) = (tables[even], tables[even + 1]);
        return sequencers[even / 2].Value switch
        {
            FlipFlop => second.Direct ? first.Direct : first.Sequenced,
            ToggleFlop => first.Sequenced ? !second.Direct : first.Direct,
            _ => first.Sequenced,
        };
    }

    private bool SequencerMoves(int even) => NextState(even) != tables[even].Sequenced;

    private void RequestTick(Table table)
    {
        if (table.TickPending)
        {
            return;
        }
        double hertz = table.ClockSource switch
        {
            FastClock => System.Clock.OscillatorHertz,
            SlowClock => XtClock.SlowHertz,
            SlowestClock => XtClock.SlowHertz / 32,
            PeripheralClock => System.Clock.Frequency,
            _ => 0,
        };
        if (0 < hertz)
        {
            table.TickPending = true;
            After(Math.Max(1, (long)Math.Round(System.Clock.Frequency / hertz)), table.Tick);
        }
    }

    /// <summary>A rising edge of a table's clock, which the sequencer of an even table shares.</summary>
    private void TickClock(Table table)
    {
        int index = Array.IndexOf(tables, table);
        bool sequenced = 0 == (index & 1) ? NextState(index) : table.Sequenced;
        table.TakeClock();
        table.Sequenced = sequenced;
        Update();
    }

    private void Show(int index)
    {
        var table = tables[index];
        bool runs = control.Has(Enable) && table.Enabled;
        bool stopped = sleep.InStandby && !control.Has(RunStandby) && (table.IsClocked || 0 != sequencers[index / 2].Value);
        bool level = runs && !stopped && Final(index);
        if (runs && table.Control.Has(OutputEnable))
        {
            table.Pin.Drive(new XtPinDrive(level, true));
        }
        else
        {
            table.Pin.Release();
        }
        if (level == table.Output.Level)
        {
            return;
        }
        table.Output.Level = level;
        again = true;
        if (0 != (interruptControl.Value >> 2 * index & (level ? 1 : 2)))
        {
            flags.Set(1 << index);
        }
    }

    /// <summary>One look-up table.</summary>
    private sealed class Table(AvrCpu cpu, XtSignal pin, AvrRegister control, AvrRegister firstInputs, AvrRegister lastInput, AvrRegister truth)
    {
        /// <summary>The flip-flops of the synchronizer or the filter, the first in bit 0.</summary>
        private int stages;

        /// <summary>What the edge detector saw at the last clock.</summary>
        private bool filtered, edgeSeen;

        public XtSignal Pin => pin;
        public AvrRegister Control => control;
        public AvrRegister FirstInputs => firstInputs;
        public AvrRegister LastInput => lastInput;
        public AvrRegister Truth => truth;
        public bool[] Events { get; } = new bool[2];
        public Action Tick { get; set; } = () => { };
        public bool TickPending { get; set; }
        public XtEventSignal Output { get; } = new(cpu, synchronous: false);

        /// <summary>The truth table's output, and that after the filter and the edge detector.</summary>
        public bool Raw { get; set; }
        public bool Direct { get; set; }

        /// <summary>The sequencer's output, in an even table.</summary>
        public bool Sequenced { get; set; }

        public bool ClockLevel { get; set; }

        public bool Enabled => control.Has(Enable);

        public int ClockSource => control.Value >> 1 & 7;

        private int FilterMode => control.Value >> 4 & 3;

        public bool IsClocked => FilterMode is Synchronizer or Filter || control.Has(EdgeDetector);

        /// <summary>Whether more clocks change nothing while the input stays.</summary>
        public bool Settled => stages == (Raw ? 7 : 0) && filtered == Raw && edgeSeen == filtered && (!control.Has(EdgeDetector) || !Direct);

        public void Clear()
        {
            stages = 0;
            filtered = edgeSeen = Raw = Direct = Sequenced = ClockLevel = false;
        }

        public void Reset()
        {
            Clear();
            TickPending = false;
            Array.Clear(Events);
        }

        public void TakeClock()
        {
            if (!IsClocked)
            {
                return;
            }
            bool before = filtered;
            filtered = FilterMode switch
            {
                Synchronizer => 0 != (stages & 1),
                Filter => (stages >> 1 & 3) switch { 3 => true, 0 => false, _ => filtered },
                _ => Raw,
            };
            stages = stages << 1 & 6 | (Raw ? 1 : 0);
            Direct = control.Has(EdgeDetector) ? filtered && !before : filtered;
            edgeSeen = before;
        }
    }
}
