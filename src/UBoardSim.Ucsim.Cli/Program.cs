// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using UBoardSim.Avr;
using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;
using UBoardSim.Ucsim.Checking;
using UBoardSim.Ucsim.ObjectFiles;
using UBoardSim.Ucsim.Processors;

// Developer tool for uCSim. Most people use the uCSim app; checking programs against an exercise file is on its Check
// Exercise tab. Every command takes the processor as --processor NAME (or -p NAME), a processor ProcessorCatalog lists
// as available; hc11, the 68HC11, is the default.
// With another processor, avr (the ATmega328P), rv32imc (the ESP32-C3), or cortex-m0plus (the RP2040), the commands are
// these two:
// ucsim -p avr asm <file.S>                   assemble; write <file>.lst and the object file (<file>.hex) next to it
// ucsim -p avr run <file.S> [--max N]         assemble and run until the program ends, an error, or N instructions
// run also takes a program that another assembler made: <file>.hex, or <file>.s19 with hc11.
// With hc11:
// ucsim asm  <file.asm> [--mode MODE] [--strict] [--wookie]   assemble; write <file>.lst and <file>.s19 next to the
//                                             source, and warn about code or data where MODE has no memory
// ucsim run  <file.asm> [--mode MODE] [--strict] [--wookie] [--chip-stop] [--max N] [--input C=03 ...] [--dump AAAA:N]
//            [--used]                         assemble and run until STOP, an error, or N instructions
// --mode: the processor mode, as in the app's Settings: expanded (Rug Warrior Expanded, the default), bootstrap
//         (Rug Warrior Bootstrap), briefcase, or full (Full Memory)
// --wookie: give Wookie 2.3.6's results where Wookie and the Motorola documents disagree
//           (tools/measurements/wookie/WookieQuirks.md); without it, follow the Motorola documents. --spec (the
//           default) is accepted and changes nothing.
// --strict: strict Motorola syntax (official mnemonics only; no spaces inside an operand field)
// --chip-stop: STOP acts as on a 68HC11, as when the app's "STOP ends the program" is off: reset sets S, and STOP
//              does nothing until the program clears S. Without it, STOP ends the program.
// ucsim difftest                              read test cases (JSON lines) on stdin, write results on stdout
// ucsim labcases <exercises.json> <exercise id> <file.asm> <folder>   write the program once per test case of the
//                                             exercise, with the case's data applied (used to make the Wookie
//                                             comparison tests)

string[] processors = ProcessorCatalog.Available.Select(p => p.Id).ToArray();
string processor = ProcessorCatalog.DefaultId;
var rest = new List<string>();
for (int i = 0; args.Length > i; ++i)
{
    if (args[i] is "--processor" or "-p")
    {
        if (args.Length == i + 1) return Usage();
        processor = args[++i].ToLowerInvariant();
    }
    else rest.Add(args[i]);
}
if (!processors.Contains(processor))
{
    string notYet = ProcessorCatalog.Find(processor) is { Available: false } listed ? $"{listed.Name} is not available yet" : $"unknown processor \"{processor}\"";
    Console.Error.WriteLine($"ucsim: {notYet}; the processors are {string.Join(", ", processors)}");
    return 2;
}
args = rest.ToArray();

if (Hc11Processor.Id != processor)
{
    return 2 <= args.Length && !IsObjectToAssemble(args) && (args[0] is "asm" or "run") ? Generic(ProcessorCatalog.Create(processor)!, args[0], args[1], args.Skip(2).ToArray()) : Usage();
}

return 0 == args.Length || IsObjectToAssemble(args) ? Usage() : args[0] switch
{
    "asm" or "run" when args.Length >= 2 && null == ModeOption(args) => Usage(),
    "asm" when args.Length >= 2 => Asm(args[1], ModeOption(args)!.Value, args.Contains("--strict"), args.Contains("--wookie")),
    "run" when args.Length >= 2 => Run(args[1], ModeOption(args)!.Value, args.Skip(2).ToArray()),
    "difftest" => DiffTest(),
    "labcases" when args.Length == 5 => ExerciseCases(args[1], args[2], args[3], args[4]),
    _ => Usage(),
};

static int Usage()
{
    Console.Error.WriteLine("usage: ucsim [--processor hc11] asm <file.asm> [--mode MODE] [--strict] [--wookie]\n" +
                            "       ucsim [--processor hc11] run <file.asm> [--mode MODE] [--strict] [--wookie] [--chip-stop] [--max N] [--input C=03 ...] [--dump AAAA:N] [--used]\n" +
                            "       ucsim [--processor hc11] difftest\n" +
                            "       ucsim [--processor hc11] labcases <exercises.json> <exercise id> <file.asm> <folder>\n" +
                            "       ucsim --processor avr|rv32imc|cortex-m0plus asm <file.S>\n" +
                            "       ucsim --processor avr|rv32imc|cortex-m0plus run <file.S> [--max N]\n" +
                            "MODE: expanded (Rug Warrior Expanded, the default), bootstrap (Rug Warrior Bootstrap), briefcase, or full (Full Memory)");
    return 2;
}

