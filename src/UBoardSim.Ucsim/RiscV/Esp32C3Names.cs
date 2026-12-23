// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text.RegularExpressions;
using UBoardSim.Avr;

namespace UBoardSim.Ucsim.Processors;

/// <summary>A field of a register: its name in ESP-IDF without the register's own part, its lowest bit, and its size in
/// bits.</summary>
internal sealed record Esp32C3Field(string Name, int Bit, int Size);

/// <summary>A register: its name in ESP-IDF without _REG, its address, and its fields.</summary>
internal sealed record Esp32C3Register(string Name, uint Address, IReadOnlyList<Esp32C3Field> Fields);

/// <summary>
/// The names ESP-IDF's headers give an assembly program for the ESP32-C3's registers and their fields, as preprocessor
/// macros in the headers' own form (tools/gen_esp32c3_register_names.py), so that a program reads the same here and in
/// ESP-IDF.
/// </summary>
internal static class Esp32C3Names
{
    private sealed record HeaderText(List<string> Includes, List<string> Definitions);

    private static readonly Lazy<Dictionary<string, HeaderText>> Headers = new(Read);

    /// <summary>The headers a program can include.</summary>
    public static IEnumerable<string> Files => Headers.Value.Keys.Where(name => name.StartsWith("soc/", StringComparison.Ordinal));

    private static Dictionary<string, HeaderText> Read()
    {
        using var stream = typeof(Esp32C3Names).Assembly.GetManifestResourceStream("UBoardSim.Ucsim.esp32c3.names")!;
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

    /// <summary>The definitions a program gets from a header, with those of the headers it includes: "NAME body" or
    /// "NAME(parameters) body". Null if there is no such header.</summary>
    public static IEnumerable<string>? Header(string file) => Headers.Value.TryGetValue(file, out var header)
        ? header.Includes.SelectMany(name => Header(name) ?? []).Concat(header.Definitions) : null;

    /// <summary>The value of each expression in the headers' names; null where it is not a number.</summary>
    private static List<long?> Values(string file, IEnumerable<string> expressions)
    {
        string[] lines = RiscVPreprocessor.Process([$"#include \"{file}\"", .. expressions], (_, _) => { });
        return lines.Skip(1).Select(line =>
        {
            try
            {
                var evaluator = new ExpressionEvaluator(_ => null, (_, _) => null, 0);
                long value = evaluator.Evaluate(line);
                return evaluator.HasUndefinedSymbol ? (long?)null : value;
            }
            catch (AssemblerException)
            {
                return null;
            }
        }).ToList();
    }

    private static readonly Regex RegisterMacro = new(@"^(\w+)_REG(\(i\))? ", RegexOptions.CultureInvariant);

    /// <summary>The registers a header names, by address, each with its fields; <paramref name="instance"/> chooses among
    /// peripherals of a kind (UART0 and UART1).</summary>
    public static List<Esp32C3Register> Registers(string file, int instance = 0)
    {
        var found = new List<(string Name, string Expression, List<string> Fields)>();
        foreach (string definition in Headers.Value[file].Definitions)
        {
            if (RegisterMacro.Match(definition) is { Success: true } match)
            {
                found.Add((match.Groups[1].Value, $"{match.Groups[1].Value}_REG{(match.Groups[2].Success ? $"({instance})" : "")}", []));
            }
            else if (0 < found.Count && definition.Split(' ')[0] is { } name && name.EndsWith("_S", StringComparison.Ordinal))
            {
                found[^1].Fields.Add(name[..^2]);
            }
        }
        var addresses = Values(file, found.Select(register => register.Expression));
        var fields = found.SelectMany(register => register.Fields).ToList();
        var bits = Values(file, fields.SelectMany(name => new[] { name + "_S", name + "_V" }));
        var registers = new List<Esp32C3Register>();
        int next = 0;
        for (int i = 0; found.Count > i; ++i)
        {
            var list = new List<Esp32C3Field>();
            foreach (string name in found[i].Fields)
            {
                if (bits[2 * next] is long bit && bits[2 * next + 1] is long values)
                {
                    list.Add(new Esp32C3Field(name, (int)bit, System.Numerics.BitOperations.PopCount((uint)values)));
                }
                ++next;
            }
            if (addresses[i] is long address)
            {
                registers.Add(new Esp32C3Register(found[i].Name, (uint)address, list.OrderBy(field => field.Bit).ToList()));
            }
        }
        return registers.OrderBy(register => register.Address).DistinctBy(register => register.Address).ToList();
    }

    /// <summary>An address as the guide and the messages write it.</summary>
    public static string Hex(long address) => "0x" + address.ToString("X8", CultureInfo.InvariantCulture);
}
