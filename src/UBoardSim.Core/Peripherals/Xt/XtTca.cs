// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "TCA - 16-bit Timer/Counter Type A".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>
/// The 16-bit timer/counter type A (TCAn) with three compare channels, or in split mode two 8-bit timers that count down with
/// three channels each. Reaching a compare value, TOP, or BOTTOM shows a tick later: in the flags, the events, and the
/// waveform outputs.
/// </summary>
public sealed class XtTca : XtPeripheral
{
    public const int Channels = 3, Outputs = 2 * Channels;

    private const byte Enable = 0x01, SplitMode = 0x01, AutoLock = 0x08, CountEvents = 0x01;
    private const byte Direction = 0x01, LockUpdate = 0x02, PeriodBufferValid = 0x01;
    private const byte Overflow = 0x01, HighUnderflow = 0x02, Compare0 = 0x10;
    private const int Update = 1, Restart = 2, HardReset = 3;
    private const int Frequency = 1, SingleSlope = 3, DualSlopeTop = 5, DualSlopeBoth = 6, DualSlopeBottom = 7;
    private const int PositiveEdge = 0, AnyEdge = 1, HighLevel = 2, UpDown = 3;

    private static readonly int[] Divisions = [1, 2, 4, 8, 16, 64, 256, 1024];

    private readonly AvrRegister controlA, controlB, controlC, controlD, controlE, bufferValid, eventControl, flags;
    private readonly AvrRegister[] registers;
    private readonly XtWordRegister countWord, period, periodBuffer;
    private readonly XtWordRegister[] compare, compareBuffer;
    private readonly XtCounter counter, highCounter;
    private readonly XtSignal[] pins;
    private readonly bool[] outputs = new bool[Outputs];
    private bool eventLevel;

    /// <summary>The cycle on which CLK_TCA began, and the cycles of its ticks.</summary>
    private long clockStart;
    private int clockCycles;

    /// <param name="firstVector">The vector of OVF and LUNF, which HUNF's and the three of CMP0 to CMP2 follow.</param>
    /// <param name="pins">The pins of WO0 to WO5.</param>
    public XtTca(XtSystem system, int address, ClockDomain domain, int firstVector, XtSignal[] pins)
        : base(system, address, domain)
    {
        this.pins = pins;
        controlA = Register(0x00, 0x0F);
        controlB = Register(0x01, 0x7F);
        controlC = Register(0x02, 0x77);
        controlD = Register(0x03, SplitMode);
        controlE = Register(0x04, 0x0F);
        var controlESet = Register(0x05, 0x0F);
        bufferValid = Register(0x06, 0x0F);
        var bufferValidSet = Register(0x07, 0x0F);
        eventControl = Register(0x09, 0x0F);
        var enables = Register(0x0A, 0x73);
        flags = Register(0x0B, 0x73);
        flags.AddFlags(0x73);
        var debug = Register(0x0E, 0x01);
        var temp = Register(0x0F);
        countWord = Word(0x20, temp);
        period = Word(0x26, temp, 0xFFFF);
        compare = [.. Enumerable.Range(0, Channels).Select(channel => Word(0x28 + 2 * channel, temp))];
        periodBuffer = Word(0x36, temp, 0xFFFF);
        compareBuffer = [.. Enumerable.Range(0, Channels).Select(channel => Word(0x38 + 2 * channel, temp))];
        registers = [controlA, controlB, controlC, controlD, controlE, bufferValid, eventControl, enables, flags, debug, temp];
        counter = new XtCounter(Cpu, domain, 0xFFFF, LeaveMark);
        highCounter = new XtCounter(Cpu, domain, 0xFF, () => LeaveSplitMark(high: true));
        OverflowSignal = new XtEventSignal(Cpu, synchronous: true);
        HighUnderflowSignal = new XtEventSignal(Cpu, synchronous: true);
        CompareSignals = [.. Enumerable.Range(0, Channels).Select(_ => new XtEventSignal(Cpu, synchronous: true))];

        Cpu.Events.Resumed += (resumed, stopped) => clockStart += resumed == domain ? stopped : 0;
        controlA.OnWrite(value => { controlA.Value = value; ApplyClock(); });
        controlB.OnWrite(value => { controlB.Value = value; Configure(); });
        controlC.OnWrite(value =>
        {
            // Only while the timer stands still, and then the bits are the waveform outputs themselves.
            if (!controlA.Has(Enable))
            {
                for (int channel = 0; Channels > channel; ++channel)
                {
                    SetOutput(channel, 0 != (value & 1 << channel));
                    SetOutput(Channels + channel, Split && 0 != (value & 0x10 << channel));
                }
            }
        });
        controlC.OnRead(() => (byte)Enumerable.Range(0, Channels).Sum(channel =>
            (outputs[channel] ? 1 << channel : 0) | (outputs[Channels + channel] ? 0x10 << channel : 0)));
        controlD.OnWrite(value => { controlD.Value = value; Configure(); });
        controlE.OnRead(ReadControlE);
        controlE.OnWrite(value => WriteControlE((byte)(ReadControlE() & ~value & (Direction | LockUpdate)), value));
        controlESet.OnRead(ReadControlE);
        controlESet.OnWrite(value => WriteControlE((byte)((ReadControlE() | value) & (Direction | LockUpdate)), value));
        bufferValid.OnWrite(value => bufferValid.Value &= (byte)~value);
        bufferValidSet.OnRead(() => bufferValid.Value);
        bufferValidSet.OnWrite(value => bufferValid.Value |= value);
        eventControl.OnWrite(value => { eventControl.Value = value; ApplyClock(); });
        countWord.OnRead(() => (ushort)(Split ? highCounter.Value << 8 | counter.Value : counter.Value));
        countWord.OnWrite(value =>
        {
            counter.Set(Split ? value & 0xFF : value);
            highCounter.Set(value >> 8);
        });
        period.OnWrite(value => { period.Value = value; ApplyMarks(); });
        periodBuffer.OnWrite(value => { periodBuffer.Value = value; NoteBuffer(PeriodBufferValid); });
        for (int channel = 0; Channels > channel; ++channel)
        {
            int index = channel;
            compare[channel].OnWrite(value => { compare[index].Value = value; ApplyMarks(); });
            compareBuffer[channel].OnWrite(value => { compareBuffer[index].Value = value; NoteBuffer((byte)(2 << index)); });
            system.Interrupts.Add(firstVector + 2 + channel, flags, enables, Compare0 << channel);
        }
        system.Interrupts.Add(firstVector, flags, enables, Overflow);
        system.Interrupts.Add(firstVector + 1, flags, enables, HighUnderflow);
    }

