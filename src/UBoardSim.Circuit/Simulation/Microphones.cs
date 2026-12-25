// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Modules;
using UBoardSim.Components.Sound;

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    private readonly List<Microphone> microphones = [];

    public IReadOnlyList<Microphone> Microphones => microphones;

    private void AddMicrophone(PartInstance part, ModuleSpec spec, Func<string, Node> node, Func<string, double> setting)
    {
        string id = part.Id;
        int seed = (int)(StableSerial(id) & int.MaxValue);
        Node supply = node("max4466" == part.Type ? "VCC" : "max9814" == part.Type ? "VDD" : "3V"), ground = node("GND");
        bool wired = part.Type is ("max4466" or "max9814") && IsWired(new PinRef(id, "OUT"));
        Microphone microphone = part.Type switch
        {
            "max4466" => new Max4466Microphone(this, id, seed, supply, ground, node("OUT"), wired, setting("gain")),
            "max9814" => new Max9814Microphone(this, id, seed, supply, ground, node("OUT"), wired, node("GAIN"), node("AR")),
            "sph0645" => new I2sMicrophone(this, id, seed, supply, ground, node("SEL"), node("BCLK"), node("DOUT"), node("LRCL")),
            _ => new PdmMicrophone(this, id, seed, supply, ground, node("SEL"), node("CLK"), node("DAT"),
                1 == Netlist.NetOf(new PinRef(id, "DAT")).Pins.Count(pin => "DAT" == pin.Pin)),
        };
        microphone.Sound.Source = Microphone.Source(TextSetting(part, spec, Microphone.SourceParam));
        for (int i = 0; spec.Controls.Count > i; ++i) microphone.Set(i, setting(spec.Controls[i].Param));
        microphones.Add(microphone);
        behaviors[id] = microphone;
        if (microphone is ElectretMicrophone electret && wired) analogUpdates.Add(electret.Start);
    }
}

/// <summary>A microphone part: what it hears is a setting, and how loud, and a tone's frequency, are its controls.</summary>
public abstract class Microphone(CircuitSimulation simulation, string id, int seed) : IPartControls
{
    public const string SourceParam = "source", LoudnessParam = "loudness", ToneParam = "tone", FileParam = "file";

    public string Id { get; } = id;

    public HeardSound Sound { get; } = new(seed);

    protected CircuitSimulation Simulation { get; } = simulation;

    /// <summary>Whether it has a supply (and, a digital one, a clock).</summary>
    public abstract bool On { get; }

    public virtual double Get(int control) => 0 == control ? Sound.Loudness : Sound.ToneHertz;

    public virtual void Set(int control, double value)
    {
        if (0 == control) Sound.Loudness = value;
        else Sound.ToneHertz = value;
    }

    /// <summary>A source's name in a part's settings.</summary>
    public static SoundSource Source(string name) => name switch
    {
        "computer" => SoundSource.Computer,
        "tone" => SoundSource.Tone,
        "file" => SoundSource.File,
        _ => SoundSource.Quiet,
    };
}

/// <summary>
/// An electret microphone (CUI's CMA-4544PF-W: 6.3 mV for 1 Pa into 2.2 kΩ, and noise 60 dB under that) with an amplifier, whose output
/// is worked out 48000 times a second while it is wired.
/// </summary>
public abstract class ElectretMicrophone : Microphone
{
    protected const double StepSeconds = 1.0 / IComputerSound.Rate;

    /// <summary>The capsule's current for 1 Pa.</summary>
    protected const double AmpsPerPascal = 6.31e-3 / 2200;

    private const double NoisePascals = 0.001;

    private readonly Node supply, ground;
    private readonly Driver output;
    private readonly double leastVolts, outputOhms;
    private bool on;

    protected ElectretMicrophone(CircuitSimulation simulation, string id, int seed, Node supply, Node ground, Node output, bool wired,
        double leastVolts, double outputOhms) : base(simulation, id, seed)
    {
        (this.supply, this.ground, this.leastVolts, this.outputOhms) = (supply, ground, leastVolts, outputOhms);
        this.output = simulation.Network.Add(new Driver(output));
        if (wired) supply.Changed += _ => Start();
    }

    public override bool On => on;

    protected double Supply => supply.Volts - ground.Volts;

