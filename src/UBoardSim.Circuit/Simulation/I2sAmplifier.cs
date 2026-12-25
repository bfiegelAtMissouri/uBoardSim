// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components.Sound;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// Adafruit's MAX98357A amplifier (Maxim's data sheet, typical values), which takes I2S sound: DIN is read at BCLK's rising edges, each
/// word starts one clock after LRC changes, and LRC is low for the left word; 16, 24, or 32 clocks a word. SD chooses what is played:
/// above 1.4 V the left word, above 0.77 V the right one, above 0.16 V the mean of both, and below that the chip is off. The board pulls
/// SD up to VIN with 1 MΩ against the chip's 100 kΩ, which gives the mean. GAIN sets the gain above a full scale of 2.1 dBV: open 9 dB,
/// to GND 12 dB, to VIN 6 dB, and through 100 kΩ to GND 15 dB or to VIN 3 dB. The sound starts 7 ms after the clocks do. Without BCLK
/// the outputs are open. The chip switches its outputs at 330 kHz; here they are the average that a speaker follows.
/// </summary>
public sealed class I2sAmplifier
{
    public const double LeastSupplyVolts = 2.5, FullScaleVolts = 1.8, TurnOnSeconds = 0.007;

    private const double LowVolts = 0.6, HighVolts = 1.3;
    private const double ShutdownPullUpOhms = 1_000_000, ShutdownPullDownOhms = 100_000, GainDividerOhms = 200_000, OutputOhms = 0.3;

    /// <summary>Without a frame for this long, the clocks have stopped: the slowest frame, at 8 kHz, takes 125 µs.</summary>
    private const double ClockStopSeconds = 0.0005;

    private readonly CircuitSimulation simulation;
    private readonly Node vin, ground, shutdown, gain, data, clock, select;
    private readonly Driver outputPlus, outputMinus;
    private readonly Interpolator interpolator = new();
    private bool clockHigh, selectHigh, wordSelect, watching, running;
    private uint word;
    private int bits, leftBits;
    private double left, lastFrame, startedAt;

    public I2sAmplifier(CircuitSimulation simulation, Node vin, Node ground, Node shutdown, Node gain, Node data, Node clock, Node select,
        Node speakerPlus, Node speakerMinus)
    {
        this.simulation = simulation;
        (this.vin, this.ground, this.shutdown, this.gain, this.data, this.clock, this.select) = (vin, ground, shutdown, gain, data, clock, select);
        var network = simulation.Network;
        network.Add(new Conductance(shutdown, vin, ShutdownPullUpOhms));
        network.Add(new Conductance(shutdown, ground, ShutdownPullDownOhms));
        network.Add(new Conductance(gain, vin, GainDividerOhms));
        network.Add(new Conductance(gain, ground, GainDividerOhms));
        outputPlus = network.Add(new Driver(speakerPlus));
        outputMinus = network.Add(new Driver(speakerMinus));
        clock.Changed += _ => Clock();
    }

    /// <summary>The frames a second it is given, 0 without clocks.</summary>
    public double SampleRate { get; private set; }

    /// <summary>The gain GAIN's wiring selects, in decibels.</summary>
    public double Decibels => ((gain.Volts - ground.Volts) / Math.Max(1e-3, Supply)) switch
    {
        < 0.125 => 12,
        < 0.375 => 15,
        < 0.625 => 9,
        < 0.875 => 3,
        _ => 6,
    };

    private double Supply => vin.Volts - ground.Volts;

    private static bool Level(bool was, double volts) => was ? LowVolts < volts : HighVolts <= volts;

    private void Clock()
    {
        bool was = clockHigh;
        clockHigh = Level(was, clock.Volts - ground.Volts);
        if (was || !clockHigh || LeastSupplyVolts > Supply) return;
        // The first bit after LRC changes is still the last one of the word before.
        word = word << 1 | (HighVolts <= data.Volts - ground.Volts ? 1u : 0);
        ++bits;
        selectHigh = Level(selectHigh, select.Volts - ground.Volts);
        if (selectHigh == wordSelect) return;
        double value = 32 < bits ? 0 : (int)(word << (32 - bits)) / 2147483648.0;
        if (!wordSelect) (left, leftBits) = (value, bits);
        else Frame(left, value, leftBits == bits && bits is 16 or 24 or 32);
        (wordSelect, word, bits) = (selectHigh, 0, 0);
    }

    private void Frame(double leftWord, double rightWord, bool valid)
    {
        double now = simulation.Time, seconds = now - lastFrame;
        lastFrame = now;
        if (!watching)
        {
            watching = true;
            simulation.After(ClockStopSeconds, Watch);
        }
        if (!running || !valid)
        {
            running = valid;
            startedAt = now;
            interpolator.Clear();
            return;
        }
        SampleRate = 1 / seconds;
        double choice = shutdown.Volts - ground.Volts;
        if (0.16 > choice || TurnOnSeconds > now - startedAt)
        {
            Release();
            return;
        }
        double sample = 1.4 < choice ? leftWord : 0.77 < choice ? rightWord : (leftWord + rightWord) / 2;
        interpolator.Add(sample * FullScaleVolts * Math.Pow(10, Decibels / 20));
        // The chip's filter leaves a smooth curve through the samples; at low rates its steps would be heard.
        int steps = Math.Clamp((int)Math.Floor(IComputerSound.Rate * seconds + 0.01), 1, Interpolator.MostSteps);
        Drive(interpolator.At(0));
        for (int step = 1; steps > step; ++step)
        {
            double volts = interpolator.At((double)step / steps);
            simulation.After(seconds * step / steps, () =>
            {
                if (running) Drive(volts);
            });
        }
    }

    private void Drive(double volts)
    {
        double supply = Supply, half = Math.Clamp(volts, -supply, supply) / 2;
        outputPlus.Drive(ground.Volts + supply / 2 + half, OutputOhms);
        outputMinus.Drive(ground.Volts + supply / 2 - half, OutputOhms);
    }

    private void Release()
    {
        outputPlus.Release();
        outputMinus.Release();
    }

    private void Watch()
    {
        double left = lastFrame + ClockStopSeconds - simulation.Time;
        if (1e-9 < left)
        {
            simulation.After(left, Watch);
            return;
        }
        (watching, running, SampleRate) = (false, false, 0);
        Release();
    }

    /// <summary>The curve through evenly spaced samples without anything above half their rate (a windowed sinc), four samples late.</summary>
    private sealed class Interpolator
    {
        public const int MostSteps = 6;

        private const int Taps = 8;

        private readonly double[] samples = new double[Taps];

        public void Clear() => Array.Clear(samples);

        public void Add(double sample)
        {
            Array.Copy(samples, 1, samples, 0, Taps - 1);
            samples[^1] = sample;
        }

        public double At(double fraction)
        {
            if (0 == fraction) return samples[Taps / 2 - 1];
            double sum = 0;
            for (int i = 0; Taps > i; ++i)
            {
                double x = i - (Taps / 2 - 1) - fraction;
                double window = 0.5 + 0.5 * Math.Cos(2 * Math.PI * x / Taps);
                sum += samples[i] * window * Math.Sin(Math.PI * x) / (Math.PI * x);
            }
            return sum;
        }
    }
}
