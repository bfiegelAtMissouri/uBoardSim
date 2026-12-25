// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;
using UBoardSim.Components.Sound;

namespace UBoardSim.Tests;

/// <summary>Speakers, buzzers, and amplifiers on a bench supply, and what the computer's speakers are given.</summary>
public class SoundTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>A Feather with CircuitPython running a program, and other parts on its pins.</summary>
    private static CircuitSimulation OnFeather((string Id, string Type, (string Name, double Value)[] Settings)[] parts, string code,
        params (string From, string To)[] wires) => OnFeather(Parts(parts, wires), code);

    internal static CircuitSimulation OnFeather(Project project, string code)
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(File.Exists(image), $"{CircuitPythonFirmware.CircuitPythonVariable} does not name the firmware image.");
        byte[] romBytes = File.ReadAllBytes(rom!), firmware = File.ReadAllBytes(image!);
        string folder = Directory.CreateTempSubdirectory("uboardsim-sound").FullName, program = Path.Combine(folder, "code.py");
        try
        {
            File.WriteAllText(program, code);
            project.Parts.Add(new PartInstance { Id = "feather", Type = UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, X = 0, Y = 100, Program = program });
            return new CircuitSimulation(project, Library,
                espFirmware: file => UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom == file ? romBytes : firmware);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static CircuitSimulation Design((string Id, string Type, (string Name, double Value)[] Settings)[] parts, params (string From, string To)[] wires) =>
        new(Parts(parts, wires), Library);

    private static Project Parts((string Id, string Type, (string Name, double Value)[] Settings)[] parts, (string From, string To)[] wires)
    {
        var project = new Project();
        foreach (var (id, type, settings) in parts)
        {
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = type, X = 100 * project.Parts.Count, Y = 0,
                Params = settings.ToDictionary(setting => setting.Name, setting => Project.Value(setting.Value)),
            });
        }
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = from, To = to });
        return project;
    }

    /// <summary>The amplitude of one frequency in the samples (a Fourier component), over whole periods.</summary>
    internal static double Amplitude(ReadOnlySpan<float> samples, double hertz)
    {
        int count = (int)(Math.Floor(samples.Length * hertz / IComputerSound.Rate) * IComputerSound.Rate / hertz);
        double sine = 0, cosine = 0;
        for (int i = 0; count > i; ++i)
        {
            sine += samples[i] * Math.Sin(2 * Math.PI * hertz * i / IComputerSound.Rate);
            cosine += samples[i] * Math.Cos(2 * Math.PI * hertz * i / IComputerSound.Rate);
        }
        return 2 * Math.Sqrt(sine * sine + cosine * cosine) / count;
    }

    [Fact(DisplayName = "A buzzer's square wave reaches the computer's speakers at its frequency, and a steady level is silent")]
    public void Buzzer()
    {
        var simulation = Design([("vcc", "dc-supply", [("volts", 5)]), ("clk", "clock-generator", [("frequency", 1000)]), ("bz", "buzzer", [])],
            ("clk.CLK", "bz.2"), ("clk.GND", "bz.1"), ("vcc.-", "clk.GND"));
        simulation.PowerOn();
        simulation.RunMilliseconds(200);
        var buzzer = simulation.Part<BuzzerState>("bz");
        Assert.True(buzzer.Audible);
        Assert.Equal(1000, buzzer.Frequency, 1.0);
        float[] samples = buzzer.Sound.Take();
        Assert.InRange(samples.Length, 9598, 9601);
        // A square wave of 0 V and 5 V has a fundamental of 2 / pi of its height; each volt is 0.05.
        Assert.Equal(0.25 * 2 / Math.PI, Amplitude(samples.AsSpan(4800), 1000), 0.01);
        Assert.Equal(0.25 * 2 / Math.PI / 3, Amplitude(samples.AsSpan(4800), 3000), 0.01);
        Assert.InRange(Amplitude(samples.AsSpan(4800), 1500), 0, 0.001);
    }

    [Fact(DisplayName = "PAM8302: 24 dB from A+ and A- to a speaker with the trimmer full up, less with it down, clipping at the supply, and SD off")]
    public void AnalogAmplifier()
    {
        // A 5 V square wave through a divider: about 0.1 V from peak to peak at A+.
        CircuitSimulation Build(double volume, double volts, bool off = false) => Design(
            [("vcc", "dc-supply", [("volts", 5)]), ("clk", "clock-generator", [("frequency", 1000)]), ("amp", "pam8302", [("volume", volume)]),
                ("sp", "speaker", []), ("r1", "resistor", [("ohms", 1000)]), ("r2", "resistor", [("ohms", 1000 * volts / (5 - volts))])],
            [("vcc.+", "amp.VIN"), ("vcc.-", "amp.GND"), ("clk.GND", "vcc.-"), ("clk.CLK", "r1.1"), ("r1.2", "amp.A+"), ("r2.1", "amp.A+"), ("r2.2", "vcc.-"),
                ("amp.A-", "vcc.-"), ("amp.SPK+", "sp.+"), ("amp.SPK-", "sp.-"), .. off ? new[] { ("amp.SD", "vcc.-") } : []]);
        double Volts(CircuitSimulation simulation)
        {
            simulation.PowerOn();
            simulation.RunMilliseconds(300);
            float[] samples = simulation.Part<SpeakerState>("sp").Sound.Take();
            return SpeakerState.FullVolts * Amplitude(samples.AsSpan(samples.Length - 9600), 1000);
        }
        // The amplitude of the fundamental of a square wave of height h is 2 h / pi; the outputs' 0.66 ohms take 8 % of it.
        double full = Volts(Build(1, 0.1));
        Assert.Equal(0.1 * 16 * 2 / Math.PI * 8 / 8.66, full, 0.03);
        Assert.Equal(full / 4, Volts(Build(0.25, 0.1)), 0.03);
        Assert.Equal(2 * 5 * 2 / Math.PI * 8 / 8.66, Volts(Build(1, 2)), 0.1);
        Assert.Equal(0, Volts(Build(1, 0.1, true)), 0.001);
    }

    [Fact(DisplayName = "MAX98357A: a Feather's audiobusio.I2SOut plays a 440 Hz sine on a speaker, both channels mixed at 9 dB, and stops with the clocks")]
    public void FeatherPlaysI2s()
    {
        var simulation = OnFeather([("amp", "max98357", []), ("sp", "speaker", [])], """
            import array, math, audiobusio, audiocore, board, time
            wave = array.array("h", [int(10000 * math.sin(2 * math.pi * i / 32)) for i in range(32)])
            i2s = audiobusio.I2SOut(board.D9, board.D10, board.D11)
            i2s.play(audiocore.RawSample(wave, sample_rate=16000), loop=True)
            time.sleep(0.5)
            i2s.stop()
            time.sleep(10)
            """, ("feather.3V", "amp.VIN"), ("feather.GND", "amp.GND"), ("feather.D9", "amp.BCLK"), ("feather.D10", "amp.LRC"), ("feather.D11", "amp.DIN"),
            ("amp.SPK+", "sp.+"), ("amp.SPK-", "sp.-"));
        simulation.PowerOn();
        var amplifier = simulation.Part<I2sAmplifier>("amp");
        var speaker = simulation.Part<SpeakerState>("sp");
        for (int i = 0; 15000 > i && 0 == amplifier.SampleRate; ++i) simulation.RunMilliseconds(1);
        simulation.RunMilliseconds(100);
        Assert.Equal(16000, amplifier.SampleRate, 200.0);
        Assert.Equal(9, amplifier.Decibels);
        speaker.Sound.Take();
        var wall = System.Diagnostics.Stopwatch.StartNew();
        simulation.RunMilliseconds(200);
        TestContext.Current.TestOutputHelper?.WriteLine($"200 ms of sound took {wall.ElapsedMilliseconds} ms");
        float[] samples = speaker.Sound.Take();
        double volts = SpeakerState.FullVolts * Amplitude(samples, 500);
        Assert.Equal(10000 / 32768.0 * 1.8 * Math.Pow(10, 9 / 20.0) * 8 / 8.6, volts, 0.05);
        // What the steps between samples add is gone.
        Assert.InRange(SpeakerState.FullVolts * Amplitude(samples, 15500), 0, 0.02);
        for (int i = 0; 2000 > i && 0 != amplifier.SampleRate; ++i) simulation.RunMilliseconds(1);
        Assert.Equal(0, amplifier.SampleRate);
        simulation.RunMilliseconds(200);
        Assert.InRange(speaker.Amplitude, 0, 0.001);
    }

    private sealed class Computer : IComputerSound, IComputerSpeaker
    {
        public readonly List<float> Played = [];

        public bool Opened, Closed;

        public double QueuedSeconds { get; set; }

        public IReadOnlyList<ComputerDevice> Speakers() => [];

        public IReadOnlyList<ComputerDevice> Microphones() => [];

        public IComputerSpeaker OpenSpeaker(string? id)
        {
            Opened = true;
            return this;
        }

        public IComputerMicrophone OpenMicrophone(string? id) => throw new IOException("none");

        public void Play(ReadOnlySpan<float> samples)
        {
            Played.AddRange(samples);
            QueuedSeconds += (double)samples.Length / IComputerSound.Rate;
        }

        public void Dispose() => Closed = true;
    }

    [Fact(DisplayName = "The computer's speakers open at the first sound, get a lead of silence, and wait for a new lead after they ran out")]
    public void Feed()
    {
        const int Block = 960;
        var computer = new Computer();
        using var feed = new SpeakerFeed(() => computer.OpenSpeaker(null));
        float[] silence = new float[Block], sound = [.. Enumerable.Repeat(0.5f, Block)];
        for (int i = 0; 20 > i; ++i) feed.Add(silence);
        Assert.False(computer.Opened);
        for (int i = 0; 100 > i && !feed.Playing; ++i)
        {
            feed.Add(sound);
            Thread.Sleep(10); // they open on another thread
        }
        Assert.True(feed.Playing);
        int lead = computer.Played.FindIndex(sample => 0 != sample);
        Assert.InRange(lead, 4800, 5760);
        Assert.InRange(computer.Played.Count, 5760, 5760 + 20 * Block);

        // They ran dry: the next sound waits until there is a lead of it.
        computer.QueuedSeconds = 0;
        computer.Played.Clear();
        for (int i = 0; 5 > i; ++i) feed.Add(sound);
        Assert.Empty(computer.Played);
        feed.Add(sound);
        Assert.Equal(6 * Block, computer.Played.Count);
        // Half a second of silence ends the sound.
        for (int i = 0; 30 > i; ++i) feed.Add(silence);
        Assert.False(feed.Playing);
    }
}
