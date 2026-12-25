// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Electrical;

/// <summary>A coil from A to B: an inductance in series with its winding's resistance, stepped through time by the backward Euler method as a
/// capacitor is. Its core does not saturate.</summary>
public sealed class Inductor(Node a, Node b, double henries, double ohms) : Element
{
    /// <summary>A voltage across the inductance below this counts as none: the current has stopped changing.</summary>
    private const double SettledVolts = 1e-6;

    public Node A { get; } = a;

    public Node B { get; } = b;

    public double Henries { get; } = henries;

    /// <summary>The winding's resistance.</summary>
    public double Ohms { get; } = ohms;

    /// <summary>The current from A to B at the last solve, in amperes.</summary>
    public double Amps { get; private set; }

    /// <summary>The time of the last solve, in seconds.</summary>
    private double solvedAt = double.NaN;

    internal override Node[] Terminals { get; } = [a, b];

    /// <summary>Carries a settled coil, its current steady, on to <paramref name="now"/>.</summary>
    internal void Rest(double now)
    {
        if (!double.IsNaN(solvedAt) && now > solvedAt) solvedAt = now;
    }

    private double InductiveOhms(double now)
    {
        const double LeastStep = 1e-9;
        double step = now - solvedAt;
        return Henries / (double.IsNaN(step) || LeastStep > step ? LeastStep : step);
    }

    /// <summary>The coil as a conductance with a voltage behind it: the current from A to B is <c>siemens × (Va − Vb − offset)</c>.</summary>
    internal (double Siemens, double OffsetVolts) Companion(double now)
    {
        double inductive = InductiveOhms(now);
        return (1 / (Ohms + inductive), -inductive * Amps);
    }

    /// <summary>Takes the current that the solved voltages give at <paramref name="now"/>; returns whether it has stopped changing.</summary>
    internal bool Advance(double now)
    {
        var (siemens, offset) = Companion(now);
        Amps = siemens * (A.Volts - B.Volts - offset);
        solvedAt = now;
        return SettledVolts >= Math.Abs(A.Volts - B.Volts - Ohms * Amps);
    }
}
