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
    private bool solving;

    public IReadOnlyList<Node> Nodes => nodes;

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
    /// Solves the islands waiting to be solved. A node's change can drive an element of another island (a chip input
    /// moving its output), which adds that island to the queue; this loop solves it rather than recursing.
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
            for (int guard = 0; 0 < dirty.Count && 100_000 > guard; ++guard)
            {
                var island = dirty.Dequeue();
                island.Dirty = false;
                Solve(island, false);
            }
        }
        finally
        {
            solving = false;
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
        var members = island.Nodes;
        int n = members.Length;
        for (int i = 0; n > i; ++i)
        {
            island.Before[i] = members[i].Volts;
        }
        for (int iteration = 0; 30 > iteration; ++iteration)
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
                break;
            }
        }
        for (int i = 0; n > i; ++i)
        {
            if (reportAll || ChangeVolts < Math.Abs(members[i].Volts - island.Before[i]))
            {
                members[i].RaiseChanged();
            }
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
