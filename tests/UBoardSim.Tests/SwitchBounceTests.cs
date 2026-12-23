// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>The contacts of switches and buttons, which bounce when their part's checkbox says so.</summary>
public class SwitchBounceTests
{
    /// <summary>The times, from an action on, at which a pin crosses 2.5 V within 20 ms.</summary>
    static List<double> Edges(CircuitSimulation simulation, string pin, Action act)
    {
        var node = simulation.NodeOf(PinRef.Parse(pin));
        var edges = new List<double>();
        double start = simulation.Time;
        bool high = 2.5 < node.Volts;
        void Changed(Circuit.Electrical.Node _)
        {
            if (high == 2.5 < node.Volts) return;
            high = !high;
            edges.Add(simulation.Time - start);
        }
        node.Changed += Changed;
        act();
        simulation.RunMilliseconds(20);
        node.Changed -= Changed;
        return edges;
    }

    static CircuitSimulation Button(params (string, object)[] settings)
    {
        var project = new Project();
        void Add(string id, string type, params (string Name, object Value)[] values)
        {
            int x = 100 * project.Parts.Count;
            var part = new PartInstance { Id = id, Type = type, X = x, Y = 0 };
            if ("resistor" == type) part.Legs = new() { ["1"] = new(x, 0), ["2"] = new(x + 10, 0) };
            if (0 < values.Length) part.Params = values.ToDictionary(v => v.Name, v => Project.Value(Convert.ToDouble(v.Value)));
            project.Parts.Add(part);
        }
        Add("vcc", "dc-supply", ("volts", 5));
        Add("r1", "resistor", ("ohms", 10_000));
        Add("sw", "pushbutton", settings);
        foreach (var (from, to) in new[] { ("vcc.+", "r1.1"), ("r1.2", "sw.1"), ("sw.4", "vcc.-") }) project.Wires.Add(new Wire { From = from, To = to });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
        simulation.PowerOn();
        simulation.RunMilliseconds(1);
        return simulation;
    }

    [Fact(DisplayName = "Switches: a button's contact is clean unless its checkbox is on, which bounces each press and release for at most 6 ms and settles")]
    public void ButtonBounces()
    {
        var clean = Button();
        var button = clean.Part<PushbuttonState>("sw");
        Assert.False(button.Bounces);
        Assert.Single(Edges(clean, "sw.1", button.Press));
        Assert.Single(Edges(clean, "sw.1", button.Release));

        var bouncing = Button((SwitchContact.BounceParam, 1));
        button = bouncing.Part<PushbuttonState>("sw");
        var presses = new List<List<double>>();
        for (int press = 0; 20 > press; ++press)
            foreach (Action act in new[] { button.Press, button.Release })
            {
                var edges = Edges(bouncing, "sw.1", act);
                // The last level is the new one: an odd number of changes.
                Assert.True(1 == edges.Count % 2 && 5 <= edges.Count && 15 >= edges.Count, $"{edges.Count} edges");
                Assert.InRange(edges[^1], 0.1e-3, 6e-3);
                Assert.Equal(button.IsPressed, 2.5 > bouncing.NodeOf(PinRef.Parse("sw.1")).Volts);
                presses.Add(edges);
            }
        Assert.True(10 < presses.Select(edges => edges[^1]).Distinct().Count());

        // Turned off as the circuit runs, it is clean again; and a release amid the bounces of a press ends them.
        button.Bounces = false;
        Assert.Single(Edges(bouncing, "sw.1", button.Press));
        Edges(bouncing, "sw.1", button.Release);
        button.Bounces = true;
        button.Press();
        button.Bounces = false;
        button.Release();
        Assert.Empty(Edges(bouncing, "sw.1", () => { }));
    }

    [Fact(DisplayName = "Switches: every part with contacts has the bounce checkbox, off at first")]
    public void EveryPartWithContacts()
    {
        foreach (string type in new[] { "slide-switch", "dip-switch-8", "analog-joystick", "rotary-encoder" })
        {
            var control = ModuleCatalog.Find(type)!.Controls[^1];
            Assert.Equal((SwitchContact.BounceParam, ModuleCatalog.BounceLabel, ControlKind.Toggle, 0.0), (control.Param, control.Label, control.Kind, control.Default));
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "part", Type = type, X = 0, Y = 0 });
            var controls = new CircuitSimulation(project, PartLibrary.Builtin()).Part<IPartControls>("part");
            int index = ModuleCatalog.Find(type)!.Controls.Count - 1;
            Assert.Equal(0, controls.Get(index));
            controls.Set(index, 1);
            Assert.Equal(1, controls.Get(index));
        }
    }
}
