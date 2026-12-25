// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using UBoardSim.App.Drawing;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components.Camera;

namespace UBoardSim.App;

/// <summary>What a design's cameras see: this computer's camera, a picture file, or a drawn scene.</summary>
public partial class MainView
{
    /// <summary>This computer's cameras, which the desktop and browser programs provide where they can; null where there is none.</summary>
    public static IComputerCameras? ComputerCameras { get; set; }

    /// <summary>A picture file wider than this is made smaller.</summary>
    private const int MostPictureWidth = 1600;

    /// <summary>Whether the user lets designs see through this computer's camera; null before the user was asked. It is not saved, so that
    /// opening a design never opens the camera.</summary>
    private bool? cameraAllowed;

    private QuestionPanel? cameraQuestion;
    private Task<IComputerCamera>? camera;

    /// <summary>The closing of the last run's camera, which the next one waits for: a computer's camera opens once at a time.</summary>
    private Task cameraClosing = Task.CompletedTask;

    /// <summary>The question whether a design may see through the computer's camera, while it is shown.</summary>
    public QuestionPanel? CameraQuestion => cameraQuestion;

    /// <summary>The picture files of the cameras, by part id.</summary>
    private readonly Dictionary<string, CameraPicture> pictureFiles = [];

    /// <summary>What the status line says while the computer's camera is open.</summary>
    private string CameraText => true == camera?.IsCompletedSuccessfully ? "   Camera on" : "";

    /// <summary>Gives the cameras their picture files, and opens the computer's camera if one of them sees through it and the user lets it.
    /// </summary>
    private void StartCameras(CircuitSimulation simulation)
    {
        foreach (var part in simulation.Cameras)
            if (CameraSource.File == part.Source) part.File = PictureOf(Canvas.Project.Part(part.Id));
        if (!simulation.Cameras.Any(part => CameraSource.Computer == part.Source))
        {
            CloseCamera();
            return;
        }
        // One question at a time: the answer about the microphone comes back here.
        if (null != camera || false == cameraAllowed || null != cameraQuestion || null != microphoneQuestion) return;
        if (null == ComputerCameras)
        {
            Message("uBoardSim cannot use a camera on this system, so the design's camera sees nothing. Click the part to have it see a drawn scene or a picture.");
            return;
        }
        if (null == cameraAllowed)
        {
            cameraQuestion = QuestionPanel.Ask(this, "Use this computer's camera?",
                "A camera in this design is set to see what this computer's camera sees. The pictures go to the design's program and " +
                "are not kept anywhere else. To use a drawn scene or a picture instead, click the part.", "Use the camera", "Not now", answer =>
                {
                    cameraQuestion = null;
                    cameraAllowed = answer;
                    if (runner?.Simulation is { } running) StartCameras(running);
                });
            return;
        }
        camera = OperatingSystem.IsBrowser() ? OpenHere(OpenCamera) : OpenAfter(cameraClosing, OpenCamera);
    }

    /// <summary>Shows the design's cameras what the computer's camera sees now.</summary>
    private void Look(CircuitSimulation simulation)
    {
        if (null == camera || !camera.IsCompleted) return;
        try
        {
            if (camera.IsFaulted) throw camera.Exception.InnerException ?? camera.Exception;
            var picture = camera.Result.Latest;
            foreach (var part in simulation.Cameras) part.Computer = CameraSource.Computer == part.Source ? picture : null;
        }
        catch (Exception problem)
        {
            Message($"This computer's camera cannot be used: {problem.Message}");
            CloseCamera();
            cameraAllowed = null; // it may be free, or allowed, at the next run
        }
    }

    private static Task<IComputerCamera> OpenAfter(Task closing, Func<IComputerCamera> open) => Task.Run(async () =>
    {
        await closing.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return open();
    });

    private void CloseCamera()
    {
        if (null != camera)
        {
            cameraClosing = camera.ContinueWith(opened =>
            {
                if (opened.IsCompletedSuccessfully) opened.Result.Dispose();
            }, TaskScheduler.Default);
        }
        camera = null;
        foreach (var part in runner?.Simulation.Cameras ?? []) part.Computer = null;
    }

    private void StopCameras()
    {
        CloseCamera();
        if (null != cameraQuestion) WindowOverlay.Close(cameraQuestion);
        cameraQuestion = null;
    }

    private CameraPicture? PictureOf(PartInstance part)
    {
        if (pictureFiles.TryGetValue(part.Id, out var loaded)) return loaded;
        string name = PartArt.Text(part, CameraModule.FileParam, "");
        if (0 == name.Length)
        {
            Message($"{part.Id}: no picture is chosen, so it sees nothing.");
            return null;
        }
        string path = Path.Combine(Path.GetDirectoryName(projectFile?.TryGetLocalPath() ?? "") ?? "", CircuitSimulation.PortablePath(name));
        try
        {
            return pictureFiles[part.Id] = Decode(File.ReadAllBytes(path));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or FormatException)
        {
            Message($"{part.Id}: the picture {name} cannot be used: {problem.Message}");
            return null;
        }
    }

