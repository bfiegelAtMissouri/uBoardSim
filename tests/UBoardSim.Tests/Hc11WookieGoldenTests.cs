// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Tests;

/// <summary>
/// Compares the simulator with results recorded from Wookie 2.3.6 (the "golden" files in tests/Hc11Golden).
/// Each program was assembled and run in Wookie, and Wookie's listing, S-records, and memory were saved. These tests
/// assemble and run the same programs in the simulator and require the same results. tools/measurements/wookie/goldens/README.md says how the
/// golden files were made and how to add more.
/// <para>
/// Each golden runs twice. With Hc11Behavior.Wookie the simulator must give Wookie's results. With
/// Hc11Behavior.Specification (the default) it must give Wookie's results too, except where NAME.spec gives the Motorola
/// documents' result instead; each NAME.spec names the differences in tools/measurements/wookie/WookieQuirks.md that
/// explain it. So a program differs from Wookie in the default behavior only where a documented Wookie quirk says it should.
/// </para>
/// </summary>
public class Hc11WookieGoldenTests
{
    // ------------------------------------------------------------------ assembler

    public static TheoryData<string> AssemblerCases() => Cases("asm", ".lst");

    /// <summary>
    /// tests/Hc11Golden/asm/NAME.asm with Wookie's listing NAME.lst (and NAME.s19 when Wookie assembled it). When Wookie assembles
    /// the program, the simulator must too, with the same address and bytes on every line and the same S-records. When Wookie
    /// does not, the simulator must not either, and the simulator must report a message on every line where Wookie reports one.
    /// Lines are matched by their text, because Wookie's listing numbers lines differently in two cases (see
    /// tools/measurements/wookie/WookieQuirks.md, "Assembler"). NAME.differences, when present, lists lines where the simulator differs on purpose,
    /// one per line, as "line N: reason" (a line number in the simulator's listing) or "Wookie line N: reason" (a line number in Wookie's
    /// listing); those lines are not compared, nor are the S-records.
    /// </summary>
    [Theory(DisplayName = "Wookie assembler golden")]
    [MemberData(nameof(AssemblerCases))]
    public void Assembler(string name) => CheckAssembler(name, Hc11Behavior.Wookie);

    /// <summary>
    /// The same programs with Hc11Behavior.Specification. NAME.spec, when present, lists where the Motorola syntax gives a
    /// different listing than Wookie, one per line after "#" comments that name the quirk:
    /// "error line N" (the simulator reports an error on its line N, and that line's bytes are not compared),
    /// "Wookie line N" (Wookie's listing line N has no counterpart), and "assembles yes" or "assembles no".
    /// </summary>
    [Theory(DisplayName = "Wookie assembler golden, Motorola spec behavior")]
    [MemberData(nameof(AssemblerCases))]
    public void AssemblerSpecification(string name) => CheckAssembler(name, Hc11Behavior.Specification);

