// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;
using UBoardSim.Components.Sound;

namespace UBoardSim.App.Tests;

/// <summary>A design's speakers and microphones and the computer's own, which a stand-in is here.</summary>
public class SoundViewTests
{
    private sealed class Computer : IComputerSound, IComputerSpeaker, IComputerMicrophone
    {
        private int sample;

        public int MicrophonesOpened, MicrophonesClosed;
        public bool Refuses;
        public readonly List<float> Played = [];

        /// <summary>The ids asked for, "" for the system's default.</summary>
        public readonly List<string> SpeakersAsked = [], MicrophonesAsked = [];
        public ComputerDevice[] Connected = [new("a", "Built-in"), new("b", "Headset")];

        public IReadOnlyList<ComputerDevice> Speakers() => Connected;

        public IReadOnlyList<ComputerDevice> Microphones() => Connected;

        public IComputerSpeaker OpenSpeaker(string? id)
        {
            SpeakersAsked.Add(id ?? "");
            return this;
        }

        public IComputerMicrophone OpenMicrophone(string? id)
        {
            if (Refuses) throw new IOException("none here");
            ++MicrophonesOpened;
            MicrophonesAsked.Add(id ?? "");
            return this;
        }

        public void Play(ReadOnlySpan<float> samples) => Played.AddRange(samples);

        public double QueuedSeconds => 0.1;

        /// <summary>A second of a 500 Hz tone at half of full scale for each call: more than the design takes.</summary>
        public void Read(List<float> heard)
        {
            for (int i = 0; 1000 > i; ++i) heard.Add((float)(0.5 * Math.Sin(2 * Math.PI * 500 * sample++ / IComputerSound.Rate)));
        }

        public void Dispose() => ++MicrophonesClosed;
    }

    private static Project Design() => Project.FromJson("""
        {
          "format": 1,
          "parts": [
            { "id": "vcc", "type": "dc-supply", "x": 0, "y": 0, "params": { "volts": 3.3 } },
            { "id": "mic", "type": "max4466", "x": 10, "y": 8, "params": { "source": "computer" } },
            { "id": "r1", "type": "resistor", "x": 30, "y": 8, "legs": { "1": { "x": 30, "y": 8 }, "2": { "x": 34, "y": 8 } }, "params": { "ohms": 100000 } }
          ],
          "wires": [
            { "from": "vcc.+", "to": "mic.VCC", "color": "red" }, { "from": "vcc.-", "to": "mic.GND", "color": "black" },
            { "from": "mic.OUT", "to": "r1.1", "color": "green" }, { "from": "r1.2", "to": "vcc.-", "color": "black" }
          ]
        }
        """);

    private static void WithComputer(Action<MainWindow, Computer> test)
    {
        var computer = new Computer();
        MainView.ComputerSound = computer;
        try
        {
            Gui.Run(window => test(window, computer));
        }
        finally
        {
            MainView.ComputerSound = null;
        }
    }

    private static double Hears(MainView view)
    {
        for (int i = 0; 40 > i; ++i)
        {
            view.Runner!.Advance(20);
            Thread.Sleep(1); // the microphone opens on another thread
        }
        return view.Runner!.Simulation.Microphones[0].Sound.Decibels;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact(DisplayName = "Microphone: a design asks before it hears the computer's microphone, hears a quiet room without it, and closes it when it stops")]
    public void AsksFirst() => WithComputer((window, computer) =>
    {
        var view = window.View;
        view.Show(Design(), "mic.ubsim", null);
        view.Run();
        Gui.Settle();
        Assert.NotNull(view.MicrophoneQuestion);
        Assert.Equal(0, computer.MicrophonesOpened);
        Assert.InRange(Hears(view), 37, 43);

        Click(view.MicrophoneQuestion!.Yes);
        Assert.Null(view.MicrophoneQuestion);
        // Half of a full scale of 94 dB.
        Assert.InRange(Hears(view), 86, 90);
        Assert.Equal(1, computer.MicrophonesOpened);
        Assert.Contains("Microphone on", view.FindControl<TextBlock>("RunText")!.Text);
        view.Stop();
        for (int i = 0; 100 > i && 0 == computer.MicrophonesClosed; ++i) Thread.Sleep(5);
        Assert.Equal(1, computer.MicrophonesClosed);

        // It asks once a session.
        view.Run();
        Assert.Null(view.MicrophoneQuestion);
        Assert.InRange(Hears(view), 86, 90);
        view.Stop();
    });

