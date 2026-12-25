// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Components.Camera;
using UBoardSim.Components.Sound;
using UBoardSim.ComputerDevices;

namespace UBoardSim.App.Tests;

/// <summary>The lists of the devices of the computer that runs the tests, which may have none. No device is opened.</summary>
public class ComputerDevicesTests
{
    [Fact(DisplayName = "The computer's microphones, speakers, and cameras are listed, each with an id of its own and a name")]
    public void Lists()
    {
        IComputerSound sound;
        IComputerCameras cameras;
        if (OperatingSystem.IsWindows()) (sound, cameras) = (new WindowsSound(), new WindowsCamera());
        else if (OperatingSystem.IsMacOS()) (sound, cameras) = (new MacSound(), new MacCamera());
        else
        {
            Assert.Skip("uBoardSim has no sound or camera on this system.");
            return;
        }
        foreach (var devices in new[] { sound.Speakers(), sound.Microphones(), cameras.Cameras() })
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{devices.Count} devices");
            Assert.All(devices, device => Assert.False(string.IsNullOrWhiteSpace(device.Id) || string.IsNullOrWhiteSpace(device.Name)));
            Assert.Equal(devices.Count, devices.Select(device => device.Id).Distinct().Count());
        }
    }

    [Fact(DisplayName = "Windows: a microphone, speakers, or a camera that is not connected is refused by its id")]
    public void Missing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows only.");
        if (!OperatingSystem.IsWindows()) return;
        Assert.Throws<IOException>(() => new WindowsSound().OpenSpeaker("none"));
        Assert.Throws<IOException>(() => new WindowsSound().OpenMicrophone("none"));
        Assert.Throws<IOException>(() => new WindowsCamera().Open("none"));
    }
}
