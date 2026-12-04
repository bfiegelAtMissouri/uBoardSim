// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Analog;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>The analog parts: bench supplies, regulators, timers, comparators, op-amps, and Darlington arrays.</summary>
public sealed partial class CircuitSimulation
{
    /// <summary>A 555's internal divider resistors.</summary>
    public const double TimerDividerOhms = 5000;

    /// <summary>A 555's RESET input resets it below this voltage (the datasheet's typical reset threshold).</summary>
    public const double TimerResetVolts = 0.7;

    /// <summary>How far an NE555's high output sits below VCC (typical, at light loads).</summary>
    public const double BipolarTimerHeadroom = 1.5;

    /// <summary>A 555's discharge transistor when on, and its output resistance.</summary>
    public const double TimerSwitchOhms = 10;

    /// <summary>A comparator's or Darlington array's output when it sinks current.</summary>
    public const double SinkOhms = 20;

    /// <summary>A ULN2003A/ULN2803A output's saturation voltage when on (typical, at about 100 mA).</summary>
    public const double DarlingtonSaturationVolts = 0.9;

    /// <summary>A linear regulator's dropout: it regulates while its input is at least this far beyond its output.</summary>
    public const double RegulatorDropoutVolts = 2;

    private readonly List<Action> analogUpdates = [];

    /// <summary>
    /// Bench supplies and regulators hold their outputs as supplies do. A bench supply holds its + terminal V above
    /// its − terminal, once either is on a supply net (with no ground in the design, the first supply's − terminal is
    /// ground). A regulator whose input and ground are on supply nets holds its output at its voltage, or at its input
    /// less the dropout when the input is too low. Each pass can make a net a supply for the next.
    /// </summary>
    private void FixBenchSupplies()
    {
        var pending = Project.Parts.Where(part => "dc-supply" == part.Type ||
            (AnalogCatalog.IsAnalog(part.Type) && AnalogKind.Regulator == AnalogCatalog.Spec(part.Type).Kind)).ToList();
        bool progress = true;
        while (0 < pending.Count && progress)
        {
            progress = false;
            foreach (var part in pending.ToList())
            {
                if (FixBenchSupply(part))
                {
                    pending.Remove(part);
                    progress = true;
                }
            }
            if (!progress && pending.FirstOrDefault(part => "dc-supply" == part.Type) is { } first &&
                !Network.Nodes.Any(node => 0 == node.FixedVolts))
            {
                Network.Fix(NodeOf(new PinRef(first.Id, "-")), 0);
                progress = true;
            }
        }
        foreach (var part in pending)
        {
            Warnings.Add("dc-supply" == part.Type
                ? $"{part.Id}: connect one of the supply's terminals to GND."
                : $"{part.Id}: the regulator's IN and GND must be connected to supplies.");
        }
    }

    private bool FixBenchSupply(PartInstance part)
    {
        if ("dc-supply" == part.Type)
        {
            double volts = Math.Clamp(Param(part, "volts", 12), 0, 30);
            var plus = NodeOf(new PinRef(part.Id, "+"));
            var minus = NodeOf(new PinRef(part.Id, "-"));
            if (minus.FixedVolts is { } low)
            {
                FixOrWarn(part, plus, low + volts, "+");
                return true;
            }
            if (plus.FixedVolts is { } high)
            {
                FixOrWarn(part, minus, high - volts, "-");
                return true;
            }
            return false;
        }
        var spec = AnalogCatalog.Spec(part.Type);
        var input = NodeOf(new PinRef(part.Id, "IN"));
        var ground = NodeOf(new PinRef(part.Id, "GND"));
        if (input.FixedVolts is not { } inVolts || ground.FixedVolts is not { } groundVolts)
        {
            return false;
        }
        double target = spec.RegulatorVolts, available = inVolts - groundVolts;
        double output = 0 < target
            ? Math.Min(target, Math.Max(0, available - RegulatorDropoutVolts))
            : Math.Max(target, Math.Min(0, available + RegulatorDropoutVolts));
        if (output != target)
        {
            Warnings.Add($"{part.Id}: the input is {available:0.##} V; the {spec.Marking} needs at least " +
                $"{Math.Abs(target) + RegulatorDropoutVolts:0.##} V to regulate, so its output is {output:0.##} V.");
        }
        FixOrWarn(part, NodeOf(new PinRef(part.Id, "OUT")), groundVolts + output, "OUT");
        return true;
    }

    private void FixOrWarn(PartInstance part, Node node, double volts, string pin)
    {
        if (null != node.FixedVolts && Math.Abs(volts - node.FixedVolts.Value) > 1e-9)
        {
            Warnings.Add($"{part.Id}: {pin} is connected to the {node.FixedVolts} V supply: a short circuit.");
            return;
        }
        Network.Fix(node, volts);
    }

