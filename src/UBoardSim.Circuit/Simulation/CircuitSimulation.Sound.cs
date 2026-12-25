// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components.Sound;

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    private readonly List<ISoundingPart> soundingParts = [];

    /// <summary>The parts that make sound: speakers and piezo buzzers.</summary>
    public IReadOnlyList<ISoundingPart> SoundingParts => soundingParts;
}

/// <summary>A part that makes sound.</summary>
public interface ISoundingPart
{
    /// <summary>The setting of whether the computer's speakers play it.</summary>
    public const string AudibleParam = "audible";

    /// <summary>What it plays, 1 being as loud as the computer should play it.</summary>
    SoundRecorder Sound { get; }

    /// <summary>Whether the user wants to hear it.</summary>
    bool Audible { get; }
}

/// <summary>Follows the voltage between two nodes as sound.</summary>
internal sealed class SoundOutput
{
    public SoundOutput(CircuitSimulation simulation, Node plus, Node minus, double gain)
    {
        Recorder = new SoundRecorder(() => simulation.Time);
        void Changed(Node _) => Recorder.Level = (plus.Volts - minus.Volts) * gain;
        plus.Changed += Changed;
        if (minus != plus) minus.Changed += Changed;
        Changed(plus);
    }

    public SoundRecorder Recorder { get; }
}

/// <summary>
/// A small 8 Ω, 1 W speaker. The computer plays the voltage across it, 1 W of a sine being the loudest. Its peak voltage and its
/// frequency, over the last twentieth of a second, are for the drawing.
/// </summary>
public sealed class SpeakerState : ISoundingPart, IPartControls
{
    public const double Ohms = 8, RatedWatts = 1;

    /// <summary>The peak of a sine that puts 1 W into 8 Ω.</summary>
    public const double FullVolts = 4;

    private const double WindowSeconds = 0.05;

    private readonly CircuitSimulation simulation;
    private readonly Node plus, minus;
    private readonly SoundOutput output;
    private double windowStart, highest, lowest, peak;

    public SpeakerState(CircuitSimulation simulation, Node plus, Node minus, bool audible)
    {
        (this.simulation, this.plus, this.minus, Audible) = (simulation, plus, minus, audible);
        simulation.Network.Add(new Conductance(plus, minus, Ohms));
        output = new SoundOutput(simulation, plus, minus, 1 / FullVolts);
        plus.Changed += Follow;
        minus.Changed += Follow;
    }

    public SoundRecorder Sound => output.Recorder;

    public bool Audible { get; private set; }

    /// <summary>The voltage across it.</summary>
    public double Volts => plus.Volts - minus.Volts;

    /// <summary>Half the voltage's swing over the last window: the amplitude of a sine.</summary>
    public double Amplitude
    {
        get
        {
            Follow(plus);
            return peak;
        }
    }

    private void Follow(Node _)
    {
        double now = simulation.Time;
        if (now < windowStart || WindowSeconds <= now - windowStart)
        {
            // Two windows without a change are silence.
            peak = 2 * WindowSeconds <= now - windowStart ? 0 : (highest - lowest) / 2;
            (windowStart, highest, lowest) = (now, Volts, Volts);
            return;
        }
        highest = Math.Max(highest, Volts);
        lowest = Math.Min(lowest, Volts);
    }

    public double Get(int control) => Audible ? 1 : 0;

    public void Set(int control, double value) => Audible = 0.5 <= value;
}

/// <summary>
/// Adafruit's PAM8302 amplifier: Diodes Incorporated's PAM8302A (data sheet, rev. 2-5, typical values) with the board's 10 kΩ trimmer
/// between A+ and A-, and 1 µF and 100 Ω into each of the chip's 10 kΩ inputs, which pass sound above 16 Hz. The gain is 24 dB with
/// the trimmer full up. The outputs move in opposite directions from half the supply, and clip at the supply. The chip makes them by
/// switching at 250 kHz, which a speaker does not follow; here they are the average that it follows. SD below 0.4 V turns the chip off;
/// the board pulls it up to VIN with 10 kΩ.
/// </summary>
public sealed class AnalogAmplifier : IPartControls
{
    public const double LeastSupplyVolts = 2.0, Gain = 16;

    private const double TrimmerOhms = 10_000, InputOhms = 10_100, InputFarads = 1e-6, ShutdownPullUpOhms = 10_000;
    private const double OffVolts = 0.4, OnVolts = 1.2;

    /// <summary>The output transistors' resistance (P and N channel, the mean).</summary>
    private const double OutputOhms = 0.33;

    /// <summary>How often the outputs follow the input capacitors while the input rests, and the change that ends it.</summary>
    private const double SettleSeconds = 0.0005, SettledVolts = 0.005;

    private readonly CircuitSimulation simulation;
    private readonly Node vin, ground, shutdown, plus, minus;
    private readonly Driver outputPlus, outputMinus;
    private double volume, input, capacitor, at;
    private bool on, settling, started;

    public AnalogAmplifier(CircuitSimulation simulation, Node vin, Node ground, Node shutdown, Node minus, Node plus, Node speakerPlus,
        Node speakerMinus, double volume)
    {
        this.simulation = simulation;
        (this.vin, this.ground, this.shutdown, this.plus, this.minus, this.volume) = (vin, ground, shutdown, plus, minus, volume);
        var network = simulation.Network;
        network.Add(new Conductance(plus, minus, TrimmerOhms));
        network.Add(new Conductance(shutdown, vin, ShutdownPullUpOhms));
        outputPlus = network.Add(new Driver(speakerPlus));
        outputMinus = network.Add(new Driver(speakerMinus));
        foreach (var node in new[] { vin, ground, shutdown, plus, minus }.Distinct()) node.Changed += _ => Update();
    }

    /// <summary>Whether it is powered and not shut down.</summary>
    public bool On => on;

    public double Get(int control) => volume;

    public void Set(int control, double value)
    {
        volume = value;
        Update();
    }

    public void Update()
    {
        double now = simulation.Time, supply = vin.Volts - ground.Volts;
        // The input capacitors charged with what was there since the last change.
        double elapsed = now - at;
        if (0 < elapsed) capacitor += (input - capacitor) * (1 - Math.Exp(-elapsed / (InputOhms * InputFarads)));
        at = now;
        input = volume * (plus.Volts - minus.Volts);
        double level = shutdown.Volts - ground.Volts;
        on = LeastSupplyVolts <= supply && (on ? OffVolts < level : OnVolts <= level);
        if (!on || !started)
        {
            capacitor = input;
            started = on;
        }
        if (!on)
        {
            outputPlus.Release();
            outputMinus.Release();
            return;
        }
        double half = Math.Clamp(Gain * (input - capacitor), -supply, supply) / 2;
        outputPlus.Drive(ground.Volts + supply / 2 + half, OutputOhms);
        outputMinus.Drive(ground.Volts + supply / 2 - half, OutputOhms);
        if (settling || SettledVolts > Math.Abs(half)) return;
        settling = true;
        simulation.After(SettleSeconds, () =>
        {
            settling = false;
            Update();
        });
    }
}
