// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Buffers.Binary;
using System.Text;

namespace UBoardSim.Components.Storage;

/// <summary>An entry of a FAT directory listing.</summary>
public sealed record FatEntry(string Name, bool IsDirectory, int Size);

/// <summary>
/// A FAT12, FAT16, or FAT32 file system in a region of memory, such as the CIRCUITPY drive in the flash of a
/// CircuitPython board or a microSD card: format it, list directories, and read, write, and delete files and directories by path ("lib/foo.py").
/// Names longer than 8.3 or in mixed case get long file name entries. Paths are matched without regard to case.
/// Timestamps are fixed at <see cref="Timestamp"/>, so that the same files give the same image.
/// </summary>
public sealed class FatVolume
{
    const int EntrySize = 32;
    const byte AttributeVolume = 0x08, AttributeDirectory = 0x10, AttributeArchive = 0x20, AttributeLongName = 0x0F;
    const byte Deleted = 0xE5;

    readonly byte[] image;
    readonly int baseOffset;
    readonly int length;
    int bytesPerSector, sectorsPerCluster, reservedSectors, fatCount, rootEntries, sectorsPerFat, totalSectors;
    int clusterCount;
    bool fat16, fat32;
    int rootCluster, fsInfoSector;

    /// <summary>The time written into new directory entries.</summary>
    public DateTime Timestamp { get; set; } = new(2026, 1, 1);

    /// <summary>Opens the file system in <paramref name="image"/> at <paramref name="offset"/>. Call
    /// <see cref="Format"/> first if the region holds none.</summary>
    public FatVolume(byte[] image, int offset, int length)
    {
        this.image = image;
        baseOffset = offset;
        this.length = length;
        if (IsFormatted) ReadBootSector();
    }

    /// <summary>
    /// Opens the file system on a whole disk: at its start, or, if the disk starts with a master boot record instead
    /// (as the disk CircuitPython presents over USB does), in its first partition.
    /// </summary>
    public static FatVolume OnDisk(byte[] disk)
    {
        var whole = new FatVolume(disk, 0, disk.Length);
        if (whole.IsFormatted || 512 > disk.Length || 0x55 != disk[510] || 0xAA != disk[511]) return whole;
        // Partition entry 1 at 0x1BE: type at +4, first sector at +8, sector count at +12.
        long first = BinaryPrimitives.ReadUInt32LittleEndian(disk.AsSpan(0x1C6)) * 512L;
        long count = BinaryPrimitives.ReadUInt32LittleEndian(disk.AsSpan(0x1CA)) * 512L;
        if (0 == disk[0x1C2] || 0 >= first || disk.Length < first + count) return whole;
        return new FatVolume(disk, (int)first, (int)count);
    }

    Span<byte> Bytes(long at, int count) => image.AsSpan(baseOffset + (int)at, count);

    /// <summary>The region starts with a FAT boot sector (the 0x55AA signature and 512-byte sectors).</summary>
    public bool IsFormatted =>
        512 <= length && 0x55 == image[baseOffset + 510] && 0xAA == image[baseOffset + 511]
        && 512 == BinaryPrimitives.ReadUInt16LittleEndian(image.AsSpan(baseOffset + 11));

