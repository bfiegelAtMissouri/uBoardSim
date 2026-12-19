// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>What a part of a source line is, as the assembler read it.</summary>
public enum Hc11FieldKind
{
    /// <summary>A word in column 1.</summary>
    Label,
    /// <summary>A 68HC11 instruction mnemonic (or an accepted alias such as LDA).</summary>
    Instruction,
    /// <summary>An assembler directive (ORG, EQU, FCB, ...).</summary>
    Directive,
    /// <summary>A word in the mnemonic column that is neither an instruction nor a directive.</summary>
    Unknown,
    Operand,
    /// <summary>Text after the operand; also everything after an instruction that takes no operand.</summary>
    Comment,
    /// <summary>A whole line that is a comment (* or ; in column 1).</summary>
    CommentLine,
}

/// <summary>
/// One part of a source line: where it starts in the line, how long it is, what it is, and the assembler message
/// about it, if the message is about this part (for example "Unrecognized Mnemonic" on the mnemonic).
/// </summary>
public readonly record struct Hc11SourceField(int Start, int Length, Hc11FieldKind Kind, Hc11AssemblerMessage? Problem = null);

/// <summary>
/// Splits an assembled line into its columns the way the assembler read it, for syntax coloring. The fields come
/// from what the assembler recorded for the line (<see cref="AsmLine.Label"/>, <see cref="AsmLine.Mnemonic"/>,
/// <see cref="AsmLine.OperandText"/>), so the coloring shows exactly how the line was read: a word in column 1 is a
/// label, the operand ends at the first space, and an instruction with no operand turns the rest into a comment.
/// </summary>
public static class Hc11SourceFields
{
    public static List<Hc11SourceField> Of(Hc11ListingLine line)
    {
        var fields = new List<Hc11SourceField>();
        string s = line.Source;
        if (0 == s.Trim().Length) return fields;
        if (s[0] is '*' or ';')
        {
            fields.Add(new Hc11SourceField(0, s.Length, Hc11FieldKind.CommentLine));
            return fields;
        }

        Hc11AssemblerMessage? Message(params string[] starts) =>
            line.Messages.FirstOrDefault(m => starts.Any(t => m.Text.StartsWith(t, StringComparison.Ordinal)));

        int i = 0;
        if (!char.IsWhiteSpace(s[0]))
        {
            while (i < s.Length && !char.IsWhiteSpace(s[i])) ++i;
            var labelProblem = Message("Invalid label", "Phasing Error")
                               ?? line.Messages.FirstOrDefault(m => m.Text.Contains("is in column 1", StringComparison.Ordinal));
            fields.Add(new Hc11SourceField(0, i, Hc11FieldKind.Label, labelProblem));
        }
        while (i < s.Length && char.IsWhiteSpace(s[i])) ++i;
        if (i >= s.Length) return fields;
        if (s[i] is '*' or ';')
        {
            // A comment where the mnemonic would start (the assembler reads it as Wookie does).
            fields.Add(new Hc11SourceField(i, s.Length - i, 0 == fields.Count ? Hc11FieldKind.CommentLine : Hc11FieldKind.Comment));
            return fields;
        }

        int mnemonicStart = i;
        while (i < s.Length && !char.IsWhiteSpace(s[i])) ++i;
        string mnemonic = s[mnemonicStart..i];
        Hc11FieldKind kind = null != Hc11OpcodeTable.Lookup(mnemonic) ? Hc11FieldKind.Instruction
                       : Hc11Assembler.IsDirectiveName(mnemonic) ? Hc11FieldKind.Directive
                       : Hc11FieldKind.Unknown;
        fields.Add(new Hc11SourceField(mnemonicStart, i - mnemonicStart, kind,
            Hc11FieldKind.Unknown == kind ? Message("Unrecognized Mnemonic") : Message("Not a Motorola 68HC11 mnemonic")));

        while (i < s.Length && char.IsWhiteSpace(s[i])) ++i;
        int operandStart = i;
        string operand = line.OperandText;
        int operandLength = 0 < operand.Length && 0 == string.CompareOrdinal(s, operandStart, operand, 0, operand.Length)
            ? operand.Length : 0;
        int c = operandStart + operandLength;
        while (c < s.Length && char.IsWhiteSpace(s[c])) ++c;
        Hc11AssemblerMessage? commentProblem = c < s.Length ? Message("The operand ends at the space", "Nothing follows #") : null;
        if (0 < operandLength)
        {
            // The other messages on the line are about the operand (an undefined symbol, a value out of range, ...).
            var attached = fields.Select(f => f.Problem).Append(commentProblem).ToList();
            var operandProblem = line.Messages.OrderBy(m => Hc11MessageKind.Error == m.Kind ? 0 : 1)
                .FirstOrDefault(m => !attached.Contains(m) && !m.Text.Contains("is in column 1", StringComparison.Ordinal));
            fields.Add(new Hc11SourceField(operandStart, operandLength, Hc11FieldKind.Operand, operandProblem));
        }
        if (c < s.Length)
            fields.Add(new Hc11SourceField(c, s.Length - c, Hc11FieldKind.Comment, commentProblem));
        return fields;
    }
}
