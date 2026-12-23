// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Analog;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>The analog parts: bench supplies, regulators, timers, comparators, op-amps, and Darlington arrays.</summary>
public sealed partial class CircuitSimulation
{
    /// <summary>
    /// An LMC555's output resistance, high and low, from the data sheet's typical output voltages (SNAS558O section 5.5):
    /// high, 0.25 V down at 0.25 mA from 1.5 V, 0.3 V at 2 mA from 5 V, and 0.7 V at 10 mA from 12 V; low, 0.2 V at 1 mA,
    /// 0.3 V at 8 mA, and 1.0 V at 50 mA. Between those supplies the conductance follows a straight line.
    /// </summary>
    private static (double High, double Low) CmosTimerOhms(double supplyVolts)
    {
        double At(double siemens1V5, double siemens5V, double siemens12V)
        {
            double low = Math.Clamp((supplyVolts - 1.5) / 3.5, 0, 1), high = Math.Max(0, (supplyVolts - 5) / 7);
            return 1 / (siemens1V5 + low * (siemens5V - siemens1V5) + high * (siemens12V - siemens5V));
        }
        return (At(0.25e-3 / 0.25, 2e-3 / 0.3, 10e-3 / 0.7), At(1e-3 / 0.2, 8e-3 / 0.3, 50e-3 / 1.0));
    }

    /// <summary>A 555's internal divider resistors.</summary>
    public const double TimerDividerOhms = 5000;

    /// <summary>A 555's RESET input resets it below this voltage (the datasheet's typical reset threshold).</summary>
    public const double TimerResetVolts = 0.7;

    /// <summary>An NE555's output: high, this far below VCC behind <see cref="BipolarTimerHighOhms"/>, a straight line
    /// within 0.07 V of the data sheet's typical drop at 25 °C from 1 to 100 mA (SLFS022K figure 5-4: 1.30 V at 1 mA,
    /// 1.40 V at 10 mA, 1.61 V at 100 mA); low, 0 V behind <see cref="BipolarTimerLowOhms"/> (figure 5-1, at VCC = 5 V:
    /// 0.05 V at 10 mA and 0.1 V at 20 mA; above 40 mA a real one's rises faster).</summary>
    public const double BipolarTimerHeadroom = 1.37, BipolarTimerHighOhms = 2.5, BipolarTimerLowOhms = 5;

    /// <summary>A 555's discharge transistor when on.</summary>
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
            if (!progress && pending.FirstOrDefault(part => "dc-supply" == part.Type && Isolated(part)) is { } first)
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

