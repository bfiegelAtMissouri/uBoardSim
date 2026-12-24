// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>An ESP32-S3's LCD and camera controller against what a Feather ESP32-S3 TFT printed (tools/measurements/s3_lcd_cam). The
/// tests that run the sketches are skipped unless UBOARDSIM_ESP32S3_ROM_ELF names the mask ROM and
/// UBOARDSIM_FEATHER_LCD_CAM_SKETCHES the folder with the .ino.merged.bin files.</summary>
public partial class Esp32S3LcdCamTests
{
    const string Folder = "s3_lcd_cam", Camera = "measured_camera_feather_esp32s3_tft.txt", Lcd = "measured_lcd_feather_esp32s3_tft.txt";

    [GeneratedRegex(@"\d+\.\d+")]
    private static partial Regex Time();

    [Fact(DisplayName = "ESP32-S3: the color converters give a real Feather's bytes in every standard and range")]
    public void ConverterTables()
    {
        string[] printed = FeatherMeasurement.Printed(Folder, Camera);
        int tables = 0;
        for (int n = 0; printed.Length > n; ++n)
        {
            if (!printed[n].StartsWith("table ", StringComparison.Ordinal)) continue;
            uint setting = uint.Parse(printed[n].Split("RGB_YUV ")[1].Split(',')[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            byte[] wanted = [.. printed[n + 3].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(value => Convert.ToByte(value, 16))];
            byte[] data = Data(printed[n].StartsWith("table RGB twice", StringComparison.Ordinal));
            Assert.Equal(wanted, new ColorConverter(setting, false).Convert(data));
            ++tables;
        }
        Assert.Equal(24, tables);
    }

    /// <summary>The sketch's 256 bytes: every table starts the generator again.</summary>
    static byte[] Data(bool twice)
    {
        var data = new byte[256];
        uint x = 1;
        for (int n = 0; data.Length > n; ++n)
        {
            if (twice && 0 != (n & 2))
            {
                data[n] = data[n - 2];
                continue;
            }
            x = 1103515245 * x + 12345;
            data[n] = (byte)(x >> 16);
        }
        return data;
    }

    static (string[] Measured, string[] Said) Run(string sketch, string printed, string first)
    {
        string? folder = Environment.GetEnvironmentVariable("UBOARDSIM_FEATHER_LCD_CAM_SKETCHES");
        Assert.SkipUnless(null != folder && Directory.Exists(folder), "UBOARDSIM_FEATHER_LCD_CAM_SKETCHES does not name the sketches' folder.");
        string[] said = [.. FeatherMeasurement.RunProgram(Path.Combine(folder!, sketch + ".ino.merged.bin"), first, "done").TakeWhile(line => "done" != line)];
        string[] measured = [.. FeatherMeasurement.Printed(Folder, printed).Select(line => line.TrimEnd()).SkipWhile(line => first != line).TakeWhile(line => "done" != line)];
        Assert.Equal(measured.Length, said.Length);
        return (measured, said);
    }

    [Fact(DisplayName = "ESP32-S3: the camera's bytes, descriptors, and interrupts are a real Feather's, clock by clock")]
    public void CameraAsMeasured()
    {
        var (measured, said) = Run("S3Camera", Camera, "ESP32-S3 camera controller");
        Assert.Equal(measured, said);
    }

    [Fact(DisplayName = "ESP32-S3: the LCD's lines change as a real Feather's in i80 and RGB modes")]
    public void LcdAsMeasured()
    {
        var (measured, said) = Run("S3LcdCam", Lcd, "ESP32-S3 LCD controller");
        string setting = "";
        for (int n = 0; measured.Length > n; ++n)
        {
            if (!measured[n].StartsWith("  ", StringComparison.Ordinal)) setting = measured[n];
            // As GAPS.md S3-17 says: LCD_CK_OUT_EDGE with LCD_CK_IDLE_EDGE, and the converted bytes after the sixteenth.
            if (setting.Contains("all with DC, idle high", StringComparison.Ordinal) && measured[n].StartsWith("  PCLK", StringComparison.Ordinal)) continue;
            string wanted = measured[n], had = said[n];
            if (setting.Contains(" to ", StringComparison.Ordinal) && wanted.StartsWith("  data", StringComparison.Ordinal))
            {
                wanted = wanted[..wanted.LastIndexOf(' ')];
                had = string.Join(' ', had.Split(' ').Take(wanted.Split(' ').Length));
            }
            // What the lines hold when the program stops the frames depends on the moment.
            if (setting.StartsWith("  after", StringComparison.Ordinal) || "  after LCD_START is cleared:" == wanted)
            {
                setting = "  after";
                if (!wanted.StartsWith("  TRANS_DONE", StringComparison.Ordinal)) continue;
            }
            Assert.True(Time().Replace(wanted, "#") == Time().Replace(had, "#"), $"{setting}\n{had}\nwhere the board printed\n{wanted}");
            var (a, b) = (Times(wanted), Times(had));
            for (int time = 0; a.Length > time; ++time)
                Assert.True(0.4 >= Math.Abs(a[time] - b[time]), $"{setting}\n{had}\nwhere the board printed\n{wanted}");
        }

        static double[] Times(string line) => [.. Time().Matches(line).Select(match => double.Parse(match.Value, CultureInfo.InvariantCulture))];
    }
}
