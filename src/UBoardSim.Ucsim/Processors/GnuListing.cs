// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The listing of a program in a GNU assembler's syntax, as uCSim shows it: the line number, the address, the bytes,
/// and the source, with each message under its line.</summary>
internal static class GnuListing
{
    /// <summary>The rows, with <paramref name="bytesPerRow"/> bytes on each: a longer line goes on in rows below it. A macro's instructions have a
    /// row each below the line that uses it, with + before them. Each of
    /// <paramref name="literals"/>, the values the assembler put in the program itself, has a row after its line.</summary>
    public static IReadOnlyList<ListingRow> Rows(AssembledProgram program, int bytesPerRow, int addressDigits, int tabWidth, IReadOnlyList<GnuLiteral>? literals = null)
    {
        var literalsOf = (literals ?? []).ToLookup(literal => literal.Line);
        var expansionsOf = program.Expansions.ToLookup(line => line.LineNumber);
        const int LineNumberWidth = 5, CyclesWidth = 5; // " 12~" and a space
        int bytesEnd = LineNumberWidth + addressDigits + 3 * bytesPerRow;
        var rows = new List<ListingRow>();
        string Address(int? address) => (address?.ToString("x" + addressDigits, CultureInfo.InvariantCulture) ?? "").PadRight(addressDigits);
        foreach (var line in program.Lines)
        {
            string Bytes(int from) => string.Join(" ", line.Bytes.Skip(from).Take(bytesPerRow).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
            rows.Add(new ListingRow($"{line.LineNumber,4} {Address(line.Address)} {Bytes(0).PadRight(3 * bytesPerRow - 1 + CyclesWidth)}{Expanded(line.Source, tabWidth)}", line.LineNumber,
                line.IsInstruction ? line.Address : null, false, null, line.Cycles, bytesEnd + 1));
            for (int from = bytesPerRow; line.Bytes.Count > from; from += bytesPerRow)
            {
                rows.Add(new ListingRow($"     {Address(line.Address + from)} {Bytes(from)}", null, null, false, null, null));
            }
            foreach (var part in expansionsOf[line.LineNumber])
            {
                string PartBytes(int from) => string.Join(" ", part.Bytes.Skip(from).Take(bytesPerRow).Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
                rows.Add(new ListingRow($"     {Address(part.Address)} {PartBytes(0).PadRight(3 * bytesPerRow - 1 + CyclesWidth)}+ {Expanded(part.Source, tabWidth)}", null,
                    part.IsInstruction ? part.Address : null, false, null, part.Cycles, bytesEnd + 1));
                for (int from = bytesPerRow; part.Bytes.Count > from; from += bytesPerRow)
                {
                    rows.Add(new ListingRow($"     {Address(part.Address + from)} {PartBytes(from)}", null, null, false, null, null));
                }
            }
            foreach (var literal in literalsOf[line.LineNumber])
            {
                string bytes = string.Join(" ", literal.Bytes.Select(value => value.ToString("x2", CultureInfo.InvariantCulture)));
                rows.Add(new ListingRow($"     {Address(literal.Address)} {bytes.PadRight(3 * bytesPerRow - 1 + CyclesWidth)}={literal.Expression}", null, null, false, null, null));
            }
            foreach (var message in line.Messages)
            {
                rows.Add(new ListingRow($"     {(message.IsWarning ? "Warning" : "Error")}: {message.Text}", null, null, true, line.LineNumber, null));
            }
        }
        return rows;
    }

    /// <summary>The listing file's text.</summary>
    public static string Text(IEnumerable<ListingRow> rows) => string.Join("\n", rows.Select(row => row.Text.TrimEnd())) + "\n";

    private static string Expanded(string text, int tabWidth)
    {
        var expanded = new StringBuilder();
        foreach (char c in text)
        {
            if ('\t' != c) expanded.Append(c);
            else expanded.Append(' ', tabWidth - expanded.Length % tabWidth);
        }
        return expanded.ToString();
    }
}
