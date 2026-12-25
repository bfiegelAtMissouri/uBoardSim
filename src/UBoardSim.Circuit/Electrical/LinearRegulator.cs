// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Electrical;

/// <summary>What a <see cref="LinearRegulator"/> does: the voltage from GND at which it holds OUT (negative for a negative regulator), the
/// voltage and the resistance from IN to OUT when IN is too low, and the current limit, which falls in a straight line to
/// <see cref="ShortAmps"/> as OUT is pulled to GND.</summary>
public sealed record RegulatorLimits(double Volts, double DropoutVolts, double DropoutOhms, double LimitAmps, double ShortAmps);

/// <summary>
/// The pass transistor of a fixed regulator or a battery charger, between two nets that need not be supplies: what OUT gives, IN takes. It
/// passes no current backward. The current of the regulator itself, from IN to GND, is its part's to add.
/// </summary>
public sealed class LinearRegulator(Node input, Node ground, Node output, RegulatorLimits limits) : Element
{
    /// <summary>Passing nothing; holding OUT; as near to IN as it gets; or passing its largest current.</summary>
    public enum Region { Off, Regulating, Dropout, Limit }

    /// <summary>The output resistance while regulating.</summary>
    private const double RegulatingOhms = 5e-3;

    private bool enabled = true;

    public Node Input { get; } = input;

    public Node Ground { get; } = ground;

    public Node Output { get; } = output;

    public RegulatorLimits Limits { get; private set; } = limits;

    public Region State { get; private set; }

    internal override Node[] Terminals { get; } = [input, ground, output];

    private double Sign => 0 > Limits.Volts ? -1 : 1;

    private double InputVolts => Sign * (Input.Volts - Ground.Volts);

    private double OutputVolts => Sign * (Output.Volts - Ground.Volts);

    /// <summary>How much the current limit rises for each volt on OUT.</summary>
    private double FoldbackSiemens => (Limits.LimitAmps - Limits.ShortAmps) / Math.Abs(Limits.Volts);

    /// <summary>Whether the regulator is on; off, it passes nothing.</summary>
    public bool Enabled
    {
        get => enabled;
        set
        {
            if (value == enabled) return;
            enabled = value;
            Changed();
        }
    }

    /// <summary>The current from IN to OUT after the last solve, in amperes.</summary>
    public double Amps => Sign * AmpsIn(State);

    /// <summary>Changes the voltage or the current that the regulator holds.</summary>
    public void Set(RegulatorLimits next)
    {
        if (next == Limits) return;
        Limits = next;
        Changed();
    }

    private double AmpsIn(Region region) => region switch
    {
        Region.Regulating => (Math.Abs(Limits.Volts) - OutputVolts) / RegulatingOhms,
        Region.Dropout => (InputVolts - Limits.DropoutVolts - OutputVolts) / Limits.DropoutOhms,
        Region.Limit => Limits.ShortAmps + FoldbackSiemens * OutputVolts,
        _ => 0,
    };

    /// <summary>The current from IN to OUT in the present region: siemens times IN's voltage from GND, siemens times OUT's, and amperes.
    /// </summary>
    internal (double InputSiemens, double OutputSiemens, double Amps) Linear() => State switch
    {
        Region.Regulating => (0, -1 / RegulatingOhms, Limits.Volts / RegulatingOhms),
        Region.Dropout => (1 / Limits.DropoutOhms, -1 / Limits.DropoutOhms, -Sign * Limits.DropoutVolts / Limits.DropoutOhms),
        Region.Limit => (0, FoldbackSiemens, Sign * Limits.ShortAmps),
        _ => (0, 0, 0),
    };

    /// <summary>Moves to the region that agrees with the node voltages: the smallest of the currents, and none backward. Returns whether it
    /// was there already.</summary>
    internal bool Settle()
    {
        const double Tolerance = 1e-9;
        double regulating = AmpsIn(Region.Regulating), dropout = AmpsIn(Region.Dropout);
        var smaller = Region.Dropout == State
            ? dropout <= regulating + Tolerance ? Region.Dropout : Region.Regulating
            : regulating <= dropout + Tolerance ? Region.Regulating : Region.Dropout;
        double amps = Math.Min(regulating, dropout);
        // Of the two regions with a voltage of their own, the right one comes before the limit and before off: going straight to either could
        // repeat forever.
        var next = State switch
        {
            _ when !enabled => Region.Off,
            Region.Off => Tolerance >= amps ? Region.Off : smaller,
            Region.Limit => amps > AmpsIn(Region.Limit) + Tolerance ? Region.Limit : smaller,
            _ when smaller != State => smaller,
            _ => -Tolerance > amps ? Region.Off : amps > AmpsIn(Region.Limit) + Tolerance ? Region.Limit : State,
        };
        bool settled = next == State;
        State = next;
        return settled;
    }
}

/// <summary>A battery: its voltage behind its internal resistance.</summary>
public sealed class Battery(Node plus, Node minus, double volts, double ohms) : Element
{
    public Node Plus { get; } = plus;

    public Node Minus { get; } = minus;

    public double Ohms { get; } = ohms;

    /// <summary>The voltage with no load.</summary>
    public double Volts { get; private set; } = volts;

    internal override Node[] Terminals { get; } = [plus, minus];

    /// <summary>The current out of +, in amperes; negative while the battery is charged.</summary>
    public double Amps => (Volts - (Plus.Volts - Minus.Volts)) / Ohms;

    public void SetVolts(double next)
    {
        if (next == Volts) return;
        Volts = next;
        Changed();
    }
}