    [Fact(DisplayName = "Microphone: Not now leaves the computer's microphone closed, and its properties change what it hears while the design runs")]
    public void Sources() => WithComputer((window, computer) =>
    {
        var view = window.View;
        view.Show(Design(), "mic.ubsim", null);
        view.Run();
        Gui.Settle();
        Click(view.MicrophoneQuestion!.No);
        Assert.InRange(Hears(view), 37, 43);
        Assert.Equal(0, computer.MicrophonesOpened);

        var part = view.Board.Project.Part("mic");
        view.Board.Select(part);
        Gui.Settle();
        var box = window.GetVisualDescendants().OfType<ComboBox>().First(box => "MicrophoneSource" == box.Name);
        Assert.Equal("This computer's microphone", box.SelectedItem);
        box.SelectedIndex = 1;
        Assert.InRange(Hears(view), 93, 95); // a tone of 94 dB
        view.SetSoundFile(part, "steady.wav", Wav(0));
        Assert.InRange(Hears(view), 37, 43);
        view.SetSoundFile(part, "loud.wav", Wav(16384));
        Assert.InRange(Hears(view), 90, 92); // a square wave of half the scale: 3 dB over a sine of that height
        view.Stop();
        Assert.Contains("\"source\": \"file\"", view.Board.Project.ToJson());

        // Whoever chooses the computer's microphone on the part has allowed it.
        view.SetSource(part, "computer");
        view.Run();
        Assert.Null(view.MicrophoneQuestion);
        Assert.InRange(Hears(view), 86, 90);
        view.Stop();
        computer.Refuses = true;
        view.Run();
        Assert.InRange(Hears(view), 37, 43);
        Assert.Contains(view.FindControl<ListBox>("MessageList")!.Items, message => ((string)message!).Contains("microphone cannot be used: none here"));
        view.Stop();
    });

    [Fact(DisplayName = "Microphone: the one chosen on the part is used at once and next time, an earlier choice when it is not connected, and else the system's")]
    public void Chosen() => WithComputer((window, computer) =>
    {
        var view = window.View;
        view.Show(Design(), "mic.ubsim", null);
        view.SetSource(view.Board.Project.Part("mic"), "computer");
        view.Run();
        Assert.InRange(Hears(view), 86, 90);
        view.Board.Select(view.Board.Project.Part("mic"));
        var box = window.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(box => "MicrophoneDevice" == box.Name);
        for (int i = 0; 200 > i && 3 != box?.ItemCount; ++i)
        {
            Thread.Sleep(5); // listed on another thread
            Gui.Settle();
            box = window.GetVisualDescendants().OfType<ComboBox>().FirstOrDefault(box => "MicrophoneDevice" == box.Name);
        }
        Assert.Equal(["System default", "Built-in", "Headset"], box!.Items.Cast<ComputerDevice>().Select(device => device.Name));
        Assert.Equal(0, box.SelectedIndex);
        Gui.Screenshot(window, "microphone-choice");
        box.SelectedIndex = 1;
        Assert.InRange(Hears(view), 86, 90);
        box.SelectedIndex = 2;
        Assert.InRange(Hears(view), 86, 90);
        Assert.Equal(["", "a", "b"], computer.MicrophonesAsked);
        view.Stop();
        Assert.DoesNotContain("Headset", view.Board.Project.ToJson());

        void RunsWith(string id, params ComputerDevice[] connected)
        {
            computer.Connected = connected;
            view.Run();
            Hears(view);
            Gui.Settle();
            Assert.Equal(id, computer.MicrophonesAsked[^1]);
            view.Stop();
        }
        RunsWith("b", new("b", "Headset"), new("a", "Built-in"));
        RunsWith("a", new ComputerDevice("a", "Built-in"));
        Assert.Contains(view.FindControl<ListBox>("MessageList")!.Items, message => ((string)message!).Contains("Headset is not connected, so uBoardSim uses Built-in"));
        RunsWith("", new ComputerDevice("c", "Another"));
        view.ChooseDevice(DeviceKind.Microphone, DeviceChoices.SystemDefault);
        RunsWith("", new("b", "Headset"), new("a", "Built-in"));
    });

