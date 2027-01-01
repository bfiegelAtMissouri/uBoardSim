// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Ucsim.Checking;

public enum CheckStatus { Pass, Fail, NotChecked }

/// <summary>Outcome of one check. Hint is the exercise file's hint for this check, shown when it does not pass.</summary>
public sealed record CheckResult(string Id, string Title, CheckStatus Status, IReadOnlyList<string> Details, string? Hint);

/// <summary>Outcome of one test-case run; Group is the check the case belongs to.</summary>
public sealed record CaseResult(string Name, bool Passed, string Detail, string Group);

/// <summary>Everything the checker found for one program.</summary>
public sealed class ExerciseReport
{
    public string FileName { get; init; } = "";
    public string? AuthorName { get; set; }
    public string? AuthorId { get; set; }
    public bool Assembled { get; set; }
    public List<CheckResult> Checks { get; } = new();
    public List<CaseResult> Cases { get; } = new();

    public int CasesPassed => Cases.Count(c => c.Passed);
    public IEnumerable<CheckResult> Failed => Checks.Where(c => CheckStatus.Fail == c.Status);
}

/// <summary>
/// Checks a program against a <see cref="ExerciseSpec"/>: rules that can be read from the source, and test runs. With a reference solution, every test case (including random ones) is also run on the reference and
/// the outputs are compared; without one, only cases that list expected values are checked.
/// </summary>
public sealed class ExerciseChecker
{
    /// <summary>Shown with every result, so a pass is not read as "the exercise is done".</summary>
    public const string Disclaimer =
        "Passing these checks does not mean the exercise is complete or correct. The checker tests only what this exercise " +
        "file lists; the exercise's other requirements still apply.";

    private static readonly Regex RandList = new(@"randlist\((\d+),(\d+),(\d+)\)", RegexOptions.IgnoreCase);
    private static readonly Regex Rand = new(@"rand\((\d+),(\d+)\)", RegexOptions.IgnoreCase);

    private readonly ExerciseSpec spec;
    private readonly string? referenceSource;
    private readonly Random random;
    private readonly Func<IProcessor> newProcessor;

    /// <param name="newProcessor">Makes the processor each program assembles and runs on, with its default options;
    /// the exercise's processor when null.</param>
    public ExerciseChecker(ExerciseSpec spec, string? referenceSource = null, int seed = 1, Func<IProcessor>? newProcessor = null)
    {
        this.spec = spec;
        this.referenceSource = referenceSource;
        random = new Random(seed);
        this.newProcessor = newProcessor ?? (() => ProcessorCatalog.Create(spec.Processor) ?? new Hc11Processor());
    }

    /// <summary>Gives the text of a file that the program includes; null when no file can be had.</summary>
    public Func<string, byte[]?>? ReadFile { get; init; }

    /// <summary>A processor in the exercise file's mode (its first mode when the file names none it has).</summary>
    private IProcessor NewProcessor()
    {
        var processor = newProcessor();
        processor.ReadFile = ReadFile;
        int mode = processor.Modes.ToList().FindIndex(m => m.Id.Equals(spec.Mode, StringComparison.OrdinalIgnoreCase));
        processor.ModeIndex = Math.Max(0, mode);
        processor.PeripheralsRunOn = false;
        return processor;
    }

    public ExerciseReport Check(string source, string fileName)
    {
        var report = new ExerciseReport { FileName = fileName };
        var asm = NewProcessor().Assemble(source);
        report.Assembled = asm.Success;

        if (null != spec.Header) ReadHeaderIdentity(source, report);

        // ---- assembler
        var asmMessages = asm.Messages.Select(m => $"line {m.LineNumber}: {(m.IsWarning ? "warning: " : "")}{m.Text}").ToList();
        Add(report, CheckIds.AssemblerErrors, "Assembles without errors or warnings", 0 == asmMessages.Count, asmMessages);

        // ---- header and comments
        if (null != spec.Header) CheckHeader(source, report);
        if (0 < spec.MinCommentPercent) CheckComments(asm, report);
        if (null != spec.BranchLabelPattern) CheckBranchLabels(asm, report);
        if (0 < spec.ForbiddenMnemonics.Count) CheckForbidden(asm, report);
        if (0 < spec.RequiredMnemonics.Count) CheckRequired(asm, report);
        if (0 < spec.MaxStop) CheckStopCount(asm, report);
        if (spec.NoHardcodedAddresses) CheckHardcoded(asm, report);
        if (0 < spec.RequiredLines.Count) CheckRequiredLines(source, report);
        if (null != spec.Subroutine) CheckSubroutineStatic(asm, report);

        // ---- runs
        if (asm.Success) RunCases(source, report);
        else
        {
            // No test case can run, so none produces a correct result.
            report.Checks.Add(new CheckResult(CheckIds.Results, Title(CheckIds.Results), CheckStatus.Fail,
                ["no test case could run: the program did not assemble"], HintFor(CheckIds.Results)));
            foreach (var id in new[] { CheckIds.SimulatorErrors, CheckIds.InputsChanged, CheckIds.StackBalanced,
                         CheckIds.MainDataInSubroutine, CheckIds.StaticVariables, CheckIds.ClosedStack, CheckIds.ResultOnStack })
                if (Applies(id)) report.Checks.Add(new CheckResult(id, Title(id), CheckStatus.NotChecked, ["the program did not assemble"], HintFor(id)));
        }

        return report;
    }

    // ------------------------------------------------------------------ helpers

    private CheckText? TextFor(string id) => spec.Checks.TryGetValue(id, out var t) ? t : null;

    private string? HintFor(string id) => TextFor(id)?.Hint is { Length: > 0 } h ? h : null;

    private bool Applies(string id) => id switch
    {
        CheckIds.InputsChanged => 0 < spec.Inputs.Count,
        CheckIds.StackBalanced => spec.StackBalanced,
        CheckIds.MainDataInSubroutine => spec.Subroutine is { MainDataLabels.Count: > 0 },
        CheckIds.StaticVariables => spec.Subroutine is { NoStaticVariables: true },
        CheckIds.ClosedStack => spec.NoClosedStack,
        CheckIds.ResultOnStack => spec.Subroutine is { ResultBytesOnStack: > 0 },
        _ => true,
    };

    /// <summary>The exercise file's title for a check when it gives one, otherwise the default title.</summary>
    private string Title(string id, string? fallback = null) =>
        TextFor(id)?.Title is { Length: > 0 } t ? t : fallback ?? DefaultTitle(id);

