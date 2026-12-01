// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App;

/// <summary>
/// Keeps a disk between sessions as an image in a file: the Feather's CIRCUITPY drive (an image of the drive's
/// partition), so a student's programs and libraries are there the next time the Feather window opens, and the MKS
/// DLC32's microSD card.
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
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "dlc32"), "sdcard.img");

    public string Folder { get; }

    public string FilePath { get; }

    /// <param name="folder">The folder; null for <see cref="DefaultFolder"/>.</param>
    /// <param name="fileName">The image's file name in the folder.</param>
    public DriveStore(string? folder = null, string fileName = FileName)
    {
        Folder = folder ?? DefaultFolder;
        FilePath = Path.Combine(Folder, fileName);
    }

    /// <summary>The saved drive, or null if there is none or it cannot be read.</summary>
    public byte[]? Load()
    {
        try
        {
            return File.Exists(FilePath) ? File.ReadAllBytes(FilePath) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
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
            File.WriteAllBytes(partial, drive);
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
