// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using Avalonia.Platform.Storage;
using UBoardSim.App.Drawing;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components.Sound;

namespace UBoardSim.App;

/// <summary>A design's speakers and buzzers on the computer's own speakers, and its microphones on the computer's own.</summary>
public partial class MainView
{
    /// <summary>This computer's sound, which the desktop and browser programs provide where they can; null where there is none.</summary>
    public static IComputerSound? ComputerSound { get; set; }

    private SpeakerFeed? speakers;

    /// <summary>Plays what the design's parts sounded since the last call, together, and hears what the computer's microphone did.</summary>
    private void PlaySound(CircuitSimulation simulation)
    {
        Listen(simulation);
        if (null == ComputerSound || 0 == simulation.SoundingParts.Count) return;
        speakers ??= new SpeakerFeed(OpenSpeaker);
        bool worked = null == speakers.Problem;
        float[] mixed = [];
        foreach (var part in simulation.SoundingParts)
        {
            float[] samples = part.Sound.Take();
            if (mixed.Length < samples.Length) Array.Resize(ref mixed, samples.Length);
            if (!part.Audible) continue;
            for (int i = 0; samples.Length > i; ++i) mixed[i] += samples[i];
        }
        speakers.Add(mixed);
        if (worked && null != speakers.Problem) Message($"This computer's speakers cannot be used: {speakers.Problem}");
    }

    private void StopSound()
    {
        speakers?.Dispose();
        speakers = null;
        CloseMicrophone();
        if (null != microphoneQuestion) WindowOverlay.Close(microphoneQuestion);
        microphoneQuestion = null;
    }

    /// <summary>Whether the user lets designs hear this computer's microphone; null before the user was asked. It is not saved, so that
    /// opening a design never opens the microphone.</summary>
    private bool? microphoneAllowed;

    private QuestionPanel? microphoneQuestion;
    private Task<IComputerMicrophone>? microphone;
    private ComputerEar? ear;
    private readonly List<float> heard = [];

    /// <summary>The question whether a design may hear the computer's microphone, while it is shown.</summary>
    public QuestionPanel? MicrophoneQuestion => microphoneQuestion;

    /// <summary>The sound files of the microphones, by part id.</summary>
    private readonly Dictionary<string, SoundFile> soundFiles = [];

    /// <summary>What the status line says while the computer's microphone is open.</summary>
    private string MicrophoneText => true == microphone?.IsCompletedSuccessfully ? "   Microphone on" : "";

    private static bool HearsComputer(CircuitSimulation simulation) =>
        simulation.Microphones.Any(part => SoundSource.Computer == part.Sound.Source);

    /// <summary>Gives the microphones their sound files, and opens the computer's microphone if one of them hears it and the user lets it.
    /// </summary>
    private void StartMicrophones(CircuitSimulation simulation)
    {
        foreach (var part in simulation.Microphones)
        {
            if (SoundSource.File == part.Sound.Source) part.Sound.File = SoundFileOf(Canvas.Project.Part(part.Id));
        }
        if (!HearsComputer(simulation))
        {
            CloseMicrophone();
            return;
        }
        if (null != microphone || false == microphoneAllowed || null != microphoneQuestion) return;
        if (null == ComputerSound)
        {
            Message("uBoardSim cannot use a microphone on this system, so the design's microphones hear a quiet room.");
            return;
        }
        if (null == microphoneAllowed)
        {
            microphoneQuestion = QuestionPanel.Ask(this, "Use this computer's microphone?",
                "A microphone in this design is set to hear what this computer's microphone hears. The sound goes to the design's program and " +
                "is not kept anywhere else. To use a tone or a sound file instead, click the part.", "Use the microphone", "Not now", answer =>
                {
                    microphoneQuestion = null;
                    microphoneAllowed = answer;
                    if (runner?.Simulation is not { } running) return;
                    StartMicrophones(running);
                    StartCameras(running);
                });
            return;
        }
        ear = new ComputerEar();
        microphone = OperatingSystem.IsBrowser() ? OpenHere(OpenMicrophone) : Task.Run(OpenMicrophone);
        foreach (var part in simulation.Microphones) part.Sound.Ear = ear;
    }

    /// <summary>Opens a device on this thread: the browser has no other.</summary>
    private static Task<T> OpenHere<T>(Func<T> open)
    {
        try
        {
            return Task.FromResult(open());
        }
        catch (IOException problem)
        {
            return Task.FromException<T>(problem);
        }
    }

    private void Listen(CircuitSimulation simulation)
    {
        if (null == microphone || !microphone.IsCompleted) return;
        if (microphone.IsFaulted)
        {
            Message($"This computer's microphone cannot be used: {microphone.Exception.InnerException?.Message}");
            CloseMicrophone();
            microphoneAllowed = false;
            return;
        }
        heard.Clear();
        try
        {
            microphone.Result.Read(heard);
        }
        catch (IOException problem)
        {
            Message($"This computer's microphone cannot be used: {problem.Message}");
            CloseMicrophone();
            microphoneAllowed = false;
            return;
        }
        ear!.Add(heard);
    }