// asm writes the files that it would have to read.
static bool IsObjectToAssemble(string[] args) => 2 <= args.Length && "asm" == args[0] && ObjectFile.IsNamed(args[1]);

// The source in a file, or made from a program that another assembler made; null after a message when it cannot be.
static string? SourceOf(IProcessor processor, string path)
{
    string text = File.ReadAllText(path);
    if (!ObjectFile.IsNamed(path)) return text;
    try
    {
        return processor.SourceFromObject(text, Path.GetFileName(path)).Source;
    }
    catch (ObjectFileException exception)
    {
        Console.Error.WriteLine($"ucsim: {path}: {exception.Message}");
        return null;
    }
}

// asm and run for any processor, through its IProcessor.
static int Generic(IProcessor processor, string command, string path, string[] opts)
{
    processor.ReadFile = IncludedFiles.In(Path.GetDirectoryName(Path.GetFullPath(path))!);
    if (SourceOf(processor, path) is not { } source) return 1;
    var program = processor.Assemble(source);
    foreach (var m in program.Messages)
        Console.WriteLine($"{path}:{m.LineNumber}: {(m.IsWarning ? "warning" : "error")}: {m.Text}");
    if ("asm" == command)
    {
        string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));
        File.WriteAllText(stem + ".lst", processor.ListingText(program, Path.GetFileName(path)));
        if (processor.ObjectText(program) is { } text) File.WriteAllText(stem + processor.ObjectExtension, text);
        Console.WriteLine(program.Success ? $"assembled ({program.Image.Count} bytes)" : $"DID NOT ASSEMBLE ({program.ErrorCount} errors)");
        return program.Success ? 0 : 1;
    }
    if (!program.Success) { Console.WriteLine("DID NOT ASSEMBLE"); return 1; }
    int i = Array.IndexOf(opts, "--max");
    int max = 0 <= i && i + 1 < opts.Length ? int.Parse(opts[i + 1]) : 10_000_000;
    processor.Load(program);
    var outcome = processor.Run(max);
    Console.WriteLine($"stop: {outcome}{(null != processor.LastError ? " - " + processor.LastError : "")}");
    Console.WriteLine(string.Join(" ", processor.Registers.Select((r, k) => $"{r.ShortName}={processor.HexPrefix}{processor.ReadRegister(k).ToString("X" + r.Digits)}")));
    Console.WriteLine($"instructions={processor.InstructionCount} cycles={processor.Cycles}");
    foreach (var v in program.Variables)
        Console.WriteLine($"  {v.Name,-10} {processor.HexPrefix}{v.Address:X4} {processor.HexPrefix}{processor.ReadVariable(v).ToString("X" + 2 * v.Size)}");
    return RunOutcome.Error == outcome ? 3 : 0;
}

// The mode --mode names (Rug Warrior Expanded without it), or null for a mode that is not one of them.
static ProcessorMode? ModeOption(string[] opts)
{
    int i = Array.IndexOf(opts, "--mode");
    if (0 > i) return ProcessorMode.RugWarriorExpanded;
    if (opts.Length == i + 1) return null;
    ProcessorMode? mode = opts[i + 1].ToLowerInvariant() switch
    {
        "expanded" or "rugwarriorexpanded" => ProcessorMode.RugWarriorExpanded,
        "bootstrap" or "rugwarriorbootstrap" => ProcessorMode.RugWarriorBootstrap,
        "briefcase" => ProcessorMode.Briefcase,
        "full" or "fullmemory" => ProcessorMode.FullMemory,
        _ => null,
    };
    if (null == mode) Console.Error.WriteLine($"ucsim: unknown mode \"{opts[i + 1]}\"");
    return mode;
}

// Warns about each block of code or data where the mode has no memory, as the app's Memory Map panel does.
static void WarnUnmapped(Hc11AssemblyResult result, ProcessorMode mode, string path)
{
    string name = mode switch
    {
        ProcessorMode.FullMemory => "Full Memory",
        ProcessorMode.Briefcase => "Briefcase",
        ProcessorMode.RugWarriorBootstrap => "Rug Warrior Bootstrap",
        _ => "Rug Warrior Expanded",
    };
    foreach (var b in MemoryLayout.Blocks(result, mode).Where(b => !b.Mapped))
    {
        string range = b.Start == b.End ? $"${b.Start:X4}" : $"${b.Start:X4}-${b.End:X4}";
        Console.WriteLine($"{path}:{b.FirstLine}: warning: {range} has no memory in {name} mode; move it with ORG");
    }
}

