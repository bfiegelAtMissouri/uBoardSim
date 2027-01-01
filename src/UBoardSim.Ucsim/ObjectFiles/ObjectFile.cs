// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Avr;
using UBoardSim.Hc11;

namespace UBoardSim.Ucsim.ObjectFiles;

/// <summary>Why a file that another assembler made cannot be opened, in words for the person who opens it.</summary>
public sealed class ObjectFileException(string message) : Exception(message);

/// <summary>A program made from an object file.</summary>
/// <param name="Source">Assembly source that gives exactly the file's bytes.</param>
/// <param name="Start">The address of the program's first instruction.</param>
/// <param name="StartIsGuess">Whether the file does not say where the program starts.</param>
public sealed record ObjectSource(string Source, int Start, bool StartIsGuess);

/// <summary>The bytes of a file that an assembler or linker made: Intel HEX or Motorola S-records.</summary>
/// <param name="Runs">The bytes in runs without a gap, in the file's order.</param>
/// <param name="Start">The start address that the file gives, or null.</param>
public sealed record ObjectFile(IReadOnlyList<IntelHexBlock> Runs, int? Start)
{
    /// <summary>The names of Intel HEX and S-record files, as a file picker takes them.</summary>
    public static IReadOnlyList<string> Patterns { get; } = ["*.hex", "*.ihex", "*.s19", "*.srec"];

    /// <summary>Whether a file's name is that of an object file.</summary>
    public static bool IsNamed(string name) => Patterns.Any(pattern => name.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase));

    /// <summary>The name for the source made from an object file, so that saving it does not write over the file.</summary>
    public static string SourceName(string name) => Path.ChangeExtension(Path.GetFileName(name), name.EndsWith("x", StringComparison.OrdinalIgnoreCase) ? ".S" : ".asm");

    /// <summary>Reads Intel HEX, or S-records for <paramref name="isSRecords"/>.</summary>
    /// <exception cref="ObjectFileException">The file is of the other format, damaged, or empty.</exception>
    public static ObjectFile Read(string text, bool isSRecords)
    {
        char first = text.TrimStart().FirstOrDefault();
        if (isSRecords && ':' == first)
            throw new ObjectFileException("This is an Intel HEX file, and the 68HC11's programs are S-records (.s19). For another processor's program, choose the processor first");
        if (!isSRecords && first is 'S' or 's')
            throw new ObjectFileException("This file has S-records, and this processor's programs are Intel HEX (.hex). For a 68HC11 program, choose the 68HC11 first");
        try
        {
            ObjectFile file;
            if (isSRecords)
            {
                var read = Hc11S19Reader.Read(text);
                file = new ObjectFile(Joined(read.Runs.Select(run => new IntelHexBlock(run.Address, run.Bytes))), read.StartAddress);
            }
            else
            {
                var blocks = IntelHex.Parse(text, out int? start);
                file = new ObjectFile(Joined(blocks), start);
            }
            return 0 < file.Runs.Count ? file : throw new ObjectFileException("The file has no program in it");
        }
        catch (Exception exception) when (exception is S19Exception or IntelHexException)
        {
            throw new ObjectFileException(exception.Message.TrimEnd('.'));
        }
    }

    /// <summary>The blocks with each that touches another joined to it. Each run keeps the place of its first block in the file.</summary>
    private static List<IntelHexBlock> Joined(IEnumerable<IntelHexBlock> blocks)
    {
        var ordered = blocks.Where(block => 0 < block.Bytes.Length).Select((block, order) => (block, order)).OrderBy(entry => entry.block.Address).ToList();
        var runs = new List<(int Address, List<byte> Bytes, int Order)>();
        foreach (var (block, order) in ordered)
        {
            if (0 < runs.Count && runs[^1].Address + runs[^1].Bytes.Count is var end && end >= block.Address)
            {
                if (end > block.Address) throw new ObjectFileException($"The file gives the byte at 0x{block.Address:X4} twice");
                runs[^1].Bytes.AddRange(block.Bytes);
                runs[^1] = runs[^1] with { Order = Math.Min(order, runs[^1].Order) };
            }
            else runs.Add((block.Address, [.. block.Bytes], order));
        }
        return runs.OrderBy(run => run.Order).Select(run => new IntelHexBlock(run.Address, [.. run.Bytes])).ToList();
    }
}
