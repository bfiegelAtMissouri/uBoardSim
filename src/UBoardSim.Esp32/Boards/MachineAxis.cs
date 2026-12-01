// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// One axis of the machine a stepper driver moves: a carriage on a rail with the axis's limit switch at one end. The
/// carriage's place is counted in motor steps from the switch: each step moves it one step toward the switch or away
/// from it, as the driver's DIR input and the way the motor is wired say (<see cref="DirectionHighTowardSwitch"/>).
/// The switch is closed while the carriage is at the switch or past it. The carriage stops at the hard stops, at
/// <see cref="OvertravelMm"/> past the switch and at <see cref="TravelMm"/> from it; a step against a stop is lost,
/// as a stalled motor loses it. Inertia, acceleration limits, and switch bounce are not modeled.
/// </summary>
public sealed class MachineAxis
{
    /// <summary>Motor steps per millimeter of carriage travel (with the driver's microstepping).</summary>
    public double StepsPerMm { get; set; } = 100;

    /// <summary>The distance from the switch to the far hard stop, in millimeters.</summary>
    public double TravelMm { get; set; } = 300;

    /// <summary>How far past the switch the carriage can go before the near hard stop, in millimeters.</summary>
    public double OvertravelMm { get; set; } = 1;

    /// <summary>Whether a step with DIR high moves the carriage toward the switch.</summary>
    public bool DirectionHighTowardSwitch { get; set; }

    /// <summary>The carriage's place, in steps from the switch: negative past it.</summary>
    public long Carriage { get; set; }

    /// <summary>The steps lost against the hard stops.</summary>
    public long LostSteps { get; private set; }

    /// <summary>The carriage's place in millimeters from the switch.</summary>
    public double CarriageMm => Carriage / StepsPerMm;

    /// <summary>Whether the carriage holds the switch closed.</summary>
    public bool SwitchClosed => 0 >= Carriage;

    /// <summary>Puts the carriage <paramref name="mm"/> millimeters from the switch.</summary>
    public void PlaceAt(double mm) => Carriage = (long)Math.Round(mm * StepsPerMm);

    /// <summary>A motor step with DIR at <paramref name="directionHigh"/>.</summary>
    public void Step(bool directionHigh)
    {
        long next = Carriage + (directionHigh == DirectionHighTowardSwitch ? -1 : 1);
        long near = -(long)Math.Round(OvertravelMm * StepsPerMm), far = (long)Math.Round(TravelMm * StepsPerMm);
        if (near > next || far < next)
        {
            ++LostSteps;
            return;
        }
        Carriage = next;
    }
}
