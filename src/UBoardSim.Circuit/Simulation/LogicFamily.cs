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

    /// <summary>CD4000B-series CMOS at VDD = 5 V (<see cref="Cmos"/>).</summary>
    public static readonly LogicFamily Cmos4000 = Cmos("CD4000", 5.0);

    /// <summary>
    /// A CMOS family (CD4000B or 74HC) at a supply: its inputs switch from 0.45 to 0.55 of the supply. The datasheets
    /// guarantee only 0.3 and 0.7 of the supply (VIL 1.5 V and VIH 3.5 V for the CD4000B at 5 V), but a CMOS input's
    /// switching point is near half the supply (TI's typical voltage-transfer curves for the CD4000B family), so a
    /// 555's 3.6 V high clocks a CD4029 as it does on the bench. An input between the guaranteed levels, which a chip
    /// is not guaranteed to read either way, is not reported; the band is an approximation of a typical chip.
    /// </summary>
    public static LogicFamily Cmos(string name, double supplyVolts) => new(name, 0.45 * supplyVolts, 0.55 * supplyVolts);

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
