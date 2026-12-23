// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Electrical;

/// <summary>A node of the network: one net. A supply net has a fixed voltage; the others are solved.</summary>
public sealed class Node(int index, string name)
{
    public int Index { get; } = index;

    public string Name { get; } = name;

    /// <summary>The voltage of a supply net (5 V, GND), or null for a solved node.</summary>
    public double? FixedVolts { get; internal set; }

    /// <summary>The node's voltage after the last solve.</summary>
    public double Volts { get; internal set; }

    internal readonly List<Element> Elements = [];

    /// <summary>Raised after a solve changes <see cref="Volts"/>.</summary>
    public event Action<Node>? Changed;

    internal void RaiseChanged() => Changed?.Invoke(this);

    internal int Island = -1;

    /// <summary>The node's row in its island's equations.</summary>
    internal int Position;
}

/// <summary>An element of the network, stamped into the nodal equations of its island.</summary>
public abstract class Element
{
    internal ElectricalNetwork? Network;

    /// <summary>The nodes this element ties together, which puts them in one island.</summary>
    internal abstract Node[] Terminals { get; }

    /// <summary>Asks for the element's island to be solved again (its value or state changed).</summary>
    protected void Changed() => Network?.Invalidate(this);
}

/// <summary>A resistance between two nodes: a resistor, or a switch (very small when closed, very large when open).</summary>
public sealed class Conductance(Node a, Node b, double ohms) : Element
{
    public Node A { get; } = a;

    public Node B { get; } = b;

    public double Ohms { get; private set; } = ohms;

    internal override Node[] Terminals { get; } = [a, b];

    public void SetOhms(double ohms)
    {
        if (ohms != Ohms)
        {
            Ohms = ohms;
            Changed();
        }
    }

    /// <summary>The current from A to B after the last solve, in amperes.</summary>
    public double Amps => (A.Volts - B.Volts) / Ohms;
}

/// <summary>
/// A source that drives a node through its output resistance, or does not drive it (high impedance): a chip's
/// output, a microcontroller pin, an internal pull-up resistor.
/// </summary>
public sealed class Driver(Node node) : Element
{
    public Node Node { get; } = node;

    public bool Active { get; private set; }

    public double Volts { get; private set; }

    public double Ohms { get; private set; } = 1;

    internal override Node[] Terminals { get; } = [node];

    /// <summary>Drives <paramref name="volts"/> through <paramref name="ohms"/>.</summary>
    public void Drive(double volts, double ohms)
    {
        if (!Active || volts != Volts || ohms != Ohms)
        {
            Active = true;
            Volts = volts;
            Ohms = ohms;
            Changed();
        }
    }

    /// <summary>Stops driving: high impedance.</summary>
    public void Release()
    {
        if (Active)
        {
            Active = false;
            Changed();
        }
    }

    /// <summary>The current the driver sends into the node after the last solve, in amperes.</summary>
    public double Amps => Active ? (Volts - Node.Volts) / Ohms : 0;
}

/// <summary>
/// A diode or LED, as a switch: off it passes nothing; on it is <see cref="ForwardVolts"/> in series with
/// <see cref="OnOhms"/>. The solver picks the state that is consistent with the node voltages.
/// </summary>
public sealed class Diode(Node anode, Node cathode, double forwardVolts, double onOhms = 10) : Element
{
    public Node Anode { get; } = anode;

    public Node Cathode { get; } = cathode;

    public double ForwardVolts { get; } = forwardVolts;

    public double OnOhms { get; } = onOhms;

    public bool Conducting { get; internal set; }

    internal override Node[] Terminals { get; } = [anode, cathode];

    /// <summary>The forward current after the last solve, in amperes.</summary>
    public double Amps => Conducting ? (Anode.Volts - Cathode.Volts - ForwardVolts) / OnOhms : 0;
}

/// <summary>
/// A capacitor, stepped through time by the backward Euler method: over a step of dt it is a conductance C / dt with
/// the voltage it had at the start of the step behind it. Within one instant (dt = 0) it holds its voltage.
/// </summary>
public sealed class Capacitor(Node a, Node b, double farads) : Element
{
    public Node A { get; } = a;

