// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>What erasing, writing, and reading the flash takes, against the least times in the boards' printouts
/// (tools/measurements/flash_times). The sketches' tests are skipped unless UBOARDSIM_ESP32C3_ROM_ELF,
/// UBOARDSIM_ESP32C6_ROM_ELF, and UBOARDSIM_ESP32S3_ROM_ELF name the mask ROMs, and UBOARDSIM_XIAO_FLASH_SKETCH,
/// UBOARDSIM_C6_FLASH_SKETCH, and UBOARDSIM_FEATHER_FLASH_SKETCH FlashTimes's .ino.merged.bin for each.</summary>
public partial class EspFlashTimeTests
{
    private const uint Command = 0x0, Address = 0x4, User = 0x18, User1 = 0x1C, User2 = 0x20, MisoBits = 0x28, ReadStatus = 0x2C, Data = 0x58;
    private const uint StartUser = 1u << 18, StartSectorErase = 1u << 24, StartProgram = 1u << 25, StartReadStatus = 1u << 27, StartWriteEnable = 1u << 30;

    [GeneratedRegex(@"^([^:\r\n]+): \d+ us \((\d+) to \d+, \d+ times\)", RegexOptions.Multiline)]
    private static partial Regex TimeLine();

    private static byte[] Fixture(string variable)
    {
        string? path = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != path && File.Exists(path), $"{variable} does not name a file.");
        return File.ReadAllBytes(path!);
    }

    private static void Compare(string printed, params (string What, int Microseconds)[] measured)
    {
        TestContext.Current.TestOutputHelper?.WriteLine(printed);
        var simulated = TimeLine().Matches(printed).DistinctBy(m => m.Groups[1].Value)
            .ToDictionary(m => m.Groups[1].Value, m => int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture));
        foreach (var (what, microseconds) in measured)
            Assert.True(simulated.TryGetValue(what, out int time) && 0.25 * microseconds > Math.Abs(time - microseconds),
                $"{what}: {time} us, measured {microseconds} us");
    }

    [Fact(DisplayName = "ESP32-C3: the flash's erases, writes, and reads take a XIAO's times")]
    public void C3()
    {
        var chip = new Esp32C3();
        chip.LoadRom(Fixture("UBOARDSIM_ESP32C3_ROM_ELF"));
        chip.LoadFlash(0, Fixture("UBOARDSIM_XIAO_FLASH_SKETCH"));
        chip.Reset();
        while (2_000_000_000 > chip.Cycles && !chip.UsbConsole.ToString().Contains("\nend", StringComparison.Ordinal)) chip.RunRound();
        Compare(chip.UsbConsole.ToString(), ("erase 64 KB, first", 29213), ("erase 4 KB, blank", 1747), ("write 4 KB", 4354),
            ("read 4 KB", 355), ("erase 4 KB, written", 14987), ("write 1 bytes", 82), ("write 16 bytes", 89), ("write 64 bytes", 115),
            ("write 256 bytes", 315), ("erase 64 KB, written", 76996));
    }

    [Fact(DisplayName = "ESP32-C6: the flash's erases and writes take an ESP32-C6 board's times")]
    public void C6()
    {
        var chip = new Esp32C6();
        chip.LoadRom(Fixture("UBOARDSIM_ESP32C6_ROM_ELF"));
        chip.LoadFlash(0, Fixture("UBOARDSIM_C6_FLASH_SKETCH"));
        chip.Reset();
        while (2_000_000_000 > chip.Cycles && !chip.UsbConsole.ToString().Contains("\nend", StringComparison.Ordinal)) chip.RunRound();
        Compare(chip.UsbConsole.ToString(), ("erase 64 KB, first", 179802), ("erase 4 KB, blank", 23719), ("write 4 KB", 20468),
            ("read 4 KB", 689), ("erase 4 KB, written", 24791), ("write 1 bytes", 99), ("write 16 bytes", 159), ("write 64 bytes", 347),
            ("write 256 bytes", 1241), ("erase 64 KB, written", 180821));
    }

    [Fact(DisplayName = "ESP32-S3: the flash's erases, writes, and reads take a Feather ESP32-S3 TFT's times")]
    public void S3()
    {
        byte[] rom = Fixture("UBOARDSIM_ESP32S3_ROM_ELF");
        Fixture("UBOARDSIM_FEATHER_FLASH_SKETCH");
        var project = new Project();
        project.Parts.Add(new PartInstance
        {
            Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_FLASH_SKETCH"),
        });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => rom);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.Trim());
        simulation.PowerOn();
        for (int t = 0; 60 > t && !said.Contains("end"); ++t) simulation.RunMilliseconds(100);
        Compare(string.Join('\n', said), ("erase 64 KB, first", 6171), ("erase 4 KB, blank", 1810), ("write 4 KB", 5474),
            ("read 4 KB", 350), ("erase 4 KB, written", 15745), ("write 1 bytes", 132), ("write 16 bytes", 134), ("write 64 bytes", 167),
            ("write 256 bytes", 422), ("erase 64 KB, written", 83181));
    }

    private static void Run(SpiMemory spi, byte[] flash, uint command)
    {
        spi.Write(Command, command);
        spi.Execute(flash, []);
    }

    /// <summary>The flash's status, by the controller's own status command.</summary>
    private static uint Status(SpiMemory spi, byte[] flash)
    {
        Run(spi, flash, StartReadStatus);
        return spi.Read(ReadStatus) & 0xFF;
    }

    [Fact(DisplayName = "ESP32 flash: an erase needs the write-enable latch and shows WIP until it ends")]
    public void WriteEnableAndBusy()
    {
        var spi = new SpiMemory(true, FlashChip.XiaoEsp32C3);
        var flash = new byte[0x10000];
        spi.Write(Address, 0x1000);
        Run(spi, flash, StartSectorErase);
        Assert.Equal(0, flash[0x1000]);                 // no write enable
        Assert.Equal(0u, Status(spi, flash));
        Run(spi, flash, StartWriteEnable);
        Assert.Equal(2u, Status(spi, flash));
        Run(spi, flash, StartSectorErase);
        Assert.Equal(0xFF, flash[0x1000]);
        Assert.Equal(3u, Status(spi, flash));
        spi.Write(Address, 0x2000);
        Run(spi, flash, StartWriteEnable);              // a busy flash takes neither command
        Run(spi, flash, StartSectorErase);
        Assert.Equal(0, flash[0x2000]);
        spi.Tick(14_000 * 16);
        Assert.Equal(3u, Status(spi, flash));
        spi.Tick(200 * 16);
        Assert.Equal(0u, Status(spi, flash));
    }

    [Fact(DisplayName = "ESP32 flash: a program needs the write-enable latch, and clears bits only")]
    public void Program()
    {
        var spi = new SpiMemory(true);
        var flash = new byte[0x1000];
        flash[0x10] = 0xF0;
        spi.Write(Address, 0x10 | 1u << 24);
        spi.Write(Data, 0x3C);
        Run(spi, flash, StartProgram);
        Assert.Equal(0xF0, flash[0x10]);
        Run(spi, flash, StartWriteEnable);
        Run(spi, flash, StartProgram);
        Assert.Equal(0x30, flash[0x10]);
        Assert.Equal(0u, Status(spi, flash));           // a flash without times is never busy
    }

    [Fact(DisplayName = "ESP32 flash: SPI1's command bit stays set for the transaction's clocks")]
    public void TransactionTime()
    {
        var spi = new SpiMemory(true, FlashChip.XiaoEsp32C3);
        spi.Write(0x14, 1u << 31);                               // 80 MHz
        spi.Write(User, (1u << 31) | (1u << 30) | (1u << 28));   // command, address, and data in, on one line
        spi.Write(User1, 23u << 26);
        spi.Write(User2, (7u << 28) | 0x03);
        spi.Write(MisoBits, 64 * 8 - 1);
        Run(spi, new byte[0x1000], StartUser);                   // 544 clocks, 6.8 us
        spi.Tick(108);
        Assert.Equal(StartUser, spi.Read(Command));
        spi.Tick(1);
        Assert.Equal(0u, spi.Read(Command));
    }
}