    /// <summary>Starts the amplifier if it has its supply and stands still.</summary>
    public void Start()
    {
        if (on || leastVolts > Supply) return;
        on = true;
        Reset();
        Step();
    }

    private void Step()
    {
        if (leastVolts > Supply)
        {
            on = false;
            output.Release();
            return;
        }
        output.Drive(ground.Volts + Amplify(AmpsPerPascal * (Sound.At(Simulation.Time) + Sound.Noise(NoisePascals))), outputOhms);
        Simulation.After(StepSeconds, Step);
    }

    protected abstract void Reset();

    /// <summary>The output's voltage after a step with the capsule's current, in amperes from its average.</summary>
    protected abstract double Amplify(double amps);

    /// <summary>What a filter of one resistor and one capacitor keeps of a step.</summary>
    protected static double Follow(double hertz) => 1 - Math.Exp(-2 * Math.PI * hertz * StepSeconds);
}

/// <summary>
/// Adafruit's MAX4466 microphone amplifier, from the board's schematic and Maxim's data sheet: the capsule's load is 1 kΩ, and 1 kΩ more
/// beside 0.1 µF; 10 nF into two 1 MΩ resistors puts the signal on half the supply; and the trimmer sets the gain from 23 to 123. The
/// trimmer beside 100 pF, and the amplifier's gain bandwidth product of 600 kHz, take the high tones: at the highest gain what is above 4.6 kHz.
/// The output reaches within 10 mV of the supplies.
/// </summary>
public sealed class Max4466Microphone(CircuitSimulation simulation, string id, int seed, Node vcc, Node ground, Node output, bool wired, double trimmer)
    : ElectretMicrophone(simulation, id, seed, vcc, ground, output, wired, 2.4, OutputOhms)
{
    public const double LeastFeedbackOhms = 22_000, TrimmerOhms = 100_000;

    private const double OutputOhms = 10, SwingVolts = 0.01, LoadOhms = 1000;

    private double feedbackOhms = LeastFeedbackOhms + TrimmerOhms * trimmer;
    private double bias, input, gained, filtered;

    /// <summary>The amplifier's gain between its corner frequencies.</summary>
    public double Gain => 1 + feedbackOhms / 1000;

    public override double Get(int control) => 2 == control ? (feedbackOhms - LeastFeedbackOhms) / TrimmerOhms : base.Get(control);

    public override void Set(int control, double value)
    {
        if (2 == control) feedbackOhms = LeastFeedbackOhms + TrimmerOhms * value;
        else base.Set(control, value);
    }

    protected override void Reset() => (bias, input, gained, filtered) = (0, 0, 0, 0);

    protected override double Amplify(double amps)
    {
        // The second load resistor's voltage, slowed by its 0.1 µF.
        bias += (amps * LoadOhms - bias) * Follow(1592);
        double volts = amps * LoadOhms + bias;
        input += (volts - input) * Follow(31.8);      // 10 nF and 500 kΩ
        double high = volts - input;
        gained += (high - gained) * Follow(15.9);     // 10 µF and 1 kΩ: no gain for a steady voltage
        double feedbackHertz = 1 / (2 * Math.PI * feedbackOhms * 100e-12), amplifierHertz = 600_000 / Gain;
        double corner = 1 / Math.Sqrt(1 / (feedbackHertz * feedbackHertz) + 1 / (amplifierHertz * amplifierHertz));
        filtered += (high * Gain - gained * (Gain - 1) - filtered) * Follow(corner);
        return Math.Clamp(Supply / 2 + filtered, SwingVolts, Supply - SwingVolts);
    }
}

/// <summary>
/// Adafruit's MAX9814 microphone amplifier, from the board's schematic and Maxim's data sheet, typical values: a gain of 60 dB with GAIN
/// open, 50 dB at GND, and 40 dB at VDD, which its automatic control lowers by up to 20 dB to hold the output to 1.6 V from peak to peak
/// around 1.23 V. It lowers the gain with a time of 1.1 ms (to 90 %), holds it for 30 ms, and raises it 4000 times as slowly with AR open,
/// 500 times at GND, and 2000 times at VDD.
/// </summary>
public sealed class Max9814Microphone : ElectretMicrophone
{
    public const double BiasVolts = 1.23;

    /// <summary>TH's divider, 100 kΩ and 150 kΩ on the 2 V microphone supply, gives 0.8 V: the output's peak.</summary>
    public const double ThresholdVolts = 0.8;