    public Node B { get; } = b;

    public double Farads { get; } = farads;

    /// <summary>The voltage from A to B at the last solve, and when that was.</summary>
    public double Volts { get; internal set; }

    internal double SolvedAt = double.NaN;

    internal override Node[] Terminals { get; } = [a, b];

    public void SetVolts(double volts) => Volts = volts;
}

/// <summary>
/// An operational amplifier's output: the gain times the difference of its inputs, behind an output resistance,
/// limited to <see cref="LowVolts"/> and <see cref="HighVolts"/> (how close the output gets to each supply rail). The
/// inputs draw no current.
/// </summary>
public sealed class OpAmp(Node plus, Node minus, Node output, double lowVolts, double highVolts, double gain = 1e5,
    double outputOhms = 50, double offsetVolts = 0) : Element
{
    public enum Region { Linear, High, Low }

    public Node Plus { get; } = plus;

    public Node Minus { get; } = minus;

    public Node Output { get; } = output;

    public double LowVolts { get; } = lowVolts;

    public double HighVolts { get; } = highVolts;

    public double Gain { get; } = gain;

    public double OutputOhms { get; } = outputOhms;

    /// <summary>A voltage added to the difference of the inputs: the output aims for
    /// <see cref="Gain"/> × (V+ − V− + <see cref="OffsetVolts"/>).</summary>
    public double OffsetVolts { get; } = offsetVolts;

    public Region State { get; internal set; }

    internal override Node[] Terminals { get; } = [plus, minus, output];
}

/// <summary>A constant current from one node to another, whatever their voltages: a regulator's adjustment-pin
/// current.</summary>
public sealed class CurrentSource(Node from, Node to, double amps) : Element
{
    public Node From { get; } = from;

    public Node To { get; } = to;

    public double Amps { get; } = amps;

    internal override Node[] Terminals { get; } = [from, to];
}

/// <summary>
/// A bipolar transistor, piecewise linear: off, active, or saturated, the state the solver finds consistent with the
/// node voltages. Its base-emitter junction is a diode of <see cref="BaseEmitterVolts"/> behind
/// <see cref="BaseOhms"/>; active, the collector current is <see cref="Beta"/> times the base current; saturated, the
/// collector sits <see cref="SaturationVolts"/> from the emitter behind <see cref="SaturationOhms"/>, until that
/// current would exceed the active one. A PNP transistor (<see cref="Pnp"/>) has every voltage and current reversed.
/// </summary>
public sealed class Bjt(Node collector, Node baseNode, Node emitter, bool pnp, double beta, double baseEmitterVolts,
    double baseOhms, double saturationVolts, double saturationOhms = Bjt.DefaultSaturationOhms) : Element
{
    /// <summary>The saturated collector's resistance unless given.</summary>
    public const double DefaultSaturationOhms = 0.1;

    public enum Region { Off, Active, Saturated }

    public Node Collector { get; } = collector;

    public Node Base { get; } = baseNode;

    public Node Emitter { get; } = emitter;

    public bool Pnp { get; } = pnp;

    public double Beta { get; } = beta;

    public double BaseEmitterVolts { get; } = baseEmitterVolts;

    public double BaseOhms { get; } = baseOhms;

    public double SaturationVolts { get; } = saturationVolts;

    public double SaturationOhms { get; } = saturationOhms;

    public Region State { get; internal set; }

    internal override Node[] Terminals { get; } = [collector, baseNode, emitter];

    private double Sign => Pnp ? -1 : 1;

    /// <summary>The base current after the last solve, in amperes (into the base for an NPN, out of it for a PNP).</summary>
    public double BaseAmps => Region.Off == State ? 0
        : (Sign * (Base.Volts - Emitter.Volts) - BaseEmitterVolts) / BaseOhms;

    /// <summary>The collector current after the last solve, in amperes (into the collector for an NPN, out of it for a
    /// PNP).</summary>
    public double CollectorAmps => State switch
    {
        Region.Active => Beta * BaseAmps,
        Region.Saturated => (Sign * (Collector.Volts - Emitter.Volts) - SaturationVolts) / SaturationOhms,
        _ => 0,
    };
}