    public XtEventSignal OverflowSignal { get; }

    public XtEventSignal HighUnderflowSignal { get; }

    public IReadOnlyList<XtEventSignal> CompareSignals { get; }

    /// <summary>The cycles of a tick of CLK_TCA, which a TCB can count, or 0 while the timer is off.</summary>
    public int TickCycles => controlA.Has(Enable) ? Divisions[controlA.Value >> 1 & 7] : 0;

    /// <summary>The cycle of CLK_TCA's last tick.</summary>
    public long LastTick => 0 == clockCycles ? Cpu.Cycles : Cpu.Cycles - (Cpu.Cycles - clockStart) % clockCycles;

    /// <summary>Raised when CLK_TCA changes.</summary>
    public event Action? ClockChanged;

    /// <summary>Raised when the timer restarts: at an overflow, or by the RESTART command.</summary>
    public event Action? Restarted;

    /// <summary>The level of a waveform output, whether or not it is on a pin.</summary>
    public bool Output(int index) => outputs[index];

    /// <summary>Raised when a waveform output changes.</summary>
    public event Action? OutputChanged;

    /// <summary>The event system's signal for the timer.</summary>
    public void TakeEvent(bool level)
    {
        eventLevel = level;
        if (Split || !eventControl.Has(CountEvents) || !controlA.Has(Enable))
        {
            return;
        }
        switch (EventAction)
        {
            case PositiveEdge when level:
            case AnyEdge:
                if (!Cpu.Events.IsFrozen(Domain))
                {
                    counter.Tick();
                }
                break;
            case HighLevel:
                ApplyClock();
                break;
            case UpDown:
                counter.SetDirection(level);
                break;
        }
    }

    public override void Reset()
    {
        counter.Reset();
        highCounter.Reset();
        Array.Clear(outputs);
        eventLevel = false;
        clockCycles = 0;
        SetSplit();
        Configure();
    }

    private bool Split => controlD.Has(SplitMode);

    private int Mode => controlB.Value & 7;

    private int EventAction => eventControl.Value >> 1 & 7;

    private bool DualSlope => Mode is DualSlopeTop or DualSlopeBoth or DualSlopeBottom;

