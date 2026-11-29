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
}

/// <summary>An element of the network, stamped into the nodal equations of its island.</summary>
public abstract class Element
{
    internal ElectricalNetwork? Network;

    /// <summary>The nodes this element ties together, which puts them in one island.</summary>
    internal abstract IEnumerable<Node> Terminals { get; }

    /// <summary>Asks for the element's island to be solved again (its value or state changed).</summary>
    protected void Changed() => Network?.Invalidate(this);
}

/// <summary>A resistance between two nodes: a resistor, or a switch (very small when closed, very large when open).</summary>
public sealed class Conductance(Node a, Node b, double ohms) : Element
{
    public Node A { get; } = a;

    public Node B { get; } = b;

    public double Ohms { get; private set; } = ohms;

    internal override IEnumerable<Node> Terminals => [A, B];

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

    internal override IEnumerable<Node> Terminals => [Node];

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

    internal override IEnumerable<Node> Terminals => [Anode, Cathode];

    /// <summary>The forward current after the last solve, in amperes.</summary>
    public double Amps => Conducting ? (Anode.Volts - Cathode.Volts - ForwardVolts) / OnOhms : 0;
}

/// <summary>
/// The analog side of a circuit: nodes and the elements between them, split into islands (nodes joined through
/// elements, not counting supply nodes). A change to an element solves its island again by nodal analysis, and nodes
/// whose voltage changed raise <see cref="Node.Changed"/>, which may change other elements in turn.
/// </summary>
public sealed class ElectricalNetwork
{
    /// <summary>A tiny conductance from every solved node to GND, so a node that nothing drives reads 0 V.</summary>
    private const double LeakageSiemens = 1e-12;

    /// <summary>The conductance of a diode that is off.</summary>
    private const double OffSiemens = 1e-12;

    private readonly List<Node> nodes = [];
    private readonly List<Element> elements = [];
    private List<List<Node>>? islands;
    private readonly HashSet<int> dirty = [];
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

    /// <summary>Makes <paramref name="node"/> a supply at <paramref name="volts"/>.</summary>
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
            var island = new List<Node>();
            var stack = new Stack<Node>();
            start.Island = islands.Count;
            stack.Push(start);
            while (0 < stack.Count)
            {
                var node = stack.Pop();
                island.Add(node);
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
            islands.Add(island);
        }
    }

    /// <summary>Solves every island, as at start-up.</summary>
    public void SolveAll()
    {
        if (null == islands)
        {
            BuildIslands();
        }
        for (int i = 0; islands!.Count > i; ++i)
        {
            dirty.Add(i);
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
                dirty.Add(node.Island);
            }
        }
        Drain();
    }

    /// <summary>Solves the islands that changed; a solve that changes an input may make more islands dirty, which
    /// this loop solves too, never recursively.</summary>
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
                int island = dirty.First();
                dirty.Remove(island);
                Solve(islands![island]);
            }
        }
        finally
        {
            solving = false;
        }
    }

    private void Solve(List<Node> island)
    {
        int n = island.Count;
        var position = new Dictionary<Node, int>(n);
        for (int i = 0; n > i; ++i)
        {
            position[island[i]] = i;
        }
        var islandElements = island.SelectMany(node => node.Elements).Distinct().ToList();
        var diodes = islandElements.OfType<Diode>().ToList();
        var volts = new double[n];
        for (int iteration = 0; 30 > iteration; ++iteration)
        {
            var g = new double[n, n];
            var current = new double[n];
            for (int i = 0; n > i; ++i)
            {
                g[i, i] += LeakageSiemens;
            }
            void Between(Node a, Node b, double siemens, double offsetVolts)
            {
                // A current siemens * (Va - Vb - offset) from a to b.
                bool aSolved = position.TryGetValue(a, out int ia), bSolved = position.TryGetValue(b, out int ib);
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
            foreach (var element in islandElements)
            {
                switch (element)
                {
                    case Conductance resistance:
                        Between(resistance.A, resistance.B, 1 / resistance.Ohms, 0);
                        break;
                    case Driver driver when driver.Active:
                        int i = position[driver.Node];
                        g[i, i] += 1 / driver.Ohms;
                        current[i] += driver.Volts / driver.Ohms;
                        break;
                    case Diode diode:
                        if (diode.Conducting)
                        {
                            Between(diode.Anode, diode.Cathode, 1 / diode.OnOhms, diode.ForwardVolts);
                        }
                        else
                        {
                            Between(diode.Anode, diode.Cathode, OffSiemens, 0);
                        }
                        break;
                }
            }
            volts = SolveLinear(g, current);
            for (int i = 0; n > i; ++i)
            {
                island[i].Volts = volts[i];
            }
            bool consistent = true;
            foreach (var diode in diodes)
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
        foreach (var node in island)
        {
            node.RaiseChanged();
        }
    }

    /// <summary>Gaussian elimination with partial pivoting.</summary>
    private static double[] SolveLinear(double[,] a, double[] b)
    {
        int n = b.Length;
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
        var x = new double[n];
        for (int row = n - 1; 0 <= row; --row)
        {
            double sum = b[row];
            for (int k = row + 1; n > k; ++k)
            {
                sum -= a[row, k] * x[k];
            }
            x[row] = sum / a[row, row];
        }
        return x;
    }
}
