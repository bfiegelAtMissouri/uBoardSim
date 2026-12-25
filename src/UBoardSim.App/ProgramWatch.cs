// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Simulation;
using UBoardSim.Components.Storage;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.App;

/// <summary>
/// Copies a running board's CircuitPython program, and the files of its folder that go with it, to the CIRCUITPY drive when the user
/// saves them, so that CircuitPython reloads the program, as it does when an editor saves to a real board's drive. <see cref="Look"/> is called while the design runs.
/// When it has stopped, <see cref="BringBack"/> copies the files that the program wrote to its folder.
/// </summary>
public sealed class ProgramWatch
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(0.5);

    private sealed class Watched(string id, CircuitPythonFeather board, string path)
    {
        public readonly string Id = id;
        public readonly CircuitPythonFeather Board = board;
        public readonly string Path = path;
        public DateTime Saved = File.GetLastWriteTimeUtc(path);
        public string? Text = Decode(Read(path));
        // The other files of the program's folder, by their path on the drive.
        public readonly Dictionary<string, (DateTime Saved, byte[]? Bytes)> Others = CircuitPythonFolder.Files(path)
            .ToDictionary(file => file.Drive, file => (File.GetLastWriteTimeUtc(file.Local), Read(file.Local)));
    }

    private readonly CircuitSimulation simulation;
    private readonly List<Watched> programs = [];
    private readonly Action<string> say;
    private DateTime next = DateTime.UtcNow + Interval;

    /// <param name="programPaths">Each board's program file, by part id.</param>
    /// <param name="say">Tells the user.</param>
    public ProgramWatch(CircuitSimulation simulation, IReadOnlyDictionary<string, string> programPaths, Action<string> say)
    {
        this.simulation = simulation;
        this.say = say;
        foreach (var (id, session) in simulation.Feathers)
        {
            if (session is CircuitPythonFeather board && programPaths.TryGetValue(id, out string? path) && CircuitSimulation.IsCircuitPythonCode(path) && File.Exists(path))
            {
                programs.Add(new Watched(id, board, path));
            }
        }
    }

    private static byte[]? Read(string path)
    {
        try
        {
            return File.ReadAllBytes(path);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return null; // the editor is still writing it
        }
    }

    private static string? Decode(byte[]? bytes)
    {
        if (null == bytes)
        {
            return null;
        }
        using var reader = new StreamReader(new MemoryStream(bytes));
        return reader.ReadToEnd();
    }

    /// <summary>Looks for saved files, at most twice a second.</summary>
    public void Look()
    {
        if (0 == programs.Count || DateTime.UtcNow < next)
        {
            return;
        }
        next = DateTime.UtcNow + Interval;
        foreach (var program in programs)
        {
            try
            {
                Look(program);
            }
            catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
            {
                // The folder is changing: the next look sees it.
            }
        }
    }

    /// <summary>Copies what the programs wrote on their drives, such as a log of readings, to their folders. It leaves Python files,
    /// settings.toml, lib, and CircuitPython's own files alone, deletes nothing, and never writes over a file of the folder that is not as
    /// the program found it.</summary>
    public void BringBack()
    {
        foreach (var program in programs)
        {
            try
            {
                BringBack(program);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                say($"{program.Id}: what the program wrote on its drive could not be copied to its folder: {failure.Message}");
            }
        }
    }

    private void BringBack(Watched program)
    {
        byte[] image = program.Board.DriveImage();
        var drive = new FatVolume(image, 0, image.Length);
        string folder = Path.GetDirectoryName(Path.GetFullPath(program.Path)) ?? "";
        List<string> copied = [], kept = [];
        foreach (var (path, entry) in drive.ListAll())
        {
            if (entry.IsDirectory || "boot_out.txt" == path || "settings.toml" == path || CircuitPythonFeather.CardFolderNote == path || path.StartsWith("lib/", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".py", StringComparison.OrdinalIgnoreCase) || path.Split('/').Any(part => part.StartsWith('.'))) continue;
            byte[] written = drive.ReadAllBytes(path);
            var before = program.Others.GetValueOrDefault(path).Bytes;
            if (null != before && written.AsSpan().SequenceEqual(before)) continue;
            string local = Path.GetFullPath(Path.Combine(folder, path));
            if (!local.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            if (File.Exists(local))
            {
                byte[]? now = Read(local);
                if (null != now && written.AsSpan().SequenceEqual(now)) continue;
                // An empty file is one that the program had opened for writing and not closed yet.
                if (null == now || null == before || 0 == written.Length || !now.AsSpan().SequenceEqual(before))
                {
                    kept.Add(path);
                    continue;
                }
            }
            Directory.CreateDirectory(Path.GetDirectoryName(local)!);
            File.WriteAllBytes(local, written);
            copied.Add(path);
        }
        if (0 < copied.Count) say($"{program.Id}: the program wrote {string.Join(", ", copied)}; {(1 == copied.Count ? "it is" : "they are")} now in {folder}.");
        if (0 < kept.Count) say($"{program.Id}: the program also wrote {string.Join(", ", kept)}, but the folder has another file of that name, which was left as it is.");
    }

    private void Look(Watched program)
    {
        var changed = new List<(string Path, byte[] Bytes)>();
        var names = new List<string>();
        var saved = File.GetLastWriteTimeUtc(program.Path);
        if (saved != program.Saved && File.Exists(program.Path) && Decode(Read(program.Path)) is { } text)
        {
            program.Saved = saved;
            if (text != program.Text)
            {
                program.Text = text;
                changed.Add(("code.py", System.Text.Encoding.UTF8.GetBytes(text)));
                names.Add(Path.GetFileName(program.Path));
            }
        }

        var others = CircuitPythonFolder.Files(program.Path);
        foreach (var (drive, local) in others)
        {
            var written = File.GetLastWriteTimeUtc(local);
            bool known = program.Others.TryGetValue(drive, out var before);
            if ((known && written == before.Saved) || Read(local) is not { } bytes)
            {
                continue;
            }
            program.Others[drive] = (written, bytes);
            if (null != before.Bytes && bytes.AsSpan().SequenceEqual(before.Bytes))
            {
                continue;
            }
            changed.Add((drive, bytes));
            names.Add(drive);
        }
        // A module that is no longer imported can stay on the drive; a file that is gone from the folder cannot.
        string folder = Path.GetDirectoryName(Path.GetFullPath(program.Path)) ?? "";
        var gone = program.Others.Keys.Except(others.Select(file => file.Drive)).Where(drive => !File.Exists(Path.Combine(folder, drive))).ToList();
        foreach (string drive in gone)
        {
            program.Others.Remove(drive);
            names.Add(drive);
        }
        if (0 == names.Count)
        {
            return;
        }
        // With the debugger on, the student's own files are on the drive with its checks.
        if (simulation.PythonPrograms.TryGetValue(program.Id, out var debugged) &&
            changed.Select(file => file.Path).Concat(gone).Any(drive => drive.EndsWith(".py", StringComparison.Ordinal) && !drive.Contains('/')))
        {
            UBoardSim.Esp32.PythonDebug.PythonProgram prepared;
            try
            {
                prepared = CircuitPythonFolder.Prepare(program.Path);
            }
            catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
            {
                program.Text = null; // an editor is writing one of the files: the next look sends them all
                program.Saved = default;
                throw;
            }
            debugged.Replace(prepared);
            var files = prepared.DriveFiles;
            changed.RemoveAll(file => files.Any(other => other.Path == file.Path));
            changed.AddRange(files);
        }
        string what = 1 == names.Count ? names[0] : $"{names.Count} files of the program";
        program.Board.ChangeFiles(changed, gone, done =>
            say(done ? $"{program.Id}: {what} {(1 == names.Count ? "was" : "were")} {(0 < changed.Count ? "saved" : "deleted")}, so CircuitPython runs the program anew."
                : $"{program.Id}: the change to {what} did not reach the board. Press Run to start with it."));
    }
}
