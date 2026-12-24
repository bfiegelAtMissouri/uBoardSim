// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;

namespace UBoardSim.App;

/// <summary>
/// Opens a board's program text in an editor: VS Code with the program's folder, from which it also debugs, or the computer's
/// text editor without it. The program that the computer has for the file is not used: for a .py file that can be Python itself,
/// which would run it.
/// </summary>
public static class ProgramEditor
{
    /// <summary>Whether a program is text to edit: CircuitPython code or assembly.</summary>
    public static bool IsText(string? program) => null != program
        && Path.GetExtension(program).ToLowerInvariant() is ".py" or ".txt" or ".s" or ".asm";

    /// <summary>The command that opens <paramref name="path"/>.</summary>
    /// <param name="exists">Whether a file or folder is on this computer.</param>
    /// <param name="folderOf">Where the computer keeps something.</param>
    public static ProcessStartInfo Command(string path, OSPlatformKind system, Func<string, bool> exists, Func<Environment.SpecialFolder, string> folderOf)
    {
        string folder = Path.GetDirectoryName(path)!;
        switch (system)
        {
            case OSPlatformKind.Windows:
                string? code = new[]
                {
                    Path.Combine(folderOf(Environment.SpecialFolder.LocalApplicationData), "Programs", "Microsoft VS Code", "Code.exe"),
                    Path.Combine(folderOf(Environment.SpecialFolder.ProgramFiles), "Microsoft VS Code", "Code.exe"),
                }.FirstOrDefault(exists);
                return null != code ? new(code, [folder, path]) : new("notepad.exe", [path]);
            case OSPlatformKind.Mac:
                bool installed = exists("/Applications/Visual Studio Code.app")
                    || exists(Path.Combine(folderOf(Environment.SpecialFolder.UserProfile), "Applications", "Visual Studio Code.app"));
                return new("/usr/bin/open", installed ? ["-a", "Visual Studio Code", folder, path] : ["-t", path]);
            default:
                string? linux = new[] { "/usr/bin/code", "/usr/local/bin/code", "/snap/bin/code" }.FirstOrDefault(exists);
                return null != linux ? new(linux, [folder, path]) : new("xdg-open", [path]);
        }
    }

    public static void Open(string path)
    {
        var system = OperatingSystem.IsWindows() ? OSPlatformKind.Windows : OperatingSystem.IsMacOS() ? OSPlatformKind.Mac : OSPlatformKind.Linux;
        using var started = Process.Start(Command(Path.GetFullPath(path), system, Path.Exists, Environment.GetFolderPath));
    }
}

/// <summary>The computers that <see cref="ProgramEditor"/> knows.</summary>
public enum OSPlatformKind { Windows, Mac, Linux }
