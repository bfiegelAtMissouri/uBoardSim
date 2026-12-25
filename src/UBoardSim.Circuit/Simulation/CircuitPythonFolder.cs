// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Esp32.PythonDebug;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The folder that takes the place of a board's CIRCUITPY drive: the program is its code.py, and with it go settings.toml (the Wi-Fi
/// network's name and password, among others), boot.py, the lib folder, the modules and packages beside the program that it or one of them
/// imports, and the files and folders that a string in one of these names, such as a picture, or log1.csv for "/log{number}.csv". Other files stay behind, since a program can
/// lie in a folder of unrelated ones.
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
        // Adds a folder's files, and returns those that are Python source.
        List<string> AddFolder(string name)
        {
            var added = new List<string>();
            foreach (string path in Directory.EnumerateFiles(name, "*", SearchOption.AllDirectories))
            {
                Add(path);
                if (path.EndsWith(".py", StringComparison.Ordinal)) added.Add(path);
            }
            return added;
        }
        void Add(string path)
        {
            string drive = Path.GetRelativePath(folder, path).Replace('\\', '/');
            if (code != path && !files.Any(file => file.Item1 == drive)) files.Add((drive, path));
        }
        if (Directory.Exists(lib)) AddFolder(lib);

        // A module can import others, and name files of its own.
        var found = new HashSet<string>();
        var toRead = new Queue<string>([code, Path.Combine(folder, "boot.py")]);
        while (toRead.TryDequeue(out string? importer))
        {
            string text = Text(importer);
            foreach (var pattern in Patterns(text))
            {
                if (!Directory.Exists(folder)) break;
                foreach (string path in Directory.EnumerateFiles(folder))
                    if (pattern.IsMatch(Path.GetFileName(path)) && !path.EndsWith(".py", StringComparison.Ordinal)) Add(path);
            }
            foreach (string name in Named(text))
            {
                if (!found.Add("/" + name)) continue;
                string path = Path.GetFullPath(Path.Combine(folder, name));
                if (!path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                if (File.Exists(path)) Add(path);
                else if (Directory.Exists(path)) AddFolder(path);
            }
            foreach (string name in Imported(text))
            {
                if (!found.Add(name)) continue;
                string source = Path.Combine(folder, name + ".py"), compiled = Path.Combine(folder, name + ".mpy");
                if (code == source || "lib" == name) continue;
                if (File.Exists(source))
                {
                    Add(source);
                    toRead.Enqueue(source);
                }
                else if (File.Exists(compiled)) Add(compiled);
                else if (Directory.Exists(Path.Combine(folder, name))) AddFolder(Path.Combine(folder, name)).ForEach(toRead.Enqueue);
            }
        }
        return files;
    }

    /// <summary>The program and the student's own modules that go with it, prepared for a debugger. What lib holds runs as it is, and so
    /// does boot.py, which has ended when code.py starts.</summary>
    public static PythonProgram Prepare(string program) => new(Files(program)
        .Where(file => file.Drive.EndsWith(".py", StringComparison.Ordinal) && !file.Drive.Contains('/') && "boot.py" != file.Drive)
        .Prepend((Drive: "code.py", Local: Path.GetFullPath(program))).Select(file => (file.Drive, file.Local, File.ReadAllText(file.Local))));

    // A file's text; empty for one that is missing or that an editor is writing.
    private static string Text(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    // The paths that a Python file's strings could name, from the drive's root. Of a string with a place for a value, such as
    // "/images/{number}.bmp", the folder.
    private static IEnumerable<string> Named(string text)
    {
        foreach (Match match in StringOrComment().Matches(text))
        {
            string name = match.Groups["text"].Value;
            if (name.IndexOfAny(['{', '%']) is var place && 0 <= place) name = name[..(name.LastIndexOf('/', place) + 1)];
            name = name.Trim('/');
            if (0 < name.Length && 256 > name.Length && 0 > name.IndexOfAny(['\\', ':', '*', '?', '"', '<', '>', '|', '\n', '\r', '\0']) &&
                !name.Split('/').Any(part => part.StartsWith('.') || part.EndsWith('.') || part.EndsWith(' ') || 0 == part.Length)) yield return name;
        }
    }

    // The names of files at the drive's root that a string with a place for a value stands for: "/log{number}.csv" or "log%d.csv", which
    // must end in a kind of file.
    private static IEnumerable<Regex> Patterns(string text)
    {
        foreach (Match match in StringOrComment().Matches(text))
        {
            string name = match.Groups["text"].Value.TrimStart('/');
            if (256 <= name.Length || name.Contains('/') || !FileKind().IsMatch(name)) continue;
            string[] parts = Place().Split(name);
            if (1 < parts.Length && FileKind().IsMatch(parts[^1])) yield return new Regex("^" + string.Join(".*", parts.Select(Regex.Escape)) + "$");
        }
    }

    [GeneratedRegex(@"\.[A-Za-z]\w*$")]
    private static partial Regex FileKind();

    [GeneratedRegex(@"\{[^{}]*\}|%[-+ 0#]*\d*(?:\.\d+)?[a-zA-Z]")]
    private static partial Regex Place();

    // The names a Python file imports, up to their first dot.
    private static IEnumerable<string> Imported(string text)
    {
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

    // Comments are matched so that an apostrophe in one starts no string.
    [GeneratedRegex(""""#[^\r\n]*|(?<quote>\"""|\'\'\')(?:\\.|[\s\S])*?\k<quote>|"(?<text>(?:\\.|[^"\\\r\n])*)"|'(?<text>(?:\\.|[^'\\\r\n])*)'"""")]
    private static partial Regex StringOrComment();

    [GeneratedRegex(@"\w+")]
    private static partial Regex Name();
}
