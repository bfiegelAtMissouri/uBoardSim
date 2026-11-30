// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-S3 chip: peripheral models through their registers, the memory map and cache MMU, and ESP-IDF's
/// hello_world booting from the mask ROM. The boot test needs Espressif's ROM ELF file and the firmware, which are not in
/// this repository: set UBOARDSIM_ESP32S3_ROM_ELF to esp32s3_rev0_rom.elf (espressif/esp-rom-elfs) and
/// UBOARDSIM_ESP32S3_HELLO to a folder that holds hello-bootloader.bin, hello-ptable.bin, and hello_world.bin
/// (esp32sim's web/wasm/fw/public). The CircuitPython test also needs the full flash image of CircuitPython for the
/// Adafruit Feather ESP32-S3 TFT (circuitpython.org), named by UBOARDSIM_ESP32S3_CIRCUITPYTHON. Without them the tests
/// that need them are skipped.
/// </summary>
public class Esp32S3Tests
{
    const string RomVariable = "UBOARDSIM_ESP32S3_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32S3_HELLO";
    const string CircuitPythonVariable = "UBOARDSIM_ESP32S3_CIRCUITPYTHON";

    [Fact(DisplayName = "ESP32-S3: hello_world boots from the mask ROM and prints what esp32sim prints")]
    public void HelloWorldBoots()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? folder = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != folder && File.Exists(Path.Combine(folder, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        var chip = new Esp32S3();
        chip.LoadRom(File.ReadAllBytes(rom));
        chip.LoadFlash(Esp32S3.BootloaderOffset, File.ReadAllBytes(Path.Combine(folder, "hello-bootloader.bin")));
        chip.LoadFlash(Esp32S3.PartitionTableOffset, File.ReadAllBytes(Path.Combine(folder, "hello-ptable.bin")));
        chip.LoadFlash(Esp32S3.ApplicationOffset, File.ReadAllBytes(Path.Combine(folder, "hello_world.bin")));
        chip.RunSeconds(3);
        string expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Esp32Golden", "hello-s3.console.txt"));
        Assert.Equal(expected, chip.Console.ToString());
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython boots, answers at its REPL over USB, and draws it on the TFT")]
    public void CircuitPythonRepl()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var host = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        host.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(host);

        bool RunUntil(Func<bool> condition, double seconds)
        {
            for (double t = 0; seconds > t; t += 0.05)
            {
                if (condition()) return true;
                board.RunSeconds(0.05);
            }
            return condition();
        }

        Assert.True(RunUntil(() => host.Open, 10), "The serial port did not open.");
        Assert.Contains((2, 2, 0), host.Interfaces.Select(f => (f.Class, f.Subclass, f.Protocol)));
        board.RunSeconds(0.5);
        host.Type("\r");
        Assert.True(RunUntil(() => serial.ToString().Contains(">>> "), 3), "No REPL prompt: " + serial);
        Assert.Contains("Adafruit CircuitPython", serial.ToString());
        serial.Clear();
        host.Type("print(6*7)\r");
        Assert.True(RunUntil(() => serial.ToString().Contains("\r\n42\r\n"), 3), "No answer: " + serial);

        // The console is on the screen too: white text on black.
        Assert.True(board.Display.DisplayOn);
        int white = 0;
        for (int y = 0; FeatherEsp32S3Tft.ScreenHeight > y; ++y)
            for (int x = 0; FeatherEsp32S3Tft.ScreenWidth > x; ++x)
                if (0xFFFFFF == board.GetScreenPixel(x, y)) ++white;
        Assert.InRange(white, 500, FeatherEsp32S3Tft.ScreenWidth * FeatherEsp32S3Tft.ScreenHeight / 2);
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: CircuitPython runs the code.py put on a preloaded CIRCUITPY drive")]
    public void CircuitPythonRunsPreloadedCode()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition();
        Assert.NotNull(drive);
        drive.Format();
        drive.WriteAllText("code.py", """
            import board, digitalio, neopixel_write, time
            power = digitalio.DigitalInOut(board.NEOPIXEL_POWER)
            power.switch_to_output(True)
            pixel = digitalio.DigitalInOut(board.NEOPIXEL)
            pixel.direction = digitalio.Direction.OUTPUT
            neopixel_write.neopixel_write(pixel, bytearray([16, 32, 64]))
            n = 0
            while True:
                print("tick", n)
                n += 1
                time.sleep(0.25)
            """);
        var host = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        host.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(host);
        for (double t = 0; 10 > t && !serial.ToString().Contains("tick 3"); t += 0.05) board.RunSeconds(0.05);
        Assert.Contains("tick 3", serial.ToString());
        // neopixel_write sends green, red, blue.
        Assert.Equal(0x201040, board.NeoPixel);
        // CircuitPython did not add its default files to the drive; it writes boot_out.txt at every start.
        Assert.Equal(["boot_out.txt", "code.py"], drive.List().Select(e => e.Name).Order());
    }

    [Fact(DisplayName = "Feather ESP32-S3 TFT: saving code.py over USB mass storage makes CircuitPython reload and run it")]
    public void CircuitPythonReloadsEditedCode()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? image = Environment.GetEnvironmentVariable(CircuitPythonVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != image && File.Exists(image), $"{CircuitPythonVariable} does not name the firmware image.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom));
        board.LoadFlash(0, File.ReadAllBytes(image));
        var drive = board.OpenFatPartition()!;
        drive.Format();
        const string program = """
            import time
            while True:
                print("version 1")
                time.sleep(0.25)
            """;
        drive.WriteAllText("code.py", program);
        var computer = new UBoardSim.Esp32.Usb.UsbComputer();
        var serial = new StringBuilder();
        computer.Received = bytes => serial.Append(Encoding.UTF8.GetString(bytes));
        board.PlugIn(computer);

        bool RunUntil(Func<bool> condition, double seconds)
        {
            for (double t = 0; seconds > t; t += 0.05)
            {
                if (condition()) return true;
                board.RunSeconds(0.05);
            }
            return condition();
        }

        Assert.True(RunUntil(() => serial.ToString().Contains("version 1"), 10), "code.py did not run: " + serial);
        bool? saved = null;
        computer.EditDrive(volume => volume.WriteAllText("code.py", program.Replace("version 1", "version 2")), ok => saved = ok);
        Assert.True(RunUntil(() => null != saved, 10), "The drive edit did not finish.");
        Assert.True(saved);
        Assert.True(computer.DriveMounted);
        Assert.True(RunUntil(() => serial.ToString().Contains("version 2"), 5), "No reload: " + serial);
        Assert.Contains("auto-reload", serial.ToString());
        // The program's own view of its flash holds the new file too.
        Assert.Contains("version 2", board.OpenFatPartition()!.ReadAllText("code.py"));
    }

    [Fact(DisplayName = "ESP32-S3: an RMT channel plays its symbols, keeps them as WS2812 bits, and raises TX_END")]
    public void RmtTransmits()
    {
        var rmt = new Rmt();
        var frames = new List<(int Channel, bool[] Bits)>();
        rmt.FrameSent = (channel, bits) => frames.Add((channel, bits));
        IEspDevice device = rmt;
        // A WS2812 1 (long high, short low), a 0 (short high, long low), and the end marker.
        rmt.Write(0x800, 0x0010_8030);
        rmt.Write(0x804, 0x0030_8010);
        rmt.Write(0x808, 0);
        rmt.Write(0x78, 1);
        rmt.Write(0x20, 1u << 8 | 1u << 16 | 1);    // divider 1, one memory block, TX_START
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(0x40);
        Assert.Equal(0ul, device.InterruptSources);
        device.Tick(0x41);
        Assert.Equal(1ul, device.InterruptSources);
        Assert.Equal([true, false], Assert.Single(frames).Bits);
        rmt.Write(0x7C, 1);
        Assert.Equal(0ul, device.InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S3: the cache MMU maps flash pages into the data and instruction buses")]
    public void MmuMapsFlash()
    {
        var chip = new Esp32S3(flashSize: 1 << 20);
        var page = new byte[0x10000];
        page[0x1234] = 0x5A;
        page[0x1235] = 0xA5;
        chip.LoadFlash(0x30000, page);
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Read8(0x3C001234));
        chip.Bus.Write32(Esp32S3Bus.MmuTable + 0 * 4, 3);        // data bus page 0 -> flash page 3
        chip.Bus.Write32(Esp32S3Bus.MmuTable + 5 * 4, 3);        // instruction bus page 5 (0x42050000) -> flash page 3
        Assert.Equal(0x5A, chip.Bus.Read8(0x3C001234));
        Assert.Equal(0xA55Au, chip.Bus.Read16(0x42051234));
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Write8(0x3C001234, 0));
        Assert.Throws<UBoardSim.Xtensa.XtensaBusException>(() => chip.Bus.Read8(0x60000000));   // peripherals: 32-bit only
    }

    [Fact(DisplayName = "ESP32-S3: the SHA accelerator gives the SHA-256 of \"abc\"")]
    public void Sha256OfAbc()
    {
        var sha = new Sha();
        sha.Write(0x0, 2);
        var block = new byte[64];
        Encoding.ASCII.GetBytes("abc").CopyTo(block, 0);
        block[3] = 0x80;
        block[63] = 24;
        for (int i = 0; 16 > i; ++i) sha.Write(0x80 + 4 * (uint)i, BitConverter.ToUInt32(block, 4 * i));
        sha.Write(0x10, 1);
        var digest = new StringBuilder();
        for (uint i = 0; 8 > i; ++i)
            foreach (byte b in BitConverter.GetBytes(sha.Read(0x40 + 4 * i))) digest.Append(b.ToString("x2"));
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", digest.ToString());
    }

    [Fact(DisplayName = "ESP32-S3: a system timer alarm armed behind the counter fires at once; a timer group alarm fires on time")]
    public void TimerAlarms()
    {
        var systimer = new Systimer();
        systimer.Write(0x0, 0x4100_0000);            // unit 0 and comparator 0 on
        systimer.Write(0x64, 1);                     // interrupt enable
        ((IEspDevice)systimer).Tick(100);
        systimer.Write(0x20, 50);                    // target 50, behind the counter
        systimer.Write(0x50, 1);                     // load: arm
        Assert.Equal(0ul, ((IEspDevice)systimer).InterruptSources);
        ((IEspDevice)systimer).Tick(1);
        Assert.Equal(1ul, ((IEspDevice)systimer).InterruptSources);

        var group = new TimerGroup();
        group.Write(0x0, (1u << 31) | (1u << 30) | (2u << 13) | (1u << 10));   // enabled, counting up, divider 2, alarm on
        group.Write(0x10, 10);                       // alarm at 10
        group.Write(0x70, 1);
        ((IEspDevice)group).Tick(19);                // 9 counts
        Assert.Equal(0ul, ((IEspDevice)group).InterruptSources);
        ((IEspDevice)group).Tick(1);                 // 10
        Assert.Equal(1ul, ((IEspDevice)group).InterruptSources);
    }

    [Fact(DisplayName = "ESP32-S3: SPI1 reads the flash's JEDEC ID and data with user commands")]
    public void SpiFlashCommands()
    {
        var spi = new SpiMemory(true);
        spi.SetFlashSize(4 << 20);
        var flash = new byte[4 << 20];
        flash[0x100] = 0x12;
        flash[0x101] = 0x34;
        var psram = Array.Empty<byte>();
        spi.Write(0x18, (1u << 31) | (1u << 30) | (1u << 28));   // USER: command, address, MISO
        spi.Write(0x1C, 23u << 26);                              // 24 address bits
        spi.Write(0x28, 15);                                     // 16 MISO bits
        spi.Write(0x20, (7u << 28) | 0x03);                      // READ
        spi.Write(0x4, 0x100);
        Assert.Equal(WriteEffect.SpiExecute, spi.Write(0x0, 1u << 18));
        spi.Execute(flash, psram);
        Assert.Equal(0x3412u, spi.Read(0x58) & 0xFFFF);
        spi.Write(0x20, (7u << 28) | 0x9F);                      // RDID
        spi.Write(0x0, 1u << 18);
        spi.Execute(flash, psram);
        Assert.Equal(0x16_40_20u, spi.Read(0x58) & 0xFF_FFFF);
    }
}
