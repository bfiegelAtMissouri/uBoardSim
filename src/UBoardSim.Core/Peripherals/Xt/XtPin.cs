// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "PORT - I/O Pin Configuration".

namespace UBoardSim.Core.Peripherals.Xt;

/// <summary>What a peripheral does with a pin in place of its port: gives it a level, makes it an output or an input, or both.
/// Null leaves that to the port's OUT or DIR.</summary>
public readonly record struct XtPinDrive(bool? Level, bool? Output = null)
{
    /// <summary>An output that only pulls low, for a line that others share.</summary>
    public static XtPinDrive OpenDrain(bool high) => new(false, !high);

    /// <summary>An input, whatever the port's DIR says.</summary>
    public static readonly XtPinDrive Input = new(null, false);
}

/// <summary>One pin of a port: what the port and the peripherals drive it with, what is outside it, and what the chip reads.
/// </summary>
public sealed class XtPin
{
    private readonly XtPort port;
    private readonly List<(object Owner, XtPinDrive Drive)> drives = [];
    private bool? external;
    private bool level, input;
    private PinState state = PinState.Input;

    internal XtPin(XtPort port, int bit)
    {
        this.port = port;
        Bit = bit;
    }

    public int Bit { get; }

    /// <summary>The pin's name in the data sheet, such as PA3.</summary>
    public string Name => $"P{port.Letter}{Bit}";

    /// <summary>What the chip drives the pin with, as something outside sees it.</summary>
    public PinState State => state;

    /// <summary>The level on the pin: what the chip drives, or what is outside; a pin with neither keeps its last level.
    /// </summary>
    public bool Level => level;

    /// <summary>The level as the chip's peripherals read it: inverted by INVEN, and low while the digital input is off.</summary>
    public bool Input => input;

    /// <summary>Whether the port's DIR makes the pin an output, whatever a peripheral does with it.</summary>
    public bool PortDrives => port.IsOutput(Bit);

    /// <summary>The voltage from outside, for the analog inputs; null where only a level is known.</summary>
    public double? Volts
    {
        get => volts;
        set
        {
            if (volts != value)
            {
                volts = value;
                VoltsChanged?.Invoke();
            }
        }
    }

    private double? volts;

    /// <summary>Raised when <see cref="Volts"/> changes.</summary>
    public event Action? VoltsChanged;

    /// <summary>The voltage on the pin, for an analog input of a chip with this supply.</summary>
    public double AnalogVolts(double supplyVolts) => Math.Clamp(volts ?? (level ? supplyVolts : 0), 0, supplyVolts);

    /// <summary>Raised when <see cref="State"/> changes.</summary>
    public event Action? StateChanged;

    /// <summary>Raised when <see cref="Input"/> changes.</summary>
    public event Action? InputChanged;

    /// <summary>Puts a level on the pin from outside, or none (null).</summary>
    public void SetExternal(bool? high)
    {
        external = high;
        Update();
    }

    /// <summary>Lets a peripheral drive the pin. Among several, the one that began first has it.</summary>
    public void Drive(object owner, XtPinDrive drive)
    {
        int index = drives.FindIndex(entry => entry.Owner == owner);
        if (0 <= index)
        {
            drives[index] = (owner, drive);
        }
        else
        {
            drives.Add((owner, drive));
        }
        Update();
    }

    /// <summary>Gives the pin back to its port, or to the next peripheral.</summary>
    public void Release(object owner)
    {
        if (0 < drives.RemoveAll(entry => entry.Owner == owner))
        {
            Update();
        }
    }

    /// <summary>Makes the pin an input in its port's DIR, as the USART does when its transmitter stops.</summary>
    public void MakeInput() => port.MakeInput(Bit);

    internal void Reset()
    {
        drives.Clear();
        Update();
    }

    /// <summary>Takes up a change of the port's registers, a peripheral's drive, or the level outside.</summary>
    internal void Update()
    {
        bool inverts = port.Inverts(Bit);
        bool output = port.IsOutput(Bit), high = port.OutputLevel(Bit);
        if (0 < drives.Count)
        {
            output = drives[0].Drive.Output ?? output;
            high = drives[0].Drive.Level ?? high;
        }
        high ^= inverts;
        bool pulledUp = !output && port.PullsUp(Bit);
        var newState = output ? high ? PinState.High : PinState.Low : pulledUp ? PinState.InputPullUp : PinState.Input;
        bool stateChanged = newState != state;
        state = newState;
        if (stateChanged)
        {
            StateChanged?.Invoke();
        }
        level = output ? high : external ?? (pulledUp || level);
        bool enabled = port.InputEnabled(Bit);
        bool newInput = enabled && level != inverts;
        if (newInput != input)
        {
            input = newInput;
            port.InputChanged(this, enabled);
            InputChanged?.Invoke();
        }
    }
}

/// <summary>
/// A peripheral's signal on the pin that PORTMUX gives it. The peripheral drives and reads the signal; when the program selects
/// another pin, the signal moves there.
/// </summary>
public sealed class XtSignal
{
    private readonly XtPin?[] pins;
    private readonly Func<int> route;
    private XtPinDrive? drive;
    private bool input;

    /// <param name="pins">The pin for each value of the signal's field in PORTMUX, or null for none.</param>
    /// <param name="register">The PORTMUX register, or null for a signal with one pin.</param>
    /// <param name="shift">The lowest bit of the field.</param>
    /// <param name="mask">The field's bits, from bit 0.</param>
    public XtSignal(XtPin?[] pins, AvrRegister? register = null, int shift = 0, int mask = 0)
    {
        this.pins = pins;
        route = null == register ? () => 0 : () => register.Value >> shift & mask;
        Pin = Selected;
        Listen();
        if (null != register)
        {
            register.Changed += Move;
        }
    }

    /// <summary>The pin the signal is on now, or null.</summary>
    public XtPin? Pin { get; private set; }

    /// <summary>The level the peripheral reads. A signal on no pin reads high.</summary>
    public bool Input => Pin?.Input ?? true;

    /// <summary>Raised when <see cref="Input"/> changes.</summary>
    public event Action? InputChanged;

    /// <summary>Drives the pin, in place of the port.</summary>
    public void Drive(XtPinDrive newDrive)
    {
        drive = newDrive;
        Pin?.Drive(this, newDrive);
    }

    /// <summary>Leaves the pin to the port.</summary>
    public void Release()
    {
        drive = null;
        Pin?.Release(this);
    }

    private XtPin? Selected => route() is var choice && pins.Length > choice ? pins[choice] : null;

    private void Move()
    {
        var selected = Selected;
        if (selected == Pin)
        {
            return;
        }
        if (null != Pin)
        {
            Pin.InputChanged -= NoteInput;
            Pin.Release(this);
        }
        Pin = selected;
        if (drive is { } driven)
        {
            Pin?.Drive(this, driven);
        }
        Listen();
        NoteInput();
    }

    private void Listen()
    {
        if (null != Pin)
        {
            Pin.InputChanged += NoteInput;
        }
        input = Input;
    }

    private void NoteInput()
    {
        if (input != Input)
        {
            input = Input;
            InputChanged?.Invoke();
        }
    }
}