/// <summary>
/// The circuit's nodes and elements, solved by nodal analysis. Nodes joined by elements form an island (nodes at a
/// fixed voltage, such as the supply rails, separate islands); a change to an element solves only its islands. Diodes
/// are piecewise linear: off, or on as a forward voltage behind a resistance, repeated until each diode's state
/// agrees with its voltage. Each island keeps its equations' storage, so a solve allocates nothing.
/// </summary>
public sealed class ElectricalNetwork
{
    /// <summary>The conductance from every solved node to ground, which keeps a node with no other path defined.</summary>
    private const double LeakageSiemens = 1e-12;

    /// <summary>A diode that is off.</summary>
    private const double OffSiemens = 1e-12;

    /// <summary>A node's voltage change smaller than this does not count as a change.</summary>
    private const double ChangeVolts = 1e-6;

    private sealed class Island(Node[] nodes, Element[] elements)
    {
        public readonly Node[] Nodes = nodes;
        public readonly Element[] Elements = elements;
        public readonly Diode[] Diodes = elements.OfType<Diode>().ToArray();
        public readonly Capacitor[] Capacitors = elements.OfType<Capacitor>().ToArray();
        public readonly OpAmp[] OpAmps = elements.OfType<OpAmp>().ToArray();
        public readonly Bjt[] Bjts = elements.OfType<Bjt>().ToArray();
        public readonly DcMotor[] Motors = elements.OfType<DcMotor>().ToArray();

        /// <summary>Whether a capacitor can charge or a motor can change speed: time moves the island.</summary>
        public bool Dynamic => 0 < Capacitors.Length || 0 < Motors.Length;

        public bool Settled;
        public readonly double[,] G = new double[nodes.Length, nodes.Length];
        public readonly double[] Current = new double[nodes.Length];
        public readonly double[] Volts = new double[nodes.Length];
        public readonly double[] Before = new double[nodes.Length];
        public bool Dirty;
    }

    private readonly List<Node> nodes = [];
    private readonly List<Element> elements = [];
    private List<Island>? islands;
    private readonly Queue<Island> dirty = new();

    // Outputs waiting for their propagation delay, by when each is due and then in the order asked for.
    private readonly PriorityQueue<Action, (double Due, long Order)> delayed = new();
    private double settlingNanoseconds;
    private long delayedOrder;
    private int delayedCount;

    /// <summary>After this many delayed outputs in one change, the rest take no time: a loop that the delays keep
    /// swinging then settles or not as it would without them.</summary>
    private const int DelayedLimit = 5_000;
    private bool solving;

    public IReadOnlyList<Node> Nodes => nodes;

    /// <summary>The time now, in seconds, for stepping capacitors. Without a clock, time stands still.</summary>
    public Func<double>? Clock { get; set; }

    /// <summary>Whether any island has a capacitor that can charge or discharge (not between two supply nets) or a
    /// motor.</summary>
    public bool HasDynamics
    {
        get
        {
            if (null == islands)
            {
                BuildIslands();
            }
            return islands!.Any(island => island.Dynamic);
        }
    }

    /// <summary>
    /// Advances the capacitors and motors to the time now: solves each island with a capacitor that is still charging
    /// or discharging or a motor still changing speed. An island that stops changing rests until something on it
    /// changes.
    /// </summary>
    public void Step()
    {
        if (null == islands)
        {
            BuildIslands();
        }
        foreach (var island in islands!)
        {
            if (island.Dynamic && !island.Settled && !island.Dirty)
            {
                island.Dirty = true;
                dirty.Enqueue(island);
            }
        }
        Drain();
    }

    public Node AddNode(string name)
    {
        var node = new Node(nodes.Count, name);
        nodes.Add(node);
        islands = null;
        return node;
    }