    private void AddAnalog(PartInstance part, AnalogSpec spec)
    {
        if (AnalogKind.Regulator == spec.Kind)
        {
            return; // set up with the supplies
        }
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        var supply = N(spec.Supply);
        var ground = N(spec.Ground);
        if (supply.FixedVolts is not { } high || ground.FixedVolts is not { } low || high <= low)
        {
            Warnings.Add($"{part.Id}: {spec.Supply} and {spec.Ground} must be connected to supplies, " +
                $"{spec.Supply} the higher, so the {spec.Marking} does nothing.");
            return;
        }
        foreach (var unit in spec.Units)
        {
            switch (spec.Kind)
            {
                case AnalogKind.OpAmp:
                    Network.Add(new OpAmp(N(unit["+"]), N(unit["-"]), N(unit["OUT"]), low + spec.LowHeadroom,
                        high - spec.HighHeadroom));
                    break;
                case AnalogKind.Comparator:
                    AddComparator(N(unit["+"]), N(unit["-"]), N(unit["OUT"]), low);
                    break;
                case AnalogKind.Timer555:
                    AddTimer(part, unit, spec.Cmos, high, low, N);
                    break;
                case AnalogKind.DarlingtonArray:
                {
                    var output = Network.Add(new Driver(N(unit["C"])));
                    var input = new LogicFamily("ULN", low + 1.0, low + 2.0).Input(N(unit["B"]));
                    void Update()
                    {
                        if (input.Level)
                        {
                            output.Drive(low + DarlingtonSaturationVolts, SinkOhms);
                        }
                        else
                        {
                            output.Release();
                        }
                    }
                    input.Changed += _ => Update();
                    analogUpdates.Add(Update);
                    Network.Add(new Diode(N(unit["C"]), N("COM"), 0.8, 1)); // the clamp diode
                    break;
                }
            }
        }
    }

    /// <summary>An open-collector comparator: the output sinks to the ground pin while + is below −.</summary>
    private void AddComparator(Node plus, Node minus, Node outputNode, double groundVolts)
    {
        var output = Network.Add(new Driver(outputNode));
        void Update()
        {
            if (plus.Volts > minus.Volts)
            {
                output.Release();
            }
            else
            {
                output.Drive(groundVolts, SinkOhms);
            }
        }
        plus.Changed += _ => Update();
        minus.Changed += _ => Update();
        analogUpdates.Add(Update);
    }

    /// <summary>
    /// A 555: three 5 kΩ resistors from VCC through CV to ground set the comparators' references (2/3 and 1/3 of VCC
    /// unless CV is driven). TRIG below the lower reference sets the flip-flop; THR above CV resets it, unless TRIG
    /// is still low; RESET below 0.7 V resets it first. Set, the output is high (VCC less 1.5 V for the NE555, VCC for
    /// the LMC555) and the discharge transistor is off; reset, the output is low and DIS is shorted to ground.
    /// RESET left open reads high.
    /// </summary>
    private void AddTimer(PartInstance part, IReadOnlyDictionary<string, string> unit, bool cmos, double vcc,
        double gnd, Func<string, Node> node)
    {
        var supply = node("VCC");
        var ground = node("GND");
        var cv = node(unit["CV"]);
        var lower = Network.AddNode($"{part.Id} {unit["CV"]} 1/3");
        Network.Add(new Conductance(supply, cv, TimerDividerOhms));
        Network.Add(new Conductance(cv, lower, TimerDividerOhms));
        Network.Add(new Conductance(lower, ground, TimerDividerOhms));
        var thr = node(unit["THR"]);
        var trig = node(unit["TRIG"]);
        var reset = node(unit["RESET"]);
        Network.Add(new Driver(reset)).Drive(vcc, 1e6); // open reads high
        var output = Network.Add(new Driver(node(unit["OUT"])));
        var discharge = Network.Add(new Conductance(node(unit["DIS"]), ground, OpenOhms));
        bool set = false;
        void Update()
        {
            if (gnd + TimerResetVolts > reset.Volts)
            {
                set = false;
            }
            else if (trig.Volts < lower.Volts)
            {
                set = true;
            }
            else if (thr.Volts > cv.Volts)
            {
                set = false;
            }
            output.Drive(set ? (cmos ? vcc : vcc - BipolarTimerHeadroom) : gnd, TimerSwitchOhms);
            discharge.SetOhms(set ? OpenOhms : TimerSwitchOhms);
        }
        foreach (var watched in new[] { thr, trig, cv, lower, reset })
        {
            watched.Changed += _ => Update();
        }
        analogUpdates.Add(Update);
    }

    /// <summary>A diode or zener between A and K, or a transistor on E, B, and C (see <see cref="DiscreteSpec"/>). A
    /// meter reads a diode's current from A to K (a zener's reverse current is negative) and a transistor's collector
    /// current.</summary>
    private void AddDiscrete(PartInstance part, DiscreteSpec spec)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        if (spec.IsTransistor)
        {
            var transistor = Network.Add(new Bjt(N("C"), N("B"), N("E"), DiscreteKind.Pnp == spec.Kind, spec.Beta,
                spec.BaseEmitterVolts, spec.BaseOhms, spec.SaturationVolts));
            behaviors[part.Id] = transistor;
            currentElements[part.Id] = (() => transistor.CollectorAmps, (new PinRef(part.Id, "C"), new PinRef(part.Id, "E")));
            return;
        }
        var forward = Network.Add(new Diode(N("A"), N("K"), spec.ForwardVolts, spec.OnOhms));
        var reverse = DiscreteKind.Zener == spec.Kind
            ? Network.Add(new Diode(N("K"), N("A"), spec.ZenerKneeVolts, spec.ZenerOhms))
            : null;
        currentElements[part.Id] = (() => forward.Amps - (reverse?.Amps ?? 0),
            (new PinRef(part.Id, "A"), new PinRef(part.Id, "K")));
    }
}
