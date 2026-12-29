// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Hc11;

/// <summary>
/// Two-pass 68HC11 assembler that follows the conventions of the Motorola freeware AS11 assembler, as Wookie
/// 2.3.6 implements them (observed by assembling test programs in Wookie and comparing its listings):
/// <list type="bullet">
/// <item>A '*' or ';' in column 1 makes the whole line a comment.</item>
/// <item>A label starts in column 1; anything else must be preceded by whitespace. A trailing ':' on a label is ignored.</item>
/// <item>Fields are separated by whitespace; everything after the operand field is a comment.
///       Inherent instructions take no operand, so everything after the mnemonic is a comment.</item>
/// <item>Bit instructions take whitespace-separated operands: <c>BSET addr mask</c>, <c>BRSET off,X mask target</c>.
///       Wookie misreads commas between these operands: with Hc11Behavior.Wookie the line gets Wookie's bytes and a
///       warning; with Hc11Behavior.Specification (or Strict) it is an error.</item>
/// <item>Symbols are case-sensitive; mnemonics and directives are not.</item>
/// <item>Directives: ORG, EQU, FCB, FDB, FCC, RMB, BSZ, ZMB, FILL; OPT, PAGE, NAM, TTL, and SPC are accepted
///       and ignored. END is accepted, and lines after it are still assembled, as in Wookie.</item>
/// <item>A forward reference in a direct/extended operand assembles as extended.
///       A leading '&lt;' forces direct and a leading '&gt;' forces extended.</item>
/// <item>Where Wookie silently ignores part of an operand, or reads a missing operand as 0, this assembler
///       produces the same bytes and adds a warning (an error in strict mode).</item>
/// </list>
/// </summary>
public sealed class Hc11Assembler
{
    private static readonly HashSet<string> IgnoredDirectives = new(StringComparer.OrdinalIgnoreCase)
    { "OPT", "PAGE", "NAM", "TTL", "SPC" };

    private sealed class ParsedLine
    {
        public string? Label;
        public string Mnemonic = "";
        public string Operand = "";      // first whitespace-delimited token after the mnemonic
        public string AfterMnemonic = ""; // raw text after the mnemonic (leading whitespace removed)
        public bool IsComment;
        public bool ListHasSpace;          // an FCB/FDB/FILL list continued past whitespace after a comma
        public int OperandEnd;             // index in AfterMnemonic where the operand field ends
    }

    /// <summary>
    /// Strict Motorola syntax. When true:
    /// (1) only mnemonics from the Motorola 68HC11 instruction set are accepted; assembler aliases such as
    ///     CMPD, LDA, and STA are errors; and
    /// (2) an operand field may not contain spaces, because the Motorola AS11 assembler separates fields with
    ///     whitespace (for example "FCB 0, 1, 5" is an error; write "FCB 0,1,5").
    /// </summary>
    public bool Strict { get; init; }

    /// <summary>
    /// Specification (the default): report as errors the lines Wookie 2.3.6 reads differently than the Motorola
    /// syntax intends. Wookie: produce Wookie's bytes and a warning for them (tools/measurements/wookie/WookieQuirks.md, "Assembler").
    /// </summary>
    public Hc11Behavior Behavior { get; init; } = Hc11Behavior.Specification;

    private readonly Dictionary<string, int> symbols = new(StringComparer.Ordinal);
    private readonly HashSet<int> forwardRefLines = new();
    private readonly HashSet<int> equForward = new();
    private int pass;
    private int pc;

    public Hc11AssemblyResult Assemble(string source)
    {
        var result = new Hc11AssemblyResult();
        var rawLines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        if (0 < rawLines.Length && 0 == rawLines[^1].Length) rawLines = rawLines[..^1];

        symbols.Clear();
        symbolLines.Clear();
        forwardRefLines.Clear();
        equForward.Clear();
        variableLines.Clear();

        var longLines = new HashSet<int>();
        for (int i = 0; i < rawLines.Length; ++i)
        {
            string text = rawLines[i];
            // Wookie 2.3.6 reads at most 510 characters of a line and reads the rest as another line
            // (tools/measurements/wookie/WookieQuirks.md, "Assembler"). With Hc11Behavior.Wookie the rest is assembled as a line of its own.
            if (text.Length > WookieLineLength && Hc11Behavior.Wookie == Behavior)
            {
                longLines.Add(i + 1);
                for (int k = 0; k < text.Length; k += WookieLineLength)
                    result.Lines.Add(new Hc11ListingLine { LineNumber = i + 1, Source = text.Substring(k, Math.Min(WookieLineLength, text.Length - k)) });
            }
            else
            {
                if (text.Length > WookieLineLength) longLines.Add(i + 1);
                result.Lines.Add(new Hc11ListingLine { LineNumber = i + 1, Source = text });
            }
        }

        for (pass = 1; 2 >= pass; ++pass)
        {
            pc = 0;
            bool endSeen = false, afterEndWarned = false;
            foreach (var line in result.Lines)
            {
                if (2 == pass) { line.Bytes.Clear(); line.Address = null; line.IsInstruction = false; }
                var parsed = Parse(line.Source);
                if (parsed.IsComment) continue;

                string mnU = parsed.Mnemonic.ToUpperInvariant();
                if ("END" == mnU)
                {
                    endSeen = true;
                    continue;            // Wookie assembles lines after END too
                }
                if (endSeen && !afterEndWarned)
                {
                    afterEndWarned = true;
                    Warn(line, "This line is after END; it is still assembled");
                }
                AssembleLine(parsed, mnU, line, result);
            }
        }

        CheckWholeProgram(result);

        // Wookie reads the rest of a long line as another line; the line is read whole otherwise.
        foreach (int n in Hc11Behavior.Wookie == Behavior ? longLines : [])
        {
            var first = result.Lines.First(l => l.LineNumber == n);
            first.Messages.Add(new Hc11AssemblerMessage(n, Hc11MessageKind.Warning,
                $"This line is longer than {WookieLineLength} characters; Wookie reads the rest of it as another line, which this listing shows under the same line number"));
        }

        foreach (var kv in symbols) result.Symbols[kv.Key] = kv.Value;
        BuildVariables(result);
        foreach (var line in result.Lines)
        {
            if (line.Address is int a && 0 < line.Bytes.Count)
            {
                for (int i = 0; i < line.Bytes.Count; ++i) result.Image[(a + i) & 0xFFFF] = line.Bytes[i];
                if (line.IsInstruction)
                {
                    result.LineOfAddress[a] = line.LineNumber;
                    result.StartAddress ??= a;
                }
            }
        }
        return result;
    }

