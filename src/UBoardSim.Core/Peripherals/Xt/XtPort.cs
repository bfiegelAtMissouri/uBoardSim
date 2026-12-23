// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "PORT - I/O Pin Configuration".

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>An I/O port (PORTx) and its virtual port (VPORTx), whose registers are the same ones at addresses that SBI, CBI,
/// SBIC, and SBIS reach.</summary>
public sealed class XtPort : XtPeripheral
{
    public const int PinCount = 8;

    // PINnCTRL
    private const byte Invert = 0x80, PullUp = 0x08, SenseMask = 0x07;
    private const byte BothEdges = 1, Rising = 2, Falling = 3, InputDisabled = 4, LowLevel = 5;

    /// <summary>The cycles from a change of a pin to IN and to the interrupt flag, through the two stages of the synchronizer.
    /// </summary>
    private const int SynchronizerCycles = 2;

    /// <summary>The cycles after an interrupt in which a fully asynchronous pin gives no other.</summary>
    private const int DeadCycles = 3;

    private readonly AvrRegister direction, output, input, flags;
    private readonly AvrRegister[] control;
    private readonly byte fullyAsynchronous;
    private readonly long[] lastFlag = new long[PinCount];

    /// <summary>What IN reads from a cycle on: the changes of the pins that are on their way through the synchronizer.</summary>
    private readonly Queue<(long Cycle, byte Value)> arriving = new();
    private byte synchronized;

    /// <param name="virtualAddress">The data address of the VPORT.</param>
    /// <param name="fullyAsynchronous">The pins that sense every kind of change without the peripheral clock.</param>
    public XtPort(XtSystem system, char letter, int address, int virtualAddress, int vector, byte fullyAsynchronous = 0x44)
        : base(system, address, ClockDomain.Io)
    {
        Letter = letter;
        this.fullyAsynchronous = fullyAsynchronous;
        direction = Register(0x00);
        AddAliases(0x01, direction);
        output = Register(0x04);
        AddAliases(0x05, output);
        input = Register(0x08);
        flags = Register(0x09);
        Register(0x0A, 0x01);
        control = [.. Enumerable.Range(0, PinCount).Select(bit => Register(0x10 + bit, Invert | PullUp | SenseMask))];
        Pins = [.. Enumerable.Range(0, PinCount).Select(bit => new XtPin(this, bit))];
        Signals = [.. Pins.Select(_ => new XtEventSignal(Cpu, synchronous: false))];
        direction.Changed += UpdatePins;
        output.Changed += UpdatePins;
        input.OnRead(ReadInput);
        input.OnWrite((value, mask) => output.Value ^= (byte)(value & mask));
        flags.OnWrite((value, mask) =>
        {
            flags.Value &= (byte)~(value & mask);
            for (int bit = 0; PinCount > bit; ++bit)
            {
                SenseLowLevel(bit);
            }
        });
        for (int bit = 0; PinCount > bit; ++bit)
        {
            int pin = bit;
            control[bit].Changed += () =>
            {
                Pins[pin].Update();
                Signals[pin].Level = Pins[pin].Input;
                SenseLowLevel(pin);
            };
        }
        AvrRegister[] registers = [direction, output, input, flags];
        for (int index = 0; registers.Length > index; ++index)
        {
            Mirror(system.Space.Add(virtualAddress + index), registers[index]);
        }
        system.Interrupts.Add(vector, () => 0 != flags.Value, flags);
    }

    public char Letter { get; }

    public IReadOnlyList<XtPin> Pins { get; }

    /// <summary>The pins' levels for the event system.</summary>
    public IReadOnlyList<XtEventSignal> Signals { get; }

    public override void Reset()
    {
        arriving.Clear();
        Array.Fill(lastFlag, long.MinValue / 2);
        foreach (var pin in Pins)
        {
            pin.Reset();
        }
        synchronized = input.Value = Levels;
    }

    internal bool Inverts(int bit) => control[bit].Has(Invert);

    internal bool PullsUp(int bit) => control[bit].Has(PullUp);

    internal bool IsOutput(int bit) => direction.Has(1 << bit);

    internal void MakeInput(int bit) => direction.Clear(1 << bit);

    internal bool OutputLevel(int bit) => output.Has(1 << bit);

    internal bool InputEnabled(int bit) => InputDisabled != Sense(bit);

    /// <summary>A pin's input changed. IN keeps its value while the digital input is off.</summary>
    internal void InputChanged(XtPin pin, bool enabled)
    {
        Signals[pin.Bit].Level = pin.Input;
        if (!enabled)
        {
            return;
        }
        byte levels = (byte)(input.Value & ~(1 << pin.Bit) | (pin.Input ? 1 << pin.Bit : 0));
        input.Value = levels;
        arriving.Enqueue((Cpu.Cycles + SynchronizerCycles, levels));
        SenseEdge(pin);
    }

    private byte Levels => (byte)Pins.Sum(pin => pin.Input ? 1 << pin.Bit : 0);

    private int Sense(int bit) => control[bit].Value & SenseMask;

    private byte ReadInput()
    {
        while (arriving.TryPeek(out var change) && change.Cycle <= Cpu.Cycles)
        {
            synchronized = change.Value;
            arriving.Dequeue();
        }
        return synchronized;
    }

    private void SenseEdge(XtPin pin)
    {
        int sense = Sense(pin.Bit);
        bool sensed = sense switch
        {
            BothEdges => true,
            Rising => pin.Input,
            Falling or LowLevel => !pin.Input,
            _ => false,
        };
        if (!sensed)
        {
            return;
        }
        bool asynchronous = 0 != (fullyAsynchronous & 1 << pin.Bit);
        if (System.MainClockStopped)
        {
            if (asynchronous || BothEdges == sense || LowLevel == sense)
            {
                flags.Set(1 << pin.Bit);
            }
            return;
        }
        if (asynchronous && LowLevel != sense && DeadCycles > Cpu.Cycles - lastFlag[pin.Bit])
        {
            return;
        }
        lastFlag[pin.Bit] = Cpu.Cycles;
        After(SynchronizerCycles, () =>
        {
            if (Sense(pin.Bit) == sense && (LowLevel != sense || !pin.Input))
            {
                flags.Set(1 << pin.Bit);
            }
        });
    }

    /// <summary>A pin that senses a low level sets its flag again as long as it is low.</summary>
    private void SenseLowLevel(int bit)
    {
        if (LowLevel == Sense(bit) && !Pins[bit].Input)
        {
            flags.Set(1 << bit);
        }
    }

    private void UpdatePins()
    {
        foreach (var pin in Pins)
        {
            pin.Update();
        }
    }

    /// <summary>Adds the registers that set, clear, and toggle bits of <paramref name="register"/>, which read as it.</summary>
    private void AddAliases(int offset, AvrRegister register)
    {
        AvrRegister set = Register(offset), clear = Register(offset + 1), toggle = Register(offset + 2);
        foreach (var alias in (AvrRegister[])[set, clear, toggle])
        {
            alias.OnRead(() => register.Value);
        }
        set.OnWrite(value => register.Value |= value);
        clear.OnWrite(value => register.Value &= (byte)~value);
        toggle.OnWrite(value => register.Value ^= value);
    }

    private static void Mirror(AvrRegister copy, AvrRegister register)
    {
        copy.OnRead(register.Read);
        copy.OnWrite(register.Write);
        register.Changed += () => copy.Value = register.Value;
    }
}
