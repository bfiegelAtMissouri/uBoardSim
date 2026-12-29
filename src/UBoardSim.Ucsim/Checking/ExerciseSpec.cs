// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace UBoardSim.Ucsim.Checking;

/// <summary>
/// Describes one exercise for the checker: which checks apply and which test cases to run. Loaded from an exercise file (JSON);
/// <see cref="ExerciseFileFormat"/> documents the format.
/// </summary>
public sealed partial class ExerciseSpec
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";

    /// <summary>
    /// Regular expression matched against a program (multiline); when it matches, the app selects this exercise
    /// automatically, for example "^\\*\\s*Exercise\\s*4\\b".
    /// </summary>
    public string? Detect { get; set; }

    /// <summary>What the exercise requires that the checker does not check, shown with every result (for example "the header and comments").</summary>
    public string? NotChecked { get; set; }

    /// <summary>The processor the exercise is for: its id in <see cref="Processors.ProcessorCatalog"/>, "hc11" (the 68HC11,
    /// the default), "avr" (the ATmega328P), "rv32imc" (the ESP32-C3), or "cortex-m0plus" (the RP2040).</summary>
    public string Processor { get; set; } = Processors.ProcessorCatalog.DefaultId;

    /// <summary>"FullMemory", "Briefcase", "RugWarriorBootstrap", or "RugWarriorExpanded".</summary>
    public string Mode { get; set; } = "FullMemory";

    /// <summary>A run that executes more instructions than this counts as "did not reach STOP".</summary>
    public int MaxInstructions { get; set; } = 5_000_000;

    public HeaderRule? Header { get; set; }

    /// <summary>Minimum percentage of instruction lines that carry a comment (0 disables the check).</summary>
    public int MinCommentPercent { get; set; }

    /// <summary>An instruction also counts as commented when the instruction line just above or below it has a comment.</summary>
    public bool CountGroupComments { get; set; }

    /// <summary>Regular expression that labels used as branch or jump targets must match (null disables the check).</summary>
    public string? BranchLabelPattern { get; set; }

    public List<string> ForbiddenMnemonics { get; set; } = new();

    /// <summary>Mnemonics the program must use at least once (for example JSR for a subroutine exercise).</summary>
    public List<string> RequiredMnemonics { get; set; } = new();

    /// <summary>Maximum number of STOP instructions (0 disables the check).</summary>
    public int MaxStop { get; set; }

    /// <summary>Report numeric addresses in instruction operands (for example LDAA $B000 instead of LDAA TOTAL).</summary>
    public bool NoHardcodedAddresses { get; set; }

    /// <summary>Lines that must be present unchanged (the provided skeleton's data section).</summary>
    public List<RequiredLine> RequiredLines { get; set; } = new();

    /// <summary>Labels whose bytes the program must not change.</summary>
    public List<string> Inputs { get; set; } = new();

    /// <summary>Labels whose bytes are the program's result; "@A", "@B", "@D", "@X", "@Y", "@SP", or "@CCR" names a register's value at STOP.</summary>
    public List<OutputSpec> Outputs { get; set; } = new();

    public SubroutineRule? Subroutine { get; set; }

    /// <summary>At STOP, SP must equal the value the program loaded with LDS (no bytes left on the stack).</summary>
    public bool StackBalanced { get; set; }

    /// <summary>The program must not read or write bytes of the stack that it has already pulled or closed (68HC11 only).</summary>
    public bool NoClosedStack { get; set; }

    public List<TestCase> Cases { get; set; } = new();

    /// <summary>Title, hint, and visibility per check id (see <see cref="CheckIds"/>, and each test case's group).</summary>
    public Dictionary<string, CheckText> Checks { get; set; } = new();

    public static ExerciseSpec Load(string json) =>
        JsonSerializer.Deserialize(json, ExerciseSpecJsonContext.Default.ExerciseSpec) ?? throw new InvalidDataException("empty exercise spec");

    /// <summary>
    /// Reads an exercise file: either one exercise (an object with "id") or a set ({"title": ..., "exercises": [ ... ]}).
    /// </summary>
    public static ExerciseFile LoadFile(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (JsonValueKind.Object == doc.RootElement.ValueKind && doc.RootElement.TryGetProperty("exercises", out _))
            return Checked(JsonSerializer.Deserialize(json, ExerciseSpecJsonContext.Default.ExerciseFile) ?? throw new InvalidDataException("empty exercise file"));
        return Checked(new ExerciseFile { Exercises = [Load(json)] });
    }

    /// <summary>The file, once each exercise names a processor there is and only the rules that fit it.</summary>
    private static ExerciseFile Checked(ExerciseFile file)
    {
        foreach (var exercise in file.Exercises)
        {
            if (Processors.ProcessorCatalog.Find(exercise.Processor) is not { Available: true })
                throw new InvalidDataException($"exercise \"{exercise.Id}\": there is no processor \"{exercise.Processor}\" ({string.Join(", ", Processors.ProcessorCatalog.Available.Select(p => p.Id))})");
            if (exercise.IsFor68HC11) continue;
            if (0 < exercise.MaxStop) throw new InvalidDataException($"exercise \"{exercise.Id}\": maxStop counts the 68HC11's STOP instructions");
            if (exercise.Subroutine is { InsDesOnlyInSubroutine: true }) throw new InvalidDataException($"exercise \"{exercise.Id}\": insDesOnlyInSubroutine is about the 68HC11's INS and DES");
            if (exercise.NoClosedStack) throw new InvalidDataException($"exercise \"{exercise.Id}\": noClosedStack is for the 68HC11");
            if (exercise.Subroutine is { ResultBytesOnStack: > 0 }) throw new InvalidDataException($"exercise \"{exercise.Id}\": resultBytesOnStack is for the 68HC11");
        }
        return file;
    }
}

