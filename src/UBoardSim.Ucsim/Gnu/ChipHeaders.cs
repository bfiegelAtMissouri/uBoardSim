// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>A field of a register: its name in the chip's headers, its lowest bit, and its size in bits.</summary>
internal sealed record ChipField(string Name, int Bit, int Size);

/// <summary>A register: its name in the chip's headers, its address, and its fields.</summary>
internal sealed record ChipRegister(string Name, uint Address, IReadOnlyList<ChipField> Fields);

/// <summary>
/// The names a chip's own headers give an assembly program for its registers and their fields, as preprocessor macros in the
/// headers' form, read from a resource that a tool made of them: "@" and a header's name, "+" and a header that it includes,
/// and definitions as "NAME body" or "NAME(parameters) body". A program can include the headers whose names start with
/// <paramref name="folder"/>.
/// </summary>
internal sealed class ChipHeaders(string resource, string folder)
{
    private sealed record HeaderText(List<string> Includes, List<string> Definitions);

    private readonly Lazy<Dictionary<string, HeaderText>> headers = new(() => Read(resource));

    /// <summary>The headers a program can include.</summary>
    public IEnumerable<string> Files => headers.Value.Keys.Where(name => name.StartsWith(folder, StringComparison.Ordinal));

    private static Dictionary<string, HeaderText> Read(string resource)
    {
        using var stream = typeof(ChipHeaders).Assembly.GetManifestResourceStream(resource)!;
        using var reader = new StreamReader(stream);
        var headers = new Dictionary<string, HeaderText>(StringComparer.Ordinal);
        HeaderText? header = null;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('@'))
            {
                headers[line[1..]] = header = new HeaderText([], []);
            }
            else if (line.StartsWith('+'))
            {
                header!.Includes.Add(line[1..]);
            }
            else if (0 < line.Length)
            {
                header!.Definitions.Add(line);
            }
        }
        return headers;
    }

    /// <summary>The definitions a program gets from a header, with those of the headers it includes. Null if there is no such
    /// header.</summary>
    public IEnumerable<string>? Header(string file) => headers.Value.TryGetValue(file, out var header)
        ? header.Includes.SelectMany(name => Header(name) ?? []).Concat(header.Definitions) : null;

    /// <summary>The definitions that are a header's own.</summary>
    public IReadOnlyList<string> OwnDefinitions(string file) => headers.Value[file].Definitions;

    /// <summary>The header a program has to include for a name, or null.</summary>
    public string? FileThatDefines(string name) => Files.FirstOrDefault(file => Header(file)!.Any(definition =>
        definition.StartsWith(name, StringComparison.Ordinal) && (definition.Length == name.Length || definition[name.Length] is ' ' or '(')));

    /// <summary>The value of each expression in a header's names; null where it is not a number.</summary>
    public static List<long?> Values(GnuLanguage language, string file, IEnumerable<string> expressions)
    {
        var lines = new GnuPreprocessor(language, null, (_, _) => { }).Process([$"#include \"{file}\"", .. expressions]);
        return lines.Skip(1).Select(line =>
        {
            try
            {
                var evaluator = new ExpressionEvaluator(_ => null, (_, _) => null, 0);
                long value = evaluator.Evaluate(line.Text);
                return evaluator.HasUndefinedSymbol ? (long?)null : value;
            }
            catch (AssemblerException)
            {
                return null;
            }
        }).ToList();
    }
}
