// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components.Sound;
using static UBoardSim.Tests.SoundTests;

namespace UBoardSim.Tests;

/// <summary>The microphones on a bench supply and on a Feather's pins, and the sounds they can hear.</summary>
public class MicrophoneTests
{
    private static JsonParam Tone(double hertz, double decibels, params (string, double)[] more) => new("tone", [("tone", hertz), ("loudness", decibels), .. more]);

    private sealed record JsonParam(string Source, (string Name, double Value)[] Settings);

    private static PartInstance Part(string id, string type, JsonParam? hears = null, params (string Name, double Value)[] settings)
    {
        var part = new PartInstance { Id = id, Type = type, Params = (hears?.Settings ?? settings).ToDictionary(setting => setting.Name, setting => Project.Value(setting.Value)) };
        if (null != hears) part.Params["source"] = Project.Value(hears.Source);
        return part;
    }

    private static Project Design(PartInstance[] parts, (string From, string To)[] wires)
    {
        var project = new Project();
        foreach (var part in parts)
        {
            part.X = 100 * project.Parts.Count;
            project.Parts.Add(part);
        }
        foreach (var (from, to) in wires) project.Wires.Add(new Wire { From = from, To = to });
        return project;
    }

    /// <summary>The amplitude of 1 kHz at an analog microphone's output, and the output's resting voltage.</summary>
    private static (double Amplitude, double RestVolts) Output(PartInstance microphone, string supply, double milliseconds, params (string From, string To)[] wires)
    {
        var simulation = new CircuitSimulation(Design([Part("vcc", "dc-supply", null, ("volts", 3.3)), microphone, Part("load", "resistor", null, ("ohms", 1e6))],
            [("vcc.+", "mic." + supply), ("vcc.-", "mic.GND"), ("mic.OUT", "load.1"), ("load.2", "vcc.-"), .. wires]), PartLibrary.Builtin());
        var output = simulation.NodeOf(PinRef.Parse("mic.OUT"));
        var recorder = new SoundRecorder(() => simulation.Time);
        output.Changed += _ => recorder.Level = output.Volts;
        simulation.PowerOn();
        simulation.RunMilliseconds(milliseconds);
        recorder.Take();
        double sum = 0;
        for (int i = 0; 100 > i; ++i)
        {
            simulation.RunMilliseconds(1.01);
            sum += output.Volts;
        }
        return (Amplitude(recorder.Take(), 1000), sum / 100);
    }

    [Fact(DisplayName = "MAX4466 microphone: rests at half the supply, and amplifies a tone as its capsule, its load, and its trimmer make it")]
    public void Max4466()
    {
        // 74 dB is 0.1 Pa: 0.41 uA peak from the capsule into 1.78 kohm at 1 kHz.
        double Expected(double gain) => Math.Sqrt(2) * 20e-6 * Math.Pow(10, 74 / 20.0) * 6.31e-3 / 2200 * 1775 * gain;
        var (half, rest) = Output(Part("mic", "max4466", Tone(1000, 74, ("gain", 0.5))), "VCC", 200);
        Assert.Equal(1.65, rest, 0.02);
        Assert.Equal(Expected(73), half, 0.05 * Expected(73));
        var (full, _) = Output(Part("mic", "max4466", Tone(1000, 74, ("gain", 1.0))), "VCC", 200);
        Assert.Equal(Expected(123), full, 0.05 * Expected(123));
    }

    [Fact(DisplayName = "MAX9814 microphone: 60, 50, or 40 dB by GAIN, and a loud tone is held to 1.6 V from peak to peak around 1.23 V")]
    public void Max9814()
    {
        double Expected(double decibels) => Math.Sqrt(2) * 20e-6 * Math.Pow(10, 60 / 20.0) * 6.31e-3 * Math.Pow(10, decibels / 20);
        var (open, rest) = Output(Part("mic", "max9814", Tone(1000, 60)), "VDD", 200);
        Assert.Equal(1.23, rest, 0.02);
        Assert.Equal(Expected(60), open, 0.05 * Expected(60));
        Assert.Equal(Expected(50), Output(Part("mic", "max9814", Tone(1000, 60)), "VDD", 200, ("mic.GAIN", "vcc.-")).Amplitude, 0.05 * Expected(50));
        Assert.Equal(Expected(40), Output(Part("mic", "max9814", Tone(1000, 60)), "VDD", 200, ("mic.GAIN", "vcc.+")).Amplitude, 0.05 * Expected(40));
        Assert.Equal(0.8, Output(Part("mic", "max9814", Tone(1000, 90)), "VDD", 300).Amplitude, 0.06);
    }

