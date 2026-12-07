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