    // ------------------------------------------------------------------ checks after assembling

    /// <summary>Messages that need every line assembled: code that overwrites earlier code, code that passes $FFFF,
    /// spaces that cut an operand short, negative counts, and a redundant message on an undefined EQU or ORG value.</summary>
    private void CheckWholeProgram(Hc11AssemblyResult result)
    {
        var owner = new Dictionary<int, int>();     // address -> the line that assembled it
        foreach (var line in result.Lines)
        {
            // "defined later" is wrong when the symbol is not defined anywhere; "Symbol undefined" says it.
            if (line.Messages.Any(m => m.Text.StartsWith("Symbol undefined", StringComparison.Ordinal)))
                line.Messages.RemoveAll(m => m.Text.EndsWith("uses a label that is defined later; define it before this line", StringComparison.Ordinal));

            CheckOperandSpaces(line);
            CheckVariableSize(line, result);

            if (line.Mnemonic?.ToUpperInvariant() is "RMB" or "BSZ" or "ZMB" or "FILL" && line.OperandText is { Length: > 0 } countText)
            {
                string count = line.Mnemonic.Equals("FILL", StringComparison.OrdinalIgnoreCase) ? countText[(countText.LastIndexOf(',') + 1)..] : countText;
                var ev = new Hc11ExpressionEvaluator(name => symbols.TryGetValue(name, out var v) ? v : null, 0);
                ev.Evaluate(count);
                if (0 > ev.Unmasked) AddMessage(line, Hc11MessageKind.Warning, $"The count ({count}) is negative; it is read as {(int)(ev.Unmasked & 0xFFFF):N0}");
            }

            if (line.Address is not int start || 0 == line.Bytes.Count) continue;
            if (0x10000 < start + line.Bytes.Count)
                AddMessage(line, Hc11MessageKind.Warning, "These bytes pass $FFFF; the rest are stored from $0000 on");
            int? firstOverlap = null, lastOverlap = null;
            var earlier = new SortedSet<int>();
            for (int i = 0; i < line.Bytes.Count; ++i)
            {
                int a = (start + i) & 0xFFFF;
                if (owner.TryGetValue(a, out int other) && other != line.LineNumber)
                {
                    firstOverlap ??= a;
                    lastOverlap = a;
                    earlier.Add(other);
                }
                owner[a] = line.LineNumber;
            }
            if (firstOverlap is int f && lastOverlap is int l)
                AddMessage(line, Hc11MessageKind.Warning,
                    $"Overwrites {(f == l ? $"${f:X4}" : $"${f:X4}-${l:X4}")}, already assembled on line{(1 == earlier.Count ? "" : "s")} " +
                    $"{string.Join(", ", earlier)}; check the ORG lines");
        }
    }

    /// <summary>
    /// The operand ends at the first space or tab, so "LDAA # 5" and "LDAA COUNT + 1" lose the rest of the operand to
    /// the comment. Says so where the comment starts the way an operand continues.
    /// </summary>
    private void CheckOperandSpaces(Hc11ListingLine line)
    {
        if (null == line.Mnemonic || line.Mnemonic.Equals("FCC", StringComparison.OrdinalIgnoreCase)) return;
        string operand = line.OperandText ?? "", comment = line.Comment ?? "";
        if (0 == comment.Length) return;
        string firstWord = comment.Split(' ', '\t')[0];
        if ("#" == operand)
        {
            const string missing = "Missing operand; 0 is used";
            int i = line.Messages.FindIndex(m => m.Text.StartsWith(missing, StringComparison.Ordinal));
            var message = new Hc11AssemblerMessage(line.LineNumber, 0 <= i ? line.Messages[i].Kind : Hc11MessageKind.Warning,
                $"Nothing follows #: the space after # ends the operand, so \"{firstWord}\" is read as a comment; write #{firstWord}" +
                (0 <= i ? " (0 is used)" : ""));
            if (0 <= i) line.Messages[i] = message;
            else line.Messages.Add(message);
        }
        else if (0 < operand.Length && GapBeforeComment(line).Length < 3 && !GapBeforeComment(line).Contains('\t') && LooksLikeMoreOperand(comment))
        {
            string rest = 24 >= comment.Length ? comment : comment[..24] + "...";
            AddMessage(line, Hc11MessageKind.Warning,
                $"The operand ends at the space, so \"{rest}\" is read as a comment; remove the spaces inside the operand");
        }
    }

    private static string GapBeforeComment(Hc11ListingLine line)
    {
        string before = line.Source[..Math.Max(0, line.Source.LastIndexOf(line.Comment, StringComparison.Ordinal))];
        return before[before.TrimEnd(Whitespace).Length..];
    }

    /// <summary>True when a comment starts the way an operand continues: an operator, or a comma, and then a number, a defined
    /// symbol, or X or Y ("+1", "+ 1", ",X"). A remark such as "+ *pointer + CF", "-> result", or "- the count" does not.</summary>
    private bool LooksLikeMoreOperand(string comment)
    {
        if (comment[0] is not ('+' or '-' or '/' or '%' or '&' or '|' or '^' or ',')) return false;
        string next = comment[1..].TrimStart(Whitespace).Split(OperandEnds, 2)[0];
        if (0 == next.Length) return false;
        if (',' == comment[0] && next.ToUpperInvariant() is "X" or "Y") return true;
        return symbols.ContainsKey(next) || char.IsAsciiDigit(next[0]) || 1 < next.Length && next[0] is '$' or '%' or '@' && char.IsAsciiHexDigit(next[1]);
    }

    private static readonly char[] OperandEnds = [' ', '\t', ',', '+', '-', '/', '&', '|', '^'];