    public T Add<T>(T element) where T : Element
    {
        element.Network = this;
        elements.Add(element);
        foreach (var node in element.Terminals)
        {
            node.Elements.Add(element);
        }
        islands = null;
        return element;
    }

    /// <summary>Holds <paramref name="node"/> at <paramref name="volts"/>, as a supply does.</summary>
    public void Fix(Node node, double volts)
    {
        node.FixedVolts = volts;
        node.Volts = volts;
        islands = null;
    }

    private void BuildIslands()
    {
        islands = [];
        foreach (var node in nodes)
        {
            node.Island = -1;
        }
        foreach (var start in nodes)
        {
            if (null != start.FixedVolts || 0 <= start.Island)
            {
                continue;
            }
            var members = new List<Node>();
            var stack = new Stack<Node>();
            start.Island = islands.Count;
            stack.Push(start);
            while (0 < stack.Count)
            {
                var node = stack.Pop();
                node.Position = members.Count;
                members.Add(node);
                foreach (var element in node.Elements)
                {
                    foreach (var other in element.Terminals)
                    {
                        if (null == other.FixedVolts && 0 > other.Island)
                        {
                            other.Island = islands.Count;
                            stack.Push(other);
                        }
                    }
                }
            }
            var islandElements = members.SelectMany(node => node.Elements).Distinct().ToArray();
            islands.Add(new Island([.. members], islandElements));
        }
        // A motor straight across supply nets has no node to solve, but still turns: an island of its own.
        foreach (var motor in elements.OfType<DcMotor>().Where(motor => motor.Terminals.All(node => null != node.FixedVolts)))
        {
            islands.Add(new Island([], [motor]));
        }
    }

    /// <summary>Solves every island and reports every node as changed, as at power-on.</summary>
    public void SolveAll()
    {
        if (null == islands)
        {
            BuildIslands();
        }
        foreach (var island in islands!)
        {
            Solve(island, true);
        }
        Drain();
    }

    internal void Invalidate(Element element)
    {
        if (null == islands)
        {
            BuildIslands();
        }
        foreach (var node in element.Terminals)
        {
            if (0 <= node.Island)
            {
                var island = islands![node.Island];
                if (!island.Dirty)
                {
                    island.Dirty = true;
                    dirty.Enqueue(island);
                }
            }
        }
        Drain();
    }

    /// <summary>
    /// Has an output change <paramref name="nanoseconds"/> after the input change that is being passed on. The delays put
    /// the changes that follow from one change in the order they come on real chips; all of them still happen at one moment
    /// of the simulated time. Outside a change, as at power-on, the output changes at once.
    /// </summary>
    public void After(double nanoseconds, Action change)
    {
        if (!solving || DelayedLimit <= delayedCount)
        {
            change();
            return;
        }
        ++delayedCount;
        delayed.Enqueue(change, (settlingNanoseconds + nanoseconds, ++delayedOrder));
    }

    /// <summary>
    /// Solves the islands waiting to be solved. A node's change can drive an element of another island (a chip input
    /// moving its output), which adds that island to the queue; this loop solves it rather than recursing. When none is
    /// left, the outputs due next change, together.
    /// </summary>
    private void Drain()
    {
        if (solving)
        {
            return;
        }
        solving = true;
        try
        {
            for (int guard = 0; (0 < dirty.Count || 0 < delayed.Count) && 100_000 > guard; ++guard)
            {
                if (dirty.TryDequeue(out var island))
                {
                    island.Dirty = false;
                    Solve(island, false);
                    continue;
                }
                delayed.TryPeek(out _, out var next);
                settlingNanoseconds = next.Due;
                while (delayed.TryPeek(out var change, out var priority) && next.Due == priority.Due)
                {
                    delayed.Dequeue();
                    change();
                }
            }
        }
        finally
        {
            solving = false;
            if (0 == delayed.Count)
            {
                settlingNanoseconds = 0;
            }
            delayedCount = 0;
        }
    }