    /// <summary>
    /// Writes an empty file system over the whole region, with the layout FatFs chooses for CircuitPython's drive:
    /// 512-byte sectors, one sector per cluster, one FAT, and 512 root directory entries, and the volume label. The
    /// rest of the region is filled with <paramref name="fill"/> (0xFF, as erased flash reads).
    /// </summary>
    public void Format(string label = "CIRCUITPY", byte fill = 0xFF)
    {
        Bytes(0, length).Fill(fill);
        int sectors = length / 512;
        Bytes(0, 512 * 2).Clear();
        var boot = Bytes(0, 512);
        boot[0] = 0xEB; boot[1] = 0xFE; boot[2] = 0x90;
        Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(boot[3..]);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[11..], 512);
        boot[13] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[14..], 1);
        boot[16] = 1;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[17..], 512);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[19..], (ushort)Math.Min(sectors, 0xFFFF));
        boot[21] = 0xF8;
        // Clusters and FAT size: solve for the FAT that covers the clusters left after it and the root directory.
        int rootSectors = 512 * EntrySize / 512;
        int fatSectors = 1;
        bool sixteen = false;
        for (int pass = 0; 8 > pass; ++pass)
        {
            int clusters = sectors - 1 - fatSectors - rootSectors;
            sixteen = 4085 <= clusters;
            int fatBytes = sixteen ? (clusters + 2) * 2 : ((clusters + 2) * 3 + 1) / 2;
            fatSectors = (fatBytes + 511) / 512;
        }
        BinaryPrimitives.WriteUInt16LittleEndian(boot[22..], (ushort)fatSectors);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[24..], 63);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[26..], 255);
        boot[36] = 0x80;
        boot[38] = 0x29;
        BinaryPrimitives.WriteUInt32LittleEndian(boot[39..], 0x2026_0101);
        Encoding.ASCII.GetBytes("NO NAME    ").CopyTo(boot[43..]);
        Encoding.ASCII.GetBytes(sixteen ? "FAT16   " : "FAT12   ").CopyTo(boot[54..]);
        boot[510] = 0x55; boot[511] = 0xAA;
        ReadBootSector();
        Bytes(FatOffset, sectorsPerFat * bytesPerSector).Clear();
        Bytes(RootOffset, rootEntries * EntrySize).Clear();
        SetFat(0, fat16 ? 0xFFF8 : 0xFF8);
        SetFat(1, fat16 ? 0xFFFF : 0xFFF);
        var volume = Bytes(RootOffset, EntrySize);
        Encoding.ASCII.GetBytes(label.ToUpperInvariant().PadRight(11)[..11]).CopyTo(volume);
        volume[11] = AttributeVolume;
        WriteTimes(volume);
    }

    /// <summary>
    /// Writes an empty FAT32 file system over the whole region, as a card's FAT32 format lays it out: 512-byte sectors,
    /// 32 reserved sectors with the FSInfo sector at 1 and the boot sector's backup at 6, two FATs, the root directory
    /// in cluster 2, and clusters of up to 8 sectors, as large as leaves at least 65,525 of them (the fewest FAT32
    /// has). Like a quick format, it clears only the reserved sectors, the FATs, and the root directory's cluster;
    /// the data clusters keep whatever they held. The region must be at least about 33 MB.
    /// </summary>
    public void FormatFat32(string label)
    {
        int sectors = length / 512;
        const int Reserved = 32, Fats = 2;
        int sectorsPerCluster = 8, fatSectors = 0, clusters = 0;
        for (; 1 <= sectorsPerCluster; sectorsPerCluster /= 2)
        {
            // The smallest FAT that holds an entry for every cluster left after the FATs, as FatFs checks on mounting.
            fatSectors = 1;
            while (true)
            {
                clusters = (sectors - Reserved - Fats * fatSectors) / sectorsPerCluster;
                if ((long)(clusters + 2) * 4 <= (long)fatSectors * 512) break;
                ++fatSectors;
            }
            if (65525 <= clusters) break;
        }
        if (65525 > clusters) throw new ArgumentException("The region is too small for FAT32.");
        Bytes(0, (Reserved + Fats * fatSectors + sectorsPerCluster) * 512).Clear();
        var boot = Bytes(0, 512);
        boot[0] = 0xEB; boot[1] = 0x58; boot[2] = 0x90;
        Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(boot[3..]);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[11..], 512);
        boot[13] = (byte)sectorsPerCluster;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[14..], Reserved);
        boot[16] = Fats;
        boot[21] = 0xF8;
        BinaryPrimitives.WriteUInt16LittleEndian(boot[24..], 63);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[26..], 255);
        BinaryPrimitives.WriteUInt32LittleEndian(boot[32..], (uint)sectors);
        BinaryPrimitives.WriteUInt32LittleEndian(boot[36..], (uint)fatSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(boot[44..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[48..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(boot[50..], 6);
        boot[64] = 0x80;
        boot[66] = 0x29;
        BinaryPrimitives.WriteUInt32LittleEndian(boot[67..], 0x2026_0101);
        Encoding.ASCII.GetBytes(label.ToUpperInvariant().PadRight(11)[..11]).CopyTo(boot[71..]);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(boot[82..]);
        boot[510] = 0x55; boot[511] = 0xAA;
        boot.CopyTo(Bytes(6 * 512, 512));
        var info = Bytes(512, 512);
        BinaryPrimitives.WriteUInt32LittleEndian(info, 0x4161_5252);
        BinaryPrimitives.WriteUInt32LittleEndian(info[484..], 0x6141_7272);
        BinaryPrimitives.WriteUInt32LittleEndian(info[508..], 0xAA55_0000);
        info.CopyTo(Bytes(7 * 512, 512));
        ReadBootSector();
        InvalidateFsInfo();
        SetFat(0, 0x0FFF_FFF8);
        SetFat(1, 0x0FFF_FFFF);
        SetFat(2, 0x0FFF_FFFF);
        var volume = Bytes(ClusterOffset(2), EntrySize);
        Encoding.ASCII.GetBytes(label.ToUpperInvariant().PadRight(11)[..11]).CopyTo(volume);
        volume[11] = AttributeVolume;
        WriteTimes(volume);
    }

    /// <summary>Marks the FAT32 FSInfo sector's free cluster count and next free cluster unknown, so that FatFs counts
    /// them again after this class changes the FAT.</summary>
    void InvalidateFsInfo()
    {
        if (!fat32 || 0 == fsInfoSector) return;
        var info = Bytes((long)fsInfoSector * bytesPerSector, 512);
        if (0x4161_5252 != BinaryPrimitives.ReadUInt32LittleEndian(info)) return;
        BinaryPrimitives.WriteUInt32LittleEndian(info[488..], 0xFFFF_FFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(info[492..], 0xFFFF_FFFF);
    }

    void ReadBootSector()
    {
        var boot = Bytes(0, 512);
        bytesPerSector = BinaryPrimitives.ReadUInt16LittleEndian(boot[11..]);
        sectorsPerCluster = boot[13];
        reservedSectors = BinaryPrimitives.ReadUInt16LittleEndian(boot[14..]);
        fatCount = boot[16];
        rootEntries = BinaryPrimitives.ReadUInt16LittleEndian(boot[17..]);
        totalSectors = BinaryPrimitives.ReadUInt16LittleEndian(boot[19..]);
        if (0 == totalSectors) totalSectors = (int)BinaryPrimitives.ReadUInt32LittleEndian(boot[32..]);
        sectorsPerFat = BinaryPrimitives.ReadUInt16LittleEndian(boot[22..]);
        if (0 == sectorsPerFat) sectorsPerFat = (int)BinaryPrimitives.ReadUInt32LittleEndian(boot[36..]);
        int rootSectors = (rootEntries * EntrySize + bytesPerSector - 1) / bytesPerSector;
        int dataSectors = totalSectors - reservedSectors - fatCount * sectorsPerFat - rootSectors;
        clusterCount = dataSectors / sectorsPerCluster;
        // The cluster count decides the type, as Microsoft's FAT specification says.
        fat32 = 65525 <= clusterCount;
        fat16 = !fat32 && 4085 <= clusterCount;
        rootCluster = fat32 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(boot[44..]) : 0;
        fsInfoSector = fat32 ? BinaryPrimitives.ReadUInt16LittleEndian(boot[48..]) : 0;
    }

    long FatOffset => (long)reservedSectors * bytesPerSector;
    long RootOffset => FatOffset + (long)fatCount * sectorsPerFat * bytesPerSector;
    long DataOffset => RootOffset + (long)((rootEntries * EntrySize + bytesPerSector - 1) / bytesPerSector) * bytesPerSector;
    int ClusterBytes => sectorsPerCluster * bytesPerSector;
    long ClusterOffset(int cluster) => DataOffset + (long)(cluster - 2) * ClusterBytes;
    int EndOfChain => fat32 ? 0x0FFF_FFF8 : fat16 ? 0xFFF8 : 0xFF8;

    int GetFat(int cluster)
    {
        if (fat32) return (int)(BinaryPrimitives.ReadUInt32LittleEndian(Bytes(FatOffset + (long)cluster * 4, 4)) & 0x0FFF_FFFF);
        if (fat16) return BinaryPrimitives.ReadUInt16LittleEndian(Bytes(FatOffset + cluster * 2, 2));
        var pair = Bytes(FatOffset + cluster * 3 / 2, 2);
        int value = pair[0] | pair[1] << 8;
        return 0 != (cluster & 1) ? value >> 4 : value & 0xFFF;
    }

    void SetFat(int cluster, int value)
    {
        for (int copy = 0; fatCount > copy; ++copy)
        {
            long fat = FatOffset + (long)copy * sectorsPerFat * bytesPerSector;
            if (fat32)
            {
                // The top four bits are reserved and kept.
                var entry = Bytes(fat + (long)cluster * 4, 4);
                uint kept = BinaryPrimitives.ReadUInt32LittleEndian(entry) & 0xF000_0000;
                BinaryPrimitives.WriteUInt32LittleEndian(entry, kept | ((uint)value & 0x0FFF_FFFF));
                continue;
            }
            if (fat16)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(Bytes(fat + cluster * 2, 2), (ushort)value);
                continue;
            }
            var pair = Bytes(fat + cluster * 3 / 2, 2);
            if (0 != (cluster & 1))
            {
                pair[0] = (byte)((pair[0] & 0x0F) | (value << 4));
                pair[1] = (byte)(value >> 4);
            }
            else
            {
                pair[0] = (byte)value;
                pair[1] = (byte)((pair[1] & 0xF0) | ((value >> 8) & 0x0F));
            }
        }
    }

    List<int> Chain(int first)
    {
        var chain = new List<int>();
        for (int c = first; 2 <= c && clusterCount + 2 > c && chain.Count <= clusterCount; c = GetFat(c)) chain.Add(c);
        return chain;
    }

    void FreeChain(int first)
    {
        foreach (int c in Chain(first)) SetFat(c, 0);
        InvalidateFsInfo();
    }

    /// <summary>Allocates <paramref name="count"/> free clusters, chained in order, cleared to zero. Returns the
    /// first, or 0 for none.</summary>
    int Allocate(int count)
    {
        if (0 == count) return 0;
        var found = new List<int>(count);
        for (int c = 2; clusterCount + 2 > c && count > found.Count; ++c)
            if (0 == GetFat(c)) found.Add(c);
        if (count > found.Count) throw new IOException("The drive is full.");
        InvalidateFsInfo();
        for (int i = 0; count > i; ++i)
        {
            SetFat(found[i], count - 1 > i ? found[i + 1] : EndOfChain | 0xF);
            Bytes(ClusterOffset(found[i]), ClusterBytes).Clear();
        }
        return found[0];
    }

    /// <summary>Free space in bytes.</summary>
    public long FreeBytes
    {
        get
        {
            long free = 0;
            for (int c = 2; clusterCount + 2 > c; ++c)
                if (0 == GetFat(c)) free += ClusterBytes;
            return free;
        }
    }

    // A directory is the root (cluster 0: a fixed area, or on FAT32 the chain from the root cluster) or a cluster
    // chain; its entries are addressed by byte offsets in the image.

    int DirectoryChain(int directoryCluster) => 0 == directoryCluster && fat32 ? rootCluster : directoryCluster;

    List<long> EntrySlots(int directoryCluster)
    {
        var slots = new List<long>();
        if (0 == directoryCluster && !fat32)
        {
            for (int i = 0; rootEntries > i; ++i) slots.Add(RootOffset + (long)i * EntrySize);
            return slots;
        }
        foreach (int c in Chain(DirectoryChain(directoryCluster)))
            for (int i = 0; ClusterBytes / EntrySize > i; ++i) slots.Add(ClusterOffset(c) + (long)i * EntrySize);
        return slots;
    }

    sealed record Found(string Name, long Slot, List<long> LongSlots, byte Attributes, int Cluster, int Size);

    IEnumerable<Found> Entries(int directoryCluster)
    {
        var longSlots = new List<long>();
        var longName = new SortedDictionary<int, string>();
        foreach (long slot in EntrySlots(directoryCluster))
        {
            var e = Bytes(slot, EntrySize).ToArray();
            if (0 == e[0]) yield break;
            if (Deleted == e[0])
            {
                longSlots.Clear();
                longName.Clear();
                continue;
            }
            if (AttributeLongName == e[11])
            {
                if (0 != (e[0] & 0x40))
                {
                    longSlots.Clear();
                    longName.Clear();
                }
                longSlots.Add(slot);
                var units = new char[13];
                int[] positions = [1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30];
                int n = 0;
                foreach (int p in positions)
                {
                    char ch = (char)(e[p] | e[p + 1] << 8);
                    if ('\0' == ch || '￿' == ch) break;
                    units[n++] = ch;
                }
                longName[e[0] & 0x1F] = new string(units, 0, n);
                continue;
            }
            if (0 != (e[11] & AttributeVolume))
            {
                longSlots.Clear();
                longName.Clear();
                continue;
            }
            string name = 0 < longName.Count ? string.Concat(longName.Values) : ShortName(e);
            int cluster = BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(26))
                | (fat32 ? BinaryPrimitives.ReadUInt16LittleEndian(e.AsSpan(20)) << 16 : 0);
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(e.AsSpan(28));
            yield return new Found(name, slot, [.. longSlots], e[11], cluster, size);
            longSlots.Clear();
            longName.Clear();
        }
    }

    static string ShortName(byte[] e)
    {
        string baseName = Encoding.ASCII.GetString(e, 0, 8).TrimEnd();
        string extension = Encoding.ASCII.GetString(e, 8, 3).TrimEnd();
        if (0x05 == e[0]) baseName = "å" + baseName[1..];
        // Windows NT case bits: base name (0x08) and extension (0x10) in lower case.
        if (0 != (e[12] & 0x08)) baseName = baseName.ToLowerInvariant();
        if (0 != (e[12] & 0x10)) extension = extension.ToLowerInvariant();
        return 0 == extension.Length ? baseName : baseName + "." + extension;
    }

    static string[] Split(string path) =>
        path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The directory's first cluster (0 for the root), or -1 if the path does not name a directory.</summary>
    int FindDirectory(IEnumerable<string> parts)
    {
        int cluster = 0;
        foreach (string part in parts)
        {
            var entry = Entries(cluster).FirstOrDefault(f => Same(f.Name, part));
            if (null == entry || 0 == (entry.Attributes & AttributeDirectory)) return -1;
            cluster = entry.Cluster;
        }
        return cluster;
    }

    static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    Found? FindEntry(string path, out int directoryCluster)
    {
        var parts = Split(path);
        directoryCluster = FindDirectory(parts[..^1]);
        if (0 > directoryCluster || 0 == parts.Length) return null;
        return Entries(directoryCluster).FirstOrDefault(f => Same(f.Name, parts[^1]));
    }

    /// <summary>The entries of a directory ("" or "/" for the root), without "." and "..".</summary>
    public IReadOnlyList<FatEntry> List(string path = "")
    {
        int cluster = FindDirectory(Split(path));
        if (0 > cluster) throw new DirectoryNotFoundException(path);
        return Entries(cluster)
            .Where(f => "." != f.Name && ".." != f.Name)
            .Select(f => new FatEntry(f.Name, 0 != (f.Attributes & AttributeDirectory), f.Size))
            .ToList();
    }

    /// <summary>Everything under a directory ("" for the root), as paths with "/" between their parts: each directory
    /// before its contents, in directory order.</summary>
    public IReadOnlyList<(string Path, FatEntry Entry)> ListAll(string path = "")
    {
        var all = new List<(string, FatEntry)>();
        string prefix = path.Trim('/');
        foreach (var entry in List(prefix))
        {
            string full = 0 == prefix.Length ? entry.Name : prefix + "/" + entry.Name;
            all.Add((full, entry));
            if (entry.IsDirectory) all.AddRange(ListAll(full));
        }
        return all;
    }

    public bool FileExists(string path) => FindEntry(path, out _) is { } f && 0 == (f.Attributes & AttributeDirectory);

    public bool DirectoryExists(string path) => 0 <= FindDirectory(Split(path));

    public byte[] ReadAllBytes(string path)
    {
        var entry = FindEntry(path, out _);
        if (null == entry || 0 != (entry.Attributes & AttributeDirectory)) throw new FileNotFoundException(path);
        var data = new byte[entry.Size];
        int done = 0;
        foreach (int c in Chain(entry.Cluster))
        {
            if (data.Length <= done) break;
            int count = Math.Min(ClusterBytes, data.Length - done);
            Bytes(ClusterOffset(c), count).CopyTo(data.AsSpan(done));
            done += count;
        }
        return data;
    }

    public string ReadAllText(string path) => Encoding.UTF8.GetString(ReadAllBytes(path));

    /// <summary>Creates or replaces a file, creating the directories on its path. A file larger than the free space
    /// (with the space of the file it replaces) is refused with an <see cref="IOException"/> before anything changes.
    /// </summary>
    public void WriteAllBytes(string path, ReadOnlySpan<byte> data)
    {
        var parts = Split(path);
        int directory = CreateDirectories(parts[..^1]);
        var existing = Entries(directory).FirstOrDefault(f => Same(f.Name, parts[^1]));
        if (null != existing && 0 != (existing.Attributes & AttributeDirectory))
            throw new IOException($"{path} is a directory.");
        int needed = (data.Length + ClusterBytes - 1) / ClusterBytes;
        // Refused before anything changes when it cannot fit, counting the clusters the old file frees.
        if (needed > FreeBytes / ClusterBytes + (null == existing ? 0 : Chain(existing.Cluster).Count))
            throw new IOException("The drive is full.");
        if (null != existing) FreeChain(existing.Cluster);
        int first = Allocate(needed);
        int done = 0;
        foreach (int c in Chain(first))
        {
            int count = Math.Min(ClusterBytes, data.Length - done);
            data.Slice(done, count).CopyTo(Bytes(ClusterOffset(c), count));
            done += count;
        }
        if (null != existing)
        {
            var e = Bytes(existing.Slot, EntrySize);
            SetCluster(e, first);
            BinaryPrimitives.WriteUInt32LittleEndian(e[28..], (uint)data.Length);
            e[11] |= AttributeArchive;
            WriteTimes(e);
        }
        else AddEntry(directory, parts[^1], AttributeArchive, first, data.Length);
    }

    public void WriteAllText(string path, string text) => WriteAllBytes(path, Encoding.UTF8.GetBytes(text));

    /// <summary>Creates a directory and its parents if they do not exist.</summary>
    public void CreateDirectory(string path) => CreateDirectories(Split(path));

    int CreateDirectories(IEnumerable<string> parts)
    {
        int cluster = 0;
        foreach (string part in parts)
        {
            var entry = Entries(cluster).FirstOrDefault(f => Same(f.Name, part));
            if (null != entry)
            {
                if (0 == (entry.Attributes & AttributeDirectory)) throw new IOException($"{part} is a file.");
                cluster = entry.Cluster;
                continue;
            }
            int created = Allocate(1);
            var dot = Bytes(ClusterOffset(created), EntrySize);
            Encoding.ASCII.GetBytes(".          ").CopyTo(dot);
            dot[11] = AttributeDirectory;
            SetCluster(dot, created);
            WriteTimes(dot);
            var dotdot = Bytes(ClusterOffset(created) + EntrySize, EntrySize);
            Encoding.ASCII.GetBytes("..         ").CopyTo(dotdot);
            dotdot[11] = AttributeDirectory;
            SetCluster(dotdot, cluster);
            WriteTimes(dotdot);
            AddEntry(cluster, part, AttributeDirectory, created, 0);
            cluster = created;
        }
        return cluster;
    }

    /// <summary>Deletes a file, or a directory with everything in it. Returns false if nothing is at the path.</summary>
    public bool Delete(string path)
    {
        var entry = FindEntry(path, out _);
        if (null == entry) return false;
        if (0 != (entry.Attributes & AttributeDirectory))
            foreach (var child in Entries(entry.Cluster).Where(f => "." != f.Name && ".." != f.Name).ToList())
                Delete(path.TrimEnd('/') + "/" + child.Name);
        if (0 != entry.Cluster) FreeChain(entry.Cluster);
        foreach (long slot in entry.LongSlots.Append(entry.Slot)) image[baseOffset + slot] = Deleted;
        return true;
    }

    /// <summary>Writes a directory entry's first cluster: the low 16 bits at 26, and on FAT32 the high 16 bits at 20.
    /// </summary>
    void SetCluster(Span<byte> e, int cluster)
    {
        BinaryPrimitives.WriteUInt16LittleEndian(e[26..], (ushort)cluster);
        if (fat32) BinaryPrimitives.WriteUInt16LittleEndian(e[20..], (ushort)(cluster >> 16));
    }

    void WriteTimes(Span<byte> e)
    {
        var t = Timestamp;
        ushort time = (ushort)(t.Hour << 11 | t.Minute << 5 | t.Second / 2);
        ushort date = (ushort)((t.Year - 1980) << 9 | t.Month << 5 | t.Day);
        BinaryPrimitives.WriteUInt16LittleEndian(e[14..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(e[16..], date);
        BinaryPrimitives.WriteUInt16LittleEndian(e[18..], date);
        BinaryPrimitives.WriteUInt16LittleEndian(e[22..], time);
        BinaryPrimitives.WriteUInt16LittleEndian(e[24..], date);
    }

    const string ShortNameCharacters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789!#$%&'()-@^_`{}~";

    /// <summary>The 8.3 name for <paramref name="name"/>, its NT case bits, and whether it needs long name entries.
    /// </summary>
    (byte[] Short, byte CaseBits, bool NeedsLong) MakeShortName(int directory, string name)
    {
        int dot = name.LastIndexOf('.');
        string baseName = 0 < dot ? name[..dot] : name;
        string extension = 0 < dot ? name[(dot + 1)..] : "";
        bool fits = 1 <= baseName.Length && 8 >= baseName.Length && 3 >= extension.Length
            && (baseName + extension).ToUpperInvariant().All(ShortNameCharacters.Contains);
        bool baseLower = baseName == baseName.ToLowerInvariant(), baseUpper = baseName == baseName.ToUpperInvariant();
        bool extLower = extension == extension.ToLowerInvariant(), extUpper = extension == extension.ToUpperInvariant();
        if (fits && (baseLower || baseUpper) && (extLower || extUpper))
        {
            byte caseBits = (byte)((baseLower && !baseUpper ? 0x08 : 0) | (extLower && !extUpper ? 0x10 : 0));
            return (Pack(baseName.ToUpperInvariant(), extension.ToUpperInvariant()), caseBits, false);
        }
        string Clean(string s) => new(s.ToUpperInvariant().Where(ShortNameCharacters.Contains).ToArray());
        string stem = Clean(baseName.Replace(" ", "").Replace(".", ""));
        string ext = Clean(extension);
        if (3 < ext.Length) ext = ext[..3];
        var taken = Entries(directory).Select(f => Bytes(f.Slot, 11).ToArray()).ToList();
        for (int n = 1; 1_000_000 > n; ++n)
        {
            string tail = "~" + n;
            string candidate = (stem.Length + tail.Length > 8 ? stem[..(8 - tail.Length)] : stem) + tail;
            var packed = Pack(candidate, ext);
            if (!taken.Any(t => t.AsSpan().SequenceEqual(packed))) return (packed, 0, true);
        }
        throw new IOException("No short name is free.");
    }

    static byte[] Pack(string baseName, string extension)
    {
        var packed = Encoding.ASCII.GetBytes(baseName.PadRight(8)[..8] + extension.PadRight(3)[..3]);
        if (0xE5 == packed[0]) packed[0] = 0x05;
        return packed;
    }

    static byte Checksum(ReadOnlySpan<byte> shortName)
    {
        byte sum = 0;
        foreach (byte b in shortName[..11]) sum = (byte)(((sum & 1) << 7) + (sum >> 1) + b);
        return sum;
    }

    void AddEntry(int directory, string name, byte attributes, int cluster, int size)
    {
        var (shortName, caseBits, needsLong) = MakeShortName(directory, name);
        int longCount = needsLong ? (name.Length + 12) / 13 : 0;
        long[] slots = FreeSlots(directory, longCount + 1);
        byte checksum = Checksum(shortName);
        for (int k = 0; longCount > k; ++k)
        {
            // Long name entries come last part first; part numbers count from 1, the last part marked with 0x40.
            int part = longCount - k;
            var e = Bytes(slots[k], EntrySize);
            e.Clear();
            e[0] = (byte)(part | (longCount == part ? 0x40 : 0));
            e[11] = AttributeLongName;
            e[13] = checksum;
            int[] positions = [1, 3, 5, 7, 9, 14, 16, 18, 20, 22, 24, 28, 30];
            for (int j = 0; 13 > j; ++j)
            {
                int index = (part - 1) * 13 + j;
                ushort unit = index < name.Length ? name[index] : index == name.Length ? (ushort)0 : (ushort)0xFFFF;
                BinaryPrimitives.WriteUInt16LittleEndian(e[positions[j]..], unit);
            }
        }
        var entry = Bytes(slots[longCount], EntrySize);
        entry.Clear();
        shortName.CopyTo(entry);
        entry[11] = attributes;
        entry[12] = caseBits;
        SetCluster(entry, cluster);
        BinaryPrimitives.WriteUInt32LittleEndian(entry[28..], (uint)size);
        WriteTimes(entry);
    }

    /// <summary>Finds <paramref name="count"/> consecutive free entry slots, extending a subdirectory by a cluster
    /// if needed.</summary>
    long[] FreeSlots(int directory, int count)
    {
        while (true)
        {
            var slots = EntrySlots(directory);
            int run = 0;
            for (int i = 0; slots.Count > i; ++i)
            {
                byte first = image[baseOffset + slots[i]];
                if (0 == first || Deleted == first)
                {
                    if (count == ++run) return slots.GetRange(i - count + 1, count).ToArray();
                }
                else run = 0;
            }
            if (0 == directory && !fat32) throw new IOException("The root directory is full.");
            var chain = Chain(DirectoryChain(directory));
            int added = Allocate(1);
            SetFat(chain[^1], added);
        }
    }
}
