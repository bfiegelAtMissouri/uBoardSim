// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.Esp32.PythonDebug;

/// <summary>A variable's name, type, and value, as the program's own repr() gives it.</summary>
public sealed record PythonVariable(string Name, string Type, string Value);

/// <summary>Where a stopped program is: the line about to run, its function ("" outside one), and the variables.</summary>
public sealed record PythonStop(int Line, string Function, IReadOnlyList<PythonVariable> Locals, IReadOnlyList<PythonVariable> Globals);

/// <summary>
/// Stops a CircuitPython program that <see cref="PythonInstrumenter"/> prepared, and runs it on, through an array in the
/// program's memory: a flag for each line, which its checks read, and the report it writes when one is set. A small module on
/// the CIRCUITPY drive makes the array, marked with bytes that this class looks for in the board's memory, so nothing about where a
/// CircuitPython release keeps things matters. While the program is stopped, <see cref="Paused"/> holds the whole design.
/// </summary>
public sealed class PythonMailbox
{
    public const string ModuleName = "_uboardsim_debug";

    private const int StateAt = 16, LengthAt = 18, ReportSize = 6144;
    private const byte Waiting = 1, Running = 2, Stopped = 3;

    // Which lines stop the program once it runs again.
    private enum Stepping { None, Into, Over, Out }

    private readonly FeatherSession session;
    private static readonly byte[] Mark = [.. Enumerable.Range(0, 16).Select(i => (byte)(i * 73 + 41 ^ i * i))];
    private readonly HashSet<int> breakpoints = [];
    private byte[]? memory;
    private int at;
    private Stepping stepping;
    private uint stoppedDepth;
    private ulong nextLook, pauseAt;
    private const ulong PrintingCycles = Esp32S3Peripherals.CpuHz / 500;

    public PythonInstrumenter Program { get; private set; }

    /// <summary>The program's file on this computer.</summary>
    public string Path { get; }

    /// <summary>Whether the program is stopped, and the design with it.</summary>
    public bool Paused { get; private set; }

    public PythonStop? Stop { get; private set; }

    /// <summary>The program stopped, and why: "breakpoint", "step", "pause", or "entry".</summary>
    public event Action<string>? HasStopped;

    private bool pausing;

    /// <param name="path">The program's file on this computer.</param>
    public PythonMailbox(FeatherSession session, PythonInstrumenter program, string path)
    {
        this.session = session;
        Program = program;
        Path = path;
        session.Board.Chip.Rebooted += Forget;
    }

    // The program that was running is gone: after a reset, or when another takes its place.
    private void Forget()
    {
        memory = null;
        Paused = false;
        Stop = null;
        stepping = Stepping.None;
        pauseAt = 0;
    }

    /// <summary>The files a prepared program is on the CIRCUITPY drive: itself, and the debugger's module.</summary>
    public static IReadOnlyList<(string Path, byte[] Bytes)> Files(PythonInstrumenter program) =>
        [("code.py", Encoding.UTF8.GetBytes(program.Program)), (ModuleName + ".py", Encoding.UTF8.GetBytes(Module(program)))];

    /// <summary>Takes a changed program in place of the one before, and returns the files to save on the board's drive for it.
    /// The breakpoints stay on their lines.</summary>
    public IReadOnlyList<(string Path, byte[] Bytes)> Replace(string source)
    {
        var changed = new PythonInstrumenter(source);
        Forget();
        Program = changed;
        return Files(changed);
    }

    /// <summary>The module's text, for the CIRCUITPY drive.</summary>
    public static string Module(PythonInstrumenter program) => $$"""
        # uBoardSim's debugger: the flags of the program's lines, and the report of where it stopped.
        _ubs_b = bytearray({{PythonInstrumenter.FlagsAt + program.LineCount + 2 + ReportSize}})
        _r = {{PythonInstrumenter.FlagsAt + program.LineCount + 2}}
        def _one(kind, name, value):
            try:
                text = repr(value)
            except Exception as problem:
                text = "<" + repr(problem) + ">"
            if len(text) > 120:
                text = text[:117] + "..."
            return "\x1e" + kind + "\x1f" + name + "\x1f" + type(value).__name__ + "\x1f" + text
        def _wait(state):
            _ubs_b[{{StateAt}}] = state
            while _ubs_b[{{StateAt}}] == state:
                pass
        def _ubs_s(line, where, names, *local):
            if _ubs_b[{{PythonInstrumenter.FlagsAt}} + line] == 2:  # a step: only where it ends is reported
                _wait({{Stopped + 1}})
                if not _ubs_b[{{StateAt + 1}}]:
                    return
            text = str(line) + "\x1f" + where
            for i in range(0, len(local), 2):
                text += _one("L", local[i], local[i + 1])
            for name in sorted(names):
                value = names[name]
                if name[0] != "_" and type(value).__name__ not in ("module", "function", "type", "closure", "generator"):
                    text += _one("G", name, value)
            data = text.encode()[:{{ReportSize}}]
            _ubs_b[_r:_r + len(data)] = data
            _ubs_b[{{LengthAt}}] = len(data) & 255
            _ubs_b[{{LengthAt + 1}}] = len(data) >> 8
            _wait({{Stopped}})
        for _i in range(16):
            _ubs_b[_i] = (_i * 73 + 41 ^ _i * _i) & 255
        _wait({{Waiting}})

        """;