    /// <summary>What a program's end is called: STOP on the 68HC11.</summary>
    private string End => spec.IsFor68HC11 ? "STOP" : "its end";

    private string DefaultTitle(string id) => id switch
    {
        CheckIds.Results => "Correct results on the test cases",
        CheckIds.SimulatorErrors => $"Runs to {End} without simulator errors",
        CheckIds.InputsChanged => "Input variables are not changed",
        CheckIds.StackBalanced => $"No bytes left on the stack at {End}",
        CheckIds.MainDataInSubroutine => "Subroutine does not access main-program variables",
        CheckIds.StaticVariables => "Subroutine uses only stack (dynamic) variables",
        CheckIds.ClosedStack => "No access to a part of the stack that is already closed",
        CheckIds.ResultOnStack => $"Subroutine returns with its {spec.Subroutine?.ResultBytesOnStack}-byte result on top of the stack",
        _ => id,
    };

    private void Add(ExerciseReport report, string id, string title, bool passed, IReadOnlyList<string> details) =>
        report.Checks.Add(new CheckResult(id, Title(id, title), passed ? CheckStatus.Pass : CheckStatus.Fail, details, HintFor(id)));

    private static readonly Regex HeaderLine = new(@"^\s*\*", RegexOptions.Compiled);
    private static readonly Regex Border = new(@"^\s*\*{5,}\s*$", RegexOptions.Compiled);

    private static readonly Regex GnuHeaderLine = new(@"^\s*(;+|@+|//+|/\*+|\*+/?|#+(?!\s*(?:include|define|undef|if|ifdef|ifndef|elif|else|endif|error)\b))", RegexOptions.Compiled);
    private static readonly Regex GnuBorder = new(@"^\s*[;@/*=#-]{5,}\s*$", RegexOptions.Compiled);

    /// <summary>The leading block of comment and blank lines, without what starts a comment: '*', or for a GNU assembler
    /// ';', '#', or "//", or a /* comment */ over several lines.</summary>
    private List<string> HeaderBlock(string source)
    {
        var lines = new List<string>();
        if (!spec.IsFor68HC11)
        {
            bool inside = false;
            foreach (var raw in source.Replace("\r", "").Split('\n'))
            {
                if (0 == raw.Trim().Length) { lines.Add(""); continue; }
                var start = GnuHeaderLine.Match(raw);
                if (!inside && (!start.Success || start.Value.TrimStart().StartsWith('*'))) break;
                bool opens = !inside && start.Value.TrimStart().StartsWith("/*", StringComparison.Ordinal);
                int close = (inside || opens) ? raw.IndexOf("*/", opens ? start.Length : 0, StringComparison.Ordinal) : -1;
                lines.Add(GnuBorder.IsMatch(raw) ? "\u0001" : raw[(start.Success ? start.Length : 0)..(0 <= close && close >= start.Length ? close : raw.Length)]);
                inside = (inside || opens) && 0 > close;
            }
            return lines;
        }
        foreach (var raw in source.Replace("\r", "").Split('\n'))
        {
            if (0 == raw.Trim().Length) { lines.Add(""); continue; }
            if (!HeaderLine.IsMatch(raw)) break;
            lines.Add(Border.IsMatch(raw) ? "\u0001" : raw.TrimStart()[1..]);
        }
        return lines;
    }

    /// <summary>Reads the author's name and ID: the text after the first ':' on the lines matching those header fields.</summary>
    private void ReadHeaderIdentity(string source, ExerciseReport report)
    {
        var rule = spec.Header!;
        string? FieldText(string fieldName)
        {
            var field = rule.Fields.FirstOrDefault(f => f.Name.Equals(fieldName, StringComparison.OrdinalIgnoreCase));
            if (null == field) return null;
            var line = HeaderBlock(source).FirstOrDefault(l => Regex.IsMatch(l, field.Pattern, RegexOptions.IgnoreCase));
            int colon = line?.IndexOf(':') ?? -1;
            return 0 > colon ? null : line![(colon + 1)..].Trim() is { Length: > 0 } text ? text : null;
        }
        report.AuthorName = FieldText(rule.NameField);
        report.AuthorId = FieldText(rule.IdField);
    }

    // ------------------------------------------------------------------ header

    private void CheckHeader(string source, ExerciseReport report)
    {
        var rule = spec.Header!;
        var header = HeaderBlock(source);

        var missing = rule.Fields
            .Where(f => !header.Any(l => Regex.IsMatch(l, f.Pattern, RegexOptions.IgnoreCase)))
            .Select(f => $"missing or empty: {f.Name}")
            .ToList();
        if (0 < rule.Fields.Count)
            Add(report, CheckIds.Header, "Header has " + string.Join(", ", rule.Fields.Select(f => f.Name)), 0 == missing.Count, missing);

        int descAt = header.FindIndex(l => Regex.IsMatch(l, rule.DescriptionHeading, RegexOptions.IgnoreCase));
        int pseudoAt = header.FindIndex(l => Regex.IsMatch(l, rule.PseudocodeHeading, RegexOptions.IgnoreCase));

        if (rule.RequireDescription)
        {
            string text = "";
            if (0 <= descAt)
            {
                int end = pseudoAt > descAt ? pseudoAt : header.Count;
                var parts = new List<string> { Regex.Replace(header[descAt], "^.*?(" + rule.DescriptionHeading + @")\s*:?", "", RegexOptions.IgnoreCase) };
                for (int i = descAt + 1; i < end && "\u0001" != header[i]; ++i) parts.Add(header[i]);
                text = string.Join(" ", parts).Trim();
            }
            int words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            Add(report, CheckIds.Description, "Header has a program description", words >= rule.MinDescriptionWords,
                0 > descAt ? ["no description heading in the header"]
                : words < rule.MinDescriptionWords ? [$"the description has {words} word(s); at least {rule.MinDescriptionWords} required"] : []);
        }

        var pseudo = new List<string>();
        if (0 <= pseudoAt)
            for (int i = pseudoAt + 1; i < header.Count; ++i)
                if ("\u0001" != header[i] && 0 < header[i].Trim().Length) pseudo.Add(header[i]);

        if (rule.RequirePseudocode)
            Add(report, CheckIds.Pseudocode, "Header has pseudocode", pseudo.Count >= rule.MinPseudocodeLines,
                0 > pseudoAt ? ["no pseudocode heading in the header"]
                : pseudo.Count < rule.MinPseudocodeLines ? [$"the pseudocode has {pseudo.Count} line(s); at least {rule.MinPseudocodeLines} required"] : []);

        if (0 < rule.ForbiddenInPseudocode.Count && 0 < pseudo.Count)
        {
            var hits = new List<string>();
            foreach (var line in pseudo)
                foreach (var pattern in rule.ForbiddenInPseudocode)
                    if (Regex.IsMatch(line, pattern, RegexOptions.IgnoreCase)) hits.Add($"\"{line.Trim()}\"");
            Add(report, CheckIds.PseudocodeWords, "Pseudocode avoids the disallowed constructs", 0 == hits.Count, hits);
        }
    }

