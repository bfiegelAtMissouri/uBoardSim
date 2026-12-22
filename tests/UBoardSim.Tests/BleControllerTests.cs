// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Runtime.CompilerServices;
using UBoardSim.Esp32.Bluetooth;

namespace UBoardSim.Tests;

/// <summary>The simulated Bluetooth LE controller, by itself and with another on its air.</summary>
public class BleControllerTests
{
    private static string Measured([CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", "ble_hci", "measured_feather_esp32s3_tft.txt");

    [Fact(DisplayName = "Bluetooth controller: every command a Feather ESP32-S3's controller was given gets the answer it gave")]
    public void AnswersAsMeasured()
    {
        var controller = new BleController(new BleAir(), [1, 2, 3, 4, 5, 6]);
        var differences = new List<string>();
        int compared = 0;
        string[] lines = File.ReadAllLines(Measured());
        for (int i = 0; lines.Length > i; ++i)
        {
            // "2006 LE Set Advertising Parameters   a000...   -> 0e0405062000 66 us"
            int arrow = lines[i].IndexOf("->", StringComparison.Ordinal);
            if (lines[i].StartsWith('#') || lines[i].StartsWith(' ') || 0 > arrow) continue;
            ushort command = ushort.Parse(lines[i][..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            string given = lines[i][..arrow].TrimEnd().Split(' ')[^1], answer = lines[i][(arrow + 3)..].Split(' ')[0];
            byte[] parameters = "-" == given ? [] : Convert.FromHexString(given);
            controller.Send([1, (byte)command, (byte)(command >> 8), (byte)parameters.Length, .. parameters]);
            var expected = new List<string> { answer };
            while (lines.Length > i + 1 && lines[i + 1].StartsWith("     also evt", StringComparison.Ordinal)) expected.Add(lines[++i].Trim().Split(' ')[^1]);
            var got = new List<string>();
            while (controller.TryReceive(out byte[] packet)) got.Add(Convert.ToHexStringLower(packet.AsSpan(1)));
            ++compared;
            if (0x2018 == command) // a random number
            {
                Assert.Equal(answer[..12], got[0][..12]);
                continue;
            }
            if (!expected.SequenceEqual(got)) differences.Add($"{lines[i]}\n   got {string.Join(" | ", got)}");
        }
        Assert.InRange(compared, 70, 200);
        Assert.True(0 == differences.Count, string.Join('\n', differences));
    }
}
