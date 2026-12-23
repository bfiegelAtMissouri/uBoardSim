// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>Finds the mnemonic that a misspelled word most likely means.</summary>
internal static class Spelling
{
    /// <summary>The name one letter or less away from <paramref name="word"/> (both in capitals), or null.</summary>
    public static string? Nearest(string word, IEnumerable<string> names)
    {
        var (nearest, distance) = names.Select(name => (name, Distance(word, name))).MinBy(pair => pair.Item2);
        return 1 >= distance ? nearest : null;
    }

    private static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (int i = 1; a.Length >= i; ++i)
        {
            int diagonal = row[0];
            row[0] = i;
            for (int j = 1; b.Length >= j; ++j)
            {
                int above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (a[i - 1] == b[j - 1] ? 0 : 1));
                diagonal = above;
            }
        }
        return row[b.Length];
    }
}