    private const double LoadOhms = 2200, OutputOhms = 50, HighestVolts = 2.45, LowestVolts = 0.003;
    private const double InputHertz = 15.9;     // 0.1 µF into 100 kΩ
    private const double MostReduction = 20, HoldSeconds = 0.03, TriLevelOhms = 200_000;

    /// <summary>1.1 ms to 90 % of the change.</summary>
    private static readonly double AttackSeconds = 0.0011 / Math.Log(10);

    private readonly Node ground, gain, release;
    private double input, reduction, holdUntil;

    public Max9814Microphone(CircuitSimulation simulation, string id, int seed, Node vdd, Node ground, Node output, bool wired, Node gain, Node release)
        : base(simulation, id, seed, vdd, ground, output, wired, 2.7, OutputOhms)
    {
        (this.ground, this.gain, this.release) = (ground, gain, release);
        // Each three-level input rests at half the supply behind 100 kΩ.
        foreach (var node in new[] { gain, release })
        {
            simulation.Network.Add(new Conductance(node, vdd, TriLevelOhms));
            simulation.Network.Add(new Conductance(node, ground, TriLevelOhms));
        }
    }

    /// <summary>The gain in decibels now, with the automatic control's reduction.</summary>
    public double Decibels => Level(gain, 50, 60, 40) - reduction;

    private double Level(Node node, double low, double open, double high) =>
        ((node.Volts - ground.Volts) / Supply) switch { < 0.3 => low, > 0.7 => high, _ => open };

    protected override void Reset() => (input, reduction, holdUntil) = (0, 0, 0);

    protected override double Amplify(double amps)
    {
        double volts = amps * LoadOhms;
        input += (volts - input) * Follow(InputHertz);
        double now = Simulation.Time, signal = (volts - input) * Math.Pow(10, Level(gain, 50, 60, 40) / 20);
        double needed = Math.Min(MostReduction, 20 * Math.Log10(Math.Max(1e-9, Math.Abs(signal)) / ThresholdVolts));
        if (needed >= reduction)
        {
            reduction += (needed - reduction) * (1 - Math.Exp(-StepSeconds / AttackSeconds));
            holdUntil = now + HoldSeconds;
        }
        else if (now > holdUntil || now + HoldSeconds < holdUntil)
        {
            reduction *= Math.Exp(-StepSeconds / (AttackSeconds * Level(release, 500, 4000, 2000)));
        }
        return Math.Clamp(BiasVolts + signal * Math.Pow(10, -reduction / 20), LowestVolts, Math.Min(HighestVolts, Supply));
    }
}

/// <summary>
/// A microphone with a digital output: full scale is a sine of 120 dB (94 dB is 26 dB below it). Its data line is driven as the clock
/// changes, so whoever reads the line at that edge reads what was there before.
/// </summary>
public abstract class DigitalMicrophone : Microphone
{
    private const double LeastVolts = 1.62, OutputOhms = 100, SelectPullDownOhms = 10_000;

    /// <summary>The level for 1 Pa: 94 dB is a sine of 1 Pa, root mean square.</summary>
    protected static readonly double LevelPerPascal = Math.Pow(10, -26 / 20.0) / Math.Sqrt(2);

    private readonly Node supply, ground, select, clock;
    private readonly Driver data;
    private readonly double slowestHertz, startSeconds;
    private double lastRise = double.NegativeInfinity, startedAt = double.PositiveInfinity;
    private bool high;

    protected DigitalMicrophone(CircuitSimulation simulation, string id, int seed, Node supply, Node ground, Node select, Node clock, Node data,
        double slowestHertz, double startSeconds) : base(simulation, id, seed)
    {
        (this.supply, this.ground, this.select, this.clock, this.slowestHertz, this.startSeconds) = (supply, ground, select, clock, slowestHertz, startSeconds);
        this.data = simulation.Network.Add(new Driver(data));
        simulation.Network.Add(new Conductance(select, ground, SelectPullDownOhms));
        clock.Changed += _ => Clock();
        supply.Changed += _ =>
        {
            if (Powered) return;
            startedAt = double.PositiveInfinity;
            Release();
        };
    }

    private bool Powered => LeastVolts <= supply.Volts - ground.Volts;