    private static void Between(Island island, Node a, Node b, double siemens, double offsetVolts)
    {
        // A current siemens * (Va - Vb - offset) from a to b.
        var g = island.G;
        var current = island.Current;
        bool aSolved = null == a.FixedVolts, bSolved = null == b.FixedVolts;
        int ia = a.Position, ib = b.Position;
        if (aSolved)
        {
            g[ia, ia] += siemens;
            current[ia] += siemens * offsetVolts;
            if (bSolved)
            {
                g[ia, ib] -= siemens;
            }
            else
            {
                current[ia] += siemens * b.Volts;
            }
        }
        if (bSolved)
        {
            g[ib, ib] += siemens;
            current[ib] -= siemens * offsetVolts;
            if (aSolved)
            {
                g[ib, ia] -= siemens;
            }
            else
            {
                current[ib] += siemens * a.Volts;
            }
        }
    }

    private void Solve(Island island, bool reportAll)
    {
        double now = Clock?.Invoke() ?? 0;
        var members = island.Nodes;
        int n = members.Length;
        for (int i = 0; n > i; ++i)
        {
            island.Before[i] = members[i].Volts;
        }
        if (island.Settled)
        {
            // A settled capacitor held its voltage, and a settled motor its speed and current, until now: the step
            // starts here, not at the last solve.
            foreach (var capacitor in island.Capacitors)
            {
                if (!double.IsNaN(capacitor.SolvedAt) && now > capacitor.SolvedAt)
                {
                    capacitor.SolvedAt = now;
                }
            }
            foreach (var motor in island.Motors)
            {
                motor.Rest(now);
            }
        }
        bool converged = false;
        for (int iteration = 0; MaxIterations > iteration; ++iteration)
        {
            Array.Clear(island.G);
            Array.Clear(island.Current);
            for (int i = 0; n > i; ++i)
            {
                island.G[i, i] = LeakageSiemens;
            }
            foreach (var element in island.Elements)
            {
                switch (element)
                {
                    case Conductance resistance:
                        Between(island, resistance.A, resistance.B, 1 / resistance.Ohms, 0);
                        break;
                    case Driver driver when driver.Active:
                        int i = driver.Node.Position;
                        island.G[i, i] += 1 / driver.Ohms;
                        island.Current[i] += driver.Volts / driver.Ohms;
                        break;
                    case Capacitor capacitor:
                    {
                        double dt = now - capacitor.SolvedAt;
                        dt = double.IsNaN(dt) || 1e-9 > dt ? 1e-9 : dt;
                        Between(island, capacitor.A, capacitor.B, capacitor.Farads / dt, capacitor.Volts);
                        break;
                    }
                    case OpAmp amp:
                        StampOpAmp(island, amp);
                        break;
                    case CurrentSource source:
                        if (null == source.From.FixedVolts) island.Current[source.From.Position] -= source.Amps;
                        if (null == source.To.FixedVolts) island.Current[source.To.Position] += source.Amps;
                        break;
                    case Bjt bjt:
                        StampBjt(island, bjt);
                        break;
                    case DcMotor motor:
                    {
                        var (siemens, offset) = motor.Companion(motor.StepAt(now));
                        Between(island, motor.Plus, motor.Minus, siemens, offset);
                        break;
                    }
                    case Diode diode:
                        if (diode.Conducting)
                        {
                            Between(island, diode.Anode, diode.Cathode, 1 / diode.OnOhms, diode.ForwardVolts);
                        }
                        else
                        {
                            Between(island, diode.Anode, diode.Cathode, OffSiemens, 0);
                        }
                        break;
                }
            }
            SolveLinear(island.G, island.Current, island.Volts, n);
            for (int i = 0; n > i; ++i)
            {
                members[i].Volts = island.Volts[i];
            }
            bool consistent = true;
            foreach (var amp in island.OpAmps)
            {
                double target = amp.Gain * (amp.Plus.Volts - amp.Minus.Volts + amp.OffsetVolts);
                var region = amp.State switch
                {
                    OpAmp.Region.Linear when target > amp.HighVolts => OpAmp.Region.High,
                    OpAmp.Region.Linear when target < amp.LowVolts => OpAmp.Region.Low,
                    OpAmp.Region.High when target < amp.HighVolts => OpAmp.Region.Linear,
                    OpAmp.Region.Low when target > amp.LowVolts => OpAmp.Region.Linear,
                    _ => amp.State,
                };
                if (region != amp.State)
                {
                    amp.State = region;
                    consistent = false;
                }
            }
            foreach (var bjt in island.Bjts)
            {
                double sign = bjt.Pnp ? -1 : 1;
                double vbe = sign * (bjt.Base.Volts - bjt.Emitter.Volts);
                double vce = sign * (bjt.Collector.Volts - bjt.Emitter.Volts);
                double baseAmps = (vbe - bjt.BaseEmitterVolts) / bjt.BaseOhms;
                var region = bjt.State switch
                {
                    Bjt.Region.Off when vbe > bjt.BaseEmitterVolts + 1e-9 => Bjt.Region.Active,
                    not Bjt.Region.Off when vbe < bjt.BaseEmitterVolts => Bjt.Region.Off,
                    Bjt.Region.Active when vce < bjt.SaturationVolts => Bjt.Region.Saturated,
                    Bjt.Region.Saturated when (vce - bjt.SaturationVolts) / bjt.SaturationOhms > bjt.Beta * baseAmps + 1e-12 =>
                        Bjt.Region.Active,
                    _ => bjt.State,
                };
                if (region != bjt.State)
                {
                    bjt.State = region;
                    consistent = false;
                }
            }
            foreach (var diode in island.Diodes)
            {
                double across = diode.Anode.Volts - diode.Cathode.Volts;
                bool on = diode.Conducting ? across > diode.ForwardVolts : across > diode.ForwardVolts + 1e-9;
                if (on != diode.Conducting)
                {
                    diode.Conducting = on;
                    consistent = false;
                }
            }
            if (consistent)
            {
                converged = true;
                break;
            }
        }
        if (!converged)
        {
            NotConverged?.Invoke(members);
        }
        bool settled = true;
        foreach (var capacitor in island.Capacitors)
        {
            double volts = capacitor.A.Volts - capacitor.B.Volts;
            double dt = now - capacitor.SolvedAt;
            dt = double.IsNaN(dt) || 1e-9 > dt ? 1e-9 : dt;
            if (SettledAmps < Math.Abs(capacitor.Farads / dt * (volts - capacitor.Volts)))
            {
                settled = false;
            }
            capacitor.Volts = volts;
            capacitor.SolvedAt = now;
        }
        foreach (var motor in island.Motors)
        {
            settled &= motor.Advance(now);
        }
        island.Settled = settled;
        for (int i = 0; n > i; ++i)
        {
            if (reportAll || ChangeVolts < Math.Abs(members[i].Volts - island.Before[i]))
            {
                members[i].RaiseChanged();
            }
        }
    }

