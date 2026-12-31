// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>The files that a program can include: those in its own folder, and in the folders inside that one.</summary>
public static class IncludedFiles
{
    private const long LongestFile = 1 << 20;

    /// <summary>Reads files of a folder by their names in a program, for <see cref="IProcessor.ReadFile"/>.</summary>
    public static Func<string, string?> In(string folder) => name =>
    {
        try
        {
            string root = Path.GetFullPath(folder), path = Path.GetFullPath(Path.Combine(root, name));
            bool isInside = path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal);
            return isInside && File.Exists(path) && LongestFile >= new FileInfo(path).Length ? File.ReadAllText(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    };
}
