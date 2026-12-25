// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components.Camera;
using UBoardSim.Components.Sound;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Tests;

/// <summary>The examples with sound and a camera in File > Examples, run with the programs that ship with them.</summary>
public class MediaExampleTests
{
    /// <summary>An example on the bench, with what its Feather has printed.</summary>
    private sealed class Bench
    {
        public required CircuitSimulation Simulation { get; init; }

        public StringBuilder Said { get; } = new();

        public FeatherEsp32S3Tft Board => (FeatherEsp32S3Tft)Simulation.Feathers["feather"].Board;

        public void Until(string text, double seconds)
        {
            for (double t = 0; seconds > t && !Said.ToString().Contains(text) && !Said.ToString().Contains("Traceback"); t += 0.02) Simulation.RunMilliseconds(20);
            Assert.True(Said.ToString().Contains(text), $"No \"{text}\": {Said}");
        }
    }

    private static Bench Start(string name, string part, params (string Name, object Value)[] settings)
    {
        string? rom = CircuitPythonFirmware.RomPath, image = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != rom && File.Exists(rom), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != image && File.Exists(image), "CircuitPython for the board is not available.");
        string projects = Path.Combine(AppContext.BaseDirectory, "Projects");
        var project = Project.FromJson(File.ReadAllText(Path.Combine(projects, name + ".ubsim")));
        project.Parts.Single(one => "feather" == one.Id).Program = Path.Combine(projects, name, "code.py");
        var changed = project.Parts.Single(one => part == one.Id);
        changed.Params ??= [];
        foreach (var (setting, value) in settings) changed.Params[setting] = value is string text ? Project.Value(text) : Project.Value((double)value);
        var bench = new Bench
        {
            Simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: file => File.ReadAllBytes(FirmwareStore.Esp32S3Rom == file ? rom! : image!)),
        };
        Assert.Empty(bench.Simulation.Warnings);
        bench.Simulation.Feathers["feather"].SerialReceived += text => bench.Said.Append(text);
        return bench;
    }

    [Fact(DisplayName = "Sound example: its program plays the first notes of its tune on the speaker, then records a tone, shows its loudness as a number and a bar, and plays it back")]
    public void Sound()
    {
        var bench = Start("feather-sound", "mic", ("source", "tone"), ("tone", 1000.0), ("loudness", 90.0));
        bench.Simulation.PowerOn();
        var speaker = bench.Simulation.Part<SpeakerState>("speaker");
        for (int i = 0; 15000 > i && 0.02 > speaker.Amplitude; ++i) bench.Simulation.RunMilliseconds(1);
        // The first two notes are E, the third F, 0.3 s apart.
        speaker.Sound.Take();
        bench.Simulation.RunMilliseconds(200);
        float[] note = speaker.Sound.Take();
        double first = SoundTests.Amplitude(note, 659);
        Assert.InRange(first, 0.02, 1);
        Assert.InRange(SoundTests.Amplitude(note, 698), 0, first / 4);
        bench.Simulation.RunMilliseconds(420);
        speaker.Sound.Take();
        bench.Simulation.RunMilliseconds(150);
        note = speaker.Sound.Take();
        double third = SoundTests.Amplitude(note, 698);
        Assert.InRange(third, 0.5 * first, 2 * first);
        Assert.InRange(SoundTests.Amplitude(note, 659), 0, third / 3);

        bench.Until("Speak now", 12);
        speaker.Sound.Take();
        bench.Simulation.RunMilliseconds(2500);
        Assert.InRange(speaker.Amplitude, 0, 0.001); // it does not play while it records
        bench.Until("Heard ", 4);
        bench.Simulation.RunMilliseconds(300);
        TestContext.Current.TestOutputHelper?.WriteLine(bench.Said.ToString());
        double decibels = double.Parse(Regex.Match(bench.Said.ToString(), @"Heard (\d+) dB").Groups[1].Value, CultureInfo.InvariantCulture);
        Assert.InRange(decibels, 88, 91);
        // The bar is green up to its share of 40 to 110 dB, and dark after that.
        int green = Enumerable.Range(0, FeatherEsp32S3Tft.ScreenWidth).Count(x => 0x80 < (bench.Board.GetScreenPixel(x, 95) >> 8 & 0xFF));
        Assert.InRange(green, 220 * (decibels - 40) / 70 - 6, 220 * (decibels - 40) / 70 + 10);
        for (int i = 0; 3000 > i && 0.02 > speaker.Amplitude; ++i) bench.Simulation.RunMilliseconds(1);
        speaker.Sound.Take();
        bench.Simulation.RunMilliseconds(100);
        note = speaker.Sound.Take();
        double back = SoundTests.Amplitude(note, 1000);
        TestContext.Current.TestOutputHelper?.WriteLine($"played back {back}, tune {first}");
        Assert.InRange(back, 2.5 * first, 3.5 * first); // made louder, as a quiet recording is
        Assert.InRange(SoundTests.Amplitude(note, 1500), 0, back / 20);
        // And again.
        bench.Said.Clear();
        bench.Until("Speak now", 6);
        bench.Until("Heard ", 5);
    }

    [Fact(DisplayName = "Camera example: its program shows what the camera sees on the Feather's screen, the right way around and in its colors, and follows a change")]
    public void Camera()
    {
        // Red at the left and blue at the right.
        static CameraPicture Halves(int left, int right)
        {
            byte[] rgb = new byte[3 * 64 * 48];
            for (int i = 0; 64 * 48 > i; ++i) rgb[3 * i + (32 > i % 64 ? left : right)] = 230;
            return new CameraPicture(64, 48, rgb);
        }
        var bench = Start("feather-camera", "camera", (CameraModule.SourceParam, "file"));
        bench.Simulation.Cameras[0].File = Halves(0, 2);
        bench.Simulation.PowerOn();
        bench.Until("pictures a second", 25);
        TestContext.Current.TestOutputHelper?.WriteLine(bench.Said.ToString());
        Assert.Contains("Found the OV5640", bench.Said.ToString());
        void Shows(int left, int right)
        {
            foreach (var (x, main) in new[] { (30, left), (100, left), (140, right), (210, right) })
            {
                foreach (int y in new[] { 3, 67, 131 })
                {
                    int pixel = bench.Board.GetScreenPixel(x, y);
                    for (int channel = 0; 3 > channel; ++channel)
                    {
                        Assert.InRange(pixel >> (16 - 8 * channel) & 0xFF, channel == main ? 0xC0 : 0, channel == main ? 0xFF : 0x20);
                    }
                }
            }
        }
        Shows(0, 2);
        bench.Simulation.Cameras[0].File = Halves(1, 0);
        bench.Simulation.RunMilliseconds(600);
        Shows(1, 0);
        Assert.DoesNotContain("No picture", bench.Said.ToString());
    }
}
