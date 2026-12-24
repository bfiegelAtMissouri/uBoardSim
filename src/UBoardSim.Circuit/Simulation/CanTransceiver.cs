// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// Adafruit's CAN Pal: a TJA1051T/3 CAN transceiver (NXP's data sheet, rev. 9, typical values), whose 5 V the board makes from VCC's 3 to 5 V,
/// and 120 Ω between CANH and CANL behind a switch. TX low is dominant: it drives CANH up and CANL down, 3.5 V and 1.5 V on a bus
/// with its two terminations. TX high is recessive: the bus's own resistors bring both lines to 2.5 V. RX is low while CANH is above
/// CANL by 0.9 V, and high again under 0.5 V. SLNT high turns the transmitter off, as TX low for 1 ms does until TX is high again.
/// </summary>
public sealed class CanTransceiver : IPartControls
{
    public const double LeastSupplyVolts = 3, TerminationOhms = 120, DominantTimeoutSeconds = 0.001;

    private const double OpenHighVolts = 4.3, OpenLowVolts = 0.7, DominantOhms = 24;
    private const double RecessiveVolts = 2.5, RecessiveOhms = 15_000;
    private const double TxPullUpOhms = 30_000, SilentPullDownOhms = 1_000_000, RxOhms = 100;

    private readonly CircuitSimulation simulation;
    private readonly Node vcc, ground, tx, silent, busHigh, busLow;
    private readonly Driver rxOutput, highOutput, lowOutput;
    private readonly Conductance termination;
    private bool txLow, timedOut, watching;
    private double txLowSince;

    public CanTransceiver(CircuitSimulation simulation, Node vcc, Node ground, Node rx, Node tx, Node silent, Node busHigh, Node busLow,
        bool terminated)
    {
        this.simulation = simulation;
        (this.vcc, this.ground, this.tx, this.silent, this.busHigh, this.busLow) = (vcc, ground, tx, silent, busHigh, busLow);
        var network = simulation.Network;
        network.Add(new Conductance(tx, vcc, TxPullUpOhms));
        network.Add(new Conductance(silent, ground, SilentPullDownOhms));
        termination = network.Add(new Conductance(busHigh, busLow, terminated ? TerminationOhms : CircuitSimulation.OpenOhms));
        rxOutput = network.Add(new Driver(rx));
        highOutput = network.Add(new Driver(busHigh));
        lowOutput = network.Add(new Driver(busLow));
        foreach (var node in new[] { vcc, ground, tx, silent }.Distinct()) node.Changed += _ => Update();
        foreach (var node in new[] { busHigh, busLow }.Distinct()) node.Changed += _ => Listen();
    }

    /// <summary>Whether the transceiver holds the bus dominant.</summary>
    public bool Dominant { get; private set; }

    /// <summary>Whether RX is low: the bus is dominant.</summary>
    public bool HearsDominant { get; private set; }

    public bool Terminated => CircuitSimulation.OpenOhms > termination.Ohms;

    /// <summary>The resistance between CANH and CANL, with every board's termination.</summary>
    public double BusOhms => ElectricalNetwork.Resistance(busHigh, busLow, CircuitSimulation.OpenOhms);

    private double Supply => vcc.Volts - ground.Volts;

    public double Get(int control) => Terminated ? 1 : 0;

    public void Set(int control, double value) => termination.SetOhms(0.5 <= value ? TerminationOhms : CircuitSimulation.OpenOhms);

    /// <summary>Drives the bus and RX from the supply, TX, and SLNT.</summary>
    public void Update()
    {
        if (LeastSupplyVolts > Supply)
        {
            Dominant = false;
            highOutput.Release();
            lowOutput.Release();
            rxOutput.Release();
            return;
        }
        double level = tx.Volts - ground.Volts;
        if (txLow ? 0.7 * Supply <= level : 0.3 * Supply >= level)
        {
            txLow = !txLow;
            timedOut = false;
            if (txLow)
            {
                txLowSince = simulation.Time;
                if (!watching) Watch(DominantTimeoutSeconds);
            }
        }
        Dominant = txLow && !timedOut && 0.5 * Supply > silent.Volts - ground.Volts;
        highOutput.Drive(ground.Volts + (Dominant ? OpenHighVolts : RecessiveVolts), Dominant ? DominantOhms : RecessiveOhms);
        lowOutput.Drive(ground.Volts + (Dominant ? OpenLowVolts : RecessiveVolts), Dominant ? DominantOhms : RecessiveOhms);
        Listen();
    }

    /// <summary>One timer follows TX, however many bits it sends: when it ends, it waits out what the present low has left.</summary>
    private void Watch(double seconds)
    {
        watching = true;
        simulation.After(seconds, () =>
        {
            watching = false;
            if (!txLow || timedOut) return;
            double left = txLowSince + DominantTimeoutSeconds - simulation.Time;
            if (1e-9 < left)
            {
                Watch(left);
                return;
            }
            timedOut = true;
            Update();
        });
    }

    private void Listen()
    {
        if (LeastSupplyVolts > Supply) return;
        double difference = busHigh.Volts - busLow.Volts;
        if (HearsDominant ? 0.5 > difference : 0.9 < difference) HearsDominant = !HearsDominant;
        rxOutput.Drive(HearsDominant ? ground.Volts : vcc.Volts, RxOhms);
    }
}