    private int Top => Frequency == Mode ? compare[0].Value : period.Value;

    private byte ReadControlE() => (byte)(controlE.Value & LockUpdate | (counter.Down && !Split ? Direction : 0));

    private void WriteControlE(byte settings, byte written)
    {
        int command = written >> 2 & 3;
        if (Split)
        {
            // CMDEN says which of the two timers take the command: both, or none.
            if (3 == (written & 3))
            {
                Command(command);
            }
            return;
        }
        controlE.Value = (byte)(settings & LockUpdate);
        counter.SetDirection(0 != (settings & Direction));
        Command(command);
    }

    private void Command(int command)
    {
        switch (command)
        {
            case Update:
                TakeBuffers();
                break;
            case Restart:
                counter.Set(0);
                highCounter.Set(0);
                counter.SetDirection(Split);
                for (int index = 0; Outputs > index; ++index)
                {
                    SetOutput(index, false);
                }
                Restarted?.Invoke();
                break;
            case HardReset when !controlA.Has(Enable):
                foreach (var register in registers)
                {
                    register.Reset();
                }
                period.Value = periodBuffer.Value = 0xFFFF;
                foreach (var word in compare.Concat(compareBuffer))
                {
                    word.Value = 0;
                }
                counter.SetClock(0);
                highCounter.SetClock(0);
                Reset();
                break;
        }
    }

    /// <summary>Takes up CTRLB and CTRLD: how the timer counts, and which outputs are on their pins.</summary>
    private void Configure()
    {
        SetSplit();
        for (int index = 0; Outputs > index; ++index)
        {
            bool enabled = Split
                ? controlB.Has(1 << index % Channels << (Channels > index ? 0 : 4))
                : Channels > index && 0 != Mode && controlB.Has(Compare0 << index);
            if (enabled)
            {
                pins[index].Drive(new XtPinDrive(outputs[index]));
            }
            else
            {
                pins[index].Release();
            }
        }
        if (!Split && controlB.Has(AutoLock))
        {
            controlE.Set(LockUpdate);
        }
        ApplyMarks();
        ApplyClock();
    }

    private void SetSplit()
    {
        foreach (var word in compare.Append(period).Append(countWord))
        {
            word.SeparateBytes = Split;
        }
        counter.SetDirection(Split || counter.Down && !splitBefore);
        highCounter.SetDirection(Split);
        if (Split && !splitBefore)
        {
            int value = counter.Value;
            counter.Set(value & 0xFF);
            highCounter.Set(value >> 8);
        }
        splitBefore = Split;
    }

    private bool splitBefore;

    private void ApplyMarks()
    {
        if (Split)
        {
            counter.SetMarks([.. compare.Select(word => word.Value & 0xFF)]);
            highCounter.SetMarks([.. compare.Select(word => word.Value >> 8)]);
        }
        else
        {
            counter.SetMarks(0, Top, compare[0].Value, compare[1].Value, compare[2].Value);
        }
    }

    private void ApplyClock()
    {
        int cycles = TickCycles;
        if (clockCycles != cycles)
        {
            clockStart = Cpu.Cycles;
            clockCycles = cycles;
            ClockChanged?.Invoke();
        }
        bool countsEvents = !Split && eventControl.Has(CountEvents);
        bool counts = !countsEvents || UpDown == EventAction || HighLevel == EventAction && eventLevel;
        int ticks = counts ? cycles : 0;
        if (counter.TickCycles != ticks)
        {
            counter.SetClock(ticks, LastTick);
        }
        if (highCounter.TickCycles != (Split ? cycles : 0))
        {
            highCounter.SetClock(Split ? cycles : 0, LastTick);
        }
    }

    private void NoteBuffer(byte bit)
    {
        bufferValid.Set(bit);
        if (controlB.Has(AutoLock))
        {
            int enabled = controlB.Value >> 4 & 7;
            if (enabled == (bufferValid.Value >> 1 & enabled))
            {
                controlE.Clear(LockUpdate);
            }
        }
    }

    /// <summary>The UPDATE condition: the valid buffers go to PER and CMPn, unless LUPD holds them.</summary>
    private void UpdateCondition()
    {
        if (!controlE.Has(LockUpdate))
        {
            TakeBuffers();
            if (controlB.Has(AutoLock))
            {
                controlE.Set(LockUpdate);
            }
        }
    }

