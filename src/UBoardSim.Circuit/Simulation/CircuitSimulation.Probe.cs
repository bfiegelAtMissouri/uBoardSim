// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Components.Instruments;

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    /// <summary>
    /// The pins a logic analyzer or a meter can probe: every pin of every part except the breadboards' holes (a hole
    /// is on its strip's net, which a part's pin in it already reaches), the board's first, in the order of the
    /// project's parts.
    /// </summary>
    public IReadOnlyList<PinRef> ProbePoints()
    {
        var points = new List<PinRef>();
        foreach (var part in Project.Parts.OrderBy(p => BoardId == p.Id ? 0 : 1))
        {
            if (part.Type.StartsWith("breadboard", StringComparison.Ordinal)) continue;
            var definition = library.Definition(part.Type);
            foreach (var pin in definition.Pins) points.Add(new PinRef(part.Id, pin.Name));
        }
        return points;
    }

    /// <summary>
    /// A logic analyzer's view of the circuit: each probe point (see <see cref="ProbePoints"/>) reads high at
    /// <paramref name="thresholdVolts"/> or more (half the board's supply when null). A recording takes each change of
    /// a net's solved voltage across the threshold, or for a net only the board reads, each change of what the board
    /// pin drives, at the simulation's time.
    /// </summary>
    public ILogicProbe CreateLogicProbe(double? thresholdVolts = null) =>
        new LogicProbe(this, thresholdVolts ?? (Board?.SupplyVolts ?? 5) / 2);

    /// <summary>Calls <paramref name="changed"/> after each change of <paramref name="pin"/>'s voltage: a solve that
    /// changes its node, or for a net only the board reads, a change of what the board pin drives. Returns the action
    /// that stops the calls.</summary>
    private Action Watch(PinRef pin, Action changed)
    {
        var node = NodeOf(pin);
        if (directPins.TryGetValue(node, out var direct))
        {
            var boardPin = direct.Pin;
            Action<IDigitalPin> handler = _ => changed();
            boardPin.DriveChanged += handler;
            return () => boardPin.DriveChanged -= handler;
        }
        Action<Node> nodeHandler = _ => changed();
        node.Changed += nodeHandler;
        return () => node.Changed -= nodeHandler;
    }

    /// <summary>A voltmeter from <paramref name="black"/> to <paramref name="red"/>: the red lead's voltage less the
    /// black lead's.</summary>
    public Multimeter CreateVoltmeter(PinRef red, PinRef black) =>
        new(() => Volts(red) - Volts(black), () => Time, changed => [Watch(red, changed), Watch(black, changed)]);

    /// <summary>A meter of the current through a resistor (from its lead 1 to lead 2), an LED or diode (from A to K),
    /// or a transistor's collector, in amperes, as a clamp meter reads it without opening the circuit; null for
    /// another part.</summary>
    public Multimeter? CreateAmmeter(string partId)
    {
        if (!currentElements.TryGetValue(partId, out var element)) return null;
        var (first, second) = element.Leads;
        return new Multimeter(element.Amps, () => Time, changed => [Watch(first, changed), Watch(second, changed)]);
    }

    /// <summary>The parts whose current a meter reads (<see cref="CreateAmmeter"/>), in the project's order.</summary>
    public IReadOnlyList<string> CurrentParts => currentElements.Keys.ToArray();

    private readonly Dictionary<string, (Func<double> Amps, (PinRef, PinRef) Leads)> currentElements = [];

    private sealed class LogicProbe : ILogicProbe
    {
        private readonly CircuitSimulation simulation;
        private readonly double threshold;
        private readonly IReadOnlyList<PinRef> points;
        private readonly List<Action> unsubscribe = [];
        private LogicCapture? capture;

        public LogicProbe(CircuitSimulation simulation, double threshold)
        {
            this.simulation = simulation;
            this.threshold = threshold;
            points = simulation.ProbePoints();
            ChannelNames = points.Select(p => p.ToString()).ToArray();
        }

        public IReadOnlyList<string> ChannelNames { get; }

        public double Now => simulation.Time;

        public bool LevelOf(int channel) => simulation.Volts(points[channel]) >= threshold;

        public LogicCapture Start(IReadOnlyList<int> channels)
        {
            Stop();
            var recording = new LogicCapture(channels.Select(c => ChannelNames[c]).ToArray(),
                channels.Select(LevelOf).ToArray(), Now);
            capture = recording;
            for (int index = 0; channels.Count > index; ++index)
            {
                int slot = index;
                var pin = points[channels[index]];
                unsubscribe.Add(simulation.Watch(pin, () => recording.Add(slot, simulation.Time, simulation.Volts(pin) >= threshold)));
            }
            return recording;
        }

        public void Stop()
        {
            foreach (var action in unsubscribe) action();
            unsubscribe.Clear();
            capture?.Extend(Now);
            capture = null;
        }
    }
}
