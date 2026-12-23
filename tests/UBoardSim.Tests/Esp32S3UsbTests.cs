// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's USB Serial/JTAG controller against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_usb), with the
/// port opened 4 s after the start as the folder's host.py does. Skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_USB_SKETCH the folder's sketch.</summary>
public partial class Esp32S3UsbTests
{
    [Fact(DisplayName = "ESP32-S3: USB packets take a real Feather's time, bytes written meanwhile are lost, a closed port keeps the endpoint full, and received packets wait to be read")]
    public void PacketsAsMeasured()
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), program = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_USB_SKETCH");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        Assert.SkipUnless(null != program && File.Exists(program), "UBOARDSIM_FEATHER_USB_SKETCH does not name the built sketch.");
        var board = new FeatherEsp32S3Tft(File.ReadAllBytes(rom!));
        board.LoadFlash(0, File.ReadAllBytes(program!));
        var usb = board.Chip.Bus.Peripherals.UsbSerialJtag;
        usb.PortOpen = false;
        board.RunSeconds(4);
        usb.PortOpen = true;
        for (int t = 0; 60 > t && !board.Chip.UsbConsole.ToString().Contains("send\r\n"); ++t) board.RunSeconds(0.1);
        usb.HostInput([.. Enumerable.Range(1, 200).Select(n => (byte)n)]);
        for (int t = 0; 30 > t && !board.Chip.UsbConsole.ToString().Contains("\nend"); ++t) board.RunSeconds(0.1);

        string[] said = [.. board.Chip.UsbConsole.ToString().Replace("\r", "").Split('\n').SkipWhile(line => "S3Usb" != line).TakeWhile(line => 0 < line.Length)];
        string[] printed = FeatherMeasurement.Printed("s3_usb", "measured_feather_esp32s3_tft.txt");
        Assert.Equal(printed.Length, said.Length);
        for (int n = 0; printed.Length > n; ++n)
        {
            string real = Settled(printed[n]), own = Settled(said[n]);
            Assert.Equal(Number().Replace(real, "#"), Number().Replace(own, "#"));
            foreach (var (a, b) in Number().Matches(real).Zip(Number().Matches(own)))
            {
                int x = int.Parse(a.Value), y = int.Parse(b.Value);
                // The computer polls when it likes: an empty packet once took 70 us, and a received one between 17 and 95.
                Assert.True(8 >= Math.Abs(x - y) || Math.Abs(x - y) * 40 <= x || (100 > x && 100 > y && (real.Contains("next packet") || real.Contains("open 0 bytes"))),
                    $"{x} on the Feather: {said[n]}");
            }
        }
    }

    /// <summary>A line without what differs by chance: a change's moments between two registers' reads, the control endpoint's status,
    /// the received part of INT_RAW that depends on when the port opened, and the buffer's address once a packet has left.</summary>
    static string Settled(string line) =>
        Chance().Replace(line, "").Replace(", 402;", ", 2;");

    [GeneratedRegex(@" \d+:0/[08]/[01]| 38=\w+| 8=\w+")]
    private static partial Regex Chance();

    [GeneratedRegex(@"(?<![\w=/.])\d+(?![\w=/])")]
    private static partial Regex Number();
}
