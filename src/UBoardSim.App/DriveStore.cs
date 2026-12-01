// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App;

/// <summary>
/// Keeps a disk between sessions as an image in a file: the Feather's CIRCUITPY drive (an image of the drive's
/// partition), so a student's programs and libraries are there the next time the Feather window opens, and the MKS
/// DLC32's microSD card. A sparse store keeps only the 64 KB chunks that hold something other than zeros, so a mostly
/// empty card takes little space: the file is "UBSPARSE", the image's length (8 bytes), and then each such chunk's
/// offset (8 bytes) and contents, little-endian.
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

    private const int ChunkSize = 64 * 1024;
    private static readonly byte[] SparseMagic = "UBSPARSE"u8.ToArray();

    public string Folder { get; }

    public string FilePath { get; }

    /// <summary>Whether the file keeps only the chunks that are not all zeros.</summary>
    public bool Sparse { get; }

    /// <param name="folder">The folder; null for <see cref="DefaultFolder"/>.</param>
    /// <param name="fileName">The image's file name in the folder.</param>
    /// <param name="sparse">Whether to keep only the chunks that are not all zeros.</param>
    public DriveStore(string? folder = null, string fileName = FileName, bool sparse = false)
    {
        Folder = folder ?? DefaultFolder;
        FilePath = Path.Combine(Folder, fileName);
        Sparse = sparse;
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
            var image = new byte[length];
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
                for (long offset = 0; drive.Length > offset; offset += ChunkSize)
                {
                    var chunk = drive.AsSpan((int)offset, (int)Math.Min(ChunkSize, drive.Length - offset));
                    if (0 > chunk.IndexOfAnyExcept((byte)0)) continue;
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
