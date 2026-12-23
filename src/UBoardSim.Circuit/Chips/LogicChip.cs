// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Chips;

/// <summary>How a chip's behavior reads its input pins and sets its output pins.</summary>
public interface IChipIo
{
    /// <summary>The logic level of a pin's net, read through the chip's input thresholds.</summary>
    bool In(string pin);

    /// <summary>Drives a pin high or low, or releases it (null: high impedance, or an open collector off).</summary>
    void Out(string pin, bool? level);

    /// <summary>Closes or opens an analog switch of the chip, by its index in the chip's description.</summary>
    void Switch(int index, bool closed);

    /// <summary>The pins the chip reads.</summary>
    IReadOnlyList<string> InputPins { get; }
}

/// <summary>
/// A logic chip's behavior: <see cref="Update"/> runs when any input changes and sets the outputs from the inputs and
/// the chip's state. Edges are found by comparing each input with its level at the last update. The delay from
/// an input to an output is <see cref="PropagationDelays"/>'s.
/// </summary>
public abstract class LogicChip
{
    private IChipIo? io;
    private readonly Dictionary<string, bool> previous = [];

    public void Attach(IChipIo chipIo) => io = chipIo;

    /// <summary>Updates the outputs, then remembers the inputs for finding the next edges.</summary>
    public void Evaluate()
    {
        Update();
        foreach (string pin in io!.InputPins)
        {
            previous[pin] = io.In(pin);
        }
    }

    protected abstract void Update();

    protected bool In(string pin) => io!.In(pin);

    private bool Before(string pin) => previous.TryGetValue(pin, out bool level) ? level : In(pin);

    /// <summary>The pin went from low to high since the last update.</summary>
    protected bool Rose(string pin) => In(pin) && !Before(pin);

    /// <summary>The pin went from high to low since the last update.</summary>
    protected bool Fell(string pin) => !In(pin) && Before(pin);

    protected void Out(string pin, bool? level) => io!.Out(pin, level);

    protected void Switch(int index, bool closed) => io!.Switch(index, closed);

    /// <summary>The binary number on <paramref name="pins"/>, least significant first.</summary>
    protected int Number(params string[] pins)
    {
        int value = 0;
        for (int i = 0; pins.Length > i; ++i)
        {
            if (In(pins[i]))
            {
                value |= 1 << i;
            }
        }
        return value;
    }
}
