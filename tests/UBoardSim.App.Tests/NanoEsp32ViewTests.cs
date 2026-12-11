// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.App;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App.Tests;

/// <summary>
/// The Arduino Nano ESP32 window. Running a program needs the ESP32-S3 mask ROM (UBOARDSIM_ESP32S3_ROM_ELF) and
/// ESP-IDF's hello_world built for the chip (UBOARDSIM_ESP32S3_HELLO: esp32sim's folder with hello-bootloader.bin,
/// hello-ptable.bin, and hello_world.bin). Without them that test is skipped.
/// </summary>
public class NanoEsp32ViewTests
{
    const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32S3_HELLO";

    static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-nanoesp32-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact(DisplayName = "App: the Arduino Nano ESP32 window asks for the ROM and cannot load a program without it")]
    public void AsksForRom() => Gui.RunNanoEsp32(new FirmwareStore(NewFolder(), ""), window =>
    {
        var view = window.View;
        Assert.False(view.RomReady);
        Assert.False(view.LoadProgram(Path.Combine(NewFolder(), "Blink.ino.bin")));
        view.Advance(0.01);
        Assert.Null(view.Board);
        Gui.Screenshot(window, "nano-esp32-no-rom");
    });

    [Fact(DisplayName = "App: the Arduino Nano ESP32 window runs a program from its Arduino-named files and shows UART0")]
    public void RunsArduinoNamedFiles()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? hello = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != hello && File.Exists(Path.Combine(hello, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        string firmware = NewFolder();
        File.Copy(rom, Path.Combine(firmware, FirmwareStore.Esp32S3Rom.Name));
        string build = NewFolder();
        File.Copy(Path.Combine(hello, "hello_world.bin"), Path.Combine(build, "Hello.ino.bin"));
        File.Copy(Path.Combine(hello, "hello-bootloader.bin"), Path.Combine(build, "Hello.ino.bootloader.bin"));
        File.Copy(Path.Combine(hello, "hello-ptable.bin"), Path.Combine(build, "Hello.ino.partitions.bin"));
        File.WriteAllText(Path.Combine(build, "notes.bin"), "not a program");
        Gui.RunNanoEsp32(new FirmwareStore(firmware, ""), window =>
        {
            var view = window.View;
            Assert.True(view.RomReady);
            Assert.False(view.LoadProgram(Path.Combine(build, "notes.bin")));
            Assert.True(view.LoadProgram(Path.Combine(build, "Hello.ino.bin")));
            Assert.Equal([0x0u, 0x8000u, 0x10000u], view.Program!.Parts.Select(part => part.Offset));
            for (int step = 0; 30 > step && !view.UartOutput.Contains("Hello world!"); ++step) view.Advance(0.1);
            Assert.Contains("Hello world!", view.UartOutput);
            Assert.Equal(ArduinoNanoEsp32.FlashSize, view.Board!.Chip.Bus.Flash.Length);
            Gui.Screenshot(window, "nano-esp32-hello-world");
        });
    }
}