    private void TakeBuffers()
    {
        if (0 == bufferValid.Value)
        {
            return;
        }
        if (bufferValid.Has(PeriodBufferValid))
        {
            period.Value = periodBuffer.Value;
        }
        for (int channel = 0; Channels > channel; ++channel)
        {
            if (bufferValid.Has(2 << channel))
            {
                compare[channel].Value = compareBuffer[channel].Value;
            }
        }
        bufferValid.Value = 0;
        ApplyMarks();
    }

    /// <summary>The tick that leaves 0, TOP, a compare value, or the counter's end.</summary>
    private void LeaveMark()
    {
        if (Split)
        {
            LeaveSplitMark(high: false);
            return;
        }
        int value = counter.Value, top = Top;
        bool turnsDown = DualSlope && !counter.Down && top == value && 0 < top;
        bool turnsUp = DualSlope && counter.Down && 0 == value;
        bool down = turnsDown || counter.Down && !turnsUp;
        for (int channel = 0; Channels > channel; ++channel)
        {
            int match = compare[channel].Value;
            if (0 == value && (SingleSlope == Mode || DualSlope))
            {
                SetOutput(channel, 0 < match);
            }
            if (match != value)
            {
                continue;
            }
            flags.Set(Compare0 << channel);
            CompareSignals[channel].Pulse();
            if (Frequency == Mode)
            {
                SetOutput(channel, !outputs[channel]);
            }
            else if (SingleSlope == Mode)
            {
                SetOutput(channel, false);
            }
            else if (DualSlope)
            {
                SetOutput(channel, down && 0 < match);
            }
        }
        if (DualSlope)
        {
            LeaveOnSlope(value, top, turnsDown, turnsUp, down);
        }
        else if (counter.Down)
        {
            counter.Set(0 == value ? top : value - 1);
            if (0 == value)
            {
                Wrap();
            }
        }
        else
        {
            counter.Set(top == value || 0xFFFF == value ? 0 : value + 1);
            if (top == value)
            {
                Wrap();
            }
        }
        void Wrap()
        {
            UpdateCondition();
            SetOverflow();
            Restarted?.Invoke();
        }
    }

    private void LeaveOnSlope(int value, int top, bool turnsDown, bool turnsUp, bool down)
    {
        counter.SetDirection(down);
        counter.Set(0 == top ? 0 : value + (down ? -1 : 1));
        if (turnsDown && Mode is DualSlopeTop or DualSlopeBoth)
        {
            SetOverflow();
        }
        if (turnsUp)
        {
            UpdateCondition();
            if (Mode is DualSlopeBottom or DualSlopeBoth)
            {
                SetOverflow();
            }
            Restarted?.Invoke();
        }
    }

    private void SetOverflow()
    {
        flags.Set(Overflow);
        OverflowSignal.Pulse();
    }

    /// <summary>The same for one of the two timers of split mode, whose outputs are set on a match and cleared at BOTTOM.
    /// </summary>
    private void LeaveSplitMark(bool high)
    {
        var timer = high ? highCounter : counter;
        int value = timer.Value;
        for (int channel = 0; Channels > channel; ++channel)
        {
            int match = high ? compare[channel].Value >> 8 : compare[channel].Value & 0xFF;
            int output = high ? Channels + channel : channel;
            if (match == value && 0 < match)
            {
                SetOutput(output, true);
            }
            if (0 == value)
            {
                SetOutput(output, false);
            }
            if (match == value && !high)
            {
                flags.Set(Compare0 << channel);
                CompareSignals[channel].Pulse();
            }
        }
        if (0 != value)
        {
            timer.Set(value - 1);
            return;
        }
        timer.Set(high ? period.Value >> 8 : period.Value & 0xFF);
        flags.Set(high ? HighUnderflow : Overflow);
        (high ? HighUnderflowSignal : OverflowSignal).Pulse();
        if (!high)
        {
            Restarted?.Invoke();
        }
    }

    private void SetOutput(int index, bool level)
    {
        if (outputs[index] == level)
        {
            return;
        }
        outputs[index] = level;
        bool enabled = Split
            ? controlB.Has(1 << index % Channels << (Channels > index ? 0 : 4))
            : Channels > index && 0 != Mode && controlB.Has(Compare0 << index);
        if (enabled)
        {
            pins[index].Drive(new XtPinDrive(level));
        }
        OutputChanged?.Invoke();
    }
}