    private static void CheckAssembler(string name, Hc11Behavior behavior)
    {
        string folder = Path.Combine(GoldenFolder, "asm");
        string source = File.ReadAllText(Path.Combine(folder, name + ".asm"), Encoding.Latin1);
        var wookie = WookieListing.Parse(File.ReadAllText(Path.Combine(folder, name + ".lst"), Encoding.Latin1));
        string s19Path = Path.Combine(folder, name + ".s19");
        string differencesPath = Path.Combine(folder, name + ".differences");
        string differences = File.Exists(differencesPath) ? File.ReadAllText(differencesPath) : "";
        var accepted = Regex.Matches(differences, @"^line (\d+):", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
        var acceptedWookieLines = Regex.Matches(differences, @"^Wookie line (\d+):", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
        var result = new Hc11Assembler { Behavior = behavior }.Assemble(source);
        var problems = new List<string>();

        string specPath = Path.Combine(folder, name + ".spec");
        var errorLines = new HashSet<int>();
        bool assembles = wookie.Assembled;
        if (Hc11Behavior.Specification == behavior && File.Exists(specPath))
        {
            string spec = File.ReadAllText(specPath);
            Assert.Matches(new Regex(@"^# W\d\d", RegexOptions.Multiline), spec);
            errorLines = Regex.Matches(spec, @"^error line (\d+)", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)).ToHashSet();
            acceptedWookieLines.UnionWith(Regex.Matches(spec, @"^Wookie line (\d+)", RegexOptions.Multiline).Select(m => int.Parse(m.Groups[1].Value)));
            if (Regex.Match(spec, @"^assembles (yes|no)", RegexOptions.Multiline) is { Success: true } a) assembles = "yes" == a.Groups[1].Value;
            foreach (int n in errorLines)
                if (!result.Lines.Any(l => l.LineNumber == n && l.Messages.Any(m => Hc11MessageKind.Error == m.Kind)))
                    problems.Add($"line {n}: the Motorola spec behavior should report an error here");
            accepted.UnionWith(errorLines);
        }

        // Match each Wookie listing line to a source line by its text.
        var map = new Dictionary<int, Hc11ListingLine>();      // Wookie line number -> the simulator's line
        int next = 0;
        foreach (var entry in wookie.Lines)
        {
            string text = Normalize(entry.Text);
            for (int k = next; k < Math.Min(next + 4, result.Lines.Count); ++k)
            {
                string mine = Normalize(result.Lines[k].Source);
                if (mine == text || (0 < text.Length && mine.StartsWith(text, StringComparison.Ordinal)))
                {
                    map[entry.Number] = result.Lines[k];
                    next = k + 1;
                    break;
                }
            }
        }

        bool acceptedFailure = assembles != result.Success && 0 < accepted.Count;
        if (assembles != result.Success && !acceptedFailure)
            problems.Add($"{(assembles == wookie.Assembled ? "Wookie" : "The .spec file says the Motorola syntax")} {(assembles ? "assembled" : "did not assemble")} the program; the simulator {(result.Success ? "assembled" : "did not")}" +
                         $" (simulator messages: {string.Join("; ", result.Messages.Select(m => $"line {m.LineNumber}: {m.Text}"))})");

        foreach (var entry in wookie.Lines)
        {
            if (!map.TryGetValue(entry.Number, out var line))
            {
                if ((0 < entry.Bytes.Length || 0 < entry.Messages.Count) && !acceptedWookieLines.Contains(entry.Number))
                    problems.Add($"Wookie listing line {entry.Number} ({entry.Text.Trim()}) has no matching source line");
                continue;
            }
            if (accepted.Contains(line.LineNumber)) continue;
            if (0 < entry.Messages.Count && !line.Messages.Any())
                problems.Add($"line {line.LineNumber}: Wookie reports \"{entry.Messages[^1]}\"; the simulator reports nothing   ({line.Source.Trim()})");
            if (!wookie.Assembled && 0 < entry.Messages.Count) continue;      // bytes on error lines are not compared
            string myBytes = string.Join(" ", line.Bytes.Select(b => b.ToString("x2")));
            string myAddress = line.Address is int a && (0 < line.Bytes.Count || 0 < entry.Bytes.Length) ? a.ToString("x4") : "";
            if (0 == entry.Bytes.Length && 0 == line.Bytes.Count) continue;
            // Wookie lists at most 64 bytes for a line (the S-records have them all).
            if (WookieListing.MaxBytesListed == entry.Bytes.Split(' ').Length && line.Bytes.Count > WookieListing.MaxBytesListed)
                myBytes = string.Join(" ", line.Bytes.Take(WookieListing.MaxBytesListed).Select(b => b.ToString("x2")));
            if (entry.Address != myAddress || entry.Bytes != myBytes)
                problems.Add($"line {line.LineNumber}: Wookie {entry.Address} {Shorten(entry.Bytes)} | simulator {myAddress} {Shorten(myBytes)}   ({line.Source.Trim()})");
        }

        if (wookie.Assembled && result.Success && File.Exists(s19Path) && 0 == accepted.Count && 0 == acceptedWookieLines.Count)
        {
            string expected = File.ReadAllText(s19Path).Replace("\r", "").Trim();
            string actual = Hc11S19Writer.Write(result).Replace("\r", "").Trim();
            if (expected != actual) problems.Add($"S-records differ:\nWookie:\n{expected}\nsimulator:\n{actual}");
        }

        Assert.True(0 == problems.Count, $"{name}: {problems.Count} difference(s)\n" + string.Join("\n", problems.Take(40)));
    }

    private static string Normalize(string text) => Regex.Replace(text, @"\s+", " ").Trim();

    private static string Shorten(string bytes) => 60 < bytes.Length ? bytes[..60] + " ..." : bytes;

    // ------------------------------------------------------------------ programs run in Wookie

    public static TheoryData<string> CpuCases() => Cases("cpu", ".wookie");

    /// <summary>
    /// tests/Hc11Golden/cpu: one instruction per test vector, for every instruction and addressing mode in the M68HC11 reference
    /// guide, with registers, condition codes, memory operands, stack bytes, and E-clock cycles saved in 16-byte rows
    /// (tools/measurements/wookie/goldens/gen_cpu.py).
    /// </summary>
    [Theory(DisplayName = "Wookie instruction golden")]
    [MemberData(nameof(CpuCases))]
    public void Instructions(string name) => RunGolden("cpu", name, Hc11Behavior.Wookie);

    [Theory(DisplayName = "Wookie instruction golden, Motorola spec behavior")]
    [MemberData(nameof(CpuCases))]
    public void InstructionsSpecification(string name) => RunGolden("cpu", name, Hc11Behavior.Specification);

    public static TheoryData<string> ProbeCases() => Cases("probes", ".wookie");

    /// <summary>
    /// tests/Hc11Golden/probes: small programs that test interrupts (RTI, TOF, OC2, SWI, WAI, and their timing), the vectors each mode presets,
    /// the timer, A/D, and COP registers, and Wookie's stack checks. Each .wookie file's first line
    /// says what the program tests.
    /// </summary>
    [Theory(DisplayName = "Wookie probe golden")]
    [MemberData(nameof(ProbeCases))]
    public void Probes(string name) => RunGolden("probes", name, Hc11Behavior.Wookie);

    [Theory(DisplayName = "Wookie probe golden, Motorola spec behavior")]
    [MemberData(nameof(ProbeCases))]
    public void ProbesSpecification(string name) => RunGolden("probes", name, Hc11Behavior.Specification);

    public static TheoryData<string> ProgramCases() => Cases("programs", ".wookie");

    /// <summary>tests/Hc11Golden/programs: the example programs in tests/Hc11Programs, run to STOP in Wookie.</summary>
    [Theory(DisplayName = "Wookie program golden")]
    [MemberData(nameof(ProgramCases))]
    public void Programs(string name) => RunGolden("programs", name, Hc11Behavior.Wookie);

    [Theory(DisplayName = "Wookie program golden, Motorola spec behavior")]
    [MemberData(nameof(ProgramCases))]
    public void ProgramsSpecification(string name) => RunGolden("programs", name, Hc11Behavior.Specification);

    private static void RunGolden(string suite, string name, Hc11Behavior behavior)
    {
        string folder = Path.Combine(GoldenFolder, suite);
        string source = File.ReadAllText(Path.Combine(folder, name + ".asm"), Encoding.Latin1);
        var golden = GoldenRun.Parse(File.ReadAllText(Path.Combine(folder, name + ".wookie")));
        string specPath = Path.Combine(folder, name + ".spec");
        if (Hc11Behavior.Specification == behavior && File.Exists(specPath))
        {
            string spec = File.ReadAllText(specPath);
            Assert.Matches(new Regex(@"^# W\d\d", RegexOptions.Multiline), spec);
            golden.Apply(GoldenRun.Parse(spec));
        }

        var result = new Hc11Assembler { Behavior = behavior }.Assemble(source);
        Assert.True(result.Success, $"{name} does not assemble: " + string.Join("; ", result.Messages.Select(m => $"line {m.LineNumber}: {m.Text}")));
        var sim = AsWookieStarts(golden.Mode, behavior, result);
        foreach (var (address, value) in golden.Inputs) sim.Poke(address, value);
        var reason = sim.Run(golden.MaxInstructions);

        var problems = new List<string>();
        if (null != golden.Stop)
        {
            string stop = StopReason.Error == reason ? "Error " + sim.LastError : reason.ToString();
            if (stop != golden.Stop) problems.Add($"stop: expected \"{golden.Stop}\", the simulator \"{stop}\"");
        }
        else if (StopReason.Stopped != reason)
            problems.Add($"simulator did not reach STOP: {reason} {sim.LastError}");

        var vectorNames = VectorNames(source);
        foreach (var block in golden.Memory)
        {
            var rowsReported = new HashSet<int>();
            for (int k = 0; k < block.Bytes.Length; ++k)
            {
                int address = block.Start + k;
                byte mine = sim.Memory[address];
                if (mine == block.Bytes[k]) continue;
                if (0 < vectorNames.Count && 0x1100 == block.Start)
                {
                    int row = k / 16;
                    if (!rowsReported.Add(row)) continue;
                    string expected = Convert.ToHexString(block.Bytes, row * 16, 16);
                    string actual = Convert.ToHexString(Enumerable.Range(address - k % 16, 16).Select(a => sim.Memory[a]).ToArray());
                    problems.Add($"vector {row} ({vectorNames.GetValueOrDefault(row, "?")}):\n" +
                                 $"    fields   CC A B XXXX YYYY SPSP MMMM CYCL S0S1S2\n" +
                                 $"    expected  {Fields(expected)}\n    simulator {Fields(actual)}");
                }
                else
                    problems.Add($"${address:X4}: expected ${block.Bytes[k]:X2}, simulator ${mine:X2}");
            }
        }

        foreach (var (register, expected) in golden.Registers)
        {
            int actual = register switch
            {
                "A" => sim.Cpu.A, "B" => sim.Cpu.B, "X" => sim.Cpu.X, "Y" => sim.Cpu.Y, "SP" => sim.Cpu.SP, "PC" => sim.Cpu.PC,
                "CCR" => sim.Cpu.CCR, _ => throw new InvalidDataException("unknown register " + register),
            };
            if (actual != expected) problems.Add($"{register}: expected ${expected:X}, simulator ${actual:X}");
        }

        if (null != golden.Display)
        {
            // As Wookie draws it: bit 7 is ignored, and only $20-$5F have a character (lowercase shows nothing).
            string shown = new(sim.Ports.Display.Select(b => (b & 0x7F) is >= 0x20 and <= 0x5F and var c ? (char)c : ' ').ToArray());
            if (shown != golden.Display) problems.Add($"display: expected \"{golden.Display}\", the simulator \"{shown}\"");
        }
        if (golden.DisplayWarning is bool warning && warning != sim.Ports.DisplayPiocIncorrect)
            problems.Add($"Incorrect PIOC Setup: Wookie {(warning ? "shows" : "does not show")} it, the simulator {(warning ? "does not" : "does")}");

        Assert.True(0 == problems.Count, $"{name}: {problems.Count} difference(s)\n" + string.Join("\n", problems.Take(30)));
    }

    /// <summary>
    /// A simulator with the program loaded and Wookie's state after a reset: S clear, and registers that count as 0. The recordings started
    /// from it, and the programs save registers and flags they never set. <see cref="Hc11MistakeTests"/> tests the state after reset
    /// and the check for registers without a value.
    /// </summary>
    internal static Simulator AsWookieStarts(ProcessorMode mode, Hc11Behavior behavior, Hc11AssemblyResult program)
    {
        var sim = new Simulator { Mode = mode, Behavior = behavior, CheckMistakes = false };
        sim.Load(program);
        sim.Cpu.CCR &= 0x7F;
        return sim;
    }

    private static string Fields(string hex) =>
        $"{hex[..2]} {hex[2..4]} {hex[4..6]} {hex[6..10]} {hex[10..14]} {hex[14..18]} {hex[18..22]} {hex[22..26]} {hex[26..32]}";

    /// <summary>"* vector N: MNEMONIC MODE" comments in a generated program.</summary>
    private static Dictionary<int, string> VectorNames(string source)
    {
        var names = new Dictionary<int, string>();
        foreach (Match m in Regex.Matches(source, @"^\* vector (\d+): (.*?)\r?$", RegexOptions.Multiline))
            names[int.Parse(m.Groups[1].Value)] = m.Groups[2].Value;
        return names;
    }

    /// <summary>Every NAME.spec sits next to the NAME.wookie or NAME.lst it changes, so none is silently unused.</summary>
    [Fact(DisplayName = "Every .spec file belongs to a Wookie golden")]
    public void SpecFilesHaveGoldens()
    {
        var orphans = Directory.GetFiles(GoldenFolder, "*.spec", SearchOption.AllDirectories)
            .Where(p => !File.Exists(Path.ChangeExtension(p, ".wookie")) && !File.Exists(Path.ChangeExtension(p, ".lst")))
            .Select(p => Path.GetRelativePath(GoldenFolder, p)).ToList();
        Assert.True(0 == orphans.Count, "no golden for " + string.Join(", ", orphans));
    }

    // ------------------------------------------------------------------ files

    internal static readonly string GoldenFolder = Path.Combine(AppContext.BaseDirectory, "Hc11Golden");

    private static TheoryData<string> Cases(string suite, string goldenExtension)
    {
        var data = new TheoryData<string>();
        string folder = Path.Combine(GoldenFolder, suite);
        if (!Directory.Exists(folder)) return data;
        foreach (var path in Directory.GetFiles(folder, "*" + goldenExtension).OrderBy(p => p, StringComparer.Ordinal))
            data.Add(Path.GetFileNameWithoutExtension(path));
        return data;
    }
}

/// <summary>The parts of a Wookie listing (.lst) the tests compare.</summary>
internal sealed class WookieListing
{
    /// <summary>One numbered listing line: its address and bytes (lower-case hex, "" for none), source text, and messages.</summary>
    public sealed record Entry(int Number, string Address, string Bytes, string Text, List<string> Messages);