static int ExerciseCases(string exerciseFile, string exerciseId, string path, string folder)
{
    var spec = ExerciseSpec.LoadFile(File.ReadAllText(exerciseFile)).Find(exerciseId);
    var checker = new ExerciseChecker(spec);
    Directory.CreateDirectory(folder);
    int n = 0;
    foreach (var (name, source) in checker.CaseSources(File.ReadAllText(path)))
    {
        string file = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(path)}_{++n:D2}.asm");
        File.WriteAllText(file, $"{spec.CommentStart} Test case {name}\r\n" + source.Replace("\r", "").Replace("\n", "\r\n"));
        Console.WriteLine($"{file}: {name}");
    }
    return 0;
}

static int Asm(string path, ProcessorMode mode, bool strict, bool wookie)
{
    var result = new Hc11Assembler { Strict = strict, Behavior = wookie ? Hc11Behavior.Wookie : Hc11Behavior.Specification }.Assemble(File.ReadAllText(path));
    string stem = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, Path.GetFileNameWithoutExtension(path));
    File.WriteAllText(stem + ".lst", Hc11ListingWriter.Write(result, Path.GetFileName(path)));
    if (result.Success) File.WriteAllText(stem + ".s19", Hc11S19Writer.Write(result));
    foreach (var m in result.Messages)
        Console.WriteLine($"{path}:{m.LineNumber}: {(Hc11MessageKind.Error == m.Kind ? "error" : "warning")}: {m.Text}");
    if (result.Success) WarnUnmapped(result, mode, path);
    Console.WriteLine(result.Success ? $"assembled ({result.Image.Count} bytes)" : $"DID NOT ASSEMBLE ({result.ErrorCount} errors)");
    return result.Success ? 0 : 1;
}

static int Run(string path, ProcessorMode mode, string[] opts)
{
    if (SourceOf(new Hc11Processor(), path) is not { } source) return 1;
    var result = new Hc11Assembler { Strict = opts.Contains("--strict"), Behavior = opts.Contains("--wookie") ? Hc11Behavior.Wookie : Hc11Behavior.Specification }.Assemble(source);
    foreach (var m in result.Messages)
        Console.WriteLine($"{path}:{m.LineNumber}: {(Hc11MessageKind.Error == m.Kind ? "error" : "warning")}: {m.Text}");
    if (!result.Success) { Console.WriteLine("DID NOT ASSEMBLE"); return 1; }
    WarnUnmapped(result, mode, path);

    var sim = new Simulator { Mode = mode, StopEndsProgram = !opts.Contains("--chip-stop") };
    if (opts.Contains("--wookie")) sim.Behavior = Hc11Behavior.Wookie;
    int max = 10_000_000;
    int i = Array.IndexOf(opts, "--max");
    if (0 <= i && i + 1 < opts.Length) max = int.Parse(opts[i + 1]);
    sim.Load(result);
    // --input C=03 sets the levels applied to port C's input pins (--mode briefcase); repeatable.
    for (int k = 0; k < opts.Length - 1; ++k)
    {
        if ("--input" != opts[k]) continue;
        var parts = opts[k + 1].Split('=');
        var port = Enum.Parse<PortId>(parts[0], ignoreCase: true);
        sim.Ports.ExternalInputs[(int)port] = Convert.ToByte(parts[1], 16);
    }
    // --trace FROM:TO prints each instruction that starts between those E-cycle counts (decimal).
    int ti = Array.IndexOf(opts, "--trace");
    StopReason reason;
    if (0 <= ti && ti + 1 < opts.Length)
    {
        var range = opts[ti + 1].Split(':').Select(ulong.Parse).ToArray();
        reason = StopReason.None;
        for (int k = 0; k < max && StopReason.None == reason; ++k)
        {
            ulong before = sim.Cpu.Cycles;
            ushort pc = sim.Cpu.PC;
            reason = sim.Step();
            if (before >= range[0] && before <= range[1])
                Console.WriteLine($"trace {before,8} -> {sim.Cpu.Cycles,8}  PC={pc:X4}  {(sim.Program!.LineOfAddress.TryGetValue(pc, out int ln) ? sim.Program.Lines.First(l => l.LineNumber == ln).Source.Trim() : "(interrupt)")}");
        }
    }
    else reason = sim.Run(max);

    var c = sim.Cpu;
    Console.WriteLine($"stop: {reason}{(null != sim.LastError ? " - " + sim.LastError : "")}");
    if (null != sim.LastError && ErrorExplainer.Explain(sim) is { Length: > 0 } explanation) Console.WriteLine("  " + explanation);
    if (ErrorExplainer.StackNote(sim) is { Length: > 0 } stackNote) Console.WriteLine("note: " + stackNote);
    if (sim.SkippedStopAddress is ushort skipped)
        Console.WriteLine($"note: the STOP at ${skipped:X4} did nothing because the S bit is set; clear S (TPA, ANDA #$7F, TAP) to stop there");
    Console.WriteLine($"A=${c.A:X2} B=${c.B:X2} D=${c.D:X4} X=${c.X:X4} Y=${c.Y:X4} SP=${c.SP:X4} PC=${c.PC:X4} CCR={Convert.ToString(c.CCR, 2).PadLeft(8, '0')} (SXHINZVC)");
    Console.WriteLine($"instructions={sim.InstructionCount} cycles={c.Cycles}");
    // --used prints the ranges of memory that hold a value (loaded or written), outside $1000-$103F.
    if (opts.Contains("--used"))
    {
        int? from = null;
        for (int a = 0; a <= 0x10000; ++a)
        {
            bool used = 0x10000 > a && sim.Memory.IsInitialized(a) && (0x1000 > a || 0x103F < a);
            if (used && null == from) from = a;
            if (!used && null != from) { Console.WriteLine($"used {from:X4}-{a - 1:X4}"); from = null; }
        }
    }
    // --dump AAAA:N prints N bytes from hex address AAAA (repeatable).
    for (int k = 0; k < opts.Length - 1; ++k)
    {
        if ("--dump" != opts[k]) continue;
        var parts = opts[k + 1].Split(':');
        int start = Convert.ToInt32(parts[0], 16), count = int.Parse(parts[1]);
        Console.WriteLine($"dump {start:X4} " + string.Concat(Enumerable.Range(start, count).Select(a => $"{sim.Memory[a]:X2}")));
    }
    foreach (var v in result.Variables)
    {
        var bytes = Enumerable.Range(0, Math.Max(v.Size, 1)).Select(k => sim.Memory.IsInitialized(v.Address + k) ? $"{sim.Memory[v.Address + k]:X2}" : "??");
        Console.WriteLine($"  {v.Name,-10} ${v.Address:X4} ${string.Concat(bytes)}");
    }
    return StopReason.Error == reason ? 3 : 0;
}