    // ------------------------------------------------------------------ source rules

    private void CheckComments(AssembledProgram asm, ExerciseReport report)
    {
        var instr = asm.Lines.Where(l => l.IsInstruction).ToList();
        if (0 == instr.Count) return;
        var commentedLines = instr.Where(l => 0 < l.Comment.Length).Select(l => l.LineNumber).ToHashSet();
        // A comment can describe a short group of instructions, so with CountGroupComments an instruction also counts when the instruction on the line just above or below it has a comment.
        bool Covered(ProgramLine l) => commentedLines.Contains(l.LineNumber) ||
                                   (spec.CountGroupComments && (commentedLines.Contains(l.LineNumber - 1) || commentedLines.Contains(l.LineNumber + 1)));
        var bare = instr.Where(l => !Covered(l)).ToList();
        int own = (int)Math.Floor(100.0 * commentedLines.Count / instr.Count);
        int percent = (int)Math.Floor(100.0 * (instr.Count - bare.Count) / instr.Count);
        var details = new List<string>
        {
            spec.CountGroupComments
                ? $"{percent}% of {instr.Count} instructions have a comment on their line or an adjacent instruction line ({own}% on their own line); at least {spec.MinCommentPercent}% required"
                : $"{percent}% of {instr.Count} instructions have a comment; at least {spec.MinCommentPercent}% required",
        };
        details.AddRange(bare.Take(10).Select(l => $"line {l.LineNumber}: no comment: {l.Source.Trim()}"));
        Add(report, CheckIds.Comments, $"At least {spec.MinCommentPercent}% of instructions are commented", percent >= spec.MinCommentPercent, details);
    }

    private void CheckBranchLabels(AssembledProgram asm, ExerciseReport report)
    {
        var pattern = new Regex(spec.BranchLabelPattern!);
        var targets = asm.AllLines.Select(l => l.JumpTarget).Where(t => null != t).Select(t => t!).ToHashSet(StringComparer.Ordinal);
        var calls = asm.AllLines
            .Where(l => l.IsCall)
            .Select(l => l.OperandText.Trim())
            .ToHashSet(StringComparer.Ordinal);
        var bad = targets.Where(t => !calls.Contains(t) && !pattern.IsMatch(t)).OrderBy(t => t).ToList();
        Add(report, CheckIds.BranchLabels, "Branch and jump labels follow the naming rule", 0 == bad.Count,
            bad.Select(b => $"label \"{b}\" does not follow the naming rule").ToList());
    }

    private void CheckForbidden(AssembledProgram asm, ExerciseReport report)
    {
        var hits = asm.AllLines.Where(l => null != l.Instruction &&
                                        spec.ForbiddenMnemonics.Contains(l.Instruction, StringComparer.OrdinalIgnoreCase))
            .Select(l => $"line {l.LineNumber}: {l.Source.Trim()}").ToList();
        Add(report, CheckIds.Forbidden, $"Does not use {string.Join(", ", spec.ForbiddenMnemonics)}", 0 == hits.Count, hits);
    }