    public List<Entry> Lines { get; } = new();

    /// <summary>Wookie's listing shows at most this many bytes for one source line.</summary>
    public const int MaxBytesListed = 64;
    public bool Assembled { get; private set; } = true;

    public static WookieListing Parse(string text)
    {
        var listing = new WookieListing();
        var pending = new List<string>();
        bool inSymbols = false;
        Entry? last = null;
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            if (raw.Contains("DID NOT ASSEMBLE")) { listing.Assembled = false; continue; }
            var code = Regex.Match(raw, @"^(\d{4}) (.{4}) ((?:[0-9a-f]{2} ?)*)");
            if (code.Success && !inSymbols)
            {
                string bytes = string.Join(" ", code.Groups[3].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                last = new Entry(int.Parse(code.Groups[1].Value), code.Groups[2].Value.Trim(), bytes,
                                 29 < raw.Length ? raw[29..] : "", new List<string>(pending));
                listing.Lines.Add(last);
                pending.Clear();
                continue;
            }
            // Bytes past the first six continue on lines that start with spaces.
            var more = Regex.Match(raw, @"^ {5}((?:[0-9a-f]{2} ?)+)\s*$");
            if (more.Success && null != last && !inSymbols)
            {
                string extra = string.Join(" ", more.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
                int k = listing.Lines.Count - 1;
                listing.Lines[k] = last = last with { Bytes = 0 == last.Bytes.Length ? extra : last.Bytes + " " + extra };
                continue;
            }
            var message = Regex.Match(raw, @"^\s*line no\. (\d+): (.*)$");
            if (message.Success)
            {
                pending.Add(message.Groups[2].Value.Trim());
                continue;
            }
            if (0 < listing.Lines.Count && Regex.IsMatch(raw, @"^(\S+)\s+([0-9a-f]{4})\s*$")) inSymbols = true;
        }
        return listing;
    }
}

/// <summary>
/// A .wookie file: what Wookie showed after running a program.
/// <code>
/// mode FullMemory                 processor mode (FullMemory, Briefcase, RugWarriorBootstrap, RugWarriorExpanded)
/// max 5000000                     instruction limit for the simulator (optional)
/// poke B000 05                    set a byte before running (optional, repeatable)
/// stop Stopped                    how the run ended (optional; "Error message" for a run-time error)
/// register A 3F                   a register after the run (optional, repeatable)
/// memory 1100                     memory from this address after the run; hex bytes follow on the next lines
/// 00 01 02 ...
/// display "W A7"                  the 4-character display, left to right, as Wookie shows it (optional)
/// display-warning yes             whether the display shows Incorrect PIOC Setup (optional)
/// </code>
/// Lines starting with # are comments.
/// </summary>
internal sealed class GoldenRun
{
    public ProcessorMode Mode { get; private set; } = ProcessorMode.FullMemory;
    public int MaxInstructions { get; private set; } = 5_000_000;
    public string? Stop { get; private set; }
    public List<(int Address, byte Value)> Inputs { get; } = new();
    public List<(string Register, int Value)> Registers { get; } = new();
    public List<(int Start, byte[] Bytes)> Memory { get; } = new();
    public string? Display { get; private set; }
    public bool? DisplayWarning { get; private set; }

