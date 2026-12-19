// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Hc11;

/// <summary>
/// Builds the .LST text in Wookie's layout (compared with listings Wookie 2.3.6 writes): line number, address, up to
/// six bytes, then the source line exactly as written; further bytes on continuation lines without an address;
/// one blank line, the symbol table, and, when there are errors, the error summary. A PAGE line is replaced by a
/// page header: a form feed, the source file name, 35 spaces, and "page" with the page number (the first page,
/// which has no header, is page 1).
/// </summary>
public static class Hc11ListingWriter
{
    private const int BytesPerLine = 6;
    private const int PrefixWidth = 4 + 1 + 4 + BytesPerLine * 3 + 2; // "0022 c000 b6 b0 00 ..  " = 29 columns

    /// <summary>One displayed row of the listing. <see cref="LineNumber"/> is null for message and summary rows;
    /// <see cref="MessageLine"/> is the source line a message row is about.</summary>
    public sealed record ListingRow(string Text, int? LineNumber, int? Address, bool IsMessage, int? MessageLine = null);

    /// <param name="result">The assembly.</param>
    /// <param name="expandTabs">True to replace tabs with spaces (for display).</param>
    /// <param name="fileName">The source file name for PAGE headers.</param>
    /// <param name="formFeed">True to start each PAGE header with a form feed, as in the .LST file.</param>
    /// <param name="tabWidth">With <paramref name="expandTabs"/>, the spaces a tab takes up.</param>
    public static List<ListingRow> BuildRows(Hc11AssemblyResult result, bool expandTabs = false, string fileName = "",
        bool formFeed = false, int tabWidth = 8)
    {
        var rows = new List<ListingRow>();
        int page = 1;
        foreach (var line in result.Lines)
        {
            if (0 == line.Messages.Count && IsPageLine(line.Source))
            {
                rows.Add(new ListingRow($"{(formFeed ? "\f" : "")}{fileName}{new string(' ', 35)}page{++page,4}", null, null, false));
                continue;
            }
            foreach (var m in line.Messages)
            {
                string text = Hc11MessageKind.Warning == m.Kind ? $"Warning ---- {m.Text}" : m.Text;  // AS11 manual warning format
                rows.Add(new ListingRow($"  line no. {m.LineNumber}: {text}", null, null, true, m.LineNumber));
            }

            string src = expandTabs ? ExpandTabs(line.Source, tabWidth) : line.Source;
            var first = new StringBuilder($"{line.LineNumber:D4}");
            if (line.Address is int a) first.Append($" {a & 0xFFFF:x4}");
            for (int j = 0; j < Math.Min(BytesPerLine, line.Bytes.Count); ++j) first.Append($" {line.Bytes[j]:x2}");
            rows.Add(new ListingRow(first.ToString().PadRight(PrefixWidth) + src, line.LineNumber,
                line.IsInstruction ? line.Address : null, false));

            for (int i = BytesPerLine; i < line.Bytes.Count; i += BytesPerLine)
            {
                var sb = new StringBuilder("    ");
                for (int j = i; j < Math.Min(i + BytesPerLine, line.Bytes.Count); ++j) sb.Append($" {line.Bytes[j]:x2}");
                rows.Add(new ListingRow(sb.ToString(), null, null, false));
            }
        }

        rows.Add(new ListingRow("", null, null, false));
        foreach (var kv in result.Symbols.OrderBy(k => k.Key, StringComparer.Ordinal))
            rows.Add(new ListingRow($"{kv.Key,-10} {kv.Value & 0xFFFF:x4}", null, null, false));

        int errors = result.ErrorCount, warnings = result.WarningCount;
        if (0 < errors)
        {
            rows.Add(new ListingRow("", null, null, false));
            rows.Add(new ListingRow("", null, null, false));
            rows.Add(new ListingRow("DID NOT ASSEMBLE!!! ", null, null, true));
            rows.Add(new ListingRow($"{errors} Error{(1 == errors ? "" : "s")} encountered", null, null, true));
        }
        if (0 < warnings)
        {
            if (0 == errors) rows.Add(new ListingRow("", null, null, false));
            rows.Add(new ListingRow($"{warnings} warning{(1 == warnings ? "" : "s")}: see the lines marked Warning", null, null, true));
        }
        return rows;
    }

    /// <summary>The .LST file text, with CR LF line ends as Wookie writes them.</summary>
    public static string Write(Hc11AssemblyResult result, string fileName = "") =>
        string.Join("\r\n", BuildRows(result, fileName: fileName, formFeed: true).Select(r => r.Text)) + "\r\n";

    /// <summary>True for a line whose operation field is PAGE.</summary>
    private static bool IsPageLine(string source)
    {
        if (0 == source.Length || source[0] is '*' or ';') return false;
        int i = 0;
        while (i < source.Length && source[i] is not (' ' or '\t')) ++i;     // label, if any
        while (i < source.Length && source[i] is ' ' or '\t') ++i;
        int start = i;
        while (i < source.Length && source[i] is not (' ' or '\t')) ++i;
        return source[start..i].Equals("PAGE", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Replaces each tab with the spaces up to the next multiple of <paramref name="tab"/> columns.</summary>
    public static string ExpandTabs(string s, int tab = 8)
    {
        if (!s.Contains('\t')) return s;
        var sb = new StringBuilder();
        foreach (char c in s)
        {
            if ('\t' == c) sb.Append(' ', tab - sb.Length % tab);
            else sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>Writes Motorola S-record (.S19) object files as Wookie does: up to 32 data bytes per S1 record, counted
/// from the start of each run of contiguous bytes, then S9030000FC.</summary>
public static class Hc11S19Writer
{
    public static string Write(Hc11AssemblyResult result, int bytesPerRecord = 32)
    {
        // Runs of contiguous bytes in source order (Wookie writes the records in the order the code appears).
        var runs = new List<(int Start, List<byte> Data)>();
        foreach (var line in result.Lines)
        {
            if (line.Address is not int a || 0 == line.Bytes.Count) continue;
            if (0 < runs.Count && ((runs[^1].Start + runs[^1].Data.Count) & 0xFFFF) == a) runs[^1].Data.AddRange(line.Bytes);
            else runs.Add((a, new List<byte>(line.Bytes)));
        }

        var sb = new StringBuilder();
        foreach (var (start, all) in runs)
        {
            for (int off = 0; off < all.Count; off += bytesPerRecord)
            {
                var data = all.Skip(off).Take(bytesPerRecord).ToList();
                int addr = (start + off) & 0xFFFF;
                int count = data.Count + 3;
                int sum = count + (addr >> 8) + (addr & 0xFF) + data.Sum(b => b);
                sb.Append($"S1{count:X2}{addr:X4}");
                foreach (var b in data) sb.Append($"{b:X2}");
                sb.Append($"{(~sum) & 0xFF:X2}\r\n");
            }
        }
        sb.Append("S9030000FC\r\n");
        return sb.ToString();
    }

    /// <summary>Parses S1 records into address/byte pairs (for loading .S19 files produced elsewhere).</summary>
    public static SortedDictionary<int, byte> Read(string text)
    {
        var image = new SortedDictionary<int, byte>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("S1") || 10 > line.Length) continue;
            int count = Convert.ToInt32(line.Substring(2, 2), 16);
            int addr = Convert.ToInt32(line.Substring(4, 4), 16);
            for (int k = 0; k < count - 3; ++k)
                image[(addr + k) & 0xFFFF] = Convert.ToByte(line.Substring(8 + 2 * k, 2), 16);
        }
        return image;
    }
}
