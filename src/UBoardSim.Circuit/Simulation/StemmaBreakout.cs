// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Adafruit's board file for its Qwiic / STEMMA QT breakout (product 5961).

using UBoardSim.Circuit.Electrical;

namespace UBoardSim.Circuit.Simulation;

/// <summary>The power light of Adafruit's STEMMA QT breakout: a green LED behind 22 kΩ from VIN to GND.</summary>
public sealed class StemmaBreakout
{
    public const string Type = "stemma-qt-breakout";

    private const double LightOhms = 22_000, GreenVolts = 2.0;

    /// <summary>The least current at which the light is taken to be seen.</summary>
    private const double SeenAmps = 10e-6;

    private readonly Diode light;

    public StemmaBreakout(ElectricalNetwork network, string id, Node supply, Node ground)
    {
        var anode = network.AddNode($"{id} light");
        network.Add(new Conductance(supply, anode, LightOhms));
        light = network.Add(new Diode(anode, ground, GreenVolts));
    }

    public bool Lit => SeenAmps <= light.Amps;
}