    public override bool On => Powered && Simulation.Time - lastRise < 0.001 && startSeconds <= Simulation.Time - startedAt;

    protected bool SelectHigh => High(select);

    /// <summary>A CMOS input: its switching point is near half the supply.</summary>
    protected bool High(Node node) => (supply.Volts + ground.Volts) / 2 < node.Volts;

    private void Clock()
    {
        bool level = High(clock);
        if (level == high || !Powered) return;
        high = level;
        double now = Simulation.Time;
        if (high)
        {
            double period = now - lastRise;
            lastRise = now;
            // A clock slower than this puts the microphone to sleep; one pause does, too.
            if (0 >= period || period * slowestHertz > 1.001)
            {
                startedAt = now;
                Release();
                return;
            }
        }
        if (startSeconds > now - startedAt) return;
        Edge(high);
    }

    protected abstract void Edge(bool rising);

    protected void Drive(bool level) => data.Drive(level ? supply.Volts : ground.Volts, OutputOhms);

    protected void Release() => data.Release();
}

/// <summary>
/// Adafruit's SPH0645LM4H I2S microphone (Knowles's data sheet, rev. B): 18 bits, the most significant first, a clock after LRCL changes,
/// and zeros to the end of its half of the frame; the left half with SEL low, which the board does, and the right with SEL high. In the other
/// half its data line is open. It wants 64 clocks a frame, and sleeps with a clock under 900 kHz. The data changes at BCLK's rising edge.
/// </summary>
public sealed class I2sMicrophone(CircuitSimulation simulation, string id, int seed, Node supply, Node ground, Node select, Node clock, Node data,
    Node wordSelect) : DigitalMicrophone(simulation, id, seed, supply, ground, select, clock, data, 900_000, 0.05)
{
    private const int DataBits = 18;

    /// <summary>The noise 65 dB under 1 Pa.</summary>
    private const double NoisePascals = 0.00056;

    private bool word, known;
    private int bit, sample;

    protected override void Edge(bool rising)
    {
        if (!rising) return;
        bool now = High(wordSelect);
        if (!known || now != word)
        {
            (word, bit) = (now, 0);
            known = true;
            if (word == SelectHigh)
            {
                double level = (Sound.At(Simulation.Time) + Sound.Noise(NoisePascals)) * LevelPerPascal;
                sample = (int)Math.Round(Math.Clamp(level, -1, 1) * ((1 << (DataBits - 1)) - 1));
            }
        }
        if (word != SelectHigh)
        {
            Release();
            return;
        }
        Drive(DataBits > bit && 0 != (sample >> (DataBits - 1 - bit) & 1));
        ++bit;
    }
}

/// <summary>
/// Adafruit's PDM microphone (ST's MP34DT01-M, data sheet rev. 3): one bit a clock, whose density of ones is the sound pressure, driven
/// while the clock is low with SEL low, and while it is high with SEL high; for the other half its data line is open, for a second
/// microphone. The bits are a second-order sigma-delta modulator's. It sleeps with a clock under 230 kHz.
/// </summary>
/// <param name="alone">Whether no other microphone is on the data line, which then need not be let go in between.</param>
public sealed class PdmMicrophone(CircuitSimulation simulation, string id, int seed, Node supply, Node ground, Node select, Node clock, Node data,
    bool alone) : DigitalMicrophone(simulation, id, seed, supply, ground, select, clock, data, 230_000, 0.01)
{
    /// <summary>The noise 61 dB under 1 Pa.</summary>
    private const double NoisePascals = 0.00089;

    private const double SampleSeconds = 1.0 / IComputerSound.Rate;

    private double level, sampledAt = double.NegativeInfinity, first, second;

    protected override void Edge(bool rising)
    {
        if (rising != SelectHigh)
        {
            if (!alone) Release();
            return;
        }
        double now = Simulation.Time;
        if (now < sampledAt || SampleSeconds <= now - sampledAt)
        {
            level = Math.Clamp((Sound.At(now) + Sound.Noise(NoisePascals)) * LevelPerPascal, -1, 1);
            sampledAt = now;
        }
        double sent = 0 <= second ? 1 : -1;
        first += level - sent;
        second += first - sent;
        // Overdriven, the modulator stays at its limits rather than running away.
        first = Math.Clamp(first, -4, 4);
        second = Math.Clamp(second, -8, 8);
        Drive(0 < sent);
    }
}
