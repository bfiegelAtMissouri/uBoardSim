// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A meter on a running circuit (<see cref="CircuitSimulation.CreateVoltmeter"/>, <see cref="CircuitSimulation.CreateAmmeter"/>):
/// <see cref="Instant"/> is the quantity now, and <see cref="Read"/> its average over the simulation's time since the
/// last reading, as a DC meter reads a PWM output as its average. Each change of the leads' voltages is taken at the
/// simulation's time. <see cref="Dispose"/> disconnects the meter.
/// </summary>
public sealed class Multimeter : IDisposable
{
    private readonly Func<double> value;
    private readonly Func<double> clock;
    private readonly Func<bool> unknown;
    private readonly Action[] unsubscribe;
    private double last, lastTime, sum, since;
    private double minimum = double.PositiveInfinity, maximum = double.NegativeInfinity;

    internal Multimeter(Func<double> value, Func<double> clock, Func<bool> unknown, Func<Action, Action[]> watch)
    {
        this.value = value;
        this.clock = clock;
        this.unknown = unknown;
        last = value();
        lastTime = since = clock();
        unsubscribe = watch(Changed);
    }

    /// <summary>Whether a lead is on a net whose voltage is unknown now (<see cref="CircuitSimulation.IsUnknown"/>).</summary>
    public bool Unknown => unknown();

    /// <summary>The quantity now.</summary>
    public double Instant => value();

    /// <summary>The least and greatest values since the meter was connected.</summary>
    public (double Minimum, double Maximum) Range => (Math.Min(minimum, last), Math.Max(maximum, last));

    private void Changed()
    {
        double now = clock();
        sum += last * (now - lastTime);
        lastTime = now;
        minimum = Math.Min(minimum, last);
        maximum = Math.Max(maximum, last);
        last = value();
    }

    /// <summary>The average since the last reading (or since the meter was connected), weighted by time; the value now
    /// when no time has passed.</summary>
    public double Read()
    {
        Changed();
        double span = lastTime - since;
        double average = 0 < span ? sum / span : last;
        sum = 0;
        since = lastTime;
        return average;
    }

    public void Dispose()
    {
        foreach (var action in unsubscribe) action();
    }
}