    /// <summary>How many times a solve may move its op-amps, transistors, and diodes to new regions before it gives
    /// up and keeps its last try.</summary>
    public const int MaxIterations = 30;

    /// <summary>Raised with an island's nodes when its op-amps, transistors, and diodes found no regions that agree
    /// with the voltages in <see cref="MaxIterations"/> tries: the island keeps its last try, which may be wrong.</summary>
    public event Action<IReadOnlyList<Node>>? NotConverged;

    /// <summary>A capacitor whose current is below this has finished charging.</summary>
    private const double SettledAmps = 1e-9;

    /// <summary>A current gm * (Vp - Vn - offset) out of <paramref name="from"/> into <paramref name="to"/>.</summary>
    private static void Transconductance(Island island, Node from, Node to, Node p, Node n, double gm, double offset)
    {
        foreach (var (row, sign) in new[] { (from, 1.0), (to, -1.0) })
        {
            if (null != row.FixedVolts)
            {
                continue;
            }
            int r = row.Position;
            double g = sign * gm;
            island.Current[r] += g * offset;
            if (null == p.FixedVolts)
            {
                island.G[r, p.Position] += g;
            }
            else
            {
                island.Current[r] -= g * p.FixedVolts.Value;
            }
            if (null == n.FixedVolts)
            {
                island.G[r, n.Position] -= g;
            }
            else
            {
                island.Current[r] += g * n.FixedVolts.Value;
            }
        }
    }

