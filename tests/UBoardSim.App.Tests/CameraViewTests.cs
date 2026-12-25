// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using Avalonia.Interactivity;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;
using UBoardSim.Components.Camera;

namespace UBoardSim.App.Tests;

/// <summary>A design's camera and the computer's own, which a stand-in is here.</summary>
public class CameraViewTests
{
    private sealed class Computer : IComputerCameras, IComputerCamera
    {
        public int Opened, Closed;
        public bool Refuses;

        public CameraPicture Picture { get; } = new(2, 2, [.. Enumerable.Repeat((byte)200, 12)]);

        public string? Asked;

        public IReadOnlyList<ComputerDevice> Cameras() => [new("a", "Built-in"), new("b", "On the desk")];

        public IComputerCamera Open(string? id)
        {
            Asked = id;
            if (Refuses) throw new IOException("none here");
            ++Opened;
            return this;
        }

        public CameraPicture? Latest => Picture;

        public void Dispose() => ++Closed;
    }

    private static Project Design() => Project.FromJson("""
        {
          "format": 1,
          "parts": [
            { "id": "vcc", "type": "dc-supply", "x": 70, "y": 4, "params": { "volts": 3.3 } },
            { "id": "cam", "type": "ov5640", "x": 10, "y": 8, "params": { "clock": "int" } }
          ],
          "wires": [{ "from": "vcc.+", "to": "cam.3V", "color": "red" }, { "from": "vcc.-", "to": "cam.GND", "color": "black" }]
        }
        """);

    private static void WithComputer(Action<MainView, Computer> test)
    {
        var computer = new Computer();
        MainView.ComputerCameras = computer;
        try
        {
            Gui.Run(window =>
            {
                window.View.Show(Design(), "camera.ubsim", null);
                test(window.View, computer);
            });
        }
        finally
        {
            MainView.ComputerCameras = null;
        }
    }

    private static CameraPicture? Sees(MainView view)
    {
        for (int i = 0; 40 > i; ++i)
        {
            view.Runner!.Advance(20);
            Thread.Sleep(1); // the camera opens on another thread
        }
        return view.Runner!.Simulation.Cameras[0].Computer;
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Fact(DisplayName = "Camera: a design asks before it sees through the computer's camera, sees nothing without it, and closes it when it stops")]
    public void AsksFirst() => WithComputer((view, computer) =>
    {
        view.Run();
        Gui.Settle();
        Assert.NotNull(view.CameraQuestion);
        Assert.Null(Sees(view));
        Assert.Equal(0, computer.Opened);

        Click(view.CameraQuestion!.Yes);
        Assert.Null(view.CameraQuestion);
        Assert.Same(computer.Picture, Sees(view));
        Assert.Contains("Camera on", view.FindControl<TextBlock>("RunText")!.Text);
        view.Stop();
        for (int i = 0; 100 > i && 0 == computer.Closed; ++i) Thread.Sleep(5);
        Assert.Equal((1, 1), (computer.Opened, computer.Closed));

        // It asks once a session.
        view.Run();
        Assert.Null(view.CameraQuestion);
        Assert.Same(computer.Picture, Sees(view));
        Assert.Null(computer.Asked);
        view.ChooseDevice(DeviceKind.Camera, new ComputerDevice("b", "On the desk"));
        Assert.Same(computer.Picture, Sees(view));
        Assert.Equal(("b", 3), (computer.Asked, computer.Opened));
        view.Stop();
    });

    [Fact(DisplayName = "Camera: refused by the user or by the computer, the design runs on, and a source chosen on the part takes its place")]
    public void Refused() => WithComputer((view, computer) =>
    {
        view.Run();
        Gui.Settle();
        Click(view.CameraQuestion!.No);
        Assert.Null(Sees(view));
        Assert.Equal(0, computer.Opened);
        computer.Refuses = true;
        var part = view.Board.Project.Part("cam");
        view.SetCameraSource(part, "computer");
        Assert.Null(Sees(view));
        view.SetCameraSource(part, "scene");
        Assert.Equal(DrawnScene.Width, view.Runner!.Simulation.Cameras[0].Seen.Width);
        view.Board.Select(part);
        for (int i = 0; 20 > i; ++i) view.Runner!.Advance(20);
        Assert.True(view.Runner!.Simulation.Cameras[0].Streaming);
        Gui.Settle();
        Gui.Screenshot((Window)TopLevel.GetTopLevel(view)!, "camera");
        view.Stop();
    });

    [Fact(DisplayName = "Camera: a JPEG file that the camera's own encoder made is what it sees, close to the original")]
    public void Picture() => WithComputer((view, _) =>
    {
        var scene = DrawnScene.At(5);
        int count = scene.Width * scene.Height;
        byte[] luma = new byte[count], blue = new byte[count], red = new byte[count];
        for (int i = 0; count > i; ++i)
        {
            double r = scene.Rgb[3 * i], g = scene.Rgb[3 * i + 1], b = scene.Rgb[3 * i + 2], y = 0.299 * r + 0.587 * g + 0.114 * b;
            (luma[i], blue[i], red[i]) = ((byte)Math.Round(y), (byte)Math.Clamp(128 + 0.564 * (b - y), 0, 255), (byte)Math.Clamp(128 + 0.713 * (r - y), 0, 255));
        }
        view.SetPicture(view.Board.Project.Part("cam"), "scene.jpg", JpegEncoder.Encode(scene.Width, scene.Height, luma, blue, red, 0.2));
        view.Run();
        Assert.Null(view.CameraQuestion);
        var seen = view.Runner!.Simulation.Cameras[0].Seen;
        Assert.Equal((scene.Width, scene.Height), (seen.Width, seen.Height));
        double difference = scene.Rgb.Zip(seen.Rgb, (a, b) => Math.Abs(a - b)).Average();
        Assert.InRange(difference, 0, 3);
        view.Stop();
        view.SetPicture(view.Board.Project.Part("cam"), "scene.jpg", [1, 2, 3]);
        Assert.Contains(view.FindControl<ListBox>("MessageList")!.Items, message => ((string)message!).Contains("scene.jpg: the file is not a picture"));
    });
}
