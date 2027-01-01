// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Avr;

/// <summary>The files that a program can include: those in its own folder, and in the folders inside that one.</summary>
public static class IncludedFiles
{
    private const long LongestFile = 1 << 20;

    /// <summary>Reads files of a folder by their names in a program, for an assembler.</summary>
    public static Func<string, byte[]?> In(string folder) => name =>
    {
        try
        {
            string root = Path.GetFullPath(folder), path = Path.GetFullPath(Path.Combine(root, name));
            bool isInside = path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            return isInside && File.Exists(path) && LongestFile >= new FileInfo(path).Length ? File.ReadAllBytes(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    };

    /// <summary>A file's text, in the encoding that its first bytes give, or UTF-8.</summary>
    public static string Text(byte[] file)
    {
        using var reader = new StreamReader(new MemoryStream(file));
        return reader.ReadToEnd();
    }

    /// <summary>Why a file of the user's cannot be included.</summary>
    public static string Missing(string name, Func<string, byte[]?>? readFile) => null == readFile
        ? $"{name} cannot be included: it is looked for in the folder of the program, so save the program as a file there first"
        : $"{name} is not in the folder of the program";
}
