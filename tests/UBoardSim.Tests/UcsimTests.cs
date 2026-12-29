// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Compression;
using System.Text;
using UBoardSim.Ucsim;
using UBoardSim.Ucsim.Checking;

namespace UBoardSim.Tests;

/// <summary>
/// uCSim's layer under the app: the exercise checker with the example exercise file (tests/Hc11Programs/examples.json),
/// whose reference programs pass every check while faulty variants made from them fail the check meant to catch each
/// fault; the guide; the Licenses topic; and the number converter. A failed check throws with what differed.
/// </summary>
public class UcsimTests
{
    private static readonly string ProgramsDir = Path.Combine(AppContext.BaseDirectory, "Hc11Programs");

    private static void Eq<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: expected {expected}, got {actual}");
    }

    private static string Reference(string id) =>
        File.ReadAllText(Path.Combine(ProgramsDir, $"{id}.asm")).Replace("\r", "");

    private static readonly ExerciseFile Examples = ExerciseSpec.LoadFile(File.ReadAllText(Path.Combine(ProgramsDir, "examples.json")));

    private static ExerciseSpec Spec(string id) => Examples.Find(id);

    private static void Check(bool condition, string what)
    {
        if (!condition) throw new Exception(what);
    }

    private static ExerciseReport Run(string id, string source, bool withReference = true) =>
        new ExerciseChecker(Spec(id), withReference ? Reference(id) : null).Check(source, $"{id}.asm");

    private static CheckStatus Status(ExerciseReport r, string id) =>
        r.Checks.FirstOrDefault(c => c.Id == id)?.Status ?? throw new Exception($"check {id} missing");

    private static string Replace(string source, string find, string with)
    {
        Check(source.Contains(find), $"test setup: \"{find}\" not in the program");
        return source.Replace(find, with);
    }

    private static void ExpectFail(ExerciseReport r, params string[] ids)
    {
        foreach (var id in ids) Check(CheckStatus.Fail == Status(r, id), $"{id} should fail:\n{ExerciseChecker.Format(r, Spec(Path.GetFileNameWithoutExtension(r.FileName)))}");
    }

    private const string StackResult = """
        	ORG	$B000
        VALUE	FCB	5
        RESULT	RMB	2
        	ORG	$C000
        	LDS	#$01FF
        	LDAA	VALUE
        	JSR	SQUARE
        	PULA
        	PULB
        	STD	RESULT
        	STOP
        	ORG	$E000
        SQUARE	TAB
        	MUL
        	PULX
        	PSHB
        	PSHA
        	PSHX
        	RTS
        """;

    private static ExerciseReport RunStack(string source) => new ExerciseChecker(ExerciseSpec.Load("""
        { "id": "stack", "noClosedStack": true, "stackBalanced": true, "outputs": [ { "label": "RESULT", "bytes": 2 } ],
          "subroutine": { "orgPattern": "ORG\\s+\\$E000", "resultBytesOnStack": 2 },
          "cases": [ { "name": "20", "set": { "VALUE": "20" }, "expect": { "RESULT": "400" } } ] }
        """)).Check(source, "stack.asm");

    [Fact(DisplayName = "Checker: a result passed over the stack is found on top after RTS; a hole opened by the caller, a result in a register, and a read of pulled bytes are reported")]
    public void CheckerStackResult()
    {
        Check(!RunStack(StackResult).Failed.Any(), "the correct program passes");
        var inRegister = RunStack(Replace(Replace(StackResult, "\tPULA\n\tPULB\n", ""), "\tPSHB\n\tPSHA\n", ""));
        Check(inRegister.Failed.Select(c => c.Id).SequenceEqual([CheckIds.ResultOnStack]), "a result in D");
        var holeInMain = RunStack(Replace(Replace(StackResult, "\tJSR", "\tDES\n\tDES\n\tJSR"), "\tPULX\n\tPSHB\n\tPSHA\n\tPSHX\n", "\tTSX\n\tSTD\t2,X\n"));
        Check(holeInMain.Failed.Select(c => c.Id).SequenceEqual([CheckIds.ResultOnStack]), "a hole opened by the main program");
        var closed = RunStack(Replace(StackResult, "\tSTD\tRESULT", "\tTSX\n\tDEX\n\tDEX\n\tLDD\t0,X\n\tSTD\tRESULT"));
        Check(closed.Failed.Select(c => c.Id).SequenceEqual([CheckIds.ClosedStack]), "a read of bytes already pulled");
        Check(CheckStatus.Fail == Status(RunStack(Replace(StackResult, "\tJSR\tSQUARE\n\tPULA\n\tPULB\n", "\tTAB\n\tMUL\n")), CheckIds.ResultOnStack), "no call at all");
    }

    [Fact(DisplayName = "Checker: a change past the first line of a long input table is found")]
    public void CheckerLongInputs()
    {
        var spec = ExerciseSpec.Load("""{ "id": "long", "inputs": [ "TABLE" ], "outputs": [ { "label": "@A" } ], "cases": [ { "name": "long", "set": { "TABLE": "rep(300,7)" }, "expect": { "@A": "0" } } ] }""");
        string source = "\tORG\t$B000\nTABLE\tFCB\t1\n\tORG\t$C000\n\tLDX\t#TABLE\n\tLDAB\t#200\n\tABX\n\tCLRA\n\tSTAA\t0,X\n\tSTOP\n";
        Check(CheckStatus.Fail == Status(new ExerciseChecker(spec).Check(source, "long.asm"), CheckIds.InputsChanged), "byte 200 of TABLE changed");
        Check(CheckStatus.Pass == Status(new ExerciseChecker(spec).Check(Replace(source, "\tSTAA\t0,X\n", ""), "long.asm"), CheckIds.InputsChanged), "TABLE unchanged");
    }

    [Fact(DisplayName = "Checker: example exercise file loads; reference programs pass every check")]
    public void CheckerReferencesPass()
    {
        Check("Example exercises" == Examples.Title, "set title");
        Check(Examples.Exercises.Select(e => e.Id).SequenceEqual(["largest", "bitcount"]), "exercise ids");
        foreach (var id in new[] { "largest", "bitcount" })
        {
            var spec = Spec(id);
            var r = Run(id, Reference(id));
            Check(0 == r.Failed.Count(), $"{id} reference:\n{ExerciseChecker.Format(r, spec)}");
            Check(5 < r.Cases.Count && r.Cases.All(c => c.Passed), $"{id} cases:\n{ExerciseChecker.Format(r, spec)}");
            Check("Ada Example" == r.AuthorName, $"{id} author read from the header");
            // Without a reference, the random cases are skipped and the cases with expected values still run.
            var alone = Run(id, Reference(id), withReference: false);
            Check(0 == alone.Failed.Count() && alone.Cases.Count < r.Cases.Count, $"{id} without reference");
        }
    }

    /// <summary>An exercise in a file of its own: register outputs, required mnemonics, no header rules.</summary>
    [Fact(DisplayName = "Checker: an exercise in a file of its own (register outputs, required mnemonics)")]
    public void CheckerGeneralExercise()
    {
        var file = ExerciseSpec.LoadFile("""
            // A comment, as exercise files allow
            {
              "id": "add", "title": "Add X and Y into A",
              "requiredMnemonics": ["ADDA"], "forbiddenMnemonics": ["ABA"],
              "inputs": ["X1", "Y1"], "outputs": [{ "label": "@A" }, { "label": "SUM" }],
              "cases": [ { "name": "3+4", "set": { "X1": "3", "Y1": "4" }, "expect": { "@A": "7", "SUM": "7" } },
                         { "name": "carry", "set": { "X1": "$FF", "Y1": "2" }, "expect": { "@A": "1", "SUM": "1" } } ],
              "checks": { "results": { "hint": "check the carry" }, "requiredMnemonics": { "title": "Uses ADDA" } }
            }
            """);
        var spec = file.Find(null);
        Check("add" == spec.Id && "" == file.Title, "single-exercise file");
        string good = "\tORG $B000\nX1\tFCB 1\nY1\tFCB 2\nSUM\tRMB 1\n\tORG $C000\n\tLDAA X1\n\tADDA Y1\n\tSTAA SUM\n\tSTOP\n";
        var r = new ExerciseChecker(spec).Check(good, "good.asm");
        Check(0 == r.Failed.Count() && 2 == r.Cases.Count && r.Cases.All(c => c.Passed), ExerciseChecker.Format(r, spec));
        Check(null == r.AuthorName && !r.Checks.Any(c => CheckIds.Header == c.Id), "no header rules");

        string bad = good.Replace("\tLDAA X1\n\tADDA Y1", "\tLDAA X1\n\tLDAB Y1\n\tABA");
        var b = new ExerciseChecker(spec).Check(bad, "bad.asm");
        Check(CheckStatus.Fail == Status(b, CheckIds.Required) && CheckStatus.Fail == Status(b, CheckIds.Forbidden)
              && CheckStatus.Pass == Status(b, CheckIds.Results), ExerciseChecker.Format(b, spec));

        string wrong = good.Replace("\tSTAA SUM\n", "\tSTAA SUM\n\tINCA\n");
        var w = new ExerciseChecker(spec).Check(wrong, "wrong.asm");
        Check(CheckStatus.Fail == Status(w, CheckIds.Results) && "check the carry" == w.Checks.First(c => CheckIds.Results == c.Id).Hint
              && ExerciseChecker.Format(w, spec).Contains("Hint: check the carry") && ExerciseChecker.Format(w, spec).Contains(ExerciseChecker.Disclaimer)
              && w.Cases.All(c => c.Detail.Contains("@A: expected")), ExerciseChecker.Format(w, spec));

        bool threw = false;
        try { Examples.Find(null); } catch (ArgumentException) { threw = true; }
        Check(threw, "a file with several exercises needs an exercise id");
    }

    [Fact(DisplayName = "Checker: faults in largest.asm (MUL, labels, inputs, hard-coded, STOP, header, pseudocode, data, results)")]
    public void CheckerLargestFaults()
    {
        string src = Reference("largest");

        var mul = Run("largest", Replace(src, "\tCLRA\t\t\tA holds the largest so far", "\tCLRA\t\t\tA holds the largest so far\n\tMUL"));
        ExpectFail(mul, CheckIds.Forbidden);

        var label = Run("largest", src.Replace("KEEP", "SKIP"));
        ExpectFail(label, CheckIds.BranchLabels);

        // Clearing a table value changes an input.
        var inputs = Run("largest", Replace(src, "\tSTAA\tBIGGEST\t\tstore the result", "\tSTAA\tBIGGEST\t\tstore the result\n\tCLR\tTABLE\t\tchange an input"));
        ExpectFail(inputs, CheckIds.InputsChanged);
        Check(CheckStatus.Pass == Status(inputs, CheckIds.Results), "results still correct when an input changes");

        var hard = Run("largest", Replace(src, "\tSTAA\tBIGGEST\t\tstore the result", "\tSTAA\t$B005\t\tstore the result"));
        ExpectFail(hard, CheckIds.HardcodedAddresses);
        Check(CheckStatus.Pass == Status(hard, CheckIds.Results), "hard-coded address still gives correct results");

        var stops = Run("largest", Replace(src, "\tBNE\tNEXT\t\tmore values?", "\tBEQ\tDONE\n\tBRA\tNEXT\nDONE\tSTAA\tBIGGEST\n\tSTOP"));
        ExpectFail(stops, CheckIds.MultipleStop);

        var header = Run("largest", Replace(src, "* Author: Ada Example", "* Author:"));
        ExpectFail(header, CheckIds.Header);

        var pseudo = Run("largest", Replace(src, "*     i = i + 1", "*     i = i + 1; goto top"));
        ExpectFail(pseudo, CheckIds.PseudocodeWords);

        var data = Run("largest", Replace(src, "TABLE\tFCB\t23,7,91,42,64", "TABLE\tFDB\t23,7"));
        ExpectFail(data, CheckIds.DataSection);

        // A signed compare takes $80 (-128) as smaller than $7F.
        var signed = Run("largest", Replace(src, "\tBHS\tKEEP", "\tBGE\tKEEP"));
        ExpectFail(signed, CheckIds.Results);
        Check(signed.Checks.First(c => CheckIds.Results == c.Id).Hint!.Contains("unsigned"), "hint shown for results");
        Check(signed.Cases.Any(c => c.Name.StartsWith("A") && c.Passed) && signed.Cases.Any(c => c.Name.StartsWith("E") && !c.Passed),
            "case A still passes; case E fails");

        // SUBA then ADDA leaves A and sets C as CMPA does, but the exercise requires CMPA.
        var noCmpa = Run("largest", Replace(src, "\tCMPA\t0,X\t\tis this value larger?", "\tSUBA\t0,X\n\tADDA\t0,X"));
        ExpectFail(noCmpa, CheckIds.Required);
        Check(CheckStatus.Pass == Status(noCmpa, CheckIds.Results), "SUBA still gives correct results");

        var broken = Run("largest", Replace(src, "\tSTAA\tBIGGEST", "\tSTAZ\tBIGGEST"));
        Check(!broken.Assembled, "STAZ does not assemble");
        ExpectFail(broken, CheckIds.AssemblerErrors);
        Check(CheckStatus.Fail == Status(broken, CheckIds.Results), "no results when assembly fails");
    }

    [Fact(DisplayName = "Checker: faults in bitcount.asm (main data, static variable, index, stack, moved, RTS, INS/DES, JSR)")]
    public void CheckerBitcountFaults()
    {
        string src = Reference("bitcount");

        // The subroutine reads the value through the main program's pointer instead of the register.
        var pointer = Run("bitcount", Replace(src, "ONES\tPSHX\t\t\tkeep the caller's X", "ONES\tLDAA\t0,X\n\tPSHX\t\t\tkeep the caller's X"));
        ExpectFail(pointer, CheckIds.MainDataInSubroutine);

        // The subroutine writes to a variable instead of the stack.
        var stat = Run("bitcount", Replace(Replace(src, "BITS\tRMB\t5\t\tone count per value", "BITS\tRMB\t5\t\tone count per value\nLEFT\tRMB\t1"),
            "\tDEC\t0,X\t\tone bit fewer", "\tDEC\t0,X\t\tone bit fewer\n\tSTAA\tLEFT"));
        ExpectFail(stat, CheckIds.StaticVariables);

        // An 8-bit index added to the table addresses with ABX and ABY fails for more than 255 values.
        int from = src.IndexOf("\tLDX\t#VALS", StringComparison.Ordinal);
        int to = src.IndexOf("DONE\tSTOP", StringComparison.Ordinal) + "DONE\tSTOP".Length;
        var index = Run("bitcount", src[..from] + """
            	CLRB			index = 0
            LOOP	LDX	#VALS
            	ABX
            	LDAA	0,X
            	BEQ	DONE
            	PSHB			keep the index
            	JSR	ONES
            	TBA			count into A
            	PULB			index back
            	LDY	#BITS
            	ABY
            	STAA	0,Y
            	INCB
            	BRA	LOOP
            DONE	STOP
            """.Replace("\r", "") + src[to..]);
        Check(CheckStatus.Pass == Status(index, CheckIds.Results), $"index version works for short tables:\n{ExerciseChecker.Format(index, Spec("bitcount"))}");
        ExpectFail(index, "long");

        // One byte left on the stack.
        var stack = Run("bitcount", Replace(src, "\tLDS\t#$01FF\t\tstack at the top of internal RAM", "\tLDS\t#$01FF\t\tstack at the top of internal RAM\n\tPSHA"));
        ExpectFail(stack, CheckIds.StackBalanced);

        var moved = Run("bitcount", Replace(src, "\tLDX\t#VALS\t\tX points at the values", "\tLDX\t#$B000\t\tX points at the values"));
        ExpectFail(moved, "moved", CheckIds.HardcodedAddresses);

        var rts = Run("bitcount", Replace(src, "\tCLRB\t\t\tB counts the ones", "\tCLRB\t\t\tB counts the ones\n\tTSTA\n\tBNE\tSHIFT\n\tINS\n\tPULX\n\tRTS"));
        ExpectFail(rts, CheckIds.MultipleRts);

        var insMain = Run("bitcount", Replace(src, "\tINY\t\t\tnext count", "\tINY\t\t\tnext count\n\tDES\n\tINS"));
        ExpectFail(insMain, CheckIds.InsDesInMain);

        // Without JSR (here a JMP there and a JMP back), the required-instruction check fails.
        var noJsr = Run("bitcount", src.Replace("\tJSR\tONES", "\tJMP\tONES\nBACK\tNOP").Replace("\tRTS", "\tJMP\tBACK"));
        ExpectFail(noJsr, CheckIds.Required);
    }

    [Fact(DisplayName = "Checker: test-case patching (set, rep, replace)")]
    public void CheckerPatching()
    {
        string src = "VALS\tFCB\t1,2,3\t comment\nLIMIT\tEQU\t$FF\n\tORG\t$B000\n\tLDS\t#$01FF\tinit";
        string patched = ExerciseChecker.Patch(src, new Dictionary<string, string> { ["VALS"] = "4,5", ["LIMIT"] = "$FE" },
            [new Replacement { Find = @"(\bLDS\s+#)[^\s;*]+", With = "${1}$$7FFF" }, new Replacement { Find = @"ORG(\s+)\$B000\b", With = "ORG${1}$$A000" }]);
        Check("VALS\tFCB\t4,5\t comment\nLIMIT\tEQU\t$FE\n\tORG\t$A000\n\tLDS\t#$7FFF\tinit" == patched, patched);
    }

    /// <summary>Checking many programs from a .zip: submitter names, Latin-1 files, the CSV, and the reports .zip.</summary>
    [Fact(DisplayName = "Checker: checking many programs from a .zip")]
    public void CheckerBatch()
    {
        string src = Reference("largest");
        using var zipBytes = new MemoryStream();
        using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, byte[] bytes) { using var e = zip.CreateEntry(name).Open(); e.Write(bytes); }
            Add("lovelaceada_123_456_largest.asm", Encoding.UTF8.GetBytes(src));
            Add("turingalan_LATE_234_567_largest.asm", Encoding.Latin1.GetBytes(src.Replace("Ada Example", "José Niño").Replace("KEEP", "SKIP")));
            Add("notes.txt", Encoding.UTF8.GetBytes("not a program"));
        }
        zipBytes.Position = 0;
        var subs = BatchChecker.ReadZip(zipBytes);
        Check(2 == subs.Count, "only .asm files are read");
        var spec = Spec("largest");
        Check(0 == BatchChecker.ReferenceProblems(spec, src, 1).Count, "reference passes");
        int progressCalls = 0;
        var results = BatchChecker.CheckAsync(spec, subs, src, progress: new Progress<int>(_ => ++progressCalls)).GetAwaiter().GetResult();
        Check(2 == results.Count, "two checked");
        var first = results[0];
        var second = results[1];
        Check("lovelaceada" == first.SubmitterName && 0 == first.Report.Failed.Count(), $"first: {first.SubmitterName}");
        Check("turingalan" == second.SubmitterName && "José Niño" == second.Report.AuthorName
              && second.Report.Failed.Select(c => c.Id).SequenceEqual([CheckIds.BranchLabels]), $"second: {second.Report.AuthorName}");
        Check(10 == second.Report.Cases.Count, "random cases ran with the reference");

        string csv = BatchChecker.Csv(results);
        var rows = csv.TrimEnd().Split('\n');
        Check(3 == rows.Length && rows[2].Contains("turingalan") && rows[2].Contains("FAIL") && !csv.Contains("score"), csv);

        using var reports = new ZipArchive(new MemoryStream(BatchChecker.ReportsZip(spec, results)));
        var names = reports.Entries.Select(e => e.FullName).OrderBy(n => n).ToList();
        Check(names.SequenceEqual(["reports/lovelaceada_123_456_largest.txt", "reports/turingalan_LATE_234_567_largest.txt", "results.csv"]),
            string.Join(", ", names));
    }

    /// <summary>A misspelled field is an error; the in-app starter exercise loads and works.</summary>
    [Fact(DisplayName = "Checker: misspelled fields rejected; starter exercise works")]
    public void CheckerFormatAndStarter()
    {
        bool threw = false;
        try { ExerciseSpec.LoadFile("""{ "id": "x", "outputz": [] }"""); } catch (System.Text.Json.JsonException) { threw = true; }
        Check(threw, "misspelled field rejected");

        var starter = ExerciseSpec.LoadFile(ExerciseFileFormat.Starter).Find(null);
        string program = "\tORG $B000\nFIRST\tFCB 1\nSECOND\tFCB 1\nSUM\tRMB 1\n\tORG $C000\n\tLDAA FIRST\n\tADDA SECOND\n\tSTAA SUM\n\tSTOP\n";
        var r = new ExerciseChecker(starter).Check(program, "add.asm");
        Check(2 == r.Cases.Count && r.Cases.All(c => c.Passed) && 0 == r.Failed.Count(), ExerciseChecker.Format(r, starter));
        Check(ExerciseFileFormat.Reference.Contains("@CCR"), "reference covers the fields");
    }

    [Fact(DisplayName = "Help: the Licenses topic holds the MIT License and the third-party licenses")]
    public void LicensesTopic()
    {
        var topic = AppGuide.Topics.Single(t => "Licenses" == t.Title);
        Check(topic.Text.Contains("Copyright (c) 2026 Brian Fiegel"), "uCSim's copyright notice");
        Check(topic.Text.Contains("Permission is hereby granted, free of charge"), "the MIT License text");
        Check(topic.Text.Contains("Copyright (c) AvaloniaUI OÜ"), "Avalonia's notice");
        Check(topic.Text.Contains("SIL OPEN FONT LICENSE Version 1.1"), "the Inter font's license");
        Check(topic.Text.Contains("Bitstream Vera"), "the DejaVu fonts' license");
    }

    /// <summary>The Number Converter: every form of a byte or word, and messages for mistakes.</summary>
    [Fact(DisplayName = "Number Converter: hex, decimal, signed, binary, ASCII")]
    public void NumberConverterForms()
    {
        string Show(string input) => string.Join(" | ", NumberConverter.Convert(input, out string? error).Select(f => $"{f.Name}: {f.Text}")) + (error ?? "");
        Eq("Hex: $C8 | Decimal (unsigned): 200 | Signed, 8 bits: −56 | Signed, 16 bits: 200 | Binary: %1100 1000 | ASCII: (not a printable character)",
           Show("$C8"), "$C8");
        Eq("Hex: $FF | Decimal (unsigned): 255 | Signed, 8 bits: −1 | Signed, 16 bits: −1 | Binary: %1111 1111 | ASCII: (not a printable character)",
           Show("-1"), "-1");
        Eq("Hex: $41 | Decimal (unsigned): 65 | Signed, 8 bits: 65 | Signed, 16 bits: 65 | Binary: %0100 0001 | ASCII: 'A", Show("'A"), "'A");
        Eq("Hex: $FF38 | Decimal (unsigned): 65,336 | Signed, 16 bits: −200 | Binary: %1111 1111 0011 1000", Show("-200"), "-200");
        Eq("Hex: $05 | Decimal (unsigned): 5 | Signed, 8 bits: 5 | Signed, 16 bits: 5 | Binary: %0000 0101 | ASCII: (not a printable character)",
           Show("%101"), "%101");
        Eq("The 68HC11 assembler writes hex with $, for example $7F (not 0x7F).", Show("0x7F"), "0x7F");
        Eq("'2' is not a binary digit (0 or 1).", Show("%102"), "%102");
        Eq("The value must fit in 16 bits: -32,768 to 65,535 ($0000-$FFFF).", Show("70000"), "too large");
    }

    /// <summary>For a GNU assembler's processor the converter reads and writes numbers as that assembler does.</summary>
    [Fact(DisplayName = "Number Converter: 0x, 0b, and octal for the ATmega328P")]
    public void NumberConverterGnuForms()
    {
        string Show(string input) => string.Join(" | ", NumberConverter.Convert(input, out string? error, "0x").Select(f => $"{f.Name}: {f.Text}")) + (error ?? "");
        const string SixtyFive = "Hex: 0x41 | Decimal (unsigned): 65 | Signed, 8 bits: 65 | Signed, 16 bits: 65 | Binary: 0b0100 0001 | ASCII: 'A'";
        foreach (string input in new[] { "0x41", "0X41", "0b01000001", "0101", "65", "'A'" }) Eq(SixtyFive, Show(input), input);
        Eq("Hex: 0xFF38 | Decimal (unsigned): 65,336 | Signed, 16 bits: −200 | Binary: 0b1111 1111 0011 1000", Show("-200"), "-200");
        Eq("The value must fit in 16 bits: -32,768 to 65,535 (0x0000-0xFFFF).", Show("70000"), "too large");
        Eq("Digits must follow 0x.", Show("0x"), "0x alone");
        Eq("Hex: 0x00", Show("0").Split(" | ")[0], "0");
    }

    [Fact(DisplayName = "Number Converter: 32 bits for the ESP32-C3")]
    public void NumberConverter32Bits()
    {
        string Show(string input) => string.Join(" | ", NumberConverter.Convert(input, out string? error, "0x", 32).Select(f => $"{f.Name}: {f.Text}")) + (error ?? "");
        Eq("Hex: 0xFFFFFFFE | Decimal (unsigned): 4,294,967,294 | Signed, 32 bits: −2 | Binary: 0b1111 1111 1111 1111 1111 1111 1111 1110", Show("0xFFFFFFFE"), "0xFFFFFFFE");
        Eq("Hex: 0xFF38 | Decimal (unsigned): 65,336 | Signed, 16 bits: −200 | Signed, 32 bits: −200 | Binary: 0b1111 1111 0011 1000", Show("-200"), "-200");
        Eq("Hex: 0x00011170 | Decimal (unsigned): 70,000 | Signed, 32 bits: 70,000 | Binary: 0b0000 0000 0000 0001 0001 0001 0111 0000", Show("70000"), "70000");
        Eq("The value must fit in 32 bits: -2,147,483,648 to 4,294,967,295 (0x00000000-0xFFFFFFFF).", Show("0x100000000"), "too large");
        Eq("The value must fit in 32 bits: -2,147,483,648 to 4,294,967,295 (0x00000000-0xFFFFFFFF).", Show("-2147483649"), "too small");
    }

    /// <summary>"Using uCSim" topics exist and have no dash in place of a comma.</summary>
    [Fact(DisplayName = "Help: Using uCSim topics")]
    public void AppGuideTopics()
    {
        Check(10 <= AppGuide.Topics.Length, "guide topics");
        foreach (var t in AppGuide.Topics)
        {
            Check(0 < t.Title.Length && 100 < t.Text.Length, $"topic {t.Title} has text");
            // The Licenses topic quotes license texts word for word, so the style check does not apply to it.
            if ("Licenses" != t.Title)
                Check(!t.Text.Contains(" \u2014 ") && !t.Text.Contains(" -- "), $"topic {t.Title}: no dash used as a comma");
        }
    }
}