public sealed partial class ExerciseSpec
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFor68HC11 => Processors.Hc11Processor.Id.Equals(Processor, StringComparison.OrdinalIgnoreCase);

    /// <summary>What starts a comment line in the syntax of the exercise's processor.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string CommentStart => Processor.ToLowerInvariant() switch
    {
        Processors.Hc11Processor.Id => "*",
        Processors.RiscVProcessor.Id => "#",
        Processors.ArmProcessor.Id => "@",
        _ => ";",
    };

    private static readonly HashSet<string> KnownChecks = typeof(CheckIds).GetFields()
        .Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!).ToHashSet(StringComparer.Ordinal);
}

/// <summary>A file holding a set of exercise specs.</summary>
public sealed class ExerciseFile
{
    /// <summary>Name of the set, shown with the exercises, for example "Loops and tables".</summary>
    public string Title { get; set; } = "";
    public List<ExerciseSpec> Exercises { get; set; } = new();

    /// <summary>The exercise with this id, or the only exercise when the file has one.</summary>
    public ExerciseSpec Find(string? id)
    {
        if (null == id)
            return 1 == Exercises.Count ? Exercises[0] : throw new ArgumentException($"the file has {Exercises.Count} exercises; choose one ({string.Join(", ", Exercises.Select(l => l.Id))})");
        return Exercises.FirstOrDefault(l => l.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
               ?? throw new ArgumentException($"no exercise \"{id}\" in the file ({string.Join(", ", Exercises.Select(l => l.Id))})");
    }
}

public sealed class HeaderRule
{
    /// <summary>Header fields, each a name and a regular expression one comment line must match (for example "Name").</summary>
    public List<HeaderField> Fields { get; set; } = new();

    /// <summary>Text after the first ':' on the field line with this name is reported as the run's name.</summary>
    public string NameField { get; set; } = "Name";

    /// <summary>Text after the first ':' on the field line with this name is reported as the run's ID.</summary>
    public string IdField { get; set; } = "ID";

    public bool RequireDescription { get; set; }

    /// <summary>Regular expression for the heading of the description section.</summary>
    public string DescriptionHeading { get; set; } = @"program\s+description";
    public int MinDescriptionWords { get; set; } = 4;

    public bool RequirePseudocode { get; set; }

    /// <summary>Regular expression for the heading of the pseudocode section.</summary>
    public string PseudocodeHeading { get; set; } = @"pseudo\s*-?\s*code";
    public int MinPseudocodeLines { get; set; } = 3;

