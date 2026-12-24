// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.Boards;

namespace UBoardSim.Esp32.PythonDebug;

/// <summary>A variable's name, type, and value, as the program's own repr() gives it.</summary>
public sealed record PythonVariable(string Name, string Type, string Value);

/// <summary>Where a stopped program is: the file and the line about to run, its function ("" outside one), and the variables.</summary>
public sealed record PythonStop(PythonFile File, int Line, string Function, IReadOnlyList<PythonVariable> Locals, IReadOnlyList<PythonVariable> Globals);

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
    private const byte Waiting = 1, Running = 2, Stopped = 3, StepStopped = 4, Asking = 5;
    // What the program does at a line that asks first.
    private const byte GoesOn = 0, Stops = 1, Tests = 2;

    // Which lines stop the program once it runs again.
    private enum Stepping { None, Into, Over, Out }

    private readonly FeatherSession session;
    private static readonly byte[] Mark = [.. Enumerable.Range(0, 16).Select(i => (byte)(i * 73 + 41 ^ i * i))];
    // Each file's breakpoints by its name on the drive: the lines, with the expression that has to be true, or null.
    private readonly Dictionary<string, IReadOnlyDictionary<int, string?>> breakpoints = [];
    private byte[]? memory;
    private int at;
    private Stepping stepping;
    private uint stoppedDepth;
    private ulong nextLook, pauseAt;
    private const ulong PrintingCycles = Esp32S3Peripherals.CpuHz / 500;

    public PythonProgram Program { get; private set; }

    /// <summary>Whether the program is stopped, and the design with it.</summary>
    public bool Paused { get; private set; }

    public PythonStop? Stop { get; private set; }

    /// <summary>The program stopped, and why: "breakpoint", "step", "pause", or "entry".</summary>
    public event Action<string>? HasStopped;

    private bool pausing;

    public PythonMailbox(FeatherSession session, PythonProgram program)
    {
        this.session = session;
        Program = program;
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
        nextStep = null;
        asked = null;
        while (questions.TryDequeue(out var question)) question.Answered(null, "The program is no longer stopped.");
    }

    /// <summary>Takes a changed program in place of the one before, whose <see cref="PythonProgram.DriveFiles"/> are then to be saved on
    /// the board's drive. The breakpoints stay on their lines.</summary>
    public void Replace(PythonProgram changed)
    {
        Forget();
        Program = changed;
    }

    /// <summary>The module's text, for the CIRCUITPY drive.</summary>
    public static string Module(PythonProgram program) => $$"""
        # uBoardSim's debugger: the flags of the program's lines, and the report of where it stopped.
        _ubs_b = bytearray({{PythonInstrumenter.FlagsAt + program.LineCount + 2 + ReportSize}})
        _r = {{PythonInstrumenter.FlagsAt + program.LineCount + 2}}
        def _one(kind, name, value, most=120):
            try:
                text = repr(value)
            except Exception as problem:
                text = "<" + repr(problem) + ">"
            if len(text) > most:
                text = text[:most - 3] + "..."
            return "\x1e" + kind + "\x1f" + name + "\x1f" + type(value).__name__ + "\x1f" + text
        def _wait(state):
            _ubs_b[{{StateAt}}] = state
            while _ubs_b[{{StateAt}}] == state:
                pass
        def _tell(text):
            data = text.encode()[:{{ReportSize}}]
            _ubs_b[_r:_r + len(data)] = data
            _ubs_b[{{LengthAt}}] = len(data) & 255
            _ubs_b[{{LengthAt + 1}}] = len(data) >> 8
        def _look(names, local):
            text = bytes(_ubs_b[_r:_r + _ubs_b[{{LengthAt}}] + (_ubs_b[{{LengthAt + 1}}] << 8)]).decode()
            known = {}
            for i in range(0, len(local), 2):
                known[local[i]] = local[i + 1]
            name, text = text.split("\x1f", 1)
            value = eval(text, names, known if local else names)
            if name:
                names[name] = value
            return value
        def _ubs_s(line, where, names, *local):
            if _ubs_b[{{PythonInstrumenter.FlagsAt}} + line] == 2:  # a step or a condition: only where the program stops is reported
                _ubs_b[{{LengthAt}}] = line & 255
                _ubs_b[{{LengthAt + 1}}] = line >> 8
                _wait({{StepStopped}})
                if _ubs_b[{{StateAt + 1}}] == {{GoesOn}}:
                    return
                if _ubs_b[{{StateAt + 1}}] == {{Tests}}:
                    try:
                        if not _look(names, local):
                            return
                    except Exception as problem:
                        print("The condition of a breakpoint failed:", repr(problem))
            text = str(line) + "\x1f" + where
            for i in range(0, len(local), 2):
                text += _one("L", local[i], local[i + 1])
            for name in sorted(names):
                value = names[name]
                if name[0] != "_" and type(value).__name__ not in ("module", "function", "type", "closure", "generator"):
                    text += _one("G", name, value)
            _tell(text)
            _wait({{Stopped}})
            while _ubs_b[{{StateAt}}] == {{Asking}}:
                try:
                    text = _one("V", "", _look(names, local), 2000)
                except Exception as problem:
                    text = _one("E", "", problem, 2000)
                _tell(text)
                _wait({{Stopped}})
        for _i in range(16):
            _ubs_b[_i] = (_i * 73 + 41 ^ _i * _i) & 255
        _wait({{Waiting}})

        """;

    /// <summary>Sets a file's breakpoints: its lines, each with the expression that has to be true for a stop, or null.</summary>
    public void SetBreakpoints(PythonFile file, IReadOnlyDictionary<int, string?> lines)
    {
        breakpoints[file.Drive] = lines;
        SetFlags();
    }

    public void ClearBreakpoints()
    {
        breakpoints.Clear();
        SetFlags();
    }

    private bool IsBreakpoint(int number, out string? condition)
    {
        var (file, line) = Program.Locate(number);
        condition = null;
        return breakpoints.TryGetValue(file.Drive, out var lines) && lines.TryGetValue(line, out condition);
    }

    public void Continue() => Go(Stepping.None);

    public void StepInto() => Go(Stepping.Into);

    public void StepOver() => Go(Stepping.Over);

    public void StepOut() => Go(Stepping.Out);

    // What an editor wants to know of the stopped program, one after the other. The design runs while the program works each out.
    private readonly Queue<(string Text, Action<PythonVariable?, string?> Answered)> questions = new();
    private Action<PythonVariable?, string?>? asked;
    private Stepping? nextStep; // asked for while the program works something out
    private ulong giveUpAt;
    private const ulong LongestAnswer = 5ul * Esp32S3Peripherals.CpuHz;

    /// <summary>Has the stopped program work out an expression, with the variables of the place where it stopped. The answer is the
    /// value, or null and what went wrong.</summary>
    /// <param name="global">The global variable that takes the value; null for none.</param>
    public void Ask(string expression, string? global, Action<PythonVariable?, string?> answered)
    {
        if (null == Stop || null == memory || null != nextStep)
        {
            answered(null, "The program is not stopped.");
            return;
        }
        string text = (global ?? "") + '\x1f' + expression;
        if (ReportSize < Encoding.UTF8.GetByteCount(text))
        {
            answered(null, "The expression is too long.");
            return;
        }
        questions.Enqueue((text, answered));
        if (null == asked) AskNext();
    }

    private void AskNext()
    {
        if (!questions.TryDequeue(out var question)) return;
        asked = question.Answered;
        SetFlags(); // what the expression calls runs without a stop
        Write(question.Text);
        giveUpAt = session.Board.Chip.Cycles + LongestAnswer;
        Paused = false;
        memory![at + StateAt] = Asking;
    }

    private void Write(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        bytes.CopyTo(memory!, at + PythonInstrumenter.FlagsAt + Program.LineCount + 2);
        memory![at + LengthAt] = (byte)bytes.Length;
        memory[at + LengthAt + 1] = (byte)(bytes.Length >> 8);
    }

    private void TakeAnswer()
    {
        var answered = asked!;
        asked = null;
        var fields = Report()[1].Split('\x1f');
        Paused = true;
        if ("V" == fields[0]) answered(new("", fields[2], fields[3]), null);
        else answered(null, fields[3]);
        if (null != asked || null == Stop) return;
        AskNext();
        if (null != asked) return;
        SetFlags();
        if (nextStep is not { } step) return;
        nextStep = null;
        Go(step);
    }

    /// <summary>Stops the program at the next line it runs.</summary>
    public void Pause()
    {
        pausing = true;
        SetFlags();
    }

    private void Go(Stepping step)
    {
        if (null != asked)
        {
            nextStep = step;
            return;
        }
        if (!Paused || null == memory) return;
        stepping = step;
        Paused = false;
        Stop = null;
        SetFlags();
        memory[at + StateAt] = Running;
    }

    // A line's flag: 1 stops there, 2 asks first, since only the depth of calls tells whether a step ends there, and only the
    // program whether a condition is true.
    private void SetFlags()
    {
        if (null == memory) return;
        for (int number = 0; Program.LineCount >= number; ++number)
        {
            bool breaks = IsBreakpoint(number, out string? condition);
            memory[at + PythonInstrumenter.FlagsAt + number] = (byte)(null != asked ? 0
                : (breaks && null == condition) || pausing || Stepping.Into == stepping ? 1 : breaks || Stepping.None != stepping ? 2 : 0);
        }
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
                byte does = GoesOn;
                if (Stepping.Over == stepping ? Depth() >= stoppedDepth : Stepping.Out == stepping && Depth() > stoppedDepth) does = Stops;
                else if (IsBreakpoint(memory[at + LengthAt] | memory[at + LengthAt + 1] << 8, out string? condition))
                {
                    does = null == condition ? Stops : Tests;
                    if (null != condition) Write('\x1f' + condition);
                }
                memory[at + StateAt + 1] = does;
                memory[at + StateAt] = Running;
                break;
            case Stopped when null != asked:
                TakeAnswer();
                break;
            case Asking when null != asked && giveUpAt <= session.Board.Chip.Cycles:
                giveUpAt = ulong.MaxValue;
                asked(null, "The program is still working on it.");
                asked = (_, _) => { };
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
                string reason = IsBreakpoint(Stop.File.Offset + Stop.Line, out _) ? "breakpoint" : pausing ? "pause" : "step";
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

    private string[] Report()
    {
        int length = memory![at + LengthAt] | memory[at + LengthAt + 1] << 8;
        return Encoding.UTF8.GetString(memory, at + PythonInstrumenter.FlagsAt + Program.LineCount + 2, length).Split('\x1e');
    }

    private PythonStop Read()
    {
        var records = Report();
        var head = records[0].Split('\x1f');
        var variables = records.Skip(1).Select(record => record.Split('\x1f')).Where(fields => 4 == fields.Length)
            .ToLookup(fields => fields[0], fields => new PythonVariable(fields[1], fields[2], fields[3]));
        var (file, line) = Program.Locate(int.Parse(head[0]));
        return new(file, line, head[1], [.. variables["L"]], [.. variables["G"]]);
    }

    /// <summary>Notes a global variable's new value in <see cref="Stop"/>.</summary>
    public void NoteGlobal(PythonVariable changed)
    {
        if (Stop is { } stop) Stop = stop with { Globals = [.. stop.Globals.Select(variable => changed.Name == variable.Name ? changed : variable)] };
    }
}
