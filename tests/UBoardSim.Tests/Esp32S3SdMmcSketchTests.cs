// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.Tests;

/// <summary>ESP-IDF's SD/MMC driver, through Arduino's SD_MMC library, with a card in the host's slot 1 (tests/Sketches/SdMmc).
/// UBOARDSIM_ESP32S3_ROM_ELF names the ROM's ELF file and UBOARDSIM_FEATHER_SD_MMC_SKETCH the sketch's .ino.merged.bin.</summary>
public class Esp32S3SdMmcSketchTests
{
    [Fact(DisplayName = "ESP32-S3: Arduino's SD_MMC formats a card, writes a file, and reads it back, on 1 line and on 4")]
    public void WritesAndReadsBack()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF");
        string? sketch = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_SD_MMC_SKETCH");
        Assert.SkipUnless(File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the ROM ELF file.");
        Assert.SkipUnless(File.Exists(sketch), "UBOARDSIM_FEATHER_SD_MMC_SKETCH does not name the sketch's image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom!));
        board.LoadFlash(0, File.ReadAllBytes(sketch!));
        board.InsertSdCard(1, new SdCard(new byte[8 << 20]));
        for (double t = 0; 10 > t && !board.Chip.UsbConsole.ToString().Contains("\nend"); t += 0.05)
            board.RunSeconds(0.05);
        string printed = board.Chip.UsbConsole.ToString();
        Assert.Contains("1 lines: 20000 bytes, 0 wrong", printed);
        Assert.Contains("4 lines: 20000 bytes, 0 wrong", printed);
    }
}
