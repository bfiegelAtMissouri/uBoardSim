// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Net.Sockets;
using System.Text;
using UBoardSim.App;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App.Tests;

/// <summary>
/// The XIAO ESP32C3 window. Running a program needs the ESP32-C3 mask ROM (UBOARDSIM_ESP32C3_ROM_ELF) and ESP-IDF's
/// hello_world built for the chip (UBOARDSIM_ESP32C3_HELLO: a folder with bootloader.bin, partition-table.bin, and
/// hello_world.bin). Without them that test is skipped.
/// </summary>
public class XiaoViewTests
{
    const string RomVariable = "UBOARDSIM_ESP32C3_ROM_ELF";
    const string HelloVariable = "UBOARDSIM_ESP32C3_HELLO";

    static string NewFolder()
    {
        string folder = Path.Combine(Path.GetTempPath(), "uboardsim-xiao-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact(DisplayName = "App: the XIAO ESP32C3 window asks for the ROM and cannot load a program without it")]
    public void AsksForRom() => Gui.RunXiao(new FirmwareStore(NewFolder(), ""), window =>
    {
        var view = window.View;
        Assert.False(view.RomReady);
        Assert.False(view.LoadProgram(Path.Combine(NewFolder(), "hello_world.bin")));
        view.Advance(0.01);
        Assert.Null(view.Board);
        Gui.Screenshot(window, "xiao-no-rom");
    });

    [Fact(DisplayName = "App: the XIAO ESP32C3 window refuses a file that is not an ESP32-C3 program, runs hello_world on the USB console, and serves GDB")]
    public void RunsHelloWorld()
    {
        string? rom = Environment.GetEnvironmentVariable(RomVariable);
        string? hello = Environment.GetEnvironmentVariable(HelloVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{RomVariable} does not name the ROM ELF file.");
        Assert.SkipUnless(null != hello && File.Exists(Path.Combine(hello, "hello_world.bin")),
            $"{HelloVariable} does not name the folder with hello_world.bin.");
        string firmware = NewFolder();
        File.Copy(rom, Path.Combine(firmware, FirmwareStore.Esp32C3Rom.Name));
        // The build folder as ESP-IDF lays it out.
        string build = NewFolder();
        Directory.CreateDirectory(Path.Combine(build, "bootloader"));
        Directory.CreateDirectory(Path.Combine(build, "partition_table"));
        File.Copy(Path.Combine(hello, "bootloader.bin"), Path.Combine(build, "bootloader", "bootloader.bin"));
        File.Copy(Path.Combine(hello, "partition-table.bin"), Path.Combine(build, "partition_table", "partition-table.bin"));
        File.Copy(Path.Combine(hello, "hello_world.bin"), Path.Combine(build, "hello_world.bin"));
        File.WriteAllText(Path.Combine(build, "notes.bin"), "not a program");
        Gui.RunXiao(new FirmwareStore(firmware, ""), window =>
        {
            var view = window.View;
            Assert.True(view.RomReady);
            Assert.False(view.LoadProgram(Path.Combine(build, "notes.bin")));
            Assert.True(view.LoadProgram(Path.Combine(build, "hello_world.bin")));
            Assert.Equal([0x0u, 0x8000u, 0x10000u], view.Program!.Parts.Select(part => part.Offset));
            for (int step = 0; 20 > step && !view.UsbOutput.Contains("Hello world!"); ++step) view.Advance(0.1);
            Assert.Contains("Hello world!", view.UsbOutput);
            Assert.Contains("Hello world!", view.UartOutput);
            Gui.Screenshot(window, "xiao-hello-world");

            view.ToggleRun();
            Assert.True(view.Running);
            var server = view.Gdb.Server;
            Assert.NotNull(server);
            using var client = new TcpClient("127.0.0.1", server.Port);
            client.GetStream().Write("$?#3f"u8);
            var reply = new StringBuilder();
            var buffer = new byte[256];
            for (int poll = 0; 200 > poll && !reply.ToString().Contains('#'); ++poll)
            {
                view.Gdb.Poll();
                Thread.Sleep(5);
                while (0 < client.Available) reply.Append(Encoding.ASCII.GetString(buffer, 0, client.GetStream().Read(buffer)));
            }
            Assert.Contains("$T02thread:1;#", reply.ToString());
            Assert.True(view.Board!.Chip.Execution.Halted);
            view.ToggleRun();
            Assert.False(view.Running);
        });
    }
}