    private static void StampBjt(Island island, Bjt bjt)
    {
        // For a PNP, the "high" side of each junction is the emitter.
        var (baseHigh, baseLow) = bjt.Pnp ? (bjt.Emitter, bjt.Base) : (bjt.Base, bjt.Emitter);
        var (collectorHigh, collectorLow) = bjt.Pnp ? (bjt.Emitter, bjt.Collector) : (bjt.Collector, bjt.Emitter);
        if (Bjt.Region.Off == bjt.State)
        {
            Between(island, baseHigh, baseLow, OffSiemens, 0);
            Between(island, collectorHigh, collectorLow, OffSiemens, 0);
            return;
        }
        Between(island, baseHigh, baseLow, 1 / bjt.BaseOhms, bjt.BaseEmitterVolts);
        if (Bjt.Region.Saturated == bjt.State)
        {
            Between(island, collectorHigh, collectorLow, 1 / bjt.SaturationOhms, bjt.SaturationVolts);
        }
        else
        {
            Transconductance(island, collectorHigh, collectorLow, baseHigh, baseLow, bjt.Beta / bjt.BaseOhms,
                bjt.BaseEmitterVolts);
            Between(island, collectorHigh, collectorLow, OffSiemens, 0);
        }
    }

    private static void StampOpAmp(Island island, OpAmp amp)
    {
        var output = amp.Output;
        if (null != output.FixedVolts)
        {
            return;
        }
        double g = 1 / amp.OutputOhms;
        int o = output.Position;
        island.G[o, o] += g;
        switch (amp.State)
        {
            case OpAmp.Region.High:
                island.Current[o] += g * amp.HighVolts;
                break;
            case OpAmp.Region.Low:
                island.Current[o] += g * amp.LowVolts;
                break;
            default:
                // Current into the output: g * (A * (V+ - V- + offset) - Vout).
                double ga = g * amp.Gain;
                island.Current[o] += ga * amp.OffsetVolts;
                foreach (var (input, sign) in new[] { (amp.Plus, 1.0), (amp.Minus, -1.0) })
                {
                    if (null == input.FixedVolts)
                    {
                        island.G[o, input.Position] -= sign * ga;
                    }
                    else
                    {
                        island.Current[o] += sign * ga * input.FixedVolts.Value;
                    }
                }
                break;
        }
    }

    /// <summary>Gaussian elimination with partial pivoting; <paramref name="a"/> and <paramref name="b"/> are
    /// overwritten.</summary>
    private static void SolveLinear(double[,] a, double[] b, double[] x, int n)
    {
        if (1 == n)
        {
            x[0] = b[0] / a[0, 0];
            return;
        }
        for (int column = 0; n > column; ++column)
        {
            int pivot = column;
            for (int row = column + 1; n > row; ++row)
            {
                if (Math.Abs(a[row, column]) > Math.Abs(a[pivot, column]))
                {
                    pivot = row;
                }
            }
            if (pivot != column)
            {
                for (int k = 0; n > k; ++k)
                {
                    (a[column, k], a[pivot, k]) = (a[pivot, k], a[column, k]);
                }
                (b[column], b[pivot]) = (b[pivot], b[column]);
            }
            for (int row = column + 1; n > row; ++row)
            {
                double factor = a[row, column] / a[column, column];
                if (0 == factor)
                {
                    continue;
                }
                for (int k = column; n > k; ++k)
                {
                    a[row, k] -= factor * a[column, k];
                }
                b[row] -= factor * b[column];
            }
        }
        for (int row = n - 1; 0 <= row; --row)
        {
            double sum = b[row];
            for (int k = row + 1; n > k; ++k)
            {
                sum -= a[row, k] * x[k];
            }
            x[row] = sum / a[row, row];
        }
    }
}