    private void CheckRequired(AssembledProgram asm, ExerciseReport report)
    {
        var used = asm.AllLines.Where(l => null != l.Instruction).Select(l => l.Instruction!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = spec.RequiredMnemonics.Where(m => !used.Contains(m)).Select(m => $"no {m.ToUpperInvariant()} instruction").ToList();
        Add(report, CheckIds.Required, $"Uses {string.Join(", ", spec.RequiredMnemonics)}", 0 == missing.Count, missing);
    }

    private void CheckStopCount(AssembledProgram asm, ExerciseReport report)
    {
        var stops = asm.Lines.Where(l => "STOP" == l.Instruction).ToList();
        Add(report, CheckIds.MultipleStop, "Exactly one STOP", 1 <= stops.Count && stops.Count <= spec.MaxStop,
            0 == stops.Count ? ["no STOP instruction"] : stops.Count > spec.MaxStop
                ? stops.Select(l => $"line {l.LineNumber}: STOP").ToList() : []);
    }

    private void CheckHardcoded(AssembledProgram asm, ExerciseReport report)
    {
        var hits = asm.AllLines.Where(l => NumericAddress.None != l.NumericAddress)
            .Select(l => $"line {l.LineNumber}: {l.Source.Trim()}" + (NumericAddress.Pointer == l.NumericAddress ? " (address loaded as a number)" : ""))
            .ToList();
        Add(report, CheckIds.HardcodedAddresses, "No hard-coded addresses in instructions (use labels)", 0 == hits.Count, hits);
    }

    private void CheckRequiredLines(string source, ExerciseReport report)
    {
        var lines = source.Replace("\r", "").Split('\n');
        var missing = spec.RequiredLines.Where(r => !lines.Any(l => Regex.IsMatch(l, r.Pattern, RegexOptions.IgnoreCase)))
            .Select(r => $"missing or changed: {r.Description}").ToList();
        Add(report, CheckIds.DataSection, "Required lines are present (provided template)", 0 == missing.Count, missing);
    }

    /// <summary>Addresses of the instructions in the subroutine section (from the subroutine ORG to the next ORG or END).</summary>
    private (int Lo, int Hi)? SubroutineRange(AssembledProgram asm)
    {
        var rule = spec.Subroutine!;
        int start = asm.Lines.ToList().FindIndex(l => Regex.IsMatch(l.Source, rule.OrgPattern, RegexOptions.IgnoreCase));
        if (0 > start) return null;
        int lo = int.MaxValue, hi = -1;
        // An ORG line has no code of its own; a subroutine's label can have its first instruction beside it.
        for (int i = spec.IsFor68HC11 ? start + 1 : start; i < asm.Lines.Count; ++i)
        {
            var l = asm.Lines[i];
            if (null != rule.EndPattern ? Regex.IsMatch(l.Source, rule.EndPattern, RegexOptions.IgnoreCase) : l.Mnemonic is { } m && EndsSection(m)) break;
            if (l.Address is int a && 0 < l.Bytes.Count)
            {
                lo = Math.Min(lo, a);
                hi = Math.Max(hi, a + l.Bytes.Count - 1);
            }
        }
        return 0 > hi ? null : (lo, hi);
    }

    private bool EndsSection(string mnemonic) => spec.IsFor68HC11 ? mnemonic.ToUpperInvariant() is "ORG" or "END"
        : mnemonic.ToLowerInvariant() is ".global" or ".globl" or ".text" or ".data" or ".bss" or ".section" or ".end";

    private void CheckSubroutineStatic(AssembledProgram asm, ExerciseReport report)
    {
        var rule = spec.Subroutine!;
        var range = SubroutineRange(asm);
        bool InSub(ProgramLine l) => range is { } r && l.Address is int a && a >= r.Lo && a <= r.Hi;

        if (0 < rule.MaxRts)
        {
            string ret = spec.IsFor68HC11 ? "RTS" : Processors.ArmProcessor.Id.Equals(spec.Processor, StringComparison.OrdinalIgnoreCase) ? "return (BX LR or POP {PC})" : "RET";
            var rts = asm.Lines.Where(l => l.IsReturn && InSub(l)).ToList();
            Add(report, CheckIds.MultipleRts, $"Subroutine has a single {ret}", null != range && rts.Count == rule.MaxRts,
                null == range ? [spec.IsFor68HC11 ? "no subroutine section found (ORG for the subroutine missing?)" : "no subroutine found (its label missing?)"]
                : 0 == rts.Count ? [$"no {ret} in the subroutine"]
                : rts.Count > rule.MaxRts ? rts.Select(l => $"line {l.LineNumber}: {l.Source.Trim()}").ToList() : []);
        }
        if (rule.InsDesOnlyInSubroutine)
        {
            var hits = asm.Lines.Where(l => l.Instruction is "INS" or "DES" && !InSub(l))
                .Select(l => $"line {l.LineNumber}: {l.Source.Trim()}").ToList();
            Add(report, CheckIds.InsDesInMain, "INS and DES are used only in the subroutine", 0 == hits.Count, hits);
        }
    }

    // ------------------------------------------------------------------ runs

    private sealed class CaseRun
    {
        public AssembledProgram? Program;
        public string? AssemblyError;
        public RunOutcome Reason;
        public string? Error;
        public IProcessor? Processor;
        public Dictionary<string, byte[]> Outputs = new();
        public List<string> InputChanges = new();
        public List<string> MainDataAccesses = new();
        public List<string> StaticWrites = new();
        public List<string> ClosedStackAccesses = new();
        public List<string> WrongReturns = new();
        public int Returns;
        public string? StackImbalance;
    }

    private void RunCases(string source, ExerciseReport report)
    {
        var simErrors = new List<string>();
        var inputChanges = new List<string>();
        var mainAccess = new List<string>();
        var staticWrites = new List<string>();
        var stack = new List<string>();
        var closedStack = new List<string>();
        var wrongReturns = new List<string>();
        int returns = 0;
        var caseFailuresByGroup = new Dictionary<string, List<string>>();

        foreach (var tc in spec.Cases)
        {
            for (int rep = 0; rep < Math.Max(1, tc.Repeat); ++rep)
            {
                var values = tc.Set.ToDictionary(kv => kv.Key, kv => Expand(kv.Value));
                bool needsReference = 0 == tc.Expect.Count;
                if (needsReference && null == referenceSource) continue;   // random or hidden case without a reference
                string name = 1 < tc.Repeat ? $"{tc.Name} #{rep + 1}" : tc.Name;
                if (0 < values.Count) name += " (" + string.Join(", ", values.Select(kv => $"{kv.Key} = {Shorten(kv.Value)}")) + ")";
                string group = tc.Group ?? CheckIds.Results;

                var outcome = RunOne(WithData(source, values, tc.Replace));
                if (null != outcome.AssemblyError)
                {
                    Fail(report, caseFailuresByGroup, name, group, $"could not set the test data: {outcome.AssemblyError}");
                    continue;
                }
                mainAccess.AddRange(outcome.MainDataAccesses.Take(3).Select(s => $"{name}: {s}"));
                staticWrites.AddRange(outcome.StaticWrites.Take(3).Select(s => $"{name}: {s}"));
                closedStack.AddRange(outcome.ClosedStackAccesses.Take(3).Select(s => $"{name}: {s}"));
                wrongReturns.AddRange(outcome.WrongReturns.Take(1).Select(s => $"{name}: {s}"));
                returns += outcome.Returns;
                if (RunOutcome.Stopped != outcome.Reason)
                {
                    string why = RunOutcome.Error == outcome.Reason ? outcome.Error! : $"did not reach {End} within {spec.MaxInstructions:N0} instructions";
                    if (CheckIds.Results == group) simErrors.Add($"{name}: {why}");
                    Fail(report, caseFailuresByGroup, name, group, why);
                    continue;
                }

                inputChanges.AddRange(outcome.InputChanges.Select(s => $"{name}: {s}"));
                if (null != outcome.StackImbalance) stack.Add($"{name}: {outcome.StackImbalance}");

                Dictionary<string, byte[]> expected;
                if (!needsReference) expected = ExpectedFromSpec(tc, outcome.Processor!);
                else
                {
                    var reference = RunOne(WithData(referenceSource!, values, tc.Replace));
                    if (null != reference.AssemblyError || RunOutcome.Stopped != reference.Reason)
                    {
                        report.Cases.Add(new CaseResult(name, true, "skipped: the reference solution did not run on this case (" +
                            (reference.AssemblyError ?? reference.Error ?? $"did not reach {End}") + ")", group));
                        continue;
                    }
                    expected = reference.Outputs;
                }

                var diffs = new List<string>();
                foreach (var (label, want) in expected)
                {
                    byte[] got;
                    if (RegisterBytes(outcome.Processor!, label) is { } regBytes) got = regBytes;
                    else if (outcome.Program!.Symbols.TryGetValue(label, out int at)) got = HighFirst(outcome.Processor!, Snapshot(outcome.Processor!, (at, at + want.Length - 1)), SizeOf(label));
                    else { diffs.Add($"{label}: label not found"); continue; }
                    if (!want.SequenceEqual(got)) diffs.Add(Difference(label, want, got));
                }
                if (0 == diffs.Count) report.Cases.Add(new CaseResult(name, true, "correct: " + string.Join("; ", expected.Select(kv => $"{kv.Key} = {ShortHex(kv.Value)}")), group));
                else Fail(report, caseFailuresByGroup, name, group, string.Join("; ", diffs));
            }
        }

        bool anyRun = 0 < report.Cases.Count;
        if (!anyRun)
        {
            report.Checks.Add(new CheckResult(CheckIds.Results, Title(CheckIds.Results), CheckStatus.NotChecked,
                ["no test cases with expected values (a reference solution is needed for the others)"], HintFor(CheckIds.Results)));
            return;
        }

        var resultFails = caseFailuresByGroup.GetValueOrDefault(CheckIds.Results) ?? [];
        Add(report, CheckIds.Results, Title(CheckIds.Results), 0 == resultFails.Count, resultFails);
        foreach (var (group, fails) in caseFailuresByGroup.Where(kv => CheckIds.Results != kv.Key))
            Add(report, group, group, false, fails);
        foreach (var group in spec.Cases.Select(c => c.Group).Where(r => null != r && CheckIds.Results != r).Distinct())
            if (!caseFailuresByGroup.ContainsKey(group!) && report.Cases.Any(c => c.Group == group))
                Add(report, group!, group!, true, []);

        Add(report, CheckIds.SimulatorErrors, Title(CheckIds.SimulatorErrors), 0 == simErrors.Count, simErrors);
        if (Applies(CheckIds.InputsChanged)) Add(report, CheckIds.InputsChanged, Title(CheckIds.InputsChanged), 0 == inputChanges.Count, inputChanges.Distinct().Take(10).ToList());
        if (Applies(CheckIds.StackBalanced)) Add(report, CheckIds.StackBalanced, Title(CheckIds.StackBalanced), 0 == stack.Count, stack.Take(10).ToList());
        if (Applies(CheckIds.MainDataInSubroutine)) Add(report, CheckIds.MainDataInSubroutine, Title(CheckIds.MainDataInSubroutine), 0 == mainAccess.Count, mainAccess.Take(10).ToList());
        if (Applies(CheckIds.StaticVariables)) Add(report, CheckIds.StaticVariables, Title(CheckIds.StaticVariables), 0 == staticWrites.Count, staticWrites.Take(10).ToList());
        if (Applies(CheckIds.ClosedStack)) Add(report, CheckIds.ClosedStack, Title(CheckIds.ClosedStack), 0 == closedStack.Count, closedStack.Take(10).ToList());
        if (Applies(CheckIds.ResultOnStack))
            Add(report, CheckIds.ResultOnStack, Title(CheckIds.ResultOnStack), 0 < returns && 0 == wrongReturns.Count,
                0 == returns ? ["the subroutine never returned"] : wrongReturns.Take(10).ToList());
    }

    private static void Fail(ExerciseReport report, Dictionary<string, List<string>> byGroup, string name, string group, string why)
    {
        report.Cases.Add(new CaseResult(name, false, why, group));
        if (!byGroup.TryGetValue(group, out var list)) byGroup[group] = list = new List<string>();
        list.Add($"{name}: {why}");
    }

    /// <summary>The bytes of each value of an output.</summary>
    private int SizeOf(string label) => spec.Outputs.FirstOrDefault(o => o.Label == label)?.Bytes ?? 1;

    /// <summary>Values of <paramref name="size"/> bytes from memory with the high byte first, as results are compared and
    /// shown, whatever the processor's order.</summary>
    private static byte[] HighFirst(IProcessor processor, byte[] bytes, int size) =>
        processor.LittleEndian && 1 < size ? bytes.Chunk(size).SelectMany(value => value.Reverse()).ToArray() : bytes;

    private Dictionary<string, byte[]> ExpectedFromSpec(TestCase tc, IProcessor processor)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var (label, text) in tc.Expect)
        {
            int size = RegisterOf(processor, label)?.Bytes ?? SizeOf(label);
            var bytes = new List<byte>();
            foreach (var item in ExpandRepeat(text).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            {
                long v = ParseNumber(item);
                for (int k = size - 1; k >= 0; --k) bytes.Add((byte)(v >> (8 * k)));
            }
            result[label] = bytes.ToArray();
        }
        return result;
    }

