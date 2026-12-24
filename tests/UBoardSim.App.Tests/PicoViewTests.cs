// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.App;
using UBoardSim.Circuit.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App.Tests;

/// <summary>
/// The Pico window. Running programs needs the boot ROMs (UBOARDSIM_RP2040_ROM, UBOARDSIM_RP2350_ROM) and pico-examples
/// built for each board (UBOARDSIM_RP2040_PROGRAMS, UBOARDSIM_RP2350_PROGRAMS: folders with hello_serial.uf2 and
/// blink.uf2). Without them those tests are skipped.
/// </summary>
public class PicoViewTests
{
    static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-pico-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    static (string Rom, string Programs) Inputs(string romVariable, string programsVariable)
    {
        string? rom = Environment.GetEnvironmentVariable(romVariable);
        string? programs = Environment.GetEnvironmentVariable(programsVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{romVariable} does not name the boot ROM.");
        Assert.SkipUnless(null != programs && File.Exists(Path.Combine(programs, "hello_serial.uf2"))
            && File.Exists(Path.Combine(programs, "blink.uf2")), $"{programsVariable} does not name a folder with hello_serial.uf2 and blink.uf2.");
        return (rom, programs);
    }

    [Fact(DisplayName = "App: the Pico window asks for the boot ROM, refuses files that are not a ROM or a UF2 file for the board, and cannot run without them")]
    public void AsksForRomAndProgram() => Gui.RunPico(new FirmwareStore(NewFolder(), ""), window =>
    {
        var view = window.View;
        Assert.Equal(PicoModel.Pico2, view.Model);
        Assert.False(view.LoadRom(new byte[32 << 10]));
        Assert.False(view.LoadProgram("notes.txt", "not a program"u8.ToArray()));
        Gui.Screenshot(window, "pico-no-rom");
        view.SelectModel(PicoModel.Pico);
        Assert.Equal(PicoModel.Pico, view.Model);
        view.Advance(0.01);
        Assert.Null(view.Board);
    });

    [Fact(DisplayName = "App: a design asks for the boot ROM of each kind of board it has, once, and takes the RP2040's from Raspberry Pi's ELF file")]
    public void MissingFirmware() => Gui.Run(window =>
    {
        var view = window.View;
        view.Firmware = new FirmwareStore(NewFolder(), "");
        var project = new UBoardSim.Circuit.Project();
        foreach (var (id, type) in new[] { ("uno", "arduino-uno-r3"), ("p1", PicoParts.Pico), ("p2", PicoParts.Pico), ("p3", PicoParts.Pico2),
                     ("x", EspParts.XiaoEsp32C3), ("n", EspParts.NanoEsp32) })
        {
            project.Parts.Add(new UBoardSim.Circuit.PartInstance { Id = id, Type = type, X = 0, Y = 0 });
        }
        view.Show(project, "boards", null);
        Assert.Equal([PicoBoard.Rp2040Rom, PicoBoard.Rp2350Rom, FirmwareStore.Esp32C3Rom, FirmwareStore.Esp32S3Rom], view.MissingFirmware());

        string? elf = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_ROM_ELF");
        Assert.SkipUnless(File.Exists(elf), "UBOARDSIM_RP2040_ROM_ELF does not name b2.elf.");
        Directory.CreateDirectory(view.Firmware.Folder);
        File.Copy(elf!, Path.Combine(view.Firmware.Folder, PicoBoard.Rp2040Rom.Name));
        Assert.DoesNotContain(PicoBoard.Rp2040Rom, view.MissingFirmware());
        Assert.True(PicoView.IsRom(PicoModel.Pico, PicoView.LoadStoredRom(view.Firmware, PicoModel.Pico)!));
    });

    [Fact(DisplayName = "App: the Pico 2 window runs hello_serial and blink, shows the LED, keeps its ROM for the next window, and drives a GPIO from outside")]
    public void RunsPico2()
    {
        var (rom, programs) = Inputs("UBOARDSIM_RP2350_ROM", "UBOARDSIM_RP2350_PROGRAMS");
        string folder = NewFolder();
        Gui.RunPico(new FirmwareStore(folder, ""), window =>
        {
            var view = window.View;
            Assert.True(view.LoadRom(File.ReadAllBytes(rom)));
            // A UF2 file for the RP2040 holds no blocks for the RP2350.
            string rp2040Programs = Environment.GetEnvironmentVariable("UBOARDSIM_RP2040_PROGRAMS") ?? "";
            if (File.Exists(Path.Combine(rp2040Programs, "blink.uf2")))
                Assert.False(view.LoadProgram("blink.uf2", File.ReadAllBytes(Path.Combine(rp2040Programs, "blink.uf2"))));
            Assert.True(view.LoadProgram("hello_serial.uf2", File.ReadAllBytes(Path.Combine(programs, "hello_serial.uf2"))));
            for (int step = 0; 40 > step && !view.ConsoleText.Contains("Hello, world!"); ++step) view.Advance(0.05);
            Assert.Contains("Hello, world!", view.ConsoleText);
            Gui.Screenshot(window, "pico2-hello-serial");

            Assert.True(view.LoadProgram("blink.uf2", File.ReadAllBytes(Path.Combine(programs, "blink.uf2"))));
            view.Advance(0.1);
            var board = view.Board!;
            var levels = new HashSet<bool>();
            for (int step = 0; 30 > step && 2 > levels.Count; ++step)
            {
                view.Advance(0.05);
                levels.Add(board.Level(PicoBoard.LedPin));
            }
            Assert.Equal(2, levels.Count);
            Assert.True(board.IsOutput(PicoBoard.LedPin));

            // GP15 is an input; the window drives it high, then low, then lets its pull-down hold it low.
            view.CyclePin(15);
            Assert.True(board.Level(15));
            Assert.Equal(true, board.Driven(15));
            view.CyclePin(15);
            Assert.False(board.Level(15));
            board.Reset();
            Assert.Equal(false, board.Driven(15));
            view.CyclePin(15);
            Assert.Null(board.Driven(15));
            Assert.False(board.Level(15));
            Gui.Screenshot(window, "pico2-blink");

            // Over USB: hello_usb's serial port, opened by the computer, prints in the console.
            string usbProgram = Path.Combine(programs, "hello_usb.uf2");
            if (File.Exists(usbProgram))
            {
                Assert.True(view.LoadProgram("hello_usb.uf2", File.ReadAllBytes(usbProgram)));
                for (int step = 0; 60 > step && 2 > view.ConsoleText.Split("Hello, world!").Length - 1; ++step) view.Advance(0.05);
                Assert.Equal(2, view.ConsoleText.Split("Hello, world!").Length - 1);
                Assert.True(view.Board!.Connections.UsbHost.SerialOpen);
            }

            // PWM dims the LED: pwm_led_fade's duty cycle passes through the middle of its range.
            string fadeProgram = Path.Combine(programs, "pwm_led_fade.uf2");
            if (File.Exists(fadeProgram))
            {
                Assert.True(view.LoadProgram("pwm_led_fade.uf2", File.ReadAllBytes(fadeProgram)));
                bool dimmed = false;
                for (int step = 0; 40 > step && !dimmed; ++step)
                {
                    view.Advance(0.02);
                    double brightness = view.Board!.LedBrightness;
                    dimmed = 0.1 < brightness && 0.9 > brightness;
                }
                Assert.True(dimmed);
                Gui.Screenshot(window, "pico2-led-fade");
            }
        });
        // The next window finds the ROM in the folder.
        Gui.RunPico(new FirmwareStore(folder, ""), window =>
        {
            Assert.True(window.View.LoadProgram("blink.uf2", File.ReadAllBytes(Path.Combine(programs, "blink.uf2"))));
            window.View.Advance(0.01);
            Assert.NotNull(window.View.Board);
        });
    }

    [Fact(DisplayName = "App: the Pico window runs hello_serial on the RP2040")]
    public void RunsPico()
    {
        var (rom, programs) = Inputs("UBOARDSIM_RP2040_ROM", "UBOARDSIM_RP2040_PROGRAMS");
        Gui.RunPico(new FirmwareStore(NewFolder(), ""), window =>
        {
            var view = window.View;
            view.SelectModel(PicoModel.Pico);
            Assert.False(view.LoadRom(new byte[PicoBoard.Rp2040RomSize]));
            Assert.True(view.LoadRom(File.ReadAllBytes(rom)));
            Assert.True(view.LoadProgram("hello_serial.uf2", File.ReadAllBytes(Path.Combine(programs, "hello_serial.uf2"))));
            for (int step = 0; 40 > step && !view.ConsoleText.Contains("Hello, world!"); ++step) view.Advance(0.05);
            Assert.Contains("Hello, world!", view.ConsoleText);
            Gui.Screenshot(window, "pico-hello-serial");
        });
    }
}
