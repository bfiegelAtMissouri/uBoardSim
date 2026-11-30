// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Storage;

namespace UBoardSim.Tests;

/// <summary>The FAT file system that holds CircuitPython's CIRCUITPY drive, in a 960 KB region as on the Feather.</summary>
public class FatVolumeTests
{
    static (byte[] Image, FatVolume Volume) Fresh()
    {
        var image = new byte[0xF0000];
        var volume = new FatVolume(image, 0, image.Length);
        volume.Format();
        return (image, volume);
    }

    [Fact(DisplayName = "FAT: a formatted 960 KB drive is FAT12 with CircuitPython's layout and is empty")]
    public void FormatLayout()
    {
        var (image, volume) = Fresh();
        Assert.True(volume.IsFormatted);
        Assert.Equal("FAT12   ", Encoding.ASCII.GetString(image, 54, 8));
        Assert.Equal(512, BitConverter.ToUInt16(image, 17));   // root entries
        Assert.Equal(6, BitConverter.ToUInt16(image, 22));     // sectors per FAT
        Assert.Empty(volume.List());
        Assert.Equal(1881 * 512, volume.FreeBytes);
    }

    [Fact(DisplayName = "FAT: files and directories with long and short names are written, listed, read, replaced, and deleted")]
    public void WriteReadDelete()
    {
        var (image, volume) = Fresh();
        volume.WriteAllText("code.py", "print('hi')\n");
        var big = new byte[3000];
        new Random(1).NextBytes(big);
        volume.WriteAllBytes("lib/adafruit_display_text/label.py", big);
        for (int i = 0; 40 > i; ++i) volume.WriteAllText($"lib/many/file_number_{i}.py", $"# {i}\n");

        // A second view of the same bytes sees the same files.
        var again = new FatVolume(image, 0, image.Length);
        Assert.Equal("print('hi')\n", again.ReadAllText("CODE.PY"));
        Assert.Equal(big, again.ReadAllBytes("lib/adafruit_display_text/label.py"));
        Assert.Equal(["adafruit_display_text", "many"], again.List("lib").Select(e => e.Name));
        Assert.True(again.List("lib").All(e => e.IsDirectory));
        Assert.Equal(40, again.List("lib/many").Count);
        Assert.Equal("# 39\n", again.ReadAllText("lib/many/file_number_39.py"));

        long free = again.FreeBytes;
        again.WriteAllText("code.py", "x");
        Assert.Equal("x", again.ReadAllText("code.py"));
        Assert.Equal(free, again.FreeBytes);
        Assert.True(again.Delete("lib"));
        Assert.False(again.DirectoryExists("lib"));
        Assert.Equal(["code.py"], again.List().Select(e => e.Name));
        Assert.Equal(1880 * 512, again.FreeBytes);
    }
}