    private CaseRun RunOne(string source)
    {
        var outcome = new CaseRun();
        var sim = NewProcessor();
        var program = sim.Assemble(source);
        outcome.Program = program;
        if (!program.Success)
        {
            var m = program.Messages.First(x => !x.IsWarning);
            outcome.AssemblyError = $"line {m.LineNumber}: {m.Text}";
            return outcome;
        }

        sim.Load(program);
        outcome.Processor = sim;
        // The stack pointer a program starts with, where the processor or the start-up code sets it: main's return address
        // may stay on the stack of a program that ends in a loop.
        int? startPointer = sim.StackDefined ? sim.StackPointer : null;

        // Input bytes before the run.
        var inputs = spec.Inputs.Select(label => (label, range: LabelRange(program, label))).Where(x => null != x.range).ToList();
        var before = inputs.ToDictionary(x => x.label, x => Snapshot(sim, x.range!.Value));

        // Subroutine observers.
        var rule = spec.Subroutine;
        var subRange = null != rule ? SubroutineRange(program) : null;
        var mainRanges = null == rule ? [] : rule.MainDataLabels.Select(l => (l, r: LabelRange(program, l))).Where(x => null != x.r).ToList();
        if (null != rule && subRange is { } sr)
        {
            sim.AccessObserver = (pc, addr, write) =>
            {
                if (pc < sr.Lo || pc > sr.Hi) return;
                foreach (var (label, r) in mainRanges)
                    if (addr >= r!.Value.Lo && addr <= r.Value.Hi && 20 > outcome.MainDataAccesses.Count)
                        outcome.MainDataAccesses.Add($"instruction at {sim.HexPrefix}{pc:X4} ({LineText(program, pc)}) {(write ? "writes" : "reads")} {label} at {sim.HexPrefix}{addr:X4}");
                if (rule.NoStaticVariables && write && sim.StackDefined && !(addr > sim.StackPointer && addr <= sim.StackBase)
                    && !(addr == sim.StackPointer) && 20 > outcome.StaticWrites.Count)
                    outcome.StaticWrites.Add($"instruction at {sim.HexPrefix}{pc:X4} ({LineText(program, pc)}) writes {sim.HexPrefix}{addr:X4}, outside the stack");
            };
        }

        if (spec.NoClosedStack || spec.Subroutine is { ResultBytesOnStack: > 0 }) WatchStack(sim, program, subRange, outcome);

        outcome.Reason = sim.Run(spec.MaxInstructions);
        if (RunOutcome.Running == outcome.Reason) outcome.Reason = RunOutcome.NotLoaded; // ran out of instructions
        outcome.Error = sim.LastError;
        if (RunOutcome.Stopped != outcome.Reason) return outcome;

        foreach (var o in spec.Outputs)
        {
            if (RegisterBytes(sim, o.Label) is { } regBytes) { outcome.Outputs[o.Label] = regBytes; continue; }
            if (!program.Symbols.TryGetValue(o.Label, out int addr)) continue;
            int count = 1;
            if (null != o.CountFrom)
            {
                var line = program.Lines.FirstOrDefault(l => l.Label == o.CountFrom);
                int bytes = true == program.DataSizes?.TryGetValue(o.CountFrom, out int size) ? size : null == line ? 0 : DataBytes(program, line);
                count = Math.Max(0, bytes + o.CountOffset);
            }
            outcome.Outputs[o.Label] = HighFirst(sim, Snapshot(sim, (addr, addr + o.Bytes * count - 1)), o.Bytes);
        }

        foreach (var (label, range) in inputs)
        {
            var after = Snapshot(sim, range!.Value);
            if (!after.SequenceEqual(before[label])) outcome.InputChanges.Add($"{label} changed from {Hex(before[label])} to {Hex(after)}");
        }

        if (spec.StackBalanced && sim.StackDefined && sim.StackPointer != sim.StackBase && sim.StackPointer != startPointer)
        {
            int from = startPointer ?? sim.StackBase;
            outcome.StackImbalance = $"SP = {sim.HexPrefix}{sim.StackPointer:X4} at {End}, but the stack started at {sim.HexPrefix}{from:X4} ({from - sim.StackPointer} byte(s) left)";
        }
        return outcome;
    }