    /// <summary>A picture file's pixels.</summary>
    /// <exception cref="FormatException">The bytes are not a picture.</exception>
    private static unsafe CameraPicture Decode(byte[] file)
    {
        Bitmap bitmap;
        try
        {
            bitmap = new Bitmap(new MemoryStream(file));
            if (MostPictureWidth < bitmap.PixelSize.Width)
            {
                bitmap.Dispose();
                bitmap = Bitmap.DecodeToWidth(new MemoryStream(file), MostPictureWidth);
            }
        }
        catch (Exception problem) when (problem is ArgumentException or InvalidOperationException or NullReferenceException)
        {
            throw new FormatException("the file is not a picture that uBoardSim can read (PNG or JPEG).", problem);
        }
        using (bitmap)
        {
            var size = bitmap.PixelSize;
            byte[] pixels = new byte[4 * size.Width * size.Height];
            fixed (byte* start = pixels) bitmap.CopyPixels(new PixelRect(size), (nint)start, pixels.Length, 4 * size.Width);
            bool blueFirst = PixelFormat.Rgba8888 != bitmap.Format;
            byte[] rgb = new byte[3 * size.Width * size.Height];
            for (int from = 0, into = 0; pixels.Length > from; from += 4, into += 3)
            {
                (rgb[into], rgb[into + 1], rgb[into + 2]) = blueFirst
                    ? (pixels[from + 2], pixels[from + 1], pixels[from]) : (pixels[from], pixels[from + 1], pixels[from + 2]);
            }
            return new CameraPicture(size.Width, size.Height, rgb);
        }
    }

    /// <summary>Has a camera see a picture file.</summary>
    /// <param name="path">Where the file is on this computer, or its name.</param>
    public void SetPicture(PartInstance part, string path, byte[] bytes)
    {
        try
        {
            pictureFiles[part.Id] = Decode(bytes);
        }
        catch (FormatException problem)
        {
            Message($"{Path.GetFileName(path)}: {problem.Message}");
            return;
        }
        SetTextParam(part, CameraModule.FileParam, path.Replace('\\', '/'));
        SetCameraSource(part, "file");
    }

    /// <summary>Chooses what a camera sees, at any time. Whoever chooses the computer's camera allows its use.</summary>
    public void SetCameraSource(PartInstance part, string source)
    {
        SetTextParam(part, CameraModule.SourceParam, source);
        if ("computer" == source) cameraAllowed = true;
        if (runner?.Simulation is not { } simulation || simulation.Cameras.FirstOrDefault(other => part.Id == other.Id) is not { } seenBy) return;
        seenBy.Source = CameraModule.SourceNamed(source);
        StartCameras(simulation);
    }

    private static readonly (string Name, string Label)[] CameraSources =
        [("computer", "This computer's camera"), ("scene", "A drawn scene"), ("file", "A picture (PNG or JPEG)")];

    private void CameraSourceField(PartInstance part)
    {
        string source = PartArt.Text(part, CameraModule.SourceParam, "computer"), name = PartArt.Text(part, CameraModule.FileParam, "");
        var box = new ComboBox
        {
            Name = "CameraSource", ItemsSource = CameraSources.Select(choice => choice.Label).ToArray(), MinWidth = 180,
            SelectedIndex = Math.Max(0, Array.FindIndex(CameraSources, choice => source == choice.Name)),
        };
        var file = new Button { Content = "Choose a picture...", IsVisible = "file" == source };
        var fileName = new TextBlock { Text = Path.GetFileName(name), IsVisible = "file" == source && 0 < name.Length };
        var device = DeviceBox(DeviceKind.Camera);
        device.IsVisible = "computer" == source && null != ComputerCameras;
        box.SelectionChanged += (_, _) =>
        {
            if (0 > box.SelectedIndex) return;
            string chosen = CameraSources[box.SelectedIndex].Name;
            file.IsVisible = fileName.IsVisible = "file" == chosen;
            device.IsVisible = "computer" == chosen && null != ComputerCameras;
            SetCameraSource(part, chosen);
        };
        file.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"What {part.Id} sees", FileTypeFilter = [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg"] }],
            });
            if (0 == files.Count) return;
            await using var stream = await files[0].OpenReadAsync();
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            SetPicture(part, files[0].TryGetLocalPath() ?? files[0].Name, bytes.ToArray());
            fileName.Text = files[0].Name;
            fileName.IsVisible = true;
        };
        Field("What it sees", box);
        PropertiesPanel.Children.Add(device);
        PropertiesPanel.Children.Add(fileName);
        PropertiesPanel.Children.Add(file);
    }
}
