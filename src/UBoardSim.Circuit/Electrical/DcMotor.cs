// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Electrical;

/// <summary>
/// A brushed DC motor's electrical and mechanical constants, in SI units: the winding's resistance and inductance,
/// the torque constant (equal to the back-EMF constant in SI units), the rotor's inertia, and its friction (viscous,
/// Coulomb while turning, and static, which a standing rotor must overcome to start).
/// </summary>
public sealed record DcMotorSpec(double Ohms, double Henries, double TorqueConstant, double Inertia,
    double ViscousFriction, double CoulombFriction, double StaticFriction)
{
    /// <summary>
    /// The Mabuchi RF-300FA-12350, the common low-inertia "solar motor" (1.5 to 6.0 V, 3 V nominal). Its datasheet
    /// gives, at 3 V: no load, 3500 r/min at 0.022 A; stall, 2.51 mN·m at 0.39 A. The resistance is 3 V over the
    /// stall current; the back-EMF constant is the no-load back EMF (3 V less 0.022 A through the resistance) over
    /// the no-load speed; the no-load friction (the torque constant times 0.022 A) is split evenly between Coulomb
    /// and viscous friction; static friction equals the whole no-load friction. The datasheet gives no inductance or
    /// inertia: 1.5 mH and 2.0e-7 kg·m² (the rotor and a tape flag) are estimates.
    /// </summary>
    public static DcMotorSpec Rf300fa { get; } = Rf300();

    /// <summary>The RF-300FA-12350's datasheet figures at its nominal voltage, which <see cref="Rf300fa"/> is
    /// worked from.</summary>
    public const double Rf300NominalVolts = 3.0, Rf300NoLoadRpm = 3500, Rf300NoLoadAmps = 0.022,
        Rf300StallAmps = 0.39, Rf300StallNewtonMeters = 2.51e-3;

    private static DcMotorSpec Rf300()
    {
        double ohms = Rf300NominalVolts / Rf300StallAmps;
        double noLoadRadians = Rf300NoLoadRpm * 2 * Math.PI / 60;
        double constant = (Rf300NominalVolts - Rf300NoLoadAmps * ohms) / noLoadRadians;
        double friction = constant * Rf300NoLoadAmps;
        return new DcMotorSpec(ohms, 1.5e-3, constant, 2.0e-7, friction / 2 / noLoadRadians, friction / 2, friction);
    }
}

/// <summary>
/// A brushed DC motor between <see cref="Plus"/> and <see cref="Minus"/>: the winding's resistance and inductance in
/// series with a back EMF proportional to the speed, stepped through time by the backward Euler method as a
/// capacitor is. After each solve the rotor's speed advances by the torque (the torque constant times the current)
/// less its friction, over its inertia, implicitly in the speed so that a long step stays stable. Current from + to
/// − through the winding, and the speed it gives, are positive.
/// </summary>
public sealed class DcMotor(Node plus, Node minus, DcMotorSpec spec) : Element
{
    public Node Plus { get; } = plus;

    public Node Minus { get; } = minus;

    public DcMotorSpec Spec { get; } = spec;

    /// <summary>The rotor's speed, in radians per second, at the last solve.</summary>
    public double RadiansPerSecond { get; private set; }

    /// <summary>The winding current from + to −, in amperes, at the last solve.</summary>
    public double Amps { get; private set; }

    /// <summary>The back EMF, in volts, at the last solve.</summary>
    public double BackEmf => Spec.TorqueConstant * RadiansPerSecond;

    /// <summary>The rotor's speed in revolutions per minute.</summary>
    public double Rpm => RadiansPerSecond * 60 / (2 * Math.PI);

    /// <summary>The time of the last solve, in seconds.</summary>
    internal double SolvedAt = double.NaN;

    /// <summary>The angle the rotor had turned through at the last solve, in radians.</summary>
    private double radians;

    internal override Node[] Terminals { get; } = [plus, minus];

    /// <summary>The revolutions the rotor has turned through by <paramref name="now"/>: those at the last solve plus
    /// the speed since then, which holds while the motor is settled.</summary>
    public double Turns(double now) =>
        (radians + RadiansPerSecond * (double.IsNaN(SolvedAt) ? 0 : Math.Max(0, now - SolvedAt))) / (2 * Math.PI);

    /// <summary>Carries a settled motor, turning steadily, on to <paramref name="now"/>.</summary>
    internal void Rest(double now)
    {
        if (!double.IsNaN(SolvedAt) && now > SolvedAt)
        {
            radians = (radians + RadiansPerSecond * (now - SolvedAt)) % (2 * Math.PI * 1e6);
            SolvedAt = now;
        }
    }

    /// <summary>The step's length for a solve at <paramref name="now"/>, as a capacitor takes it.</summary>
    internal double StepAt(double now)
    {
        double dt = now - SolvedAt;
        return double.IsNaN(dt) || 1e-9 > dt ? 1e-9 : dt;
    }

    /// <summary>The winding as a conductance with a voltage behind it: the current from + to − is
    /// <c>siemens × (V+ − V− − offset)</c>.</summary>
    internal (double Siemens, double OffsetVolts) Companion(double dt)
    {
        double inductive = Spec.Henries / dt;
        return (1 / (Spec.Ohms + inductive), BackEmf - inductive * Amps);
    }

    /// <summary>Advances the rotor to <paramref name="now"/> with the winding's solved voltage; returns whether its
    /// speed and current have stopped changing.</summary>
    internal bool Advance(double now)
    {
        double dt = StepAt(now);
        double volts = Plus.Volts - Minus.Volts;
        double inductive = Spec.Henries / dt;
        double siemens = 1 / (Spec.Ohms + inductive);
        // The current as the new speed sets the back EMF: siemens × (drive − Kt × ω).
        double drive = volts + inductive * Amps;
        double kt = Spec.TorqueConstant;
        double before = RadiansPerSecond, amps = Amps;
        double stalledTorque = kt * siemens * drive;
        double speed;
        if (0 == before && Math.Abs(stalledTorque) <= Spec.StaticFriction)
        {
            speed = 0;
        }
        else
        {
            double friction = Spec.CoulombFriction * Math.Sign(0 != before ? before : stalledTorque);
            double inertia = Spec.Inertia / dt;
            speed = (inertia * before + kt * siemens * drive - friction) / (inertia + kt * siemens * kt + Spec.ViscousFriction);
            if (0 != before && Math.Sign(speed) != Math.Sign(before))
            {
                speed = 0; // friction or a reversed drive brings it to rest; static friction decides what follows
            }
        }
        if (!double.IsNaN(SolvedAt))
        {
            radians = (radians + 0.5 * (before + speed) * Math.Max(0, now - SolvedAt)) % (2 * Math.PI * 1e6);
        }
        RadiansPerSecond = speed;
        Amps = siemens * (drive - kt * speed);
        SolvedAt = now;
        // Rates, not changes, as a capacitor's current: a solve within one instant changes nothing yet still sees
        // the rotor accelerating.
        return SettledAcceleration >= Math.Abs(speed - before) / dt && SettledAmpsPerSecond >= Math.Abs(Amps - amps) / dt;
    }

    /// <summary>An acceleration below this, in radians per second squared, counts as steady.</summary>
    private const double SettledAcceleration = 1e-2;

    /// <summary>A change of current below this, in amperes per second, counts as steady.</summary>
    private const double SettledAmpsPerSecond = 1e-5;
}
