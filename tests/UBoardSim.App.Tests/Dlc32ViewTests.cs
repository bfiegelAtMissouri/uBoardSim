// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using Avalonia.VisualTree;
using UBoardSim.App;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App.Tests;

/// <summary>
/// The MKS DLC32 window. Running FluidNC needs the ESP32 ROM (UBOARDSIM_ESP32_ROM_ELF, or the app's firmware cache),
/// FluidNC's release folder (UBOARDSIM_FLUIDNC), and fluidnc-config-files (UBOARDSIM_FLUIDNC_CONFIGS); see
/// tools/fetch_fluidnc.sh. Without them that test is skipped.
/// </summary>
public class Dlc32ViewTests
{
    static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-dlc32-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact(DisplayName = "App: the DLC32 window asks for the ROM and refuses a file that is not an ESP32 program")]
    public void AsksForRomAndProgram()
    {
        string folder = NewFolder();
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "not a program");
        Gui.RunDlc32(new FirmwareStore(folder, ""), window =>
        {
            var view = window.View;
            Assert.False(view.LoadProgram(Path.Combine(folder, "notes.txt")));
            Assert.Null(view.Program);
            Gui.Screenshot(window, "dlc32-no-rom");
        });
    }

    [Fact(DisplayName = "App: the DLC32 window runs FluidNC, joins its Wi-Fi access point, uploads its configuration, shows a cut and a travel move and their path, gives FluidNC the SD card's files, and keeps the flash for the next window")]
    public void RunsFluidNc()
    {
        string rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32_ROM_ELF")
            ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.Esp32Rom.Name);
        Assert.SkipUnless(File.Exists(rom), "UBOARDSIM_ESP32_ROM_ELF does not name the ROM ELF file, and the app has not downloaded it.");
        string? release = Environment.GetEnvironmentVariable("UBOARDSIM_FLUIDNC");
        string? configs = Environment.GetEnvironmentVariable("UBOARDSIM_FLUIDNC_CONFIGS");
        Assert.SkipUnless(null != release && File.Exists(Path.Combine(release, "wifi", "firmware.bin")), "UBOARDSIM_FLUIDNC does not name FluidNC's release folder.");
        Assert.SkipUnless(null != configs && Directory.Exists(Path.Combine(configs, "official")), "UBOARDSIM_FLUIDNC_CONFIGS does not name fluidnc-config-files.");
        string folder = NewFolder();
        File.Copy(rom, Path.Combine(folder, FirmwareStore.Esp32Rom.Name));
        // The official file's Z limit input is active high; the board's pull-up holds an open input high.
        string config = File.ReadAllText(Path.Combine(configs, "official", "MKS_DLC32_v21_laser.yaml"))
            .Replace("limit_neg_pin: gpio.34\n", "limit_neg_pin: gpio.34:low\n");
        string kept = NewFolder();
        Gui.RunDlc32(new FirmwareStore(folder, ""), window =>
        {
            var view = window.View;
            void RunUntil(Func<bool> done, double seconds)
            {
                for (double t = 0; seconds > t && !done(); t += 0.25) view.Advance(0.25);
            }
            Assert.True(view.AddCardFile("cut.gcode", Encoding.UTF8.GetBytes("G1 X1 F600\n")));
            Assert.Contains(("cut.gcode", 11), view.CardFiles);
            Assert.True(view.LoadProgram(Path.Combine(release, "wifi", "firmware.bin")));
            Assert.Contains("littlefs.bin", view.Program!.Description);
            RunUntil(() => view.SerialOutput.Contains("Grbl 4.1 [FluidNC v4.1.1"), 6);
            Assert.Contains("Grbl 4.1 [FluidNC v4.1.1", view.SerialOutput);
            // The computer joins FluidNC's access point through firmware.addrinfo, and its web server is forwarded.
            RunUntil(() =>
            {
                Gui.Settle();
                return null != view.WebAddress;
            }, 10);
            Assert.StartsWith("http://localhost", view.WebAddress);
            Assert.True(view.Upload("config.yaml", Encoding.UTF8.GetBytes(config)));
            RunUntil(() => !view.Board!.Uploading, 10);
            RunUntil(() => view.SerialOutput.Contains("/littlefs/config.yaml"), 2);
            view.Advance(0.5);
            view.Type("$Bye\n");
            RunUntil(() => view.SerialOutput.Contains("Board MKS-DLC32 V2.1"), 8);
            RunUntil(() => view.SerialOutput.EndsWith("for help]\r\n") || view.SerialOutput.EndsWith("for help]\n"), 4);
            view.Type("M3 S300\nG1 X5 Y3 F600\nM5\nG0 X0 Y5\n");
            RunUntil(() => 0 == view.Board!.Position[0] && -500 == view.Board.Position[1], 5);
            Assert.Equal([0L, -500L, 0L], view.Board!.Position);
            // The carriages start in the middle of their travel (200 mm from the switches); +X and +Y move them away
            // from the switches. The cut at 30% power reaches the corner; the travel back has the laser off.
            Assert.Contains(view.PathPoints, p => 204.9 <= p.X && 202.9 <= p.Y && 0.299 < p.Laser && 0.301 > p.Laser);
            Assert.Equal(0, view.PathPoints[^1].Laser);
            Assert.Equal(200.0, view.PathPoints[^1].X, 6);
            Assert.Equal(205.0, view.PathPoints[^1].Y, 6);
            Gui.Screenshot(window, "dlc32-fluidnc");
            window.GetVisualDescendants().OfType<Avalonia.Controls.TabControl>().First().SelectedIndex = 1;
            Gui.Screenshot(window, "dlc32-path");
            view.Type("$SD/List\n");
            RunUntil(() => view.SerialOutput.Contains("[FILE: cut.gcode|SIZE:11]"), 2);
            Assert.Contains("[FILE: cut.gcode|SIZE:11]", view.SerialOutput);
            Assert.False(view.AddCardFile("big.bin", new byte[Dlc32View.CardSize]));
            // The card is FAT32, as a card of its size comes formatted.
            Assert.Equal("FAT32   ", Encoding.ASCII.GetString(view.CardImage, 82, 8));
            Assert.Equal(["cut.gcode"], view.CardFiles.Select(f => f.Path));
            window.GetVisualDescendants().OfType<Avalonia.Controls.TabControl>().First().SelectedIndex = 2;
            Gui.Screenshot(window, "dlc32-sd-card");
            window.GetVisualDescendants().OfType<Avalonia.Controls.TabControl>().First().SelectedIndex = 3;
            Gui.Screenshot(window, "dlc32-machine");
        }, kept);

        // A new window starts from the flash the first one saved: FluidNC boots with the uploaded configuration, and
        // loading FluidNC again keeps its file system.
        Gui.RunDlc32(new FirmwareStore(folder, ""), window =>
        {
            var view = window.View;
            Assert.True(view.HasProgram);
            Assert.Null(view.Program);
            for (double t = 0; 8 > t && !view.SerialOutput.Contains("Board MKS-DLC32 V2.1"); t += 0.25) view.Advance(0.25);
            Assert.Contains("Board MKS-DLC32 V2.1", view.SerialOutput);
            // The flash's program keeps its symbol table, so this window joins the access point too.
            for (double t = 0; 10 > t && null == view.WebAddress; t += 0.25)
            {
                view.Advance(0.25);
                Gui.Settle();
            }
            Assert.NotNull(view.WebAddress);
            view.Stop();
            byte[] fileSystem = view.FlashImage[0x3D0000..0x400000];
            string? status = null;
            view.StatusChanged += text => status = text;
            Assert.True(view.LoadProgram(Path.Combine(release, "wifi", "firmware.bin")));
            Assert.Contains("littlefs.bin was not written", status);
            Assert.Equal(fileSystem, view.FlashImage[0x3D0000..0x400000]);
            view.EraseFlash();
            Assert.False(view.HasProgram);
        }, kept);
    }

    [Fact(DisplayName = "App: the DLC32 window's logic analyzer records I2S0's pads and the beeper output while the Dlc32I2s sketch runs, and its I2S decoder reads the left word")]
    public void LogicAnalyzerOnSketch()
    {
        string rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32_ROM_ELF")
            ?? Path.Combine(FirmwareStore.DefaultFolder, FirmwareStore.Esp32Rom.Name);
        Assert.SkipUnless(File.Exists(rom), "UBOARDSIM_ESP32_ROM_ELF does not name the ROM ELF file, and the app has not downloaded it.");
        string? image = Environment.GetEnvironmentVariable("UBOARDSIM_DLC32_I2S_SKETCH");
        Assert.SkipUnless(null != image && File.Exists(image), "UBOARDSIM_DLC32_I2S_SKETCH does not name the sketch's merged image.");
        string folder = NewFolder();
        File.Copy(rom, Path.Combine(folder, FirmwareStore.Esp32Rom.Name));
        string program = Path.Combine(folder, "Dlc32I2s.ino.merged.bin");
        File.Copy(image, program);
        Gui.RunDlc32(new FirmwareStore(folder, ""), window =>
        {
            var view = window.View;
            Assert.True(view.LoadProgram(program));
            for (double t = 0; 6 > t && !view.SerialOutput.Contains("Phase 2"); t += 0.25) view.Advance(0.25);
            view.Advance(0.5);
            var analyzer = view.Analyzer;
            view.ShowAnalyzer();
            analyzer.Poll();
            foreach (string channel in new[] { "GPIO16 BCK", "GPIO17 WS", "GPIO21 DATA", "I2SO.7 Beeper" }) analyzer.Select(channel);
            analyzer.StartRecording();
            view.Advance(0.001);
            analyzer.StopRecording();
            analyzer.AddDecoder("I2S", ["GPIO16 BCK", "GPIO17 WS", "GPIO21 DATA"], philips: false);
            var left = analyzer.Decoded.Where(item => item.Row.EndsWith("Left") && item.Text.EndsWith("(32 bits)")).ToList();
            Assert.NotEmpty(left);
            Assert.All(left, item => Assert.Equal(0x80, item.Value));
            Assert.True(analyzer.Capture!.StartLevels[3]);
            Gui.Screenshot(window, "dlc32-logic-analyzer");
        });
    }
}
