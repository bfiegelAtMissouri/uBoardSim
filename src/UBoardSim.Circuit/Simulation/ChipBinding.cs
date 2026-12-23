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
/// <item>Schmitt-trigger inputs (74LS14, CD4093B, CD40106B) switch at their data sheets' typical thresholds
/// (<see cref="SchmittThresholds"/>).</item>
/// <item>74LS outputs: high is 3.4 V behind 120 Ω, low is 0 V behind 30 Ω; an open-collector output that is off is
/// released.</item>
/// <item>74HC inputs, as CD4000 ones, switch near half the supply (<see cref="LogicFamily.Cmos"/>); outputs are VCC or 0 V behind
/// <see cref="HcOutputOhms"/>.</item>
/// <item>CD4000 inputs switch near half of VDD; outputs are VDD or 0 V behind 800 Ω, but for the
/// CD4511B's high ones (<see cref="ChipSpec.HighOutput"/>).</item>
/// </list>
/// An output changes after its chip's <see cref="PropagationDelays"/>; a change back before then leaves it as it was, as a
/// pulse shorter than the delay does not pass. Analog switches change at once.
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
    private readonly double supplyVolts, closedOhms;
    private readonly Dictionary<string, DigitalSignal> inputs = [];
    private readonly Dictionary<string, Output> outputs = [];
    private readonly ElectricalNetwork network;

    /// <summary>An output pin: what the chip last asked of it, which it drives once its delay has passed.</summary>
    private sealed class Output(Driver driver, double nanoseconds)
    {
        public readonly Driver Driver = driver;
        public readonly double Nanoseconds = nanoseconds;
        public bool? Level;
        public bool Asked;
        public int Request;
    }
    private readonly List<Conductance> switches = [];

    public LogicChip Chip { get; }

    public IReadOnlyList<string> InputPins { get; }

    /// <param name="place">The chip's place among the design's: no two real chips are equally fast, so each is slower than
    /// the one before it by a thousandth of a nanosecond, and each gate in a package by a hundredth of that, which decides a
    /// race between equals.</param>
    /// <param name="switchVolts">The supply across the analog switches: VDD less VEE on a chip with VEE.</param>
    public ChipBinding(ElectricalNetwork network, Func<string, Node> nodeOf, ChipSpec spec, double supplyVolts,
        double switchVolts, int place)
    {
        this.network = network;
        this.spec = spec;
        this.supplyVolts = supplyVolts;
        closedOhms = 0 < spec.Switches.Count ? spec.ClosedOhms(switchVolts) : 0;
        var family = ChipFamily.Ttl == spec.Family
            ? Ttl
            : LogicFamily.Cmos(ChipFamily.Hc == spec.Family ? "74HC" : "CD4000", supplyVolts);
        InputPins = spec.Inputs;
        Chip = spec.Create();
        foreach (string pin in spec.Inputs)
        {
            var node = nodeOf(pin);
            bool tied = Chip is Gates gates && gates.InputsBeside(pin).All(other => node == nodeOf(other));
            var schmitt = SchmittThresholds.Of(spec, supplyVolts, tied);
            if (ChipFamily.Ttl == spec.Family)
            {
                network.Add(new Driver(node)).Drive(null == schmitt ? TtlInputVolts : SchmittThresholds.TtlInputVolts,
                    null == schmitt ? TtlInputOhms : SchmittThresholds.TtlInputOhms);
            }
            inputs[pin] = (schmitt is var (negative, positive) ? new LogicFamily("Schmitt", negative, positive) : family)
                .Input(node);
        }
        foreach (var (a, b) in spec.Switches)
        {
            switches.Add(network.Add(new Conductance(nodeOf(a), nodeOf(b), CircuitSimulation.OpenOhms)));
        }
        foreach (var (index, pin) in spec.Outputs.Index())
        {
            double skew = 1e-3 * place + (Chip is Gates ? 1e-5 * index : 0);
            outputs[pin] = new Output(network.Add(new Driver(nodeOf(pin))),
                PropagationDelays.Nanoseconds(spec, pin, supplyVolts) + skew);
        }
        Chip.Attach(this);
        foreach (var signal in inputs.Values)
        {
            signal.Changed += _ => Chip.Evaluate();
        }
    }

    public bool In(string pin) => inputs[pin].Level;

    public void Out(string pin, bool? level)
    {
        var output = outputs[pin];
        if (output.Asked && level == output.Level)
        {
            return;
        }
        output.Asked = true;
        output.Level = level;
        int request = ++output.Request;
        network.After(output.Nanoseconds, () =>
        {
            if (request == output.Request)
            {
                Drive(pin, output.Driver, level);
            }
        });
    }

    private void Drive(string pin, Driver driver, bool? level)
    {
        if (null == level || (true == level && spec.IsOpenDrain(pin)))
        {
            driver.Release();
        }
        else if (ChipFamily.Ttl == spec.Family)
        {
            driver.Drive(level.Value ? TtlHighVolts : 0, level.Value ? TtlHighOhms : TtlLowOhms);
        }
        else if (level.Value && spec.HighOutput is { } highOutput)
        {
            var (dropVolts, ohms) = highOutput(supplyVolts);
            driver.Drive(supplyVolts - dropVolts, ohms);
        }
        else
        {
            driver.Drive(level.Value ? supplyVolts : 0,
                ChipFamily.Hc == spec.Family ? HcOutputOhms : CircuitSimulation.CmosOutputOhms);
        }
    }

    public void Switch(int index, bool closed) =>
        switches[index].SetOhms(closed ? closedOhms : CircuitSimulation.OpenOhms);
}