    /// <summary>
    /// Replaces what <paramref name="other"/> records: its stop, registers, display, and memory bytes take the place of
    /// this run's (a NAME.spec over a NAME.wookie).
    /// </summary>
    public void Apply(GoldenRun other)
    {
        Stop = other.Stop ?? Stop;
        Display = other.Display ?? Display;
        DisplayWarning = other.DisplayWarning ?? DisplayWarning;
        foreach (var (register, value) in other.Registers)
        {
            Registers.RemoveAll(r => r.Register == register);
            Registers.Add((register, value));
        }
        foreach (var (start, bytes) in other.Memory)
            for (int k = 0; k < bytes.Length; ++k)
            {
                int address = start + k;
                int block = Memory.FindIndex(b => b.Start <= address && address < b.Start + b.Bytes.Length);
                if (0 <= block) Memory[block].Bytes[address - Memory[block].Start] = bytes[k];
                else Memory.Add((address, new[] { bytes[k] }));
            }
    }

    public static GoldenRun Parse(string text)
    {
        var run = new GoldenRun();
        int? blockStart = null;
        var bytes = new List<byte>();
        void EndBlock()
        {
            if (blockStart is int s) run.Memory.Add((s, bytes.ToArray()));
            blockStart = null;
            bytes.Clear();
        }
        foreach (var raw in text.Replace("\r", "").Split('\n'))
        {
            string line = raw.Trim();
            if (0 == line.Length || line.StartsWith('#')) continue;
            var parts = line.Split(' ', 2);
            switch (parts[0])
            {
                case "mode": EndBlock(); run.Mode = Enum.Parse<ProcessorMode>(parts[1]); break;
                case "max": EndBlock(); run.MaxInstructions = int.Parse(parts[1]); break;
                case "stop": EndBlock(); run.Stop = parts[1]; break;
                case "poke":
                    EndBlock();
                    var p = parts[1].Split(' ');
                    run.Inputs.Add((Convert.ToInt32(p[0], 16), Convert.ToByte(p[1], 16)));
                    break;
                case "register":
                    EndBlock();
                    var r = parts[1].Split(' ');
                    run.Registers.Add((r[0], Convert.ToInt32(r[1], 16)));
                    break;
                case "memory": EndBlock(); blockStart = Convert.ToInt32(parts[1], 16); break;
                case "display": EndBlock(); run.Display = parts[1].Trim('"'); break;
                case "display-warning": EndBlock(); run.DisplayWarning = "yes" == parts[1]; break;
                default:
                    if (null == blockStart) throw new InvalidDataException("unexpected line: " + line);
                    bytes.AddRange(line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(h => Convert.ToByte(h, 16)));
                    break;
            }
        }
        EndBlock();
        return run;
    }
}
