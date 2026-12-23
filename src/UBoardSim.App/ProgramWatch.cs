// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.App;

/// <summary>
/// Copies a running board's CircuitPython program to its CIRCUITPY drive when the user saves the file, so that CircuitPython
/// reloads it, as it does when an editor saves to a real board's drive. <see cref="Look"/> is called while the design runs.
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
        public string? Text = Read(path);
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

    private static string? Read(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception busy) when (busy is IOException or UnauthorizedAccessException)
        {
            return null; // the editor is still writing it
        }
    }

    /// <summary>Looks for saved programs, at most twice a second.</summary>
    public void Look()
    {
        if (0 == programs.Count || DateTime.UtcNow < next)
        {
            return;
        }
        next = DateTime.UtcNow + Interval;
        foreach (var program in programs)
        {
            var saved = File.GetLastWriteTimeUtc(program.Path);
            if (saved == program.Saved || !File.Exists(program.Path) || Read(program.Path) is not { } text)
            {
                continue;
            }
            program.Saved = saved;
            if (text == program.Text)
            {
                continue;
            }
            program.Text = text;
            var files = simulation.PythonPrograms.TryGetValue(program.Id, out var debugged) ? debugged.Replace(text)
                : [("code.py", System.Text.Encoding.UTF8.GetBytes(text))];
            program.Board.SaveFiles(files, done =>
                say(done ? $"{program.Id}: {Path.GetFileName(program.Path)} was saved, so CircuitPython runs it anew."
                    : $"{program.Id}: the saved {Path.GetFileName(program.Path)} did not reach the board. Press Run to start with it."));
        }
    }
}