    /// <summary>Follows a 68HC11 program's stack while it runs: accesses to bytes already pulled or closed, and where SP is after each
    /// return of the subroutine.</summary>
    private void WatchStack(IProcessor sim, AssembledProgram program, (int Lo, int Hi)? subroutine, CaseRun outcome)
    {
        var instructionAt = program.Lines.Where(l => l.IsInstruction && l.Address is int).GroupBy(l => l.Address!.Value).ToDictionary(g => g.Key, g => g.First());
        int resultBytes = spec.Subroutine?.ResultBytesOnStack ?? 0;
        var before = sim.AccessObserver;
        int lowest = int.MaxValue;                       // the lowest address SP has had
        var calls = new Stack<int>();                    // SP before each call that has not returned
        bool secondByte = false;                         // of the return address, which calls and returns access low byte first or last
        sim.AccessObserver = (pc, address, write) =>
        {
            before?.Invoke(pc, address, write);
            if (!sim.StackDefined || !instructionAt.TryGetValue(pc, out var line)) return;
            if (line.IsCall && write || line.IsReturn && !write)
            {
                if (line.IsCall && !secondByte) calls.Push(address);                      // the low byte goes where SP pointed
                if (line.IsReturn && secondByte && calls.TryPop(out int atCall) && subroutine is { } s && pc >= s.Lo && pc <= s.Hi)
                {
                    ++outcome.Returns;
                    int left = atCall - address;                                          // SP is at the low byte after the return
                    if (left != resultBytes)
                        outcome.WrongReturns.Add($"{LineText(program, pc)}: after the return, the stack holds {left} byte(s) more than before the call, not {resultBytes}");
                }
                secondByte = !secondByte;
                lowest = Math.Min(lowest, address - 1);
                return;
            }
            string mnemonic = line.Instruction ?? "";
            if (mnemonic.StartsWith("PSH", StringComparison.Ordinal)) lowest = Math.Min(lowest, address - 1);
            else if (!mnemonic.StartsWith("PUL", StringComparison.Ordinal))
            {
                lowest = Math.Min(lowest, sim.StackPointer);
                if (address > lowest && address <= sim.StackPointer && 20 > outcome.ClosedStackAccesses.Count)
                    outcome.ClosedStackAccesses.Add($"{LineText(program, pc)} {(write ? "writes" : "reads")} {sim.HexPrefix}{address:X4}, but SP is {sim.HexPrefix}{sim.StackPointer:X4}");
            }
        };
    }

    /// <summary>The number of bytes a data line defines, with the unlabeled FCB, FDB, and FCC lines right after it that go on with its list.</summary>
    private static int DataBytes(AssembledProgram program, ProgramLine line)
    {
        if (0 == line.Bytes.Count || !IsData(line)) return line.Bytes.Count;
        int size = line.Bytes.Count;
        foreach (var next in program.Lines.SkipWhile(l => l != line).Skip(1))
        {
            if (string.IsNullOrEmpty(next.Mnemonic) && string.IsNullOrEmpty(next.Label)) continue;      // blank and comment lines
            if (!string.IsNullOrEmpty(next.Label) || !IsData(next) || next.Address != line.Address + size) break;
            size += next.Bytes.Count;
        }
        return size;

        static bool IsData(ProgramLine l) => l.Mnemonic?.ToUpperInvariant() is "FCB" or "FDB" or "FCC";
    }

    /// <summary>The register an output such as "@A" or "@SP" names (by its short name), or null for a label.</summary>
    private static ProcessorRegister? RegisterOf(IProcessor processor, string label) =>
        label.StartsWith('@') ? processor.Registers.FirstOrDefault(r => r.ShortName.Equals(label[1..], StringComparison.OrdinalIgnoreCase)) : null;

    /// <summary>A register's value at STOP, high byte first, for an output named "@A", "@D", "@X", and so on.</summary>
    private static byte[]? RegisterBytes(IProcessor processor, string label)
    {
        if (RegisterOf(processor, label) is not { } register) return null;
        long value = processor.ReadRegister(processor.Registers.ToList().IndexOf(register));
        var bytes = new byte[register.Bytes];
        for (int k = 0; bytes.Length > k; ++k) bytes[k] = (byte)(value >> (8 * (bytes.Length - 1 - k)));
        return bytes;
    }