    /// <summary>Regular expressions that must not appear in the pseudocode (for example "\\bgoto\\b").</summary>
    public List<string> ForbiddenInPseudocode { get; set; } = new();
}

public sealed class HeaderField
{
    public string Name { get; set; } = "";
    public string Pattern { get; set; } = "";
}

public sealed class RequiredLine
{
    public string Pattern { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class OutputSpec
{
    public string Label { get; set; } = "";

    /// <summary>Bytes per item.</summary>
    public int Bytes { get; set; } = 1;

    /// <summary>
    /// When set, the number of items is the number of values in this input label's list in the test case,
    /// plus <see cref="CountOffset"/> (for example -1 to skip a sentinel). Otherwise one item.
    /// </summary>
    public string? CountFrom { get; set; }
    public int CountOffset { get; set; }
}

public sealed class SubroutineRule
{
    /// <summary>Regular expression for the ORG line that starts the subroutine section, for example "ORG\\s+\\$E000".</summary>
    public string OrgPattern { get; set; } = "";

    /// <summary>Regular expression for the line that ends the subroutine section, when it is not the next ORG or END; the
    /// line is not part of it. For another processor without it, the section goes on to the next .global or section, or to the
    /// end.</summary>
    public string? EndPattern { get; set; }

    /// <summary>Maximum RTS instructions (RET on the other processors) in the subroutine section (0 disables the check).</summary>
    public int MaxRts { get; set; }

    /// <summary>Main-program variables the subroutine must not read or write.</summary>
    public List<string> MainDataLabels { get; set; } = new();

    /// <summary>The subroutine may write only to the stack (local variables must be dynamic).</summary>
    public bool NoStaticVariables { get; set; }

    /// <summary>INS and DES may appear only in the subroutine.</summary>
    public bool InsDesOnlyInSubroutine { get; set; }

    /// <summary>How many bytes of result the subroutine leaves on top of the stack after RTS (0 disables the check; 68HC11 only).</summary>
    public int ResultBytesOnStack { get; set; }
}

public sealed class TestCase
{
    public string Name { get; set; } = "";

    /// <summary>Run this case this many times with new random values (for cases that use rand or randlist).</summary>
    public int Repeat { get; set; } = 1;

    /// <summary>
    /// New operand for the line with this label (FCB, FDB, EQU, or RMB). Values may use rand(lo,hi) and
    /// randlist(count,lo,hi), and rep(count,value), for example "randlist(5,0,8),$FF" or "rep(300,5),$FF".
    /// </summary>
    public Dictionary<string, string> Set { get; set; } = new();

    /// <summary>Regular-expression replacements applied to every line (for example moving a table with a new ORG).</summary>
    public List<Replacement> Replace { get; set; } = new();

    /// <summary>
    /// Expected output values by label, as a comma-separated list ($ hex or decimal), one value per item; rep(count,value)
    /// is allowed. A case without expected values is checked against a reference solution, when one is given.
    /// </summary>
    public Dictionary<string, string> Expect { get; set; } = new();

    /// <summary>
    /// The check this case belongs to; default "results". Cases with the same group are reported as one check,
    /// titled by "checks" (for example a group "moved" titled "Works with the data moved").
    /// </summary>
    public string? Group { get; set; }
}

public sealed class Replacement
{
    public string Find { get; set; } = "";
    public string With { get; set; } = "";
}

/// <summary>How one check is shown.</summary>
public sealed class CheckText
{
    /// <summary>What the check verifies (for example "Works with the tables moved"); a default is used when empty.</summary>
    public string? Title { get; set; }

    /// <summary>Shown when the check does not pass (for example "Read the table through a pointer, not by address").</summary>
    public string? Hint { get; set; }
}

/// <summary>Identifiers of the checks, used as keys of <see cref="ExerciseSpec.Checks"/>.</summary>
public static class CheckIds
{
    public const string AssemblerErrors = "assemblerErrors";
    public const string SimulatorErrors = "simulatorErrors";
    public const string Results = "results";
    public const string Header = "header";
    public const string Description = "description";
    public const string Pseudocode = "pseudocode";
    public const string PseudocodeWords = "pseudocodeWords";
    public const string Comments = "comments";
    public const string BranchLabels = "branchLabels";
    public const string Forbidden = "forbiddenMnemonics";
    public const string Required = "requiredMnemonics";
    public const string MultipleStop = "multipleStop";
    public const string HardcodedAddresses = "hardcodedAddresses";
    public const string DataSection = "requiredLines";
    public const string InputsChanged = "inputsChanged";
    public const string MultipleRts = "multipleRts";
    public const string MainDataInSubroutine = "mainDataInSubroutine";
    public const string StaticVariables = "staticVariables";
    public const string InsDesInMain = "insDesInMain";
    public const string StackBalanced = "stackBalanced";
    public const string ClosedStack = "closedStack";
    public const string ResultOnStack = "resultOnStack";
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ExerciseSpec))]
[JsonSerializable(typeof(ExerciseFile))]
internal sealed partial class ExerciseSpecJsonContext : JsonSerializerContext
{
}
