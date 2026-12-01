// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App;

/// <summary>
/// Keeps a disk between sessions as an image in a file: the Feather's CIRCUITPY drive (an image of the drive's
/// partition), so a student's programs and libraries are there the next time the Feather window opens, and the MKS
/// DLC32's microSD card and flash. A sparse store keeps only the 64 KB chunks that hold something other than its fill
/// byte (0 for a card, 0xFF for erased flash), so a mostly empty disk takes little space: the file is "UBSPARSE", the
/// image's length (8 bytes), the fill byte, and then each other chunk's offset (8 bytes) and contents, little-endian.
/// </summary>
public sealed class DriveStore
{
    /// <summary>The folder: a uBoardSim/feather folder in the user's local application data.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "feather");

    public const string FileName = "CIRCUITPY.img";

    /// <summary>The DLC32's card: sdcard.img in a uBoardSim/dlc32 folder in the user's local application data.
    /// </summary>
    public static DriveStore Dlc32Card() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "dlc32"), "sdcard.sparse", true);

    /// <summary>The DLC32's flash: flash.sparse beside its card, erased bytes 0xFF.</summary>
    public static DriveStore Dlc32Flash() => new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "dlc32"), "flash.sparse", true, 0xFF);

    private const int ChunkSize = 64 * 1024;
    private static readonly byte[] SparseMagic = "UBSPARSE"u8.ToArray();

    public string Folder { get; }

    public string FilePath { get; }

    /// <summary>Whether the file keeps only the chunks that are not all <see cref="Fill"/>.</summary>
    public bool Sparse { get; }

    /// <summary>The byte a sparse store leaves out.</summary>
    public byte Fill { get; }

    /// <param name="folder">The folder; null for <see cref="DefaultFolder"/>.</param>
    /// <param name="fileName">The image's file name in the folder.</param>
    /// <param name="sparse">Whether to keep only the chunks that are not all <paramref name="fill"/>.</param>
    /// <param name="fill">The byte a sparse store leaves out.</param>
    public DriveStore(string? folder = null, string fileName = FileName, bool sparse = false, byte fill = 0)
    {
        Folder = folder ?? DefaultFolder;
        FilePath = Path.Combine(Folder, fileName);
        Sparse = sparse;
        Fill = fill;
    }

    /// <summary>The saved drive, or null if there is none or it cannot be read.</summary>
    public byte[]? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            if (!Sparse) return File.ReadAllBytes(FilePath);
            using var reader = new BinaryReader(File.OpenRead(FilePath));
            if (!reader.ReadBytes(SparseMagic.Length).AsSpan().SequenceEqual(SparseMagic)) return null;
            long length = reader.ReadInt64();
            if (0 > length || Array.MaxLength < length) return null;
            byte fill = reader.ReadByte();
            var image = new byte[length];
            if (0 != fill) Array.Fill(image, fill);
            while (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                long offset = reader.ReadInt64();
                if (0 > offset || length <= offset) return null;
                int count = (int)Math.Min(ChunkSize, length - offset);
                if (count != reader.Read(image, (int)offset, count)) return null;
            }
            return image;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
            return null;
        }
    }

    /// <summary>Saves the drive, replacing the saved one only once the new file is complete. Returns whether it
    /// worked.</summary>
    public bool Save(byte[] drive)
    {
        string partial = FilePath + ".partial";
        try
        {
            Directory.CreateDirectory(Folder);
            if (Sparse)
            {
                using var writer = new BinaryWriter(File.Create(partial));
                writer.Write(SparseMagic);
                writer.Write((long)drive.Length);
                writer.Write(Fill);
                for (long offset = 0; drive.Length > offset; offset += ChunkSize)
                {
                    var chunk = drive.AsSpan((int)offset, (int)Math.Min(ChunkSize, drive.Length - offset));
                    if (0 > chunk.IndexOfAnyExcept(Fill)) continue;
                    writer.Write(offset);
                    writer.Write(chunk);
                }
            }
            else File.WriteAllBytes(partial, drive);
            File.Move(partial, FilePath, true);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Deletes the saved drive, so the next board starts with a new one.</summary>
    public void Delete()
    {
        try
        {
            File.Delete(FilePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }
}