    private static string LineText(AssembledProgram program, int pc) =>
        program.LineOfAddress.TryGetValue(pc, out int n) ? $"line {n}: {program.Lines.First(l => l.LineNumber == n).Source.Trim()}" : "?";

    /// <summary>Address range of the bytes defined on a label's line (FCB/FDB/FCC bytes, or the RMB count).</summary>
    private static (int Lo, int Hi)? LabelRange(AssembledProgram program, string label)
    {
        if (null != program.DataSizes)
            return program.DataSizes.TryGetValue(label, out int bytes) && 0 < bytes ? (program.Symbols[label], program.Symbols[label] + bytes - 1) : null;
        var line = program.Lines.FirstOrDefault(l => l.Label == label);
        if (line?.Address is not int a) return null;
        int size = DataBytes(program, line);
        if (0 == size && true == line.Mnemonic?.Equals("RMB", StringComparison.OrdinalIgnoreCase))
        {
            var v = program.Variables.FirstOrDefault(x => x.Name == label);
            int next = program.Lines.Where(l => l.LineNumber > line.LineNumber && l.Address is int).Select(l => l.Address!.Value).FirstOrDefault(a);
            size = next > a ? next - a : v?.Size ?? 1;
        }
        return 0 == size ? null : (a, a + size - 1);
    }

    private static byte[] Snapshot(IProcessor sim, (int Lo, int Hi) r)
    {
        var bytes = new byte[Math.Max(0, r.Hi - r.Lo + 1)];
        for (int i = 0; i < bytes.Length; ++i) bytes[i] = sim.Peek(r.Lo + i, out _);
        return bytes;
    }

    /// <summary>Describes a wrong output; for long outputs, only the first differing position.</summary>
    private string Difference(string label, byte[] want, byte[] got)
    {
        if (16 >= want.Length) return $"{label}: expected {Hex(want)}, got {Hex(got)}";
        int i = 0;
        while (i < want.Length && want[i] == got[i]) ++i;
        int from = Math.Max(0, i - 2), count = Math.Min(8, want.Length - from);
        return $"{label}: first difference at byte {i} (address {label}+{i}): expected ...{Hex(want[from..(from + count)])}..., got ...{Hex(got[from..(from + count)])}...";
    }

    private static string Shorten(string list)
    {
        var items = list.Split(',');
        return 8 >= items.Length ? list : string.Join(",", items.Take(4)) + $",... ({items.Length} values)," + items[^1];
    }

    private string ShortHex(byte[] bytes) => 16 >= bytes.Length ? Hex(bytes) : Hex(bytes[..8]) + $"... ({bytes.Length} bytes)";

    private string Prefix => spec.IsFor68HC11 ? "$" : "0x";

    private string Hex(byte[] bytes) => 0 == bytes.Length ? "(none)" : Prefix + string.Concat(bytes.Select(b => b.ToString("X2")));

