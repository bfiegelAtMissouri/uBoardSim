// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Esp32.PythonDebug;

/// <summary>One file of a program that a debugger can stop: its name on the CIRCUITPY drive, its path on this computer, its code with
/// the checks, and the number of its line 0 among all the files' lines.</summary>
public sealed record PythonFile(string Drive, string Local, PythonInstrumenter Code, int Offset);

/// <summary>A CircuitPython program prepared for a debugger: code.py, and the student's own modules that go with it.</summary>
public sealed class PythonProgram
{
    /// <summary>The program's files, code.py first.</summary>
    public IReadOnlyList<PythonFile> Sources { get; }

    /// <summary>The highest number a line of any file has.</summary>
    public int LineCount { get; }

    /// <param name="sources">Each file's name on the drive, path on this computer, and text; code.py first.</param>
    public PythonProgram(IEnumerable<(string Drive, string Local, string Text)> sources)
    {
        var files = new List<PythonFile>();
        int offset = 0;
        foreach (var (drive, local, text) in sources)
        {
            var code = new PythonInstrumenter(text, offset);
            files.Add(new(drive, local, code, offset));
            offset += code.LineCount + 1;
        }
        Sources = files;
        LineCount = offset;
    }

    /// <summary>The files to have on the CIRCUITPY drive: the prepared ones, and the debugger's module.</summary>
    public IReadOnlyList<(string Path, byte[] Bytes)> DriveFiles =>
        [.. Sources.Select(file => (file.Drive, Encoding.UTF8.GetBytes(file.Code.Program))), (PythonMailbox.ModuleName + ".py", Encoding.UTF8.GetBytes(PythonMailbox.Module(this)))];

    /// <summary>The file and line that a number among all the files' lines stands for.</summary>
    public (PythonFile File, int Line) Locate(int number)
    {
        var file = Sources.Last(candidate => candidate.Offset <= number);
        return (file, number - file.Offset);
    }

    /// <summary>The program's file that an editor names by <paramref name="path"/>, or null. An editor can write a folder's path
    /// differently, and no two of the files have one name.</summary>
    public PythonFile? Find(string path) =>
        Sources.FirstOrDefault(file => Path.GetFileName(file.Local).Equals(Path.GetFileName(path), StringComparison.OrdinalIgnoreCase));
}
