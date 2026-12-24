// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The folder that takes the place of a board's CIRCUITPY drive: the program is its code.py, and with it go settings.toml (the Wi-Fi
/// network's name and password, among others), boot.py, the lib folder, and the modules beside the program that it or one of them imports. Other
/// files stay behind, since a program can lie in a folder of unrelated ones.
/// </summary>
public static partial class CircuitPythonFolder
{
    /// <summary>The files for the drive besides the program, each by its path there and its path on the computer.</summary>
    public static IReadOnlyList<(string Drive, string Local)> Files(string program)
    {
        var files = new List<(string, string)>();
        string code = Path.GetFullPath(program), folder = Path.GetDirectoryName(code) ?? "";
        string lib = Path.Combine(folder, "lib");
        foreach (string name in (string[])["settings.toml", "boot.py"])
            if (Path.Combine(folder, name) is var path && File.Exists(path) && code != path) files.Add((name, path));
        if (Directory.Exists(lib))
            foreach (string path in Directory.EnumerateFiles(lib, "*", SearchOption.AllDirectories))
                files.Add((Path.GetRelativePath(folder, path).Replace('\\', '/'), path));

        // A module can import others.
        var found = new HashSet<string>();
        var toRead = new Queue<string>([code, Path.Combine(folder, "boot.py")]);
        while (toRead.TryDequeue(out string? importer))
        {
            foreach (string name in Imported(importer))
            {
                if (!found.Add(name)) continue;
                string source = Path.Combine(folder, name + ".py"), compiled = Path.Combine(folder, name + ".mpy");
                if (code == source) continue;
                if (File.Exists(source))
                {
                    files.Add((name + ".py", source));
                    toRead.Enqueue(source);
                }
                else if (File.Exists(compiled)) files.Add((name + ".mpy", compiled));
            }
        }
        return files;
    }

    // The names a Python file imports, up to their first dot. A file that an editor is writing gives none.
    private static IEnumerable<string> Imported(string path)
    {
        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            yield break;
        }
        foreach (Match line in ImportLine().Matches(text))
        {
            if (line.Groups["from"].Success) yield return line.Groups["from"].Value;
            else
                foreach (string part in line.Groups["names"].Value.Split(','))
                    if (Name().Match(part) is { Success: true } name) yield return name.Value;
        }
    }

    [GeneratedRegex(@"^[ \t]*(?:from[ \t]+(?<from>\w+)[\w.]*[ \t]+import\b|import[ \t]+(?<names>[^#;\r\n]+))", RegexOptions.Multiline)]
    private static partial Regex ImportLine();

    [GeneratedRegex(@"\w+")]
    private static partial Regex Name();
}