    public void SetBreakpoints(IEnumerable<int> lines)
    {
        breakpoints.Clear();
        breakpoints.UnionWith(lines);
        SetFlags();
    }

    public void Continue() => Go(Stepping.None);

    public void StepInto() => Go(Stepping.Into);

    public void StepOver() => Go(Stepping.Over);

    public void StepOut() => Go(Stepping.Out);

    /// <summary>Stops the program at the next line it runs.</summary>
    public void Pause()
    {
        pausing = true;
        SetFlags();
    }

    private void Go(Stepping step)
    {
        if (!Paused || null == memory) return;
        stepping = step;
        Paused = false;
        Stop = null;
        SetFlags();
        memory[at + StateAt] = Running;
    }

    private const byte StepStopped = Stopped + 1;

    // A line's flag: 1 stops there, 2 asks first, since only the depth of calls tells whether a step ends there.
    private void SetFlags()
    {
        if (null == memory) return;
        for (int line = 0; Program.LineCount >= line; ++line)
            memory[at + PythonInstrumenter.FlagsAt + line] = (byte)(breakpoints.Contains(line) || pausing || Stepping.Into == stepping ? 1 : Stepping.None != stepping ? 2 : 0);
    }

    /// <summary>Looks at the program. Called about every millisecond of the board's time, and often while a step runs.
    /// </summary>
    public void Poll()
    {
        if (Paused) return;
        if (session.Board.Chip.Cycles >= nextLook)
        {
            nextLook = session.Board.Chip.Cycles + Esp32S3Peripherals.CpuHz / 50;
            Find();
        }
        if (null == memory || !memory.AsSpan(at, Mark.Length).SequenceEqual(Mark)) return;
        switch (memory[at + StateAt])
        {
            case Waiting:
                stepping = Stepping.None;
                SetFlags();
                memory[at + StateAt] = Running;
                break;
            case StepStopped:
                uint depth = Depth();
                bool ends = Stepping.Over == stepping ? depth >= stoppedDepth : Stepping.Out == stepping && depth > stoppedDepth;
                memory[at + StateAt + 1] = ends ? (byte)1 : (byte)0;
                memory[at + StateAt] = Running;
                break;
            case Stopped:
                // The design runs a little longer first, so that what the program has printed arrives.
                if (0 == pauseAt)
                {
                    stoppedDepth = Depth();
                    pauseAt = session.Board.Chip.Cycles + PrintingCycles;
                }
                if (pauseAt > session.Board.Chip.Cycles) return;
                pauseAt = 0;
                Stop = Read();
                string reason = breakpoints.Contains(Stop.Line) ? "breakpoint" : pausing ? "pause" : "step";
                pausing = false;
                stepping = Stepping.None;
                Paused = true;
                HasStopped?.Invoke(reason);
                break;
        }
    }

    private void Find()
    {
        var bus = session.Board.Chip.Bus;
        foreach (byte[] candidate in new[] { bus.Psram, bus.Sram })
        {
            for (int from = 0; ;)
            {
                int found = candidate.AsSpan(from).IndexOf(Mark);
                if (0 > found) break;
                // An array of a program that has ended may still be there: the one that waits is the new one.
                if (Waiting == candidate[from + found + StateAt])
                {
                    (memory, at) = (candidate, from + found);
                    return;
                }
                from += found + 1;
            }
        }
    }

    // How deep in calls the program is: the interpreter's stack pointer in the module's waiting loop. A deeper call has a lower
    // one, and the same function called from the same place the same one. What the interpreter calls for the loop's own steps
    // is deeper still, and is seen more or less often by chance, so the interpreter's is the highest on the stack that is
    // seen most; a caller of the interpreter never runs during the loop.
    private uint Depth()
    {
        const int Rounds = 600, FewestSeen = 3;
        const uint LoopStack = 2048;
        var chip = session.Board.Chip;
        var seen = new Dictionary<uint, int>();
        for (int i = 0; Rounds > i; ++i)
        {
            chip.RunRound();
            foreach (var core in chip.Cores)
            {
                if (!core.Waiting) seen[core.GetA(1)] = seen.GetValueOrDefault(core.GetA(1)) + 1;
            }
        }
        uint most = seen.MaxBy(pair => pair.Value).Key;
        return seen.Where(pair => FewestSeen <= pair.Value && most <= pair.Key && LoopStack > pair.Key - most).Max(pair => pair.Key);
    }

    private PythonStop Read()
    {
        int length = memory![at + LengthAt] | memory[at + LengthAt + 1] << 8;
        var records = Encoding.UTF8.GetString(memory, at + PythonInstrumenter.FlagsAt + Program.LineCount + 2, length).Split('\x1e');
        var head = records[0].Split('\x1f');
        var variables = records.Skip(1).Select(record => record.Split('\x1f')).Where(fields => 4 == fields.Length)
            .ToLookup(fields => fields[0], fields => new PythonVariable(fields[1], fields[2], fields[3]));
        return new(int.Parse(head[0]), head[1], [.. variables["L"]], [.. variables["G"]]);
    }
}