    private void CloseMicrophone()
    {
        microphone?.ContinueWith(opened => opened.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion);
        microphone = null;
        ear = null;
        foreach (var part in runner?.Simulation.Microphones ?? []) part.Sound.Ear = null;
    }

    private SoundFile? SoundFileOf(PartInstance part)
    {
        if (soundFiles.TryGetValue(part.Id, out var loaded)) return loaded;
        string name = PartArt.Text(part, Microphone.FileParam, "");
        if (0 == name.Length)
        {
            Message($"{part.Id}: no sound file is chosen, so it hears a quiet room.");
            return null;
        }
        string path = Path.Combine(Path.GetDirectoryName(projectFile?.TryGetLocalPath() ?? "") ?? "", CircuitSimulation.PortablePath(name));
        try
        {
            return soundFiles[part.Id] = SoundFile.FromWav(File.ReadAllBytes(path));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or FormatException)
        {
            Message($"{part.Id}: the sound file {name} cannot be used: {problem.Message}");
            return null;
        }
    }

    /// <summary>Has a microphone hear a WAV file.</summary>
    /// <param name="path">Where the file is on this computer, or its name.</param>
    public void SetSoundFile(PartInstance part, string path, byte[] bytes)
    {
        try
        {
            soundFiles[part.Id] = SoundFile.FromWav(bytes);
        }
        catch (FormatException problem)
        {
            Message($"{Path.GetFileName(path)}: {problem.Message}");
            return;
        }
        SetTextParam(part, Microphone.FileParam, path.Replace('\\', '/'));
        SetSource(part, "file");
    }

    /// <summary>Chooses what a microphone hears, at any time. Whoever chooses the computer's microphone allows its use.</summary>
    public void SetSource(PartInstance part, string source)
    {
        SetTextParam(part, Microphone.SourceParam, source);
        if ("computer" == source) microphoneAllowed = true;
        if (runner?.Simulation is not { } simulation || simulation.Microphones.FirstOrDefault(other => part.Id == other.Id) is not { } heardBy) return;
        heardBy.Sound.Source = Microphone.Source(source);
        StartMicrophones(simulation);
    }

    /// <summary>Keeps a text setting in the project: an edit while editing, and without an undo step while the design runs.</summary>
    private void SetTextParam(PartInstance part, string name, string value)
    {
        if (null == runner)
        {
            SetParam(part, name, Project.Value(value));
            return;
        }
        part.Params ??= [];
        part.Params[name] = Project.Value(value);
        unsaved = true;
    }

    private static readonly (string Name, string Label)[] Sources =
        [("computer", "This computer's microphone"), ("tone", "A tone"), ("file", "A sound file (WAV)"), ("quiet", "A quiet room")];

    private void SourceField(PartInstance part)
    {
        string source = PartArt.Text(part, Microphone.SourceParam, "computer");
        var box = new ComboBox
        {
            Name = "MicrophoneSource", ItemsSource = Sources.Select(choice => choice.Label).ToArray(), MinWidth = 180,
            SelectedIndex = Math.Max(0, Array.FindIndex(Sources, choice => source == choice.Name)),
        };
        var file = new Button { Content = "Choose a sound file...", IsVisible = "file" == source };
        string name = PartArt.Text(part, Microphone.FileParam, "");
        var fileName = new TextBlock { Text = Path.GetFileName(name), IsVisible = "file" == source && 0 < name.Length };
        var device = DeviceBox(DeviceKind.Microphone);
        device.IsVisible = "computer" == source && null != ComputerSound;
        box.SelectionChanged += (_, _) =>
        {
            if (0 > box.SelectedIndex) return;
            string chosen = Sources[box.SelectedIndex].Name;
            file.IsVisible = fileName.IsVisible = "file" == chosen;
            device.IsVisible = "computer" == chosen && null != ComputerSound;
            SetSource(part, chosen);
        };
        file.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = $"What {part.Id} hears", FileTypeFilter = [new FilePickerFileType("WAV sound") { Patterns = ["*.wav"] }],
            });
            if (0 == files.Count) return;
            await using var stream = await files[0].OpenReadAsync();
            using var bytes = new MemoryStream();
            await stream.CopyToAsync(bytes);
            SetSoundFile(part, files[0].TryGetLocalPath() ?? files[0].Name, bytes.ToArray());
            fileName.Text = files[0].Name;
            fileName.IsVisible = true;
        };
        Field("What it hears", box);
        PropertiesPanel.Children.Add(device);
        PropertiesPanel.Children.Add(fileName);
        PropertiesPanel.Children.Add(file);
    }
}