    private static long ParseNumber(string s)
    {
        s = s.Trim();
        if (s.StartsWith('$')) return long.Parse(s[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (s.StartsWith('%')) return Convert.ToInt64(s[1..], 2);
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return long.Parse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (s.StartsWith("0b", StringComparison.OrdinalIgnoreCase)) return Convert.ToInt64(s[2..], 2);
        return long.Parse(s, CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ source patching

        private static readonly Regex Repeat = new(@"rep\((\d+),([^,()]+)\)", RegexOptions.IgnoreCase);

    /// <summary>Expands rep(count,value) into count copies of value.</summary>
    private static string ExpandRepeat(string value) =>
        Repeat.Replace(value, m => string.Join(",", Enumerable.Repeat(m.Groups[2].Value.Trim(), int.Parse(m.Groups[1].Value))));

    /// <summary>
    /// The program with each test case's data applied, in the order <see cref="Check"/> runs them (random values come
    /// from this checker's seed). Used to make the Wookie comparison tests.
    /// </summary>
    public IEnumerable<(string Name, string Source)> CaseSources(string source)
    {
        foreach (var tc in spec.Cases)
            for (int rep = 0; rep < Math.Max(1, tc.Repeat); ++rep)
            {
                var values = tc.Set.ToDictionary(kv => kv.Key, kv => Expand(kv.Value));
                yield return (1 < tc.Repeat ? $"{tc.Name} #{rep + 1}" : tc.Name, WithData(source, values, tc.Replace));
            }
    }

    /// <summary>Expands rep(count,value), rand(lo,hi), and randlist(count,lo,hi) in a test value.</summary>
    private string Expand(string value)
    {
        value = ExpandRepeat(value);
        value = RandList.Replace(value, m =>
        {
            int n = int.Parse(m.Groups[1].Value), lo = int.Parse(m.Groups[2].Value), hi = int.Parse(m.Groups[3].Value);
            return string.Join(",", Enumerable.Range(0, n).Select(_ => random.Next(lo, hi + 1)));
        });
        return Rand.Replace(value, m => random.Next(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value) + 1).ToString());
    }

    private static readonly Regex DataLine = new(
        @"^(?<label>[A-Za-z_.][A-Za-z0-9_.$]*):?(?<ws1>[ \t]+)(?<dir>FCB|FDB|EQU|RMB|FCC)(?<ws2>[ \t]+)(?<op>[^ \t,]+(?:,[ \t]*[^ \t,]+)*)(?<rest>.*)$",
        RegexOptions.IgnoreCase);

    /// <summary>How the data of a program for a GNU assembler is found in its source. <paramref name="ends"/> has the characters
    /// that end an operand: ';' starts a comment for the AVR and ends a statement for the others, whose comments start with '#' (RISC-V)
    /// or '@' (Arm).
    /// </summary>
    private sealed class GnuPatterns(string ends)
    {
        private const string Name = "[A-Za-z_.][A-Za-z0-9_.$]*";

        private readonly string operand = $@"(?<op>(?:""[^""]*""|'.'?|(?!//|/\*)[^{ends}""'])*?)(?<rest>\s*(?:(?:[{ends}]|//|/\*).*)?)$";

        /// <summary>A data line, whose label can be on a line above: NAME: .byte 1, 2.</summary>
        public Regex DataLine => dataLine ??= new($@"^(?<before>\s*(?:(?<label>{Name})\s*:\s*)?\.(?:byte|half|word|short|hword|2byte|4byte|8byte|int|long|dword|quad|space|skip|zero|ascii|asciz|string)\s+)" + operand,
            RegexOptions.IgnoreCase);

        /// <summary>A constant: .equ NAME, 1; NAME = 1; or #define NAME 1.</summary>
        public Regex Constant => constant ??= new($@"^(?<before>\s*(?:\.(?:equ|set)\s+(?<label>{Name})\s*,|(?<label>{Name})\s*=(?!=)|#\s*define\s+(?<label>[A-Za-z_][A-Za-z0-9_]*)(?=\s))\s*)" + operand,
            RegexOptions.IgnoreCase);

        public Regex LabelAlone => labelAlone ??= new($@"^\s*(?<label>{Name})\s*:\s*(?:(?:[{ends}]|//|/\*).*)?$");

        public Regex Blank => blank ??= new($@"^\s*(?:(?:[{ends}]|//|/\*).*)?$");

        private Regex? dataLine, constant, labelAlone, blank;
    }

    /// <summary>The patterns for each <see cref="ExerciseSpec.CommentStart"/>.</summary>
    private static readonly Dictionary<string, GnuPatterns> PatternsOf = new() { [";"] = new(";"), ["#"] = new(";#"), ["@"] = new(";@") };

    /// <summary>Applies a test case to a program for a GNU assembler, as <see cref="Patch"/> does.</summary>
    private static string PatchGnu(GnuPatterns patterns, string source, IReadOnlyDictionary<string, string> values, IReadOnlyList<Replacement> replacements)
    {
        var lines = source.Replace("\r", "").Split('\n');
        string above = "";
        for (int i = 0; lines.Length > i; ++i)
        {
            var data = patterns.DataLine.Match(lines[i]);
            var match = data.Success ? data : patterns.Constant.Match(lines[i]);
            string label = match.Groups["label"].Success ? match.Groups["label"].Value : data.Success ? above : "";
            if (patterns.LabelAlone.Match(lines[i]) is { Success: true } alone) above = alone.Groups["label"].Value;
            else if (!patterns.Blank.IsMatch(lines[i])) above = "";
            if (match.Success && values.TryGetValue(label, out var value))
            {
                lines[i] = match.Groups["before"].Value + value + match.Groups["rest"].Value;
            }
            foreach (var r in replacements) lines[i] = Regex.Replace(lines[i], r.Find, r.With, RegexOptions.IgnoreCase);
        }
        return string.Join("\n", lines);
    }

    /// <summary>The program with a test case's data, in the exercise's processor's syntax.</summary>
    private string WithData(string source, IReadOnlyDictionary<string, string> values, List<Replacement> replacements) =>
        spec.IsFor68HC11 ? Patch(source, values, replacements) : PatchGnu(PatternsOf[spec.CommentStart], source, values, replacements);

    /// <summary>Applies a test case: new operands for labeled data lines, then regular-expression replacements.</summary>
    public static string Patch(string source, IReadOnlyDictionary<string, string> values, IEnumerable<Replacement> replacements)
    {
        var lines = source.Replace("\r", "").Split('\n');
        var reps = replacements.ToList();
        for (int i = 0; i < lines.Length; ++i)
        {
            var m = DataLine.Match(lines[i]);
            if (m.Success && values.TryGetValue(m.Groups["label"].Value, out var v))
                lines[i] = $"{m.Groups["label"].Value}{m.Groups["ws1"].Value}{m.Groups["dir"].Value}{m.Groups["ws2"].Value}{v}{m.Groups["rest"].Value}";
            foreach (var r in reps) lines[i] = Regex.Replace(lines[i], r.Find, r.With, RegexOptions.IgnoreCase);
            lines[i] = SplitLongDataLine(lines[i]);
        }
        return string.Join("\n", lines);
    }

    /// <summary>
    /// Writes a long FCB or FDB list (from rep(300,...) test data, for example) as several lines of 16 values, because
    /// Wookie reads at most 510 characters of a line (WookieQuirks.md, "Assembler").
    /// </summary>
    private static string SplitLongDataLine(string line)
    {
        if (200 >= line.Length) return line;
        var m = DataLine.Match(line);
        if (!m.Success) return line;
        string dir = m.Groups["dir"].Value;
        if (!dir.Equals("FCB", StringComparison.OrdinalIgnoreCase) && !dir.Equals("FDB", StringComparison.OrdinalIgnoreCase)) return line;
        var items = m.Groups["op"].Value.Split(',').Select(x => x.Trim()).ToList();
        var chunks = items.Chunk(16).Select(c => string.Join(",", c)).ToList();
        var sb = new StringBuilder();
        sb.Append($"{m.Groups["label"].Value}{m.Groups["ws1"].Value}{dir}{m.Groups["ws2"].Value}{chunks[0]}{m.Groups["rest"].Value}");
        foreach (var chunk in chunks.Skip(1)) sb.Append($"\n\t{dir}\t{chunk}");
        return sb.ToString();
    }

    // ------------------------------------------------------------------ text report

    public static string Format(ExerciseReport r, ExerciseSpec spec)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{spec.Title}");
        sb.AppendLine($"File: {r.FileName}");
        if (null != r.AuthorName) sb.AppendLine($"Name: {r.AuthorName}");
        if (null != r.AuthorId) sb.AppendLine($"ID: {r.AuthorId}");
        sb.AppendLine();
        foreach (var c in r.Checks)
        {
            string mark = c.Status switch { CheckStatus.Pass => "PASS", CheckStatus.Fail => "FAIL", _ => "----" };
            sb.AppendLine($"{mark}  {c.Title}");
            if (CheckStatus.Fail == c.Status && null != c.Hint) sb.AppendLine($"        Hint: {c.Hint}");
            foreach (var d in c.Details.Take(12)) sb.AppendLine($"        {d}");
        }
        if (0 < r.Cases.Count)
        {
            sb.AppendLine();
            sb.AppendLine($"Test cases: {r.CasesPassed} of {r.Cases.Count} passed");
            foreach (var c in r.Cases) sb.AppendLine($"  {(c.Passed ? "pass" : "FAIL")}  {c.Name}: {c.Detail}");
        }
        sb.AppendLine();
        sb.AppendLine(Disclaimer);
        if (spec.NotChecked is { Length: > 0 } notChecked) sb.AppendLine("Not checked here: " + notChecked);
        return sb.ToString();
    }
}