// Differential test harness. Memory starts as a deterministic pattern derived from a seed, so the
// Python reference emulator can build the identical starting state without transferring 64 KB.
static int DiffTest()
{
    string? line;
    var opts = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    while ((line = Console.ReadLine()) != null)
    {
        if (0 == line.Length) continue;
        var tc = JsonSerializer.Deserialize<TestCase>(line, opts)!;
        var bus = new PatternBus(tc.Seed);
        var code = Convert.FromHexString(tc.Code);
        for (int k = 0; k < code.Length; ++k) bus.Mem[(tc.Pc + k) & 0xFFFF] = code[k];
        var initial = (byte[])bus.Mem.Clone();

        var cpu = new Hc11Cpu(bus) { StopEndsProgram = false };
        cpu.A = (byte)tc.A; cpu.B = (byte)tc.B; cpu.X = (ushort)tc.X; cpu.Y = (ushort)tc.Y;
        cpu.SP = (ushort)tc.Sp; cpu.PC = (ushort)tc.Pc; cpu.CCR = (byte)tc.Ccr;
        string? error = null;
        try { cpu.Step(); }
        catch (Hc11BusException ex) { error = ex.Message; }

        var writes = new List<int[]>();
        for (int a = 0; a < 0x10000; ++a) if (bus.Mem[a] != initial[a]) writes.Add([a, bus.Mem[a]]);
        var outp = new TestResult(cpu.A, cpu.B, cpu.X, cpu.Y, cpu.SP, cpu.PC, cpu.CCR, (int)cpu.Cycles, null != error, writes);
        Console.WriteLine(JsonSerializer.Serialize(outp, opts));
    }
    return 0;
}

record TestCase(int Seed, int Pc, string Code, int A, int B, int X, int Y, int Sp, int Ccr);
record TestResult(int A, int B, int X, int Y, int Sp, int Pc, int Ccr, int Cycles, bool Illegal, List<int[]> Writes);

/// <summary>Plain 64 KB memory with no Wookie checks, filled with a seed-derived pattern.</summary>
sealed class PatternBus : IHc11Bus
{
    public readonly byte[] Mem = new byte[0x10000];

    public PatternBus(int seed)
    {
        // Same formula as tools/hc11_opcodes/difftest.py.
        for (int a = 0; 0x10000 > a; ++a) Mem[a] = (byte)(((a * 2654435761u) >> 13) ^ (uint)(seed * 40503) ^ (uint)(a >> 8));
    }

    public byte Read8(ushort address) => Mem[address];
    public void Write8(ushort address, byte value) => Mem[address] = value;
}
