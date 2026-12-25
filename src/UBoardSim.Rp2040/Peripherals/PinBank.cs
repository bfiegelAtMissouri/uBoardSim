// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>A chip's user GPIOs as the peripherals see them.</summary>
public interface IPinBank
{
    /// <summary>The number of pins.</summary>
    int Count { get; }

    /// <summary>The function selected on the pin (FUNCSEL of its GPIO CTRL register).</summary>
    uint Function(int pin);

    /// <summary>The pin's level.</summary>
    bool Level(int pin);

    /// <summary>The input the peripherals see: the level while the pad's input is enabled, after INOVER.</summary>
    bool Input(int pin);

    /// <summary>Whether something outside the chip drives the pin.</summary>
    bool IsDriven(int pin);

    /// <summary>Recomputes the levels after a peripheral output changed, latching edges and reporting changes.</summary>
    void Update();

    /// <summary>Recomputes the levels of the pins in <paramref name="mask"/> only.</summary>
    void Update(ulong mask);

    /// <summary>The pins whose every level change something needs as it happens (a change handler watching them, or
    /// a GPIO interrupt enabled), rather than their levels at the end of a step.</summary>
    ulong WatchedPins { get; }

    /// <summary>The clk_sys cycle (counted since power-on) that the pins' levels belong to, set by the peripheral that
    /// changes them, so that a <c>PinChanged</c> handler knows when within a step a change happened.</summary>
    ulong CycleCount { get; set; }

    /// <summary>Records the inputs of the pins in <paramref name="mask"/> as they are now, as of cycle
    /// <see cref="CycleCount"/>, for <see cref="InputsAt"/>. <see cref="Update()"/> records the pins it recomputes; a
    /// peripheral whose output reaches the pins before it calls <see cref="Update()"/> records them itself.</summary>
    void RecordInputs(ulong mask);

    /// <summary>The inputs (bit n for pin n) as they were in cycle <paramref name="cycle"/>: <paramref name="current"/>,
    /// the inputs now, with the changes recorded after that cycle undone. A 2-flip-flop input synchronizer passes on
    /// in each cycle the input of 2 cycles before.</summary>
    ulong InputsAt(ulong cycle, ulong current);

    /// <summary>The cycle of the last input change recorded.</summary>
    ulong LastInputChange { get; }

    /// <summary>Has <paramref name="changed"/> called, as of cycle <see cref="CycleCount"/>, when the inputs of pins in
    /// <paramref name="mask"/> may have changed, and adds them to <see cref="WatchedPins"/>. Each watcher has one such call; none with
    /// an empty mask.</summary>
    void Watch(object watcher, ulong mask, Action changed);
}

/// <summary>The blocks that follow pins as they change (<see cref="IPinBank.Watch"/>).</summary>
public sealed class PinWatchers
{
    (object Watcher, ulong Mask, Action Changed)[] entries = [];

    /// <summary>The pins that any block follows.</summary>
    public ulong Mask { get; private set; }

    public void Set(object watcher, ulong mask, Action changed)
    {
        foreach (var entry in entries)
            if (ReferenceEquals(watcher, entry.Watcher) && mask == entry.Mask) return;
        if (0 == mask && Array.TrueForAll(entries, entry => !ReferenceEquals(watcher, entry.Watcher))) return;
        // A new array, since a watcher may be called while another changes its pins.
        var others = entries.Where(entry => !ReferenceEquals(watcher, entry.Watcher));
        entries = [.. 0 == mask ? others : others.Append((watcher, mask, changed))];
        Mask = entries.Aggregate(0UL, (all, entry) => all | entry.Mask);
    }

    public void Notify(ulong mask)
    {
        if (0 == (mask & Mask)) return;
        foreach (var entry in entries)
            if (0 != (mask & entry.Mask)) entry.Changed();
    }
}

/// <summary>
/// The recent changes of a bank's inputs, each with the first clk_sys cycle it is seen in, so that an input
/// synchronizer can read an input as it was a few cycles before. It keeps the last 16 changes; a change recorded
/// with a cycle earlier than the last one recorded (a core whose turn runs behind the other's) takes that cycle.
/// </summary>
public sealed class InputHistory
{
    const int Depth = 16;
    readonly ulong[] cycles = new ulong[Depth], changed = new ulong[Depth], previous = new ulong[Depth];
    int newest, count;
    ulong inputs;

    /// <summary>The cycle of the last change recorded.</summary>
    public ulong LastChange { get; private set; }

    /// <summary>Records the inputs <paramref name="now"/> of the pins in <paramref name="mask"/>, seen from cycle
    /// <paramref name="cycle"/> on.</summary>
    public void Record(ulong cycle, ulong mask, ulong now)
    {
        ulong difference = (inputs ^ now) & mask;
        if (0 == difference) return;
        if (LastChange > cycle) cycle = LastChange;
        newest = (newest + 1) % Depth;
        if (Depth > count) ++count;
        cycles[newest] = cycle;
        changed[newest] = difference;
        previous[newest] = inputs & difference;
        inputs ^= difference;
        LastChange = cycle;
    }

    /// <summary>The inputs in cycle <paramref name="cycle"/>, given the inputs now.</summary>
    public ulong At(ulong cycle, ulong current)
    {
        if (LastChange <= cycle) return current;
        for (int i = 0, at = newest; count > i && cycles[at] > cycle; ++i, at = (at + Depth - 1) % Depth)
            current = (current & ~changed[at]) | previous[at];
        return current;
    }
}

/// <summary>
/// The DMA requests (DREQs) of a chip's peripherals. A level request is asserted while the peripheral can take or
/// give data (a transmit FIFO with room, a receive FIFO holding data); a pulse request counts events (a PWM wrap).
/// </summary>
public interface IDreqSink
{
    /// <summary>Counts one pulse of DREQ <paramref name="dreq"/>.</summary>
    void Pulse(int dreq);
}
