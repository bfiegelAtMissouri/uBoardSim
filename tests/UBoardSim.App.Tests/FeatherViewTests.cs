// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App.Tests;

public class FeatherViewTests
{
    const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    const string CircuitPythonVariable = "UBOARDSIM_ESP32S3_CIRCUITPYTHON";

    static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-firmware-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact(DisplayName = "App: the Feather window asks to download the firmware it lacks and cannot run without it")]
    public void AsksForFirmware() => Gui.RunFeather(new FirmwareStore(NewFolder(), ""), window =>
    {
        Assert.False(window.View.FirmwareReady);
        Gui.Screenshot(window, "feather-no-firmware");
    });

    [Fact(DisplayName = "App: the Feather window runs CircuitPython, shows its console and screen, and reloads saved code")]
    public void RunsCircuitPython()
    {
        // The ROM from UBOARDSIM_ESP32S3_ROM_ELF or the app's cache; the CircuitPython image ships with the app.
        string rom = Environment.GetEnvironmentVariable(RomVariable)
            ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.Esp32S3Rom.Name);
        Assert.SkipUnless(File.Exists(rom), $"{RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        string folder = NewFolder();
        File.Copy(rom, Path.Combine(folder, FirmwareStore.Esp32S3Rom.Name));
        if (Environment.GetEnvironmentVariable(CircuitPythonVariable) is string image)
            File.Copy(image, Path.Combine(folder, FirmwareStore.CircuitPythonFeatherS3Tft.Name));
        var store = new FirmwareStore(folder);
        Assert.SkipUnless(null != store.TryLoad(FirmwareStore.CircuitPythonFeatherS3Tft),
            "The firmware image is not CircuitPython 10.3.2 for the Feather ESP32-S3 TFT.");
        Gui.RunFeather(store, window =>
        {
            var view = window.View;
            Assert.True(view.FirmwareReady);
            for (double t = 0; 15 > t && !view.SerialOutput.Contains("CPU temperature"); t += 0.25) view.Advance(0.25);
            Assert.Contains("CPU temperature: 30.0", view.SerialOutput);
            // CircuitPython shows its console on the screen.
            Assert.Contains(view.ScreenPixels, pixel => 0 != (pixel & 0xFFFFFF));
            Gui.Screenshot(window, "feather-running");
            view.Code = "print('edited program')\nwhile True:\n    pass\n";
            view.SaveCode();
            for (double t = 0; 15 > t && !view.SerialOutput.Contains("edited program"); t += 0.25) view.Advance(0.25);
            Assert.Contains("edited program", view.SerialOutput);
        });
    }
}
