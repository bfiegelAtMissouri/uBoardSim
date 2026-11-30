// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App;

/// <summary>
/// Keeps the Feather's CIRCUITPY drive between sessions, as an image of the drive's partition in a file, so a
/// student's programs and libraries are there the next time the Feather window opens.
/// </summary>
public sealed class DriveStore
{
    /// <summary>The folder: a uBoardSim/feather folder in the user's local application data.</summary>
    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "feather");

    public const string FileName = "CIRCUITPY.img";

    public string Folder { get; }

    public string FilePath => Path.Combine(Folder, FileName);

    /// <param name="folder">The folder; null for <see cref="DefaultFolder"/>.</param>
    public DriveStore(string? folder = null) => Folder = folder ?? DefaultFolder;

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
