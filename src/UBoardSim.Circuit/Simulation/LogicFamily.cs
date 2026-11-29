// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The input thresholds of a logic family at a 5 V supply: a voltage at or below <see cref="LowVolts"/> reads 0, at
/// or above <see cref="HighVolts"/> reads 1. Between them the datasheets guarantee nothing; the simulator keeps the
/// last level.
/// </summary>
public sealed record LogicFamily(string Name, double LowVolts, double HighVolts)
{
    /// <summary>The AVR at VCC = 5 V: VIL 0.3 VCC, VIH 0.6 VCC.</summary>
    public static readonly LogicFamily Avr = new("AVR", 1.5, 3.0);

    /// <summary>CD4000B-series CMOS at VDD = 5 V: VIL 1.5 V, VIH 3.5 V.</summary>
    public static readonly LogicFamily Cmos4000 = new("CD4000", 1.5, 3.5);

    /// <summary>A signal that follows <paramref name="node"/>'s voltage through this family's thresholds.</summary>
    public DigitalSignal Input(Node node)
    {
        var signal = new DigitalSignal(node.Volts >= HighVolts);
        node.Changed += changed =>
        {
            if (changed.Volts <= LowVolts)
            {
                signal.Drive(false);
            }
            else if (changed.Volts >= HighVolts)
            {
                signal.Drive(true);
            }
        };
        return signal;
    }
}
