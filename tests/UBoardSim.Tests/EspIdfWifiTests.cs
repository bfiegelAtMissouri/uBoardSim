// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Tests;

/// <summary>Wi-Fi for a compiled program on the Feather ESP32-S3 TFT: tests/EspIdfPrograms/wifi_station, built with
/// tools/build_esp_idf_programs.sh; set UBOARDSIM_ESP32S3_WIFI_STATION to its build/flasher_args.json.</summary>
public class EspIdfWifiTests
{
    const string ProgramVariable = "UBOARDSIM_ESP32S3_WIFI_STATION";

    [Fact(DisplayName = "Feather ESP32-S3 TFT: an ESP-IDF program joins the access point, by its .elf file's symbols, and serves TCP to a connection from it")]
    public void StationServes()
    {
        string? rom = CircuitPythonFirmware.RomPath;
        string? path = Environment.GetEnvironmentVariable(ProgramVariable);
        Assert.SkipUnless(null != rom && File.Exists(rom), $"{CircuitPythonFirmware.RomVariable} does not name the ROM ELF file, and the app has not downloaded it.");
        Assert.SkipUnless(null != path && File.Exists(path), $"{ProgramVariable} does not name the program's flasher_args.json.");
        var symbols = FirmwareSymbols.Beside(path);
        Assert.SkipUnless(null != symbols, $"The program's symbol table (wifi_station.elf) is not beside {path}: tools/build_esp_idf_programs.sh builds both.");
        var plan = FlashLoader.FromFile(path, EspChip.Esp32S3, FeatherEsp32S3Tft.FlashSize, null);
        var feather = new FirmwareFeather(File.ReadAllBytes(rom), plan);
        var accessPoint = new VirtualAccessPoint { Ssid = "ClassroomNet", Password = "secret123" };
        Assert.Empty(feather.Radio.EnableWifi(symbols!, accessPoint));
        var console = new StringBuilder();
        feather.UartReceived += text => console.Append(text);
        for (double t = 0; 30 > t && !console.ToString().Contains("listening"); t += 0.05) feather.Run(0.05);
        Assert.Contains("joined", console.ToString());
        Assert.Contains("address 192.168.50.2", console.ToString());
        Assert.Contains("network ClassroomNet channel 6", console.ToString());
        Assert.Contains("listening", console.ToString());

        var reply = new StringBuilder();
        bool closed = false;
        var connection = feather.Radio.ConnectToBoard(7);
        connection.Received += bytes => reply.Append(Encoding.ASCII.GetString(bytes));
        connection.Closed += () => closed = true;
        connection.Send("hello feather"u8);
        for (double t = 0; 20 > t && !closed; t += 0.05) feather.Run(0.05);
        Assert.Equal("HELLO FEATHER", reply.ToString());
    }
}