    /// <summary>
    /// Says when an instruction names a variable that is too small for it (a 2-byte store in an RMB 1), and when it stores in a label
    /// that has no memory of its own (no RMB on its line).
    /// </summary>
    private void CheckVariableSize(Hc11ListingLine line, Hc11AssemblyResult result)
    {
        if (line.Instruction is not { Mode: Hc11AddressingMode.Direct or Hc11AddressingMode.Extended } instruction) return;
        string name = line.OperandText;
        if (instruction.Mnemonic is "BSET" or "BCLR" or "JMP" or "JSR" or "BRSET" or "BRCLR") return;
        var definition = result.Lines.FirstOrDefault(l => name == l.Label);
        if (null == definition || "EQU" == definition.Mnemonic?.ToUpperInvariant()) return;
        bool stores = instruction.Mnemonic is "STAA" or "STAB" or "STD" or "STX" or "STY" or "STS" or "CLR" or "INC" or "DEC" or "COM" or "NEG"
            or "ASL" or "LSL" or "ASR" or "LSR" or "ROL" or "ROR";
        if (definition.IsInstruction)
        {
            if (stores) AddMessage(line, Hc11MessageKind.Warning, $"{instruction.Mnemonic} {name} writes over the instruction at {name} (line {definition.LineNumber})");
            return;
        }
        if (null == definition.Mnemonic)
        {
            // The label takes the address of whatever comes next, which may be a variable on the next line.
            var next = result.Lines.SkipWhile(l => l != definition).Skip(1).FirstOrDefault(l => null != l.Mnemonic);
            if (stores && next?.Mnemonic?.ToUpperInvariant() is null or "ORG" or "END")
                AddMessage(line, Hc11MessageKind.Warning, $"{name} (line {definition.LineNumber}) has no memory of its own; reserve it there with RMB 1 or RMB 2");
            return;
        }
        bool twoBytes = instruction.Mnemonic is "STD" or "STX" or "STY" or "STS" or "LDD" or "LDX" or "LDY" or "LDS" or "ADDD" or "SUBD" or "CPD" or "CPX" or "CPY";
        if (!twoBytes || definition.Address is not int address) return;
        bool oneByte = "RMB" == definition.Mnemonic.ToUpperInvariant() ? OneByte(definition.OperandText) : "FCB" == definition.Mnemonic.ToUpperInvariant() && 1 == definition.Bytes.Count;
        if (!oneByte) return;
        string other = result.Lines.FirstOrDefault(l => address + 1 == l.Address && null != l.Label && "EQU" != l.Mnemonic?.ToUpperInvariant() && l != definition)?.Label is { } after
            ? after : $"${address + 1:X4}";
        AddMessage(line, Hc11MessageKind.Warning, $"{instruction.Mnemonic} uses 2 bytes, but {name} (line {definition.LineNumber}) has only 1; the other is {other}");
    }

    private bool OneByte(string count) => 1 == new Hc11ExpressionEvaluator(name => symbols.TryGetValue(name, out var v) ? v : null, 0).Evaluate(count);

    // ------------------------------------------------------------------ parsing

    private static bool IsWhite(char c) => ' ' == c || '\t' == c;

    private static readonly char[] Whitespace = [' ', '\t'];

    /// <summary>The most characters of one line that Wookie 2.3.6 reads (found with tests/Hc11Quirks/W21).</summary>
    public const int WookieLineLength = 510;

    private static ParsedLine Parse(string text)
    {
        var p = new ParsedLine();
        if (0 == text.Trim().Length || '*' == text[0] || ';' == text[0]) { p.IsComment = true; return p; }

        int i = 0;
        if (!IsWhite(text[0]))
        {
            while (i < text.Length && !IsWhite(text[i])) ++i;
            p.Label = text[..i];
            if (p.Label.EndsWith(':')) p.Label = p.Label[..^1];
        }
        while (i < text.Length && IsWhite(text[i])) ++i;
        // As in Wookie, a '*' or ';' where the mnemonic would start makes the rest of the line a comment; a label
        // before it is still defined, at the current address (golden tests P15_comment_star and P16_comment_semi).
        if (i < text.Length && text[i] is '*' or ';')
        {
            if (null == p.Label) p.IsComment = true;
            p.Mnemonic = "";
            p.AfterMnemonic = "";
            p.Operand = "";
            return p;
        }
        int s = i;
        while (i < text.Length && !IsWhite(text[i])) ++i;
        p.Mnemonic = text[s..i];
        while (i < text.Length && IsWhite(text[i])) ++i;
        p.AfterMnemonic = text[i..];
        if (IsListDirective(p.Mnemonic))
        {
            p.Operand = ReadListOperand(p.AfterMnemonic, out bool hasSpace, out p.OperandEnd);
            p.ListHasSpace = hasSpace;
        }
        else
        {
            p.Operand = ReadOperandToken(p.AfterMnemonic, 0, out p.OperandEnd);
        }
        return p;
    }

    /// <summary>True for a directive name (any case): ORG, EQU, FCB, ... and the ignored OPT, PAGE, NAM, TTL, SPC.</summary>
    public static bool IsDirectiveName(string name) => IsDirective(name.ToUpperInvariant());

    private static bool IsDirective(string mnU) =>
        mnU is "ORG" or "EQU" or "RMB" or "BSZ" or "ZMB" or "FILL" or "FCB" or "FDB" or "FCC" or "END" || IgnoredDirectives.Contains(mnU);