    [Fact(DisplayName = "PDM microphone: CircuitPython's audiobusio.PDMIn on a Feather records a tone at its loudness, and a second microphone as the other channel stays out of it")]
    public void PdmOnFeather()
    {
        var project = Design([Part("mic", "mp34dt01", Tone(1000, 100)), Part("other", "mp34dt01", Tone(3000, 110))],
            [("feather.3V", "mic.3V"), ("feather.GND", "mic.GND"), ("feather.D9", "mic.CLK"), ("feather.D10", "mic.DAT"),
                ("feather.3V", "other.3V"), ("feather.GND", "other.GND"), ("feather.D9", "other.CLK"), ("feather.D10", "other.DAT"), ("feather.3V", "other.SEL")]);
        string printed = Run(project, """
            import array, math, audiobusio, board, time
            mic = audiobusio.PDMIn(board.D9, board.D10, sample_rate=16000, bit_depth=16)
            samples = array.array("H", [0] * 1600)
            time.sleep(1.5)
            mic.record(samples, len(samples))
            mic.record(samples, len(samples))
            # The ESP32-S3's CircuitPython puts signed samples in the array.
            values = [v - 65536 if v > 32767 else v for v in samples]
            mean = sum(values) / len(values)
            def level(hertz):
                s = c = 0
                for i, v in enumerate(values):
                    s += (v - mean) * math.sin(2 * math.pi * hertz * i / 16000)
                    c += (v - mean) * math.cos(2 * math.pi * hertz * i / 16000)
                return 2 * math.sqrt(s * s + c * c) / len(values)
            print("levels", level(1000), level(3000), "end")
            time.sleep(100)
            """, "end");
        var words = printed[printed.IndexOf("levels", StringComparison.Ordinal)..].Split(' ');
        double tone = double.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture), other = double.Parse(words[2], System.Globalization.CultureInfo.InvariantCulture);
        TestContext.Current.TestOutputHelper?.WriteLine(printed);
        // 100 dB is 20 dB under full scale, for which the receiver gives 30935.
        Assert.Equal(3093, tone, 150.0);
        Assert.InRange(other, 0, 0.02 * tone);
    }

    [Fact(DisplayName = "I2S microphone: CircuitPython's audioi2sin.I2SIn on a Feather records a tone at its loudness as 18-bit samples")]
    public void I2sOnFeather()
    {
        var project = Design([Part("mic", "sph0645", Tone(1000, 100))],
            [("feather.3V", "mic.3V"), ("feather.GND", "mic.GND"), ("feather.D9", "mic.BCLK"), ("feather.D10", "mic.LRCL"), ("feather.D11", "mic.DOUT")]);
        string printed = Run(project, """
            import array, math, audioi2sin, board, time
            mic = audioi2sin.I2SIn(board.D9, board.D10, board.D11, sample_rate=16000, bit_depth=32)
            samples = array.array("i", [0] * 1600)
            time.sleep(1.5)
            mic.record(samples, len(samples))
            mic.record(samples, len(samples))
            mean = sum(samples) / len(samples)
            s = c = low = 0
            for i, v in enumerate(samples):
                low |= v & 0x3FFF
                s += (v - mean) * math.sin(2 * math.pi * 1000 * i / 16000)
                c += (v - mean) * math.cos(2 * math.pi * 1000 * i / 16000)
            print("rate", mic.sample_rate, "low bits", low)
            print("level", 2 * math.sqrt(s * s + c * c) / len(samples) / 2147483648, "end")
            time.sleep(100)
            """, "end");
        TestContext.Current.TestOutputHelper?.WriteLine(printed);
        double level = double.Parse(printed[printed.IndexOf("level", StringComparison.Ordinal)..].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains("low bits 0", printed);
        // 100 dB is 20 dB under full scale.
        Assert.Equal(0.1, level, 0.01);
    }

    /// <summary>Runs CircuitPython on a Feather until its program prints <paramref name="until"/>.</summary>
    private static string Run(Project project, string code, string until)
    {
        var simulation = OnFeather(project, code);
        var said = new StringBuilder();
        simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
        simulation.PowerOn();
        for (int i = 0; 300 > i && !said.ToString().Contains(until) && !said.ToString().Contains("Error"); ++i) simulation.RunMilliseconds(50);
        Assert.True(said.ToString().Contains(until), said.ToString());
        return said.ToString();
    }

    [Fact(DisplayName = "Sound file: WAV samples of 8, 16, 24, and 32 bits and floating point, stereo mixed, repeating; anything else is refused")]
    public void Wav()
    {
        static byte[] File(int format, int bits, int channels, params byte[] data)
        {
            using var bytes = new MemoryStream();
            using var writer = new BinaryWriter(bytes);
            writer.Write("RIFF"u8);
            writer.Write(36 + data.Length);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)format);
            writer.Write((short)channels);
            writer.Write(1000);
            writer.Write(1000 * channels * bits / 8);
            writer.Write((short)(channels * bits / 8));
            writer.Write((short)bits);
            writer.Write("data"u8);
            writer.Write(data.Length);
            writer.Write(data);
            return bytes.ToArray();
        }
        void Halves(SoundFile sound)
        {
            Assert.Equal(1000, sound.Rate);
            Assert.Equal(0.002, sound.Seconds, 1e-9);
            Assert.Equal(0.5, sound.At(0), 1e-6);
            Assert.Equal(0, sound.At(0.0005), 1e-6);
            Assert.Equal(-0.5, sound.At(0.001), 1e-6);
            Assert.Equal(0.5, sound.At(0.002), 1e-6);
        }
        Halves(SoundFile.FromWav(File(1, 8, 1, 192, 64)));
        Halves(SoundFile.FromWav(File(1, 16, 1, 0, 0x40, 0, 0xC0)));
        Halves(SoundFile.FromWav(File(1, 16, 2, 0, 0x40, 0, 0x40, 0, 0x80, 0, 0)));
        Halves(SoundFile.FromWav(File(1, 24, 1, 0, 0, 0x40, 0, 0, 0xC0)));
        Halves(SoundFile.FromWav(File(1, 32, 1, 0, 0, 0, 0x40, 0, 0, 0, 0xC0)));
        Halves(SoundFile.FromWav(File(3, 32, 1, [.. BitConverter.GetBytes(0.5f), .. BitConverter.GetBytes(-0.5f)])));
        Assert.Throws<FormatException>(() => SoundFile.FromWav("ID3 not a WAV file"u8));
        Assert.Throws<FormatException>(() => SoundFile.FromWav(File(1, 16, 1)));
        Assert.Throws<FormatException>(() => SoundFile.FromWav(File(2, 4, 1, 1, 2, 3, 4)));
    }

    [Fact(DisplayName = "The computer's microphone is heard 80 ms late at its pitch, skips to the present when the design falls behind, and gives silence when there is no more")]
    public void Ear()
    {
        var ear = new ComputerEar();
        float next = 0;
        float[] Samples(int count) => [.. Enumerable.Range(0, count).Select(_ => next += 1e-6f)];
        ear.Add(Samples(960));
        Assert.Equal(0, ear.At(1));
        for (int i = 0; 3 > i; ++i) ear.Add(Samples(960));
        Assert.True(ear.Listening);
        double first = ear.At(1);
        Assert.Equal(1e-6, first, 1e-7);
        Assert.Equal(480e-6, ear.At(1.01) - first, 2e-6);
        // Real time goes on for a second while the design runs for 10 ms.
        for (int i = 0; 50 > i; ++i) ear.Add(Samples(960));
        double late = next - ear.At(1.02);
        Assert.InRange(late, 0, (ComputerEar.MostSeconds + 0.03) * 48000 * 1e-6);
        Assert.Equal(0, ear.At(2));
        Assert.False(ear.Listening);
    }
}
