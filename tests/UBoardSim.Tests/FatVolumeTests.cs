// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Components.Storage;

namespace UBoardSim.Tests;

/// <summary>The FAT file system that holds CircuitPython's CIRCUITPY drive, in a 960 KB region as on the Feather, and
/// FAT32 as on the DLC32's microSD card.</summary>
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

    [Fact(DisplayName = "FAT: on a whole disk, the file system is found in the first partition of a master boot record")]
    public void OpenOnDiskWithMasterBootRecord()
    {
        var (image, volume) = Fresh();
        volume.WriteAllText("code.py", "print(1)\n");
        var disk = new byte[512 + image.Length];
        image.CopyTo(disk, 512);
        disk[0x1C2] = 0x01;                                          // FAT12
        BitConverter.GetBytes(1).CopyTo(disk, 0x1C6);                // first sector
        BitConverter.GetBytes(image.Length / 512).CopyTo(disk, 0x1CA);
        disk[510] = 0x55;
        disk[511] = 0xAA;
        Assert.Equal("print(1)\n", FatVolume.OnDisk(disk).ReadAllText("code.py"));
        Assert.Equal("print(1)\n", FatVolume.OnDisk(image).ReadAllText("code.py"));
    }

    [Fact(DisplayName = "FAT32: a 64 MB card is FAT32 with its root in cluster 2, takes files past cluster 65535, and refuses one too large without changing, and has a FAT entry for every cluster")]
    public void Fat32()
    {
        var image = new byte[64 << 20];
        var volume = new FatVolume(image, 0, image.Length);
        volume.FormatFat32("DLC32");
        Assert.Equal("FAT32   ", Encoding.ASCII.GetString(image, 82, 8));
        Assert.Equal(0, BitConverter.ToUInt16(image, 22));      // no 16-bit FAT size
        Assert.Equal(2u, BitConverter.ToUInt32(image, 44));     // root cluster
        Assert.Equal(1, image[13]);                             // one sector per cluster gives 130,000 clusters
        Assert.Equal(image.AsSpan(0, 512).ToArray(), image.AsSpan(6 * 512, 512).ToArray());
        Assert.Empty(volume.List());
        long empty = volume.FreeBytes;

        // 40 MB takes 81,920 clusters, so the files after it start past cluster 65535 and need the entry's high word.
        var big = new byte[40 << 20];
        new Random(2).NextBytes(big);
        volume.WriteAllBytes("big.bin", big);
        volume.WriteAllText("jobs/A long job name.gcode", "G1 X1 F600\n");
        for (int i = 0; 100 > i; ++i) volume.WriteAllText($"root{i}.nc", $"G0 X{i}\n");
        var reopened = new FatVolume(image, 0, image.Length);
        Assert.Equal(big, reopened.ReadAllBytes("big.bin"));
        Assert.Equal("G1 X1 F600\n", reopened.ReadAllText("jobs/a long job name.gcode"));
        Assert.Equal(102, reopened.List().Count);
        Assert.Equal("G0 X99\n", reopened.ReadAllText("root99.nc"));
        // FSInfo's free count and next free cluster are marked unknown for FatFs to count again.
        Assert.Equal(0xFFFF_FFFFu, BitConverter.ToUInt32(image, 512 + 488));

        var before = (byte[])image.Clone();
        Assert.Throws<IOException>(() => reopened.WriteAllBytes("huge.bin", new byte[30 << 20]));
        Assert.Equal(before, image);
        long free = reopened.FreeBytes;
        Assert.True(reopened.Delete("big.bin"));
        Assert.Equal(free + big.Length, reopened.FreeBytes);
        // Every cluster has its FAT entry, as FatFs requires of the FAT's size.
        long clusters = (image.Length / 512 - 32 - 2 * BitConverter.ToUInt32(image, 36)) / image[13];
        Assert.True((clusters + 2) * 4 <= BitConverter.ToUInt32(image, 36) * 512L);
        Assert.InRange(empty, 60L << 20, 64L << 20);
        Assert.Throws<ArgumentException>(() => new FatVolume(new byte[16 << 20], 0, 16 << 20).FormatFat32("SMALL"));
    }
}
