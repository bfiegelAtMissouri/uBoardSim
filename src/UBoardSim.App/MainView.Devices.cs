// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using UBoardSim.Components;
using UBoardSim.Components.Camera;
using UBoardSim.Components.Sound;

namespace UBoardSim.App;

/// <summary>Which of the computer's microphones, speakers, and cameras a design uses, chosen in a part's properties.</summary>
public partial class MainView
{
    private static IReadOnlyList<ComputerDevice> Connected(DeviceKind kind) => kind switch
    {
        DeviceKind.Microphone => ComputerSound?.Microphones() ?? [],
        DeviceKind.Speakers => ComputerSound?.Speakers() ?? [],
        _ => ComputerCameras?.Cameras() ?? [],
    };

    /// <summary>The id to open a device with; says so when the chosen one is not there. Called on any thread.</summary>
    private string? DeviceId(DeviceKind kind)
    {
        var device = DeviceChoices.Pick(kind, Connected(kind));
        if (DeviceChoices.Chosen(kind) is [var newest, ..] && newest.Id != device.Id)
        {
            string used = DeviceChoices.SystemDefault == device ? "the system's default" : device.Name;
            Dispatcher.UIThread.Post(() => Message($"{newest.Name} is not connected, so uBoardSim uses {used}."));
        }
        return DeviceChoices.SystemDefault == device ? null : device.Id;
    }

    private IComputerSpeaker OpenSpeaker() => ComputerSound!.OpenSpeaker(DeviceId(DeviceKind.Speakers));

    private IComputerMicrophone OpenMicrophone() => ComputerSound!.OpenMicrophone(DeviceId(DeviceKind.Microphone));

    private IComputerCamera OpenCamera() => ComputerCameras!.Open(DeviceId(DeviceKind.Camera));

    /// <summary>Has designs use a device from now on, the running one too.</summary>
    public void ChooseDevice(DeviceKind kind, ComputerDevice device)
    {
        DeviceChoices.Choose(kind, device);
        var simulation = runner?.Simulation;
        switch (kind)
        {
            case DeviceKind.Speakers:
                speakers?.Dispose();
                speakers = null;
                break;
            case DeviceKind.Microphone:
                // Whoever chooses one of the computer's microphones allows its use.
                microphoneAllowed = true;
                CloseMicrophone();
                if (null != simulation) StartMicrophones(simulation);
                break;
            default:
                cameraAllowed = true;
                CloseCamera();
                if (null != simulation) StartCameras(simulation);
                break;
        }
    }

    /// <summary>The box with the computer's devices of a kind. It lists them when it is made and whenever it opens.</summary>
    private Control DeviceBox(DeviceKind kind)
    {
        var box = new ComboBox { Name = $"{kind}Device", MinWidth = 180, MaxWidth = 260 };
        bool filling = false;
        void Fill(IReadOnlyList<ComputerDevice> connected)
        {
            ComputerDevice[] devices = [DeviceChoices.SystemDefault, .. connected];
            if (box.ItemsSource is ComputerDevice[] shown && shown.SequenceEqual(devices)) return;
            filling = true;
            box.ItemsSource = devices;
            box.SelectedItem = DeviceChoices.Pick(kind, connected);
            filling = false;
        }
        async Task List() => Fill(OperatingSystem.IsBrowser() ? Connected(kind) : await Task.Run(() => Connected(kind)));
        box.DisplayMemberBinding = new Avalonia.Data.Binding(nameof(ComputerDevice.Name));
        Fill([]);
        box.SelectionChanged += (_, _) =>
        {
            if (!filling && box.SelectedItem is ComputerDevice device) ChooseDevice(kind, device);
        };
        box.DropDownOpened += (_, _) => _ = List();
        _ = List();
        string label = DeviceKind.Speakers == kind ? "Which speakers" : DeviceKind.Microphone == kind ? "Which microphone" : "Which camera";
        return new StackPanel
        {
            Spacing = 2, Children = { new TextBlock { Text = label, FontSize = 12, Foreground = Avalonia.Media.Brushes.DimGray }, box },
        };
    }
}