    [Fact(DisplayName = "Speaker, amplifiers, and microphones are drawn, and each one's properties build")]
    public void Drawn() => WithComputer((window, computer) =>
    {
        var project = Design();
        int x = 0;
        foreach (string type in new[] { "speaker", "pam8302", "max98357", "max9814", "sph0645", "mp34dt01" })
        {
            project.Parts.Add(new PartInstance { Id = type, Type = type, X = x, Y = 24 });
            x += 14;
        }
        var view = window.View;
        view.Show(project, "sound.ubsim", null);
        foreach (var part in project.Parts)
        {
            view.Board.Select(part);
            Gui.Settle();
        }
        view.Run();
        view.Runner!.Advance(300);
        Gui.Settle();
        Gui.Screenshot(window, "sound-question");
        Click(view.MicrophoneQuestion!.Yes);
        Hears(view);
        Gui.Settle();
        Gui.Screenshot(window, "sound-parts");
        view.Stop();
    });

    /// <summary>A square wave of 500 Hz, 16 bits at 8 kHz.</summary>
    private static byte[] Wav(short height)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        const int Rate = 8000, Bytes = 2 * Rate / 10;
        writer.Write("RIFF"u8);
        writer.Write(36 + Bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(2 * Rate);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(Bytes);
        for (int i = 0; Rate / 10 > i; ++i) writer.Write((short)(0 == (i / 8 & 1) ? height : -height));
        return bytes.ToArray();
    }

    [Fact(DisplayName = "Buzzer: the computer's speakers play it unless its box is unticked")]
    public void BuzzerPlays() => WithComputer((window, computer) =>
    {
        var view = window.View;
        view.Show(Project.FromJson("""
            {
              "format": 1,
              "parts": [
                { "id": "vcc", "type": "dc-supply", "x": 0, "y": 0, "params": { "volts": 5 } },
                { "id": "clk", "type": "clock-generator", "x": 10, "y": 8, "params": { "frequency": 1000 } },
                { "id": "bz", "type": "buzzer", "x": 20, "y": 8 }
              ],
              "wires": [
                { "from": "clk.CLK", "to": "bz.2", "color": "green" }, { "from": "clk.GND", "to": "bz.1", "color": "black" },
                { "from": "vcc.-", "to": "clk.GND", "color": "black" }
              ]
            }
            """), "buzzer.ubsim", null);
        view.Run();
        void Play()
        {
            for (int i = 0; 50 > i; ++i)
            {
                view.Runner!.Advance(20);
                Thread.Sleep(1);
            }
        }
        Play();
        Assert.Contains(computer.Played, sample => 0.1 < sample);
        view.ChooseDevice(DeviceKind.Speakers, computer.Connected[1]);
        Play();
        Assert.Equal(["", "b"], computer.SpeakersAsked);
        view.Runner!.Simulation.Part<BuzzerState>("bz").Set(0, 0);
        Play();
        computer.Played.Clear();
        Play();
        Assert.DoesNotContain(computer.Played, sample => 0.01 < sample);
        view.Stop();
    });
}
