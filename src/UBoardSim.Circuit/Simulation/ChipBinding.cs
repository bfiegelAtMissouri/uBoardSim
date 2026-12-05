// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Chips;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A catalog chip's pins in the electrical network. Inputs read their nets through the family's thresholds; outputs
/// drive their nets through the family's output resistance; analog switches are resistances that open and close.
/// <list type="bullet">
/// <item>74LS inputs: each input sources current, as a 1.5 V source behind 6 kΩ (about 0.25 mA into a grounded input,
/// and about 1.5 V when left open, which reads high). An input reads low at 0.8 V or less and high at 1.4 V or more
/// (the typical switching point; the datasheet guarantees high only from 2.0 V) and keeps its level between.</item>
/// <item>74LS outputs: high is 3.4 V behind 120 Ω, low is 0 V behind 30 Ω; an open-collector output that is off is
/// released.</item>
/// <item>74HC inputs, as CD4000 ones, read low at 30 % of the supply or less and high at 70 % or more; outputs are VCC or
/// 0 V behind <see cref="HcOutputOhms"/>.</item>
/// <item>CD4000 inputs read low at 30 % of VDD or less and high at 70 % or more; outputs are VDD or 0 V behind
/// 800 Ω.</item>
/// </list>
/// </summary>
public sealed class ChipBinding : IChipIo
{
    public const double TtlInputVolts = 1.5;
    public const double TtlInputOhms = 6000;
    public const double TtlHighVolts = 3.4;
    public const double TtlHighOhms = 120;
    public const double TtlLowOhms = 30;

    public static readonly LogicFamily Ttl = new("74LS", 0.8, 1.4);

    /// <summary>A 74HC output's resistance at VCC = 4.5 V (VOH 4.18 V at 4 mA: about 80 Ω; the simulator uses 50 Ω, between
    /// that and the typical value).</summary>
    public const double HcOutputOhms = 50;

    private readonly ChipSpec spec;
    private readonly double supplyVolts;
    private readonly Dictionary<string, DigitalSignal> inputs = [];
    private readonly Dictionary<string, Driver> outputs = [];
    private readonly List<Conductance> switches = [];

    public LogicChip Chip { get; }

    public IReadOnlyList<string> InputPins { get; }

    public ChipBinding(ElectricalNetwork network, Func<string, Node> nodeOf, ChipSpec spec, double supplyVolts)
    {
        this.spec = spec;
        this.supplyVolts = supplyVolts;
        var family = ChipFamily.Ttl == spec.Family
            ? Ttl
            : new LogicFamily(ChipFamily.Hc == spec.Family ? "74HC" : "CD4000", 0.3 * supplyVolts, 0.7 * supplyVolts);
        InputPins = spec.Inputs;
        foreach (string pin in spec.Inputs)
        {
            var node = nodeOf(pin);
            if (ChipFamily.Ttl == spec.Family)
            {
                network.Add(new Driver(node)).Drive(TtlInputVolts, TtlInputOhms);
            }
            inputs[pin] = family.Input(node);
        }
        foreach (string pin in spec.Outputs)
        {
            outputs[pin] = network.Add(new Driver(nodeOf(pin)));
        }
        foreach (var (a, b) in spec.Switches)
        {
            switches.Add(network.Add(new Conductance(nodeOf(a), nodeOf(b), CircuitSimulation.OpenOhms)));
        }
        Chip = spec.Create();
        Chip.Attach(this);
        foreach (var signal in inputs.Values)
        {
            signal.Changed += _ => Chip.Evaluate();
        }
    }

    public bool In(string pin) => inputs[pin].Level;

    public void Out(string pin, bool? level)
    {
        var driver = outputs[pin];
        if (null == level || (true == level && spec.IsOpenDrain(pin)))
        {
            driver.Release();
        }
        else if (ChipFamily.Ttl == spec.Family)
        {
            driver.Drive(level.Value ? TtlHighVolts : 0, level.Value ? TtlHighOhms : TtlLowOhms);
        }
        else
        {
            driver.Drive(level.Value ? supplyVolts : 0,
                ChipFamily.Hc == spec.Family ? HcOutputOhms : CircuitSimulation.CmosOutputOhms);
        }
    }

    public void Switch(int index, bool closed) =>
        switches[index].SetOhms(closed ? spec.SwitchOhms : CircuitSimulation.OpenOhms);
}
