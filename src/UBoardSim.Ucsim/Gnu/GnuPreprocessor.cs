// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>The C preprocessor before a <see cref="GnuAssembler"/>, with the chip's own headers
/// (<see cref="GnuLanguage.Headers"/>).</summary>
internal sealed class GnuPreprocessor : AssemblyPreprocessor
{
    private readonly GnuLanguage language;

    public GnuPreprocessor(GnuLanguage language, Func<string, byte[]?>? readFile, Action<int, string> report) : base(language.CommentStart, readFile, report)
    {
        this.language = language;
        foreach (var (name, body) in language.Macros) Macros[name] = new(null, body);
    }

    protected override string Headers => $"{language.HeadersOf} {string.Join(", ", language.Headers.Files)}";

    protected override bool IncludeHeader(int line, string file)
    {
        if (language.Headers.Header(file) is not { } definitions) return false;
        foreach (string definition in definitions) Define(line, definition);
        return true;
    }

    /// <summary>One '#' in ## joins names, one at the start of a line is a directive, and one after a backslash is a macro's.</summary>
    protected override bool StartsComment(string line, int at, bool started)
    {
        char c = line[at];
        return language.CommentStart == c && started && '\\' != line[at - 1] && (line.Length <= at + 1 || c != line[at + 1]) && c != line[at - 1];
    }
}
