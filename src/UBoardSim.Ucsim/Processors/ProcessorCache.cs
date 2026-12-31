// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;

namespace UBoardSim.Ucsim.Processors;

/// <summary>A read through a cache: its address, whether the cache had it, and the set and way of its line.</summary>
public sealed record CacheRead(uint Address, bool Hit, int Set, int? Way);

/// <summary>The cache between a processor and its flash, as the Cache panel shows it.</summary>
/// <param name="contents">What it is for, such as "the program and its constants".</param>
/// <param name="lineAt">The first address of the line in a way of a set, with how many of its words are there, or null for an
/// empty one.</param>
public sealed class ProcessorCache(string contents, int sets, int ways, int lineSize, Func<int, int, (uint Address, string Note)?> lineAt)
{
    private readonly List<CacheRead> last = [];

    public int Sets => sets;

    public int Ways => ways;

    public int LineSize => lineSize;

    /// <summary>The cache's size and shape in words.</summary>
    public string Text => FormattableString.Invariant(
        $"{sets * ways * lineSize / 1024} KB for {contents} in flash: {sets:N0} sets, each with {ways} lines of {lineSize} bytes");

    /// <summary>The reads since the program started, and those that had to wait for flash.</summary>
    public long Reads { get; private set; }

    public long Misses { get; private set; }

    /// <summary>The reads of the last instruction, its own first.</summary>
    public IReadOnlyList<CacheRead> Last => last;

    /// <summary>What a way of a set holds, or null.</summary>
    public (uint Address, string Note)? LineAt(int set, int way) => lineAt(set, way);

    public int SetOf(uint address) => (int)(address / (uint)lineSize & (uint)(sets - 1));

    /// <summary>How a read's address finds its line: the set, the bytes in the line, and the rest, which the line keeps as its
    /// tag.</summary>
    public string PlaceOf(uint address) => string.Create(CultureInfo.InvariantCulture,
        $"set {SetOf(address)}, byte {address % (uint)lineSize}, tag 0x{address / (uint)(lineSize * sets):X}");

    /// <summary>A new instruction starts.</summary>
    internal void Begin() => last.Clear();

    internal void Note(uint address, bool hit)
    {
        ++Reads;
        if (!hit) ++Misses;
        int set = SetOf(address);
        uint start = address - address % (uint)lineSize;
        int? way = null;
        for (int k = 0; ways > k; ++k)
        {
            if (lineAt(set, k)?.Address == start) way = k;
        }
        last.Add(new CacheRead(address, hit, set, way));
    }
}