    /// <summary>
    /// Whether a bench supply's circuit is isolated: no path through the design's parts leads from its terminals to
    /// a net that already has a voltage. Its − terminal is then that circuit's ground, as a bench supply with its own
    /// circuit is on the bench (with no ground in the design at all, the first supply's − terminal is ground).
    /// </summary>
    private bool Isolated(PartInstance supply)
    {
        var start = NodeOf(new PinRef(supply.Id, "-"));
        var reached = new HashSet<Node> { start };
        var queue = new Queue<Node>([start]);
        var partsByNode = new Dictionary<Node, List<PartInstance>>();
        foreach (var part in Project.Parts.Where(part => !part.Type.StartsWith("breadboard", StringComparison.Ordinal)))
        {
            foreach (var pin in library.Definition(part.Type).Pins)
            {
                var node = NodeOf(new PinRef(part.Id, pin.Name));
                if (!partsByNode.TryGetValue(node, out var list)) partsByNode[node] = list = [];
                if (!list.Contains(part)) list.Add(part);
            }
        }
        while (queue.TryDequeue(out var node))
        {
            if (node.FixedVolts is not null) return false;
            foreach (var part in partsByNode.GetValueOrDefault(node) ?? [])
            {
                foreach (var pin in library.Definition(part.Type).Pins)
                {
                    var next = NodeOf(new PinRef(part.Id, pin.Name));
                    if (reached.Add(next)) queue.Enqueue(next);
                }
            }
        }
        return true;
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
        if (AnalogKind.Reference == spec.Kind)
        {
            // A zener from − (anode) to + (cathode): the reference voltage at 1 mA with its dynamic impedance.
            Network.Add(new Diode(N("-"), N("+"), 0.7, 2.5));
            double knee = spec.RegulatorVolts - 1e-3 * spec.ReferenceOhms;
            var zener = Network.Add(new Diode(N("+"), N("-"), knee, spec.ReferenceOhms));
            AddReferenceAdjustment(N("+"), N("ADJ"), N("-"), zener, knee, spec.RegulatorVolts);
            return;
        }
        if (AnalogKind.AdjustableRegulator == spec.Kind)
        {
            AddAdjustableRegulator(part, spec, N);
            return;
        }
        var supply = N(spec.Supply);
        var ground = N(spec.Ground);
        if (supply.FixedVolts is not { } high || ground.FixedVolts is not { } low || high <= low)
        {
            Warnings.Add($"{part.Id}: {spec.Supply} and {spec.Ground} must be connected to supplies, " +
                $"{spec.Supply} the higher, so the {spec.Marking} does nothing.");
            return;
        }
        if (AnalogKind.AudioAmplifier == spec.Kind)
        {
            AddAudioAmplifier(part, high, low, N);
            return;
        }
        if (AnalogKind.LineInterface == spec.Kind)
        {
            AddLineInterface(part, spec, high, low, N);
            return;
        }
        if (AnalogKind.NortonAmplifier == spec.Kind)
        {
            foreach (var unit in spec.Units) AddNortonAmplifier(part, unit, high, low, N);
            return;
        }
        if (AnalogKind.PhaseLockedLoop == spec.Kind)
        {
            AddPhaseLockedLoop(part, high, low, N);
            return;
        }
        if (AnalogKind.Monostable == spec.Kind)
        {
            foreach (var unit in spec.Units) AddMonostable(spec, unit, high, low, N);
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

    /// <summary>
    /// The LM336's ADJ pin (TI's LM136-2.5-N data sheet). By its schematic, ADJ leads through 30 kΩ to a point of the internal divider at
    /// two base-emitter voltages' and a band gap's share, 1.22 V, behind 6.6 kΩ. A current into ADJ raises the breakdown voltage and one
    /// out of it lowers it, in proportion, by as much as gives the typical ±120 mV over a 10 kΩ potentiometer from + to − (figure 14);
    /// the ±70 mV with a diode at each end (figure 15) then follow. The schematic's resistor values alone would give twice that.
    /// </summary>
    private void AddReferenceAdjustment(Node cathode, Node adjust, Node anode, Diode zener, double kneeVolts, double breakdownVolts)
    {
        const double OpenVolts = 1.22, PinOhms = 36_600, VoltsPerAmp = 3_370;
        // The point and its resistance, as a divider from + to −.
        Network.Add(new Conductance(cathode, adjust, PinOhms * breakdownVolts / OpenVolts));
        Network.Add(new Conductance(adjust, anode, PinOhms * breakdownVolts / (breakdownVolts - OpenVolts)));
        void Update() => zener.SetForwardVolts(kneeVolts + VoltsPerAmp / PinOhms * (adjust.Volts - anode.Volts - OpenVolts));
        adjust.Changed += _ => Update();
        anode.Changed += _ => Update();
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
    /// is still low; RESET below 0.7 V resets it first. Set, the output is high (<see cref="BipolarTimerHeadroom"/> below VCC for
    /// the NE555, VCC for the LMC555) and the discharge transistor is off; reset, the output is low and DIS is shorted to ground.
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
        var (highOhms, lowOhms) = cmos ? CmosTimerOhms(vcc - gnd) : (BipolarTimerHighOhms, BipolarTimerLowOhms);
        double highVolts = cmos ? vcc : vcc - BipolarTimerHeadroom;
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
            output.Drive(set ? highVolts : gnd, set ? highOhms : lowOhms);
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
        if (DiscreteKind.Nmos == spec.Kind)
        {
            AddMosfet(part);
            return;
        }
        if (DiscreteKind.Bridge == spec.Kind)
        {
            foreach (var (anode, cathode) in new[] { ("AC1", "+"), ("AC2", "+"), ("-", "AC1"), ("-", "AC2") })
                Network.Add(new Diode(N(anode), N(cathode), spec.ForwardVolts, spec.OnOhms));
            return;
        }
        if (DiscreteKind.Scr == spec.Kind)
        {
            AddScr(part, spec);
            return;
        }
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

    /// <summary>The 2N7000's gate threshold (typical VGS(th)) and its typical drain-source resistance at a VGS of 4.5 V
    /// and of 10 V.</summary>
    public const double MosfetThresholdVolts = 2.1, MosfetOhmsAt4V5 = 1.8, MosfetOhmsAt10V = 1.2;

    /// <summary>The 2N7000's body diode, a straight line through its typical forward voltage at 25 °C: 0.68 V at 10 mA and
    /// 0.77 V at 100 mA (onsemi's data sheet, figure 8; at 1 mA it gives 0.05 V too much).</summary>
    public const double BodyDiodeVolts = 0.67, BodyDiodeOhms = 1;

    /// <summary>The 2N7000's drain current in saturation at gate-source voltages, read from onsemi's data sheet, figure 1, at a VDS of
    /// 5 V. From 8 V up the figure ends before the current levels off: the last step goes on.</summary>
    private static readonly (double GateVolts, double Amps)[] MosfetSaturation = [(3, 0.075), (4, 0.40), (5, 0.82), (6, 1.27), (7, 1.70)];

    private static double MosfetSaturationAmps(double gateVolts)
    {
        var (firstVolts, firstAmps) = MosfetSaturation[0];
        if (firstVolts >= gateVolts)
        {
            // The square law from the threshold.
            double share = Math.Max(0, gateVolts - MosfetThresholdVolts) / (firstVolts - MosfetThresholdVolts);
            return firstAmps * share * share;
        }
        int step = Math.Max(1, Array.FindIndex(MosfetSaturation, point => gateVolts <= point.GateVolts));
        if (MosfetSaturation[^1].GateVolts < gateVolts) step = MosfetSaturation.Length - 1;
        var (lowVolts, lowAmps) = MosfetSaturation[step - 1];
        var (highVolts, highAmps) = MosfetSaturation[step];
        return lowAmps + (gateVolts - lowVolts) / (highVolts - lowVolts) * (highAmps - lowAmps);
    }

    /// <summary>The channel's conductance at small drain voltages: none at the threshold, rising in a straight line to the typical on resistance
    /// at 4.5 V, then to its value at 10 V, where it stays.</summary>
    private static double MosfetSiemens(double gateVolts) => gateVolts <= MosfetThresholdVolts ? 0
        : gateVolts <= 4.5 ? (gateVolts - MosfetThresholdVolts) / (4.5 - MosfetThresholdVolts) / MosfetOhmsAt4V5
        : gateVolts <= 10 ? 1 / MosfetOhmsAt4V5 + (gateVolts - 4.5) / 5.5 * (1 / MosfetOhmsAt10V - 1 / MosfetOhmsAt4V5)
        : 1 / MosfetOhmsAt10V;

    /// <summary>An N-channel MOSFET: its channel, with the on resistance and the saturation current of the data sheet, and its body
    /// diode, which conducts from S to D.</summary>
    private void AddMosfet(PartInstance part)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        var channel = Network.Add(new Mosfet(N("D"), N("G"), N("S"), MosfetSaturationAmps, MosfetSiemens));
        var body = Network.Add(new Diode(N("S"), N("D"), BodyDiodeVolts, BodyDiodeOhms));
        currentElements[part.Id] = (() => channel.Amps - body.Amps, (new PinRef(part.Id, "D"), new PinRef(part.Id, "S")));
    }

    /// <summary>The C106B1's typical gate trigger current and holding current.</summary>
    public const double ScrTriggerAmps = 15e-6, ScrHoldingAmps = 0.19e-3;

    /// <summary>
    /// A silicon controlled rectifier: a gate junction (0.55 V behind 1 kΩ) from G to K, and from A to K a diode that
    /// conducts only while the SCR is on. A gate current of at least <see cref="ScrTriggerAmps"/> turns it on while
    /// A is above K; it stays on, gate or no gate, until its anode current falls below <see cref="ScrHoldingAmps"/>.
    /// </summary>
    private void AddScr(PartInstance part, DiscreteSpec spec)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        var anode = N("A");
        var cathode = N("K");
        var gate = N("G");
        var gateJunction = Network.Add(new Diode(gate, cathode, 0.55, 1000));
        var inner = Network.AddNode($"{part.Id} A-K");
        var main = Network.Add(new Diode(anode, inner, spec.ForwardVolts, spec.OnOhms));
        var latch = Network.Add(new Conductance(inner, cathode, OpenOhms));
        bool on = false;
        void Update()
        {
            bool fire = gateJunction.Amps >= ScrTriggerAmps && anode.Volts > cathode.Volts;
            bool next = on ? fire || main.Amps >= ScrHoldingAmps : fire;
            if (next == on) return;
            on = next;
            latch.SetOhms(on ? 1e-3 : OpenOhms);
        }
        foreach (var node in new[] { anode, cathode, gate }) node.Changed += _ => Update();
        analogUpdates.Add(Update);
        currentElements[part.Id] = (() => on ? main.Amps : 0, (new PinRef(part.Id, "A"), new PinRef(part.Id, "K")));
    }

    /// <summary>
    /// An LM317 or LM337: OUT is held the reference voltage from ADJ, within <see cref="RegulatorDropoutVolts"/> of IN, its current
    /// limited, and never less than the minimum load current; the ADJ pin current flows out of ADJ (into it for the LM337). IN
    /// must be on a supply. The thermal shutdown is not modeled: the data sheets give neither its temperature nor how fast the chip heats.
    /// </summary>
    private void AddAdjustableRegulator(PartInstance part, AnalogSpec spec, Func<string, Node> N)
    {
        var input = N("IN");
        var adjust = N("ADJ");
        if (input.FixedVolts is null)
        {
            Warnings.Add($"{part.Id}: IN must be connected to a supply, so the {spec.Marking} does nothing.");
            return;
        }
        bool negative = 0 > spec.RegulatorVolts;
        Network.Add(new AdjustableRegulator(input, adjust, N("OUT"), negative, Math.Abs(spec.RegulatorVolts), RegulatorDropoutVolts,
            spec.MinimumLoadAmps, spec.LimitAmps, spec.FarLimitAmps, spec.FarVolts));
        // The pin current comes from the input side inside the chip.
        Network.Add(negative ? new CurrentSource(adjust, input, spec.AdjustAmps) : new CurrentSource(input, adjust, spec.AdjustAmps));
    }

    /// <summary>Op-amp limits for an LM386's internal stages, which are not limited by the model.</summary>
    private const double UnlimitedVolts = 1e3;

    /// <summary>The open-loop gain of an LM386's internal stages: high enough that the gain the resistors set is met
    /// within 0.01 %.</summary>
    private const double InternalGain = 1e8;

    /// <summary>
    /// An LM386, from the datasheet's schematic: 50 kΩ from each input to GND, and a gain of 2 × 15 kΩ over the
    /// resistance between the input stage's emitters (150 Ω in series with the 1.35 kΩ from GAIN1 to GAIN8 and
    /// whatever is connected across it). Internally, GAIN1 is held at −IN and an internal node at +IN; the current
    /// through the gain resistors flows through 30 kΩ, and a difference amplifier puts that voltage on VOUT above half
    /// the supply. VOUT is limited to the rails. BYPASS is not modeled.
    /// </summary>
    private void AddAudioAmplifier(PartInstance part, double high, double low, Func<string, Node> N)
    {
        var plus = N("+IN");
        var minus = N("-IN");
        var ground = N("GND");
        var gain1 = N("GAIN1");
        var gain8 = N("GAIN8");
        var output = N("VOUT");
        Node Internal(string name) => Network.AddNode($"{part.Id} {name}");
        var emitter = Internal("emitter");
        var sense = Internal("sense");
        var follower = Internal("+IN copy");
        var reference = Internal("half supply");
        var differencePlus = Internal("difference +");
        var differenceMinus = Internal("difference -");
        Network.Fix(reference, (high + low) / 2);
        Network.Add(new Conductance(plus, ground, 50e3));
        Network.Add(new Conductance(minus, ground, 50e3));
        Network.Add(new OpAmp(minus, gain1, gain1, -UnlimitedVolts, UnlimitedVolts, InternalGain));
        Network.Add(new Conductance(gain1, gain8, 1350));
        Network.Add(new Conductance(gain8, emitter, 150));
        Network.Add(new OpAmp(plus, emitter, sense, -UnlimitedVolts, UnlimitedVolts, InternalGain));
        Network.Add(new Conductance(sense, emitter, 30e3));
        Network.Add(new OpAmp(plus, follower, follower, -UnlimitedVolts, UnlimitedVolts, InternalGain));
        Network.Add(new Conductance(sense, differencePlus, 10e3));
        Network.Add(new Conductance(differencePlus, reference, 10e3));
        Network.Add(new Conductance(follower, differenceMinus, 10e3));
        Network.Add(new Conductance(differenceMinus, output, 10e3));
        Network.Add(new OpAmp(differencePlus, differenceMinus, output, low, high, InternalGain, outputOhms: 1));
    }

    /// <summary>An EIA-232 receiver's input resistance to ground: the typical 5 kΩ of the MC1489's and MAX232's 3 to
    /// 7 kΩ.</summary>
    private const double ReceiverInputOhms = 5e3;

    /// <summary>
    /// The MC1488, MC1489, and MAX232, at their datasheets' typical values. A driver is an inverter (an MC1488's
    /// two-input units are NANDs) with TTL inputs (VIL 0.8 V; VIH 1.9 V for the MC1488, 2 V for the MAX232); its
    /// output is the typical level into 3 kΩ, behind 20 Ω: 2 V inside each supply for the MC1488 (±7 V at ±9 V), and
    /// ±7 V for the MAX232. A receiver has 5 kΩ to GND and inverts, switching high at the typical turn-on threshold
    /// and low at the typical turn-off threshold (MC1489 1.25 V and 1.0 V; MAX232 1.7 V and 1.2 V); its output is
    /// the typical VOH of 4 V (MC1489) or the minimum of 3.5 V (MAX232), and 0.2 V or 0.4 V low. The MAX232's charge
    /// pumps are not modeled: its outputs swing whether or not the capacitors are there.
    /// </summary>
    private void AddLineInterface(PartInstance part, AnalogSpec spec, double high, double low, Func<string, Node> N)
    {
        bool mc1488 = "mc1488" == spec.Type;
        var groundNode = mc1488 ? N("GND") : N(spec.Ground);
        if (groundNode.FixedVolts is not { } ground)
        {
            Warnings.Add($"{part.Id}: GND must be connected to a supply, so the {spec.Marking} does nothing.");
            return;
        }
        double driverHigh = mc1488 ? high - 2 : ground + 7, driverLow = mc1488 ? low + 2 : ground - 7;
        double inputHigh = mc1488 ? 1.9 : 2.0;
        bool max232 = "max232" == spec.Type;
        double turnOn = max232 ? 1.7 : 1.25, turnOff = max232 ? 1.2 : 1.0;
        double outputHigh = max232 ? 3.5 : 4.0, outputLow = max232 ? 0.4 : 0.2;
        foreach (var unit in spec.Units)
        {
            if (unit.TryGetValue("Y", out string? driverPin))
            {
                var family = new LogicFamily(spec.Marking, ground + 0.8, ground + inputHigh);
                var inputs = new[] { "A", "B" }.Where(unit.ContainsKey).Select(role => family.Input(N(unit[role]))).ToList();
                var output = Network.Add(new Driver(N(driverPin)));
                void Update() => output.Drive(inputs.All(input => input.Level) ? driverLow : driverHigh, SinkOhms);
                foreach (var input in inputs) input.Changed += _ => Update();
                analogUpdates.Add(Update);
            }
            else
            {
                var inputNode = N(unit["RIN"]);
                Network.Add(new Conductance(inputNode, groundNode, ReceiverInputOhms));
                var input = new LogicFamily(spec.Marking, ground + turnOff, ground + turnOn).Input(inputNode);
                var output = Network.Add(new Driver(N(unit["ROUT"])));
                void Update() => output.Drive(ground + (input.Level ? outputLow : outputHigh), SinkOhms);
                input.Changed += _ => Update();
                analogUpdates.Add(Update);
            }
        }
    }

    /// <summary>The resistance that empties a monostable's timing capacitor when it is triggered.</summary>
    private const double MonostableDischargeOhms = 1;

    /// <summary>
    /// One unit of a monostable. A trigger empties the timing capacitor, then lets it charge through the timing
    /// resistor; the pulse ends when the RC pin reaches VCC − VCC × e^−K, so that it lasts K × R × C (the datasheets'
    /// formulas: K = 0.45 for the 74LS122 and 74LS123, ln 2 for the 74LS221, and 1 for the CD4538B). CLR low ends the
    /// pulse and holds Q low. The 74LS units trigger when (A low) and (B high) becomes true with CLR high (for the
    /// 74LS122, A1 and A2 not both high and B1 and B2 both high), and the 74LS122 and 74LS123 also on CLR rising; the
    /// CD4538B triggers on +TR rising with −TR high or −TR falling with +TR low. The retriggerable chips restart the
    /// pulse on a trigger during it; the 74LS221 ignores one. The 74LS chips' CEXT is taken as ground; the CD4538B's
    /// CX pins must be wired to VSS.
    /// </summary>
    private void AddMonostable(AnalogSpec spec, IReadOnlyDictionary<string, string> unit, double high, double low,
        Func<string, Node> N)
    {
        bool cmos = "cd4538" == spec.Type;
        double span = high - low;
        var family = cmos
            ? new LogicFamily(spec.Marking, low + 0.3 * span, low + 0.7 * span)
            : ChipBinding.Ttl;
        var inputs = new Dictionary<string, DigitalSignal>();
        foreach (string role in new[] { "A", "A2", "B", "B2", "CLR", "+TR", "-TR" }.Where(unit.ContainsKey))
        {
            var node = N(unit[role]);
            if (!cmos) Network.Add(new Driver(node)).Drive(low + ChipBinding.TtlInputVolts, ChipBinding.TtlInputOhms);
            inputs[role] = family.Input(node);
        }
        var timing = N(unit["RC"]);
        if (!cmos) Network.Add(new Conductance(N(unit["CEXT"]), N(spec.Ground), ClosedOhms));
        if (unit.TryGetValue("RINT", out string? internalPin)) Network.Add(new Conductance(N(internalPin), timing, 10e3));
        var discharge = Network.Add(new Driver(timing));
        var q = Network.Add(new Driver(N(unit["Q"])));
        var qn = Network.Add(new Driver(N(unit["QN"])));
        double threshold = high - span * Math.Exp(-spec.PulseConstant), empty = low + 0.001 * span;
        bool Level(string role) => !inputs.TryGetValue(role, out var signal) || signal.Level;
        bool Armed() => !(Level("A") && Level("A2")) && Level("B") && Level("B2");
        bool on = false, discharging = false, started = false;
        bool wasArmed = false, wasClear = false, wasRising = false, wasFalling = false;
        void Drive(Driver driver, bool level)
        {
            if (cmos) driver.Drive(level ? high : low, CmosOutputOhms);
            else driver.Drive(level ? low + ChipBinding.TtlHighVolts : low, level ? ChipBinding.TtlHighOhms : ChipBinding.TtlLowOhms);
        }
        void Update()
        {
            bool clear = Level("CLR"), armed = Armed();
            // The levels at power-on are where edges are counted from: power-on does not trigger.
            bool fire = started && (cmos
                ? clear && ((Level("+TR") && !wasRising && Level("-TR")) || (!Level("-TR") && wasFalling && !Level("+TR")))
                : clear && armed && (!wasArmed || (!wasClear && spec.ClearTriggers)));
            started = true;
            wasArmed = armed;
            wasClear = clear;
            wasRising = Level("+TR");
            wasFalling = Level("-TR");
            if (!clear)
            {
                on = false;
                discharging = false;
                discharge.Release();
            }
            else if (fire && (spec.Retriggerable || !on))
            {
                on = true;
                discharging = true;
                discharge.Drive(low, MonostableDischargeOhms);
            }
            else if (discharging && timing.Volts <= empty)
            {
                discharging = false;
                discharge.Release();
            }
            else if (on && !discharging && timing.Volts >= threshold)
            {
                on = false;
            }
            Drive(q, on);
            Drive(qn, !on);
        }
        foreach (var signal in inputs.Values) signal.Changed += _ => Update();
        timing.Changed += _ => Update();
        analogUpdates.Add(Update);
    }

    /// <summary>The value of a resistor or capacitor whose leads are on <paramref name="a"/> and <paramref name="b"/>,
    /// or null when there is none.</summary>
    private double? ValueBetween(Node a, Node b, bool capacitor)
    {
        foreach (var other in Project.Parts)
        {
            (string, string, string, double)? leads = other.Type switch
            {
                "resistor" when !capacitor => ("1", "2", "ohms", 1000),
                "capacitor" when capacitor => ("1", "2", "farads", 1e-7),
                "capacitor-electrolytic" when capacitor => ("+", "-", "farads", 1e-5),
                _ => null,
            };
            if (leads is not var (first, second, name, fallback)) continue;
            var x = NodeOf(new PinRef(other.Id, first));
            var y = NodeOf(new PinRef(other.Id, second));
            if ((x == a && y == b) || (x == b && y == a)) return Param(other, name, fallback);
        }
        return null;
    }

    /// <summary>
    /// A CD4046B. The VCO's frequency is (VCOIN − VSS) / (VDD − VSS) / (R1 × C1), plus 1 / (R2 × C1) with R2 in
    /// place, from the resistors from R1 and R2 to VSS and the capacitor between C1A and C1B, read when the design
    /// starts. The datasheet gives the VCO only as graphs; this fits TI's application-note example (10 kHz at VCOIN =
    /// VDD / 2 with R1 = 100 kΩ and C1 = 500 pF). VCOOUT is a square wave whose edges fall on the time steps; INH high
    /// stops it low. Phase comparator I is SIGIN XOR COMPIN. Phase comparator II drives PC2OUT high after a rising
    /// edge on SIGIN and low after one on COMPIN, and releases it when both have come; PP is low while PC2OUT is
    /// driven. The inputs read as the other CD4000 inputs do. SFOUT follows VCOIN 1.8 V below it (typical) into a resistor to VSS, off while INH is
    /// high; a zener from ZENER to VSS holds 5.5 V at 50 uA with 40 Ω (typical).
    /// </summary>
    private void AddPhaseLockedLoop(PartInstance part, double high, double low, Func<string, Node> N)
    {
        double span = high - low;
        var family = new LogicFamily("CD4046B", low + 0.3 * span, low + 0.7 * span);
        var signal = family.Input(N("SIGIN"));
        var comparator = family.Input(N("COMPIN"));
        var inhibit = family.Input(N("INH"));
        var vcoIn = N("VCOIN");
        var ground = N("VSS");
        double? r1 = ValueBetween(N("R1"), ground, false), r2 = ValueBetween(N("R2"), ground, false);
        double? c1 = ValueBetween(N("C1A"), N("C1B"), true);
        if (null == c1 || (null == r1 && null == r2))
        {
            Warnings.Add($"{part.Id}: the VCO needs a capacitor between C1A and C1B and a resistor from R1 (or R2) to VSS.");
        }
        var vcoOut = Network.Add(new Driver(N("VCOOUT")));
        var pc1 = Network.Add(new Driver(N("PC1OUT")));
        var pc2 = Network.Add(new Driver(N("PC2OUT")));
        var pulses = Network.Add(new Driver(N("PP")));
        void Drive(Driver driver, bool level) => driver.Drive(level ? high : low, CmosOutputOhms);
        bool up = false, down = false, wasSignal = signal.Level, wasComparator = comparator.Level, vco = false;
        double phase = 0;
        void UpdateComparators()
        {
            if (signal.Level && !wasSignal) up = true;
            if (comparator.Level && !wasComparator) down = true;
            if (up && down) up = down = false;
            wasSignal = signal.Level;
            wasComparator = comparator.Level;
            Drive(pc1, signal.Level != comparator.Level);
            if (up) Drive(pc2, true);
            else if (down) Drive(pc2, false);
            else pc2.Release();
            Drive(pulses, !(up || down));
        }
        signal.Changed += _ => UpdateComparators();
        comparator.Changed += _ => UpdateComparators();
        analogUpdates.Add(UpdateComparators);
        void UpdateVco(double seconds)
        {
            if (inhibit.Level || null == c1)
            {
                phase = 0;
                vco = false;
            }
            else
            {
                double fraction = Math.Clamp((vcoIn.Volts - low) / span, 0, 1);
                double hertz = (null == r1 ? 0 : fraction / (r1.Value * c1.Value)) + (null == r2 ? 0 : 1 / (r2.Value * c1.Value));
                phase += hertz * seconds;
                while (0.5 <= phase)
                {
                    phase -= 0.5;
                    vco = !vco;
                }
            }
            Drive(vcoOut, vco);
        }
        inhibit.Changed += _ => UpdateVco(0);

        // A source follower only pulls up: the resistor from SFOUT to VSS pulls down. The data sheet asks for 10 kΩ or more, and gives
        // no output resistance.
        const double FollowerOffsetVolts = 1.8, FollowerOhms = 100, ZenerVolts = 5.5, ZenerAmps = 50e-6, ZenerOhms = 40;
        var gate = Network.AddNode($"{part.Id} SFOUT");
        var follower = Network.Add(new Driver(gate));
        Network.Add(new Diode(gate, N("SFOUT"), 0, FollowerOhms));
        void UpdateFollower() => follower.Drive(inhibit.Level ? low : Math.Max(low, vcoIn.Volts - FollowerOffsetVolts), 1);
        vcoIn.Changed += _ => UpdateFollower();
        inhibit.Changed += _ => UpdateFollower();
        analogUpdates.Add(UpdateFollower);
        Network.Add(new Diode(N("ZENER"), ground, ZenerVolts - ZenerAmps * ZenerOhms, ZenerOhms));
        analogUpdates.Add(() => UpdateVco(0));
        clockedUpdates.Add(UpdateVco);
    }

    /// <summary>The voltage at which an LM3900's inputs sit: one diode drop, which the datasheet does not give.</summary>
    private const double NortonInputVolts = 0.6;

    /// <summary>
    /// One amplifier of an LM3900, from the datasheet's typical values. The + input is a 0.6 V junction behind 100 Ω
    /// (values the datasheet does not give) whose current a mirror of gain 1 draws out of the − input. The − input sits
    /// at 0.6 V through its 1 MΩ input resistance and draws the 30 nA input bias current; the output is 2,800 times the
    /// − input's fall below 0.6 V, behind the 8 kΩ output resistance, halfway between the supplies when the currents
    /// balance, and limited to 0.09 V above GND (VOL) and 0.5 V below VCC (VOH 29.5 V at 30 V).
    /// </summary>
    private void AddNortonAmplifier(PartInstance part, IReadOnlyDictionary<string, string> unit, double high, double low,
        Func<string, Node> N)
    {
        var plus = N(unit["+"]);
        var minus = N(unit["-"]);
        var ground = N("GND");
        var reference = Network.AddNode($"{part.Id} {unit["-"]} bias");
        Network.Fix(reference, low + NortonInputVolts);
        Network.Add(new Bjt(minus, plus, ground, false, 1, NortonInputVolts, 100, 0.1));
        Network.Add(new Conductance(minus, reference, 1e6));
        Network.Add(new CurrentSource(minus, ground, 30e-9));
        const double gain = 2800;
        Network.Add(new OpAmp(reference, minus, N(unit["OUT"]), low + 0.09, high - 0.5, gain, 8000,
            (high + low) / 2 / gain));
    }
}