    private static bool IsListDirective(string mn) =>
        mn.Equals("FCB", StringComparison.OrdinalIgnoreCase) || mn.Equals("FDB", StringComparison.OrdinalIgnoreCase)
        || mn.Equals("FILL", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads a comma-separated list that may have whitespace after each comma, for example
    /// "T  FCB  3, 9, 27, $FF". Whitespace not preceded by a comma ends the operand.
    /// </summary>
    private static string ReadListOperand(string s, out bool hasSpace, out int end)
    {
        var sb = new System.Text.StringBuilder();
        int i = 0;
        hasSpace = false;
        end = 0;
        while (i < s.Length)
        {
            string tok = ReadOperandToken(s, i, out i);
            sb.Append(tok);
            end = i;
            if (!tok.EndsWith(',')) break;
            int before = i;
            while (i < s.Length && IsWhite(s[i])) ++i;
            if (i > before && i < s.Length) hasSpace = true;
        }
        return sb.ToString();
    }

    private void CheckStrictList(ParsedLine p, Hc11ListingLine line)
    {
        if (Strict && p.ListHasSpace)
            Error(line, "Space in operand field (strict Motorola syntax): remove the spaces after the commas");
    }

    /// <summary>Reads one whitespace-delimited operand token; a quote followed by a space keeps the space (e.g. #' ').</summary>
    private static string ReadOperandToken(string s, int start, out int end)
    {
        int i = start;
        while (i < s.Length && !IsWhite(s[i]))
        {
            if ('\'' == s[i] && i + 1 < s.Length) ++i;
            ++i;
        }
        end = i;
        return s[start..Math.Min(i, s.Length)];
    }

    private static bool IsLegalSymbol(string name)
    {
        if (0 == name.Length || !Hc11ExpressionEvaluator.IsSymbolStart(name[0])) return false;
        foreach (char c in name) if (!Hc11ExpressionEvaluator.IsSymbolChar(c) && '$' != c) return false;
        return true;
    }

    // ------------------------------------------------------------------ messages

    private void AddMessage(Hc11ListingLine line, Hc11MessageKind kind, string text)
    {
        if (line.Messages.Any(m => m.Text == text)) return;
        line.Messages.Add(new Hc11AssemblerMessage(line.LineNumber, kind, text));
    }

    /// <summary>Most errors are reported in pass 2 only, so each is reported once.</summary>
    private void Error(Hc11ListingLine line, string text) { if (2 == pass) AddMessage(line, Hc11MessageKind.Error, text); }

    private void Warn(Hc11ListingLine line, string text) { if (2 == pass) AddMessage(line, Hc11MessageKind.Warning, text); }

    /// <summary>A warning normally; an error in strict mode (for operands read differently than written, as Wookie reads them).</summary>
    private void WookieQuirk(Hc11ListingLine line, string text)
    {
        if (Strict) Error(line, text + " (strict Motorola syntax)");
        else Warn(line, text);
    }

    // ------------------------------------------------------------------ expressions

    private int Eval(string expr, Hc11ListingLine line, out bool undefined)
    {
        var ev = new Hc11ExpressionEvaluator(name => symbols.TryGetValue(name, out var v) ? v : null, pc);
        int v = ev.Evaluate(expr);
        undefined = ev.Undefined;
        if (null != ev.Error) Error(line, ev.Error);
        else if (ev.Undefined && 2 == pass)
            Error(line, $"Symbol undefined: {string.Join(", ", ev.UndefinedSymbols)}{SymbolHint(ev.UndefinedSymbols[0])}");
        if (ev.DivideByZero) Warn(line, "Division by zero; that step gives 0");
        if (!ev.Undefined && null == ev.Ignored && (0xFFFF < ev.Unmasked || -0xFFFF > ev.Unmasked))
            Warn(line, $"\"{expr}\" does not fit in 16 bits; only the low 16 bits (${v:X4}) are used");
        if (ev.Empty) WookieQuirk(line, "Missing operand; 0 is used");
        else if (null != ev.Ignored)
        {
            string read = expr[..(expr.Length - ev.Ignored.Length)];
            WookieQuirk(line, 0 == read.Length
                ? $"\"{expr}\" cannot be read, and 0 is used (expressions take + - / % & | ^, left to right, and no * ( ) < > ~)"
                : $"The operand ends at \"{ev.Ignored}\"; only \"{read}\" is used (expressions take + - / % & | ^, left to right, and no * ( ) < > ~)");
        }
        return v;
    }

    /// <summary>" Did you mean X?" for an undefined symbol that differs from a defined one only in case or by a typo.</summary>
    private string SymbolHint(string name)
    {
        var sameExceptCase = symbols.Keys.FirstOrDefault(k => k.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (null != sameExceptCase) return $". Did you mean {sameExceptCase}? Labels are case-sensitive";
        if (Hc11InstructionHelp.Closest(name, symbols.Keys) is { } close) return $". Did you mean {close}?";
        return "";
    }

    /// <summary>What a line with an unknown mnemonic probably meant.</summary>
    private static string MnemonicHint(ParsedLine p)
    {
        string word = p.Mnemonic;
        if (null != p.Label && null != Hc11OpcodeTable.Lookup(p.Label) || IsDirective(p.Label?.ToUpperInvariant() ?? ""))
            return $". {p.Label} is in column 1, so it is read as a label and \"{word}\" as the mnemonic; start the line with a tab";
        if (Hc11InstructionHelp.Suggest(word) is { } guess) return $". Did you mean {guess}?";
        if (char.IsDigit(word[0]) || word[0] is '$' or '#' or '%' or '@' or '\'')
            return ". The mnemonic must come before the operand";
        if (null != p.Label)
            return $". A word in column 1 is a label, so {p.Label} is read as a label; if this line has no label, start it with a tab";
        return "";
    }

    // ------------------------------------------------------------------ one line

    private void AssembleLine(ParsedLine p, string mnU, Hc11ListingLine line, Hc11AssemblyResult result)
    {
        line.Label = p.Label;
        line.Mnemonic = 0 < p.Mnemonic.Length ? p.Mnemonic : null;
        line.OperandText = p.AfterMnemonic[..Math.Min(p.OperandEnd, p.AfterMnemonic.Length)];
        line.Comment = p.AfterMnemonic[Math.Min(p.OperandEnd, p.AfterMnemonic.Length)..].Trim();

        // Label definition (EQU defines its own value below). As in Wookie, a label on a line whose mnemonic
        // is not recognized is not defined.
        bool unknownMnemonic = 0 < p.Mnemonic.Length && null == Hc11OpcodeTable.Lookup(p.Mnemonic) && !IsDirective(mnU);
        if (null != p.Label && "EQU" != mnU && !unknownMnemonic)
        {
            if (!IsLegalSymbol(p.Label)) Error(line, $"Invalid label \"{p.Label}\": a label starts with a letter, '.', or '_'");
            else DefineLabel(p.Label, pc, line);
            // STOP or INCA typed in column 1 is a label, so the instruction is silently missing.
            if (0 == p.Mnemonic.Length && (null != Hc11OpcodeTable.Lookup(p.Label) || IsDirective(p.Label.ToUpperInvariant())))
                Warn(line, $"{p.Label} is in column 1, so it is read as a label, not an instruction; start the line with a tab");
        }

        if (0 == p.Mnemonic.Length) return;      // a label alone takes the next address; Wookie lists no address

        switch (mnU)
        {
            case "ORG":
            {
                int v = Eval(p.Operand, line, out bool und);
                if (und && 1 == pass) { AddMessage(line, Hc11MessageKind.Error, $"{mnU} value uses a label that is defined later; define it before this line"); return; }
                pc = v;
                line.Address = pc;
                return;
            }
            case "EQU":
            {
                if (null == p.Label) { line.Address = pc; Error(line, "EQU needs a label in the first column"); return; }
                if (!IsLegalSymbol(p.Label)) { Error(line, $"Invalid label \"{p.Label}\": a label starts with a letter, '.', or '_'"); return; }
                int v = Eval(p.Operand, line, out bool und);
                if (und && 1 == pass)
                {
                    // As in Wookie: an error, and the label keeps the value computed with the later label as 0.
                    AddMessage(line, Hc11MessageKind.Error, "EQU value uses a label that is defined later; define it before this line");
                    equForward.Add(line.LineNumber);
                }
                if (!equForward.Contains(line.LineNumber)) DefineEqu(p.Label, v, line);
                else if (1 == pass) symbols.TryAdd(p.Label, v);
                line.Address = v;
                return;
            }
            case "RMB":
            {
                line.Address = pc;
                int n = Eval(p.Operand, line, out bool und);
                if (und && 1 == pass) { AddMessage(line, Hc11MessageKind.Error, $"{mnU} value uses a label that is defined later; define it before this line"); return; }
                RecordVariable(p, line, result, n, "RMB");
                pc = (pc + n) & 0xFFFF;
                return;
            }
            case "BSZ":
            case "ZMB":
            {
                line.Address = pc;
                int n = Eval(p.Operand, line, out bool und);
                if (und && 1 == pass) { AddMessage(line, Hc11MessageKind.Error, $"{mnU} value uses a label that is defined later; define it before this line"); return; }
                for (int i = 0; i < n; ++i) Emit(line, 0);
                return;
            }
            case "FILL":
            {
                line.Address = pc;
                CheckStrictList(p, line);
                var parts = p.Operand.Split(',');
                if (2 != parts.Length) { Error(line, "FILL needs a value and a count: FILL value,count"); return; }
                int val = Eval(parts[0], line, out _);
                int n = Eval(parts[1], line, out bool und);
                if (und && 1 == pass) { AddMessage(line, Hc11MessageKind.Error, $"{mnU} value uses a label that is defined later; define it before this line"); return; }
                for (int i = 0; i < n; ++i) Emit(line, val);
                return;
            }
            case "FCB":
            {
                line.Address = pc;
                CheckStrictList(p, line);
                RecordVariable(p, line, result, Math.Max(1, SplitTopLevel(p.Operand).Count), "FCB");
                foreach (var part in SplitTopLevel(p.Operand))
                {
                    int v = Eval(part, line, out _);
                    if (0xFF < v && 0xFF80 > v) Error(line, "Value does not fit in one byte");
                    Emit(line, v);
                }
                return;
            }
            case "FDB":
            {
                line.Address = pc;
                CheckStrictList(p, line);
                RecordVariable(p, line, result, Math.Max(1, SplitTopLevel(p.Operand).Count), "FDB");
                foreach (var part in SplitTopLevel(p.Operand))
                {
                    int v = Eval(part, line, out _);
                    Emit(line, v >> 8);
                    Emit(line, v);
                }
                return;
            }
            case "FCC":
            {
                line.Address = pc;
                RecordVariable(p, line, result, 1, "FCC");
                string s = p.AfterMnemonic;
                if (0 == s.Length) { Error(line, "FCC needs a string between two matching delimiters, for example FCC /text/"); return; }
                char delim = s[0];
                int close = s.IndexOf(delim, 1);
                if (0 > close) { Error(line, $"FCC string has no closing '{delim}'"); close = s.Length; }
                line.OperandText = s[..Math.Min(close + 1, s.Length)];
                line.Comment = close + 1 < s.Length ? s[(close + 1)..].Trim() : "";
                for (int i = 1; i < close; ++i) Emit(line, s[i]);
                return;
            }
        }

        if (IgnoredDirectives.Contains(mnU)) return;

        var variants = Hc11OpcodeTable.Lookup(p.Mnemonic);
        if (null == variants)
        {
            Error(line, $"Unrecognized Mnemonic: \"{p.Mnemonic.ToLowerInvariant()}\"{MnemonicHint(p)}");
            return;
        }
        if (Strict && Hc11OpcodeTable.Aliases.TryGetValue(p.Mnemonic, out var official))
            Error(line, $"Not a Motorola 68HC11 mnemonic (strict Motorola syntax): \"{p.Mnemonic}\"; use {official}");
        AssembleInstruction(variants, p, line);
    }

    private void DefineLabel(string name, int value, Hc11ListingLine line)
    {
        if (1 == pass)
        {
            if (symbols.ContainsKey(name))
                AddMessage(line, Hc11MessageKind.Error, symbolLines.TryGetValue(name, out int first)
                    ? $"Phasing Error: {name} is already defined on line {first}"
                    : "Phasing Error");
            else { symbols[name] = value; symbolLines[name] = line.LineNumber; }
        }
        else if (symbols.TryGetValue(name, out int v) && v != value
                 && !line.Messages.Any(m => m.Text.StartsWith("Phasing Error", StringComparison.Ordinal)))
        {
            Error(line, "Phasing Error");
        }
    }

    private void DefineEqu(string name, int value, Hc11ListingLine line)
    {
        if (1 == pass)
        {
            if (symbols.ContainsKey(name))
                AddMessage(line, Hc11MessageKind.Error, symbolLines.TryGetValue(name, out int first)
                    ? $"Phasing Error: {name} is already defined on line {first}"
                    : "Phasing Error");
            else { symbols[name] = value; symbolLines[name] = line.LineNumber; }
        }
        else if (symbols.TryGetValue(name, out int v) && v != value
                 && !line.Messages.Any(m => m.Text.StartsWith("Phasing Error", StringComparison.Ordinal)))
        {
            Error(line, "Phasing Error");
        }
    }

    /// <summary>The line that defines each symbol, for the duplicate-label message.</summary>
    private readonly Dictionary<string, int> symbolLines = new();

    private readonly List<(string Name, int Address, string Directive, int Count, int Line)> variableLines = new();

    private void RecordVariable(ParsedLine p, Hc11ListingLine line, Hc11AssemblyResult result, int count, string directive)
    {
        if (2 != pass) return;
        bool listed = directive is "FCB" or "FDB";
        if (null == p.Label || !IsLegalSymbol(p.Label))
        {
            // Wookie lists unlabeled FCB and FDB lines too (with a number for a name), but not unlabeled RMB.
            if (listed && null == p.Label) variableLines.Add(("", pc, directive, count, line.LineNumber));
            return;
        }
        if (variableLines.Any(v => v.Name == p.Label)) return;
        variableLines.Add((p.Label, pc, directive, count, line.LineNumber));
    }

    /// <summary>The most Variable Watch rows made for one FCB or FDB table.</summary>
    public const int TableRowLimit = 8;

    /// <summary>
    /// The Variable Watch rows. First the labeled RMB lines, as Wookie 2.3.6 builds them (found by running test programs
    /// in it): RMB 1 is one byte; RMB n (n at least 2) is n/2 two-byte rows named LABEL, LABEL2, LABEL4, ..., plus a
    /// one-byte row if n is odd. Then the FCB and FDB lines in source order, one row per element: a 1-byte row per FCB
    /// value and a 2-byte row per FDB value, named LABEL, LABEL+1, LABEL+2, ... (LABEL+2, LABEL+4, ... for FDB), at most
    /// <see cref="TableRowLimit"/> rows per table. An unlabeled FCB or FDB line that directly follows the previous one
    /// continues its table; any other unlabeled line is named by its address ("$B010").
    /// Wookie differs for FCB and FDB: it splits a list into items only where a comma is followed by a space
    /// ("1, 2, 3"; "1,2,3" is one item, shown as its first byte or word), it pairs FCB bytes into 2-byte rows, and it
    /// has no limit. FCC, ZMB, BSZ, and FILL are not listed.
    /// </summary>
    private void BuildVariables(Hc11AssemblyResult result)
    {
        foreach (var v in variableLines.Where(x => "RMB" == x.Directive))
        {
            if (2 > v.Count)
            {
                result.Variables.Add(new Hc11Variable(v.Name, v.Address, 1, "RMB"));
                continue;
            }
            for (int r = 0; r < v.Count / 2; ++r)
                result.Variables.Add(new Hc11Variable(RowName(v.Name, r), (v.Address + 2 * r) & 0xFFFF, 2, "RMB"));
            if (1 == v.Count % 2)
                result.Variables.Add(new Hc11Variable(RowName(v.Name, v.Count / 2), (v.Address + v.Count - 1) & 0xFFFF, 1, "RMB"));
        }

        string table = "";          // the label of the current table ("" for an unlabeled one)
        int tableAddress = 0, nextAddress = -1, tableRows = 0;
        foreach (var v in variableLines.Where(x => x.Directive is "FCB" or "FDB"))
        {
            if (0 < v.Name.Length || v.Address != nextAddress)
            {
                table = v.Name;
                tableAddress = v.Address;
                tableRows = 0;
            }
            int size = "FDB" == v.Directive ? 2 : 1;
            for (int i = 0; i < v.Count && tableRows < TableRowLimit; ++i)
            {
                int address = (v.Address + i * size) & 0xFFFF;
                int offset = (address - tableAddress) & 0xFFFF;
                string name = 0 == table.Length ? $"${address:X4}" : 0 == offset ? table : $"{table}+{offset}";
                result.Variables.Add(new Hc11Variable(name, address, size, v.Directive));
                ++tableRows;
            }
            nextAddress = (v.Address + v.Count * size) & 0xFFFF;
        }
    }

    private static string RowName(string label, int row) =>
        0 == row ? label : label + (2 * row).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void Emit(Hc11ListingLine line, int value)
    {
        line.Bytes.Add((byte)value);
        pc = (pc + 1) & 0xFFFF;
    }

    private static List<string> SplitTopLevel(string operand)
    {
        var parts = new List<string>();
        int start = 0;
        for (int i = 0; i < operand.Length; ++i)
        {
            if ('\'' == operand[i] && i + 1 < operand.Length) { ++i; continue; }
            if (',' == operand[i]) { parts.Add(operand[start..i]); start = i + 1; }
        }
        parts.Add(operand[start..]);
        return parts;
    }

    // ------------------------------------------------------------------ instructions

    private static Hc11Opcode? Find(Hc11Opcode[] variants, Hc11AddressingMode mode) => variants.FirstOrDefault(v => v.Mode == mode);

    private void AssembleInstruction(Hc11Opcode[] variants, ParsedLine p, Hc11ListingLine line)
    {
        line.Address = pc;
        line.IsInstruction = true;

        if (Hc11BitOperand.None != variants[0].Bit)
        {
            AssembleBitOp(variants, p, line);
            return;
        }

        var inherent = Find(variants, Hc11AddressingMode.Inherent);
        if (null != inherent)
        {
            line.OperandText = "";
            line.Comment = p.AfterMnemonic.Trim();
            EmitOpcode(line, inherent);
            return;
        }

        string opnd = p.Operand;

        // Immediate
        if (0 < opnd.Length && '#' == opnd[0])
        {
            var imm = Find(variants, Hc11AddressingMode.Immediate);
            if (null == imm)
            {
                // Wookie emits nothing for this line.
                Error(line, $"{p.Mnemonic.ToUpperInvariant()} cannot use immediate addressing (#)");
                line.Address = null;
                line.IsInstruction = false;
                return;
            }
            int v = Eval(opnd[1..], line, out _);
            EmitOpcode(line, imm);
            if (imm.Immediate16) { Emit(line, v >> 8); Emit(line, v); }
            else
            {
                if (0xFF < v && 0xFF80 > v) Warn(line, "Value does not fit in one byte; only the low byte is used");
                Emit(line, v);
            }
            return;
        }

        // Indexed: "expr,X", ",X", "expr,Y", ",Y"
        int comma = opnd.LastIndexOf(',');
        if (0 <= comma)
        {
            string reg = opnd[(comma + 1)..].ToUpperInvariant();
            if ("X" != reg && "Y" != reg)
            {
                string next = line.Comment.TrimStart(Whitespace);
                bool spaced = 0 == reg.Length && 0 < next.Length && next[0] is 'X' or 'x' or 'Y' or 'y' && (1 == next.Length || IsWhite(next[1]));
                Error(line, "Indexed addressing needs X or Y after the comma" + (spaced ? $", without a space: {opnd}{next[0]}" : ""));
                reg = "X";                       // Wookie assembles the X form
            }
            var idx = Find(variants, "X" == reg ? Hc11AddressingMode.IndexedX : Hc11AddressingMode.IndexedY);
            if (null == idx) { Error(line, $"{p.Mnemonic.ToUpperInvariant()} cannot use indexed addressing"); EmitPlaceholder(line, variants); return; }
            string offExpr = opnd[..comma];
            int off = 0 == offExpr.Length ? 0 : Eval(offExpr, line, out _);
            if (0xFF < off) Error(line, "Index offset must be 0 to 255 ($00 to $FF)");
            EmitOpcode(line, idx);
            Emit(line, off);
            return;
        }

        // Relative
        var rel = Find(variants, Hc11AddressingMode.Relative);
        if (null != rel)
        {
            int target = Eval(opnd, line, out bool und);
            EmitOpcode(line, rel);
            int next = (pc + 1) & 0xFFFF;
            int offset = (short)(target - next);
            if (-128 > offset || 127 < offset)
            {
                if (2 == pass)
                    if (!und) Error(line, $"Branch target is {offset} bytes away; a branch reaches -128 to +127");
                offset = -2;                     // Wookie writes $FE (a branch to itself)
            }
            Emit(line, offset);
            return;
        }

        // Direct or extended
        bool forceDirect = false, forceExtended = false;
        string expr = opnd;
        if (expr.StartsWith('<')) { forceDirect = true; expr = expr[1..]; }
        else if (expr.StartsWith('>')) { forceExtended = true; expr = expr[1..]; }

        int value = Eval(expr, line, out bool undefined);
        if (1 == pass && undefined) forwardRefLines.Add(line.LineNumber);

        var dir = Find(variants, Hc11AddressingMode.Direct);
        var ext = Find(variants, Hc11AddressingMode.Extended);
        bool useDirect = null != dir && !forceExtended &&
                         (forceDirect || (!forwardRefLines.Contains(line.LineNumber) && 0xFF >= value));
        if (null == ext && null != dir) useDirect = true;

        if (useDirect && null != dir)
        {
            if (0xFF < value) WookieQuirk(line, "Address does not fit in direct addressing ($00 to $FF); its low byte is used");
            EmitOpcode(line, dir);
            Emit(line, value);
        }
        else if (null != ext)
        {
            EmitOpcode(line, ext);
            Emit(line, value >> 8);
            Emit(line, value);
        }
        else
        {
            Error(line, $"{p.Mnemonic.ToUpperInvariant()} cannot use this addressing mode");
            EmitPlaceholder(line, variants);
        }
    }

    /// <summary>Keeps addresses stable after an operand error by emitting the most likely instruction size.</summary>
    private void EmitPlaceholder(Hc11ListingLine line, Hc11Opcode[] variants)
    {
        var guess = Find(variants, Hc11AddressingMode.Extended) ?? variants[0];
        for (int i = 0; i < guess.Bytes; ++i) Emit(line, 0);
    }

    private void EmitOpcode(Hc11ListingLine line, Hc11Opcode info)
    {
        line.Instruction = info;
        if (info.HasPrebyte) Emit(line, info.Prebyte);
        Emit(line, info.Opcode);
    }

    /// <summary>BSET/BCLR addr mask; BRSET/BRCLR addr mask target. Addr may be "off,X" or "off,Y".</summary>
    private void AssembleBitOp(Hc11Opcode[] variants, ParsedLine p, Hc11ListingLine line)
    {
        // Gather whitespace-separated tokens and split each on commas.
        var items = new List<string>();
        int pos = 0;
        string s = p.AfterMnemonic;
        bool branch = Hc11BitOperand.BitBranch == variants[0].Bit;
        int needed = branch ? 3 : 2;
        while (pos < s.Length)
        {
            while (pos < s.Length && IsWhite(s[pos])) ++pos;
            if (pos >= s.Length) break;
            string tok = ReadOperandToken(s, pos, out pos);
            foreach (var part in SplitTopLevel(tok)) if (0 < part.Length || 0 == items.Count) items.Add(part);
            // Stop once all operands are present; the remaining text is a comment.
            int count = items.Count(it => !IsIndexReg(it));
            if (count >= needed) break;
        }
        {
            int end = Math.Min(pos, s.Length);
            line.OperandText = s[..end].TrimEnd();
            line.Comment = s[end..].Trim();
        }

        if (UsesCommaSeparators(s[..Math.Min(pos, s.Length)]) && Hc11Behavior.Wookie == Behavior && !Strict)
        {
            AssembleBitOpAsWookie(variants, p, line, branch);
            return;
        }
        if (UsesCommaSeparators(s[..Math.Min(pos, s.Length)]))
            Error(line, $"Separate {p.Mnemonic.ToUpperInvariant()} operands with spaces, for example " +
                        (branch ? "BRSET $10 $80 LABEL or BRSET 0,X $80 LABEL" : "BSET $10 $80 or BSET 0,X $80"));

        Hc11AddressingMode mode = Hc11AddressingMode.Direct;
        int idxPos = items.FindIndex(IsIndexReg);
        if (1 == idxPos) mode = items[1].Equals("X", StringComparison.OrdinalIgnoreCase) ? Hc11AddressingMode.IndexedX : Hc11AddressingMode.IndexedY;
        var operands = items.Where((it, i) => !(i == idxPos && 1 == idxPos)).ToList();
        if (operands.Count < needed)
        {
            Error(line, 3 == needed ? $"{p.Mnemonic.ToUpperInvariant()} needs an address, a mask, and a branch target"
                                    : $"{p.Mnemonic.ToUpperInvariant()} needs an address and a mask");
            EmitPlaceholder(line, variants);
            return;
        }

        var info = Find(variants, mode);
        if (null == info) { Error(line, $"{p.Mnemonic.ToUpperInvariant()} cannot use this addressing mode"); EmitPlaceholder(line, variants); return; }

        int addr = 0 == operands[0].Length ? 0 : Eval(operands[0], line, out _);
        if (0xFF < addr) Error(line, Hc11AddressingMode.Direct == mode
            ? "Bit instructions use direct addressing: the address must be $00 to $FF"
            : "Index offset must be 0 to 255 ($00 to $FF)");
        string maskText = operands[1].StartsWith('#') ? operands[1][1..] : operands[1];
        int mask = Eval(maskText, line, out _);

        EmitOpcode(line, info);
        Emit(line, addr);
        Emit(line, mask);
        if (branch)
        {
            int target = Eval(operands[2], line, out bool und);
            int next = (pc + 1) & 0xFFFF;
            int offset = (short)(target - next);
            if (-128 > offset || 127 < offset)
            {
                if (2 == pass)
                    if (!und) Error(line, $"Branch target is {offset} bytes away; a branch reaches -128 to +127");
                offset = -2;                     // Wookie writes $FE (a branch to itself)
            }
            Emit(line, offset);
        }
    }

    /// <summary>
    /// Bit-instruction operands written with commas, read as Wookie 2.3.6 reads them (found by assembling test
    /// programs in Wookie; tests/Hc11Quirks/W20): the operand fields are separated by whitespace. When the first
    /// field contains a comma, the instruction is indexed, the character right after the comma picks the index
    /// register (Y or y for Y, any other character for X), and any text after that character is the mask. So
    /// "BSET $10,$80" is BSET $10,X with mask 80 (decimal, $50), and "BSET $10,X,$01" has mask 0. Otherwise the mask
    /// is the next field, and for BRSET/BRCLR the branch target is the field after the mask.
    /// </summary>
    private void AssembleBitOpAsWookie(Hc11Opcode[] variants, ParsedLine p, Hc11ListingLine line, bool branch)
    {
        var fields = p.AfterMnemonic.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries).ToList();
        string first = 0 < fields.Count ? fields[0] : "";
        int comma = first.IndexOf(',');
        Hc11AddressingMode mode = Hc11AddressingMode.Direct;
        string addrText = first, maskText;
        int nextField;
        if (0 <= comma)
        {
            addrText = first[..comma];
            char reg = comma + 1 < first.Length ? first[comma + 1] : ' ';
            mode = reg is 'Y' or 'y' ? Hc11AddressingMode.IndexedY : Hc11AddressingMode.IndexedX;
            string rest = comma + 2 <= first.Length ? first[(comma + 2)..] : "";
            if (0 < rest.Length) { maskText = rest; nextField = 1; }
            else { maskText = 1 < fields.Count ? fields[1] : ""; nextField = 2; }
        }
        else
        {
            maskText = 1 < fields.Count ? fields[1] : "";
            nextField = 2;
        }
        if (maskText.StartsWith('#')) maskText = maskText[1..];
        string targetText = branch && fields.Count > nextField ? fields[nextField] : "";
        int used = branch ? nextField + 1 : nextField;
        line.OperandText = string.Join(" ", fields.Take(used));
        line.Comment = string.Join(" ", fields.Skip(used));

        var info = Find(variants, mode)!;
        int addr = 0 == addrText.Length ? 0 : Eval(addrText, line, out _);
        int mask = 0 == maskText.Length ? 0 : Eval(maskText, line, out _);
        string reads = $"{p.Mnemonic.ToUpperInvariant()} {(Hc11AddressingMode.Direct == mode ? $"${addr & 0xFF:X2}" : $"${addr & 0xFF:X2},{(Hc11AddressingMode.IndexedX == mode ? "X" : "Y")}")} ${mask & 0xFF:X2}";
        Warn(line, $"Wookie reads this line as {reads}{(branch ? " " + (0 == targetText.Length ? "(no branch target)" : targetText) : "")}. " +
                   "Separate bit-instruction operands with spaces, for example " +
                   (branch ? "BRSET $10 $80 LABEL or BRSET 0,X $80 LABEL" : "BSET $10 $80 or BSET 0,X $80"));

        EmitOpcode(line, info);
        Emit(line, addr);
        Emit(line, mask);
        if (branch)
        {
            if (0 == targetText.Length)
            {
                Error(line, $"{p.Mnemonic.ToUpperInvariant()} needs a branch target after the mask");
                Emit(line, -2);
                return;
            }
            int target = Eval(targetText, line, out bool und);
            int next = (pc + 1) & 0xFFFF;
            int offset = (short)(target - next);
            if (-128 > offset || 127 < offset)
            {
                if (2 == pass)
                    if (!und) Error(line, $"Branch target is {offset} bytes away; a branch reaches -128 to +127");
                offset = -2;
            }
            Emit(line, offset);
        }
    }

    /// <summary>True when a comma separates bit-instruction operands (a comma is allowed only in "off,X" or "off,Y").</summary>
    private static bool UsesCommaSeparators(string operands)
    {
        foreach (var token in operands.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = SplitTopLevel(token);
            if (1 == parts.Count) continue;
            if (2 == parts.Count && IsIndexReg(parts[1])) continue;
            return true;
        }
        return false;
    }

    private static bool IsIndexReg(string s) => s.Equals("X", StringComparison.OrdinalIgnoreCase) || s.Equals("Y", StringComparison.OrdinalIgnoreCase);
}
