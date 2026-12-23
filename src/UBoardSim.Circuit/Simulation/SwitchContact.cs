// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: J. Ganssle, "A Guide to Debouncing": 18 kinds of switches bounced for 1.6 ms on average, and all but one for 6.2 ms at most.

using UBoardSim.Circuit.Electrical;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The contact of a switch or a button. With <see cref="Bounces"/>, it touches and lets go a few times before it stays closed or open,
/// for 0.5 to 6 ms and most often less than 2, as a real one does; without, it changes at once. The bounces differ from one press
/// to the next, and are the same each time a circuit runs with the same presses.
/// </summary>
public sealed class SwitchContact(CircuitSimulation simulation, Conductance contact, double closedOhms)
{
    /// <summary>The setting of a part whose contacts bounce, in its parameters: 1, or 0 or none for clean contacts.</summary>
    public const string BounceParam = "bounce";

    const double ShortestSeconds = 0.5e-3, LongestSeconds = 6e-3;

    readonly Random random = new(1);

    // The number of the last change: what is left of the bounces of the one before no longer counts.
    int change;

    public bool Bounces { get; set; }

    /// <summary>Whether the contact is closed, or will stay so once it has stopped bouncing.</summary>
    public bool Closed { get; private set; }

    /// <summary>The longest time the contact bounces.</summary>
    public double MostSeconds { get; init; } = LongestSeconds;

    public void Set(bool closed)
    {
        if (closed == Closed) return;
        Closed = closed;
        int own = ++change;
        Touch(closed);
        if (!Bounces) return;
        // The square makes short times the likelier ones: 2.3 ms on average.
        double share = random.NextDouble(), total = Math.Min(MostSeconds, ShortestSeconds + share * share * (LongestSeconds - ShortestSeconds));
        int pulses = random.Next(2, 8);
        // Each pulse has its part of the time, and falls somewhere in it.
        for (int pulse = 0; pulses > pulse; ++pulse)
        {
            double part = total / pulses, start = part * (pulse + 0.1 + 0.4 * random.NextDouble()), length = part * (0.05 + 0.4 * random.NextDouble());
            At(start, !closed);
            At(start + length, closed);
        }

        void At(double seconds, bool touches) => simulation.After(seconds, () =>
        {
            if (own == change) Touch(touches);
        });
    }

    void Touch(bool touches) => contact.SetOhms(touches ? closedOhms : CircuitSimulation.OpenOhms);
}
