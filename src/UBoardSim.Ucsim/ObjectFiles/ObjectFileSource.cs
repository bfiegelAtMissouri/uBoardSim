// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Avr;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Ucsim.ObjectFiles;

/// <summary>
/// Writes assembly source for the program in an object file, so that uCSim shows, runs, and explains it as any other. The source is
/// assembled and compared with the file: each instruction that the assembler makes otherwise is written in another way, and at last by
/// its number, until every byte is the same. What the program reaches from its start is instructions. What it does not reach is
/// instructions when it reads as a routine, up to a return or a jump, and data otherwise.
/// </summary>
internal sealed class ObjectFileSource
{
    private const int MostRounds = 60, DataPerLine = 8;

    private readonly ObjectLanguage language;
    private readonly IReadOnlyList<ObjectSection> sections;
    private readonly IReadOnlyList<IntelHexBlock> runs;
    private readonly SortedDictionary<int, ObjectInstruction> instructions = [];
    private readonly HashSet<int> constants = [], owned = [];

    /// <summary>Addresses that the program holds or makes, which can be routines'.</summary>
    private readonly Queue<int> pointers = [];

    private ObjectFileSource(ObjectLanguage language, IReadOnlyList<IntelHexBlock> runs)
    {
        (this.language, this.runs) = (language, runs);
        sections = language.Sections(runs);
        foreach (var run in runs)
        {
            if (SectionOf(run.Address) is { } section && section.End >= run.Address + run.Bytes.Length) continue;
            throw new ObjectFileException($"The file puts {run.Bytes.Length} bytes at 0x{run.Address:X4}, where uCSim does not place a program.{language.LinkAdvice}");
        }
    }

    /// <summary>One line of the source with bytes, and the ways to write it, the best first.</summary>
    private sealed class Item(int address, byte[] bytes, bool isCode, IReadOnlyList<(string Text, bool KeepsLength)> ways)
    {
        public int Address => address;
        public byte[] Bytes => bytes;
        public bool IsCode => isCode;
        public int Way { get; private set; }
        public (string Text, bool KeepsLength) Written => ways[Way];
        public int Line { get; set; }

        public void TryNext()
        {
            if (ways.Count == ++Way)
                throw new ObjectFileException($"uCSim's assembler cannot make the instruction at 0x{address:X4} ({Convert.ToHexString(bytes)})");
        }
    }

    /// <summary>Makes the source for an object file's text.</summary>
    /// <exception cref="ObjectFileException">The file is damaged, or holds a program that this processor cannot run in uCSim.</exception>
    public static ObjectSource Make(ObjectLanguage language, string text, string fileName, Func<string, AssembledProgram> assemble)
    {
        var file = ObjectFile.Read(text, language.IsSRecords);
        var source = new ObjectFileSource(language, file.Runs);
        var (start, isGuess) = source.FindStart(file.Start);
        source.FindInstructions(start);
        return new ObjectSource(source.Write(start, isGuess, fileName, assemble), start, isGuess);
    }

    // ------------------------------------------------------------------ what is code

    private ObjectSection? SectionOf(int address) => sections.FirstOrDefault(section => section.Start <= address && section.End > address);

    private IntelHexBlock? RunOf(int address) => runs.FirstOrDefault(run => run.Address <= address && run.Address + run.Bytes.Length > address);

    /// <summary>The instruction at an address, or null where the file has none.</summary>
    private ObjectInstruction? Decode(int address) =>
        0 == address % language.Alignment && RunOf(address) is { } run && true == SectionOf(address)?.IsCode
            ? language.Decode(run.Bytes.AsSpan(address - run.Address), address) : null;

    private (int Start, bool IsGuess) FindStart(int? given)
    {
        const int ResetVector = 0xFFFE;
        int WithoutThumbBit(int address) => address / language.Alignment * language.Alignment;
        if (given is int known && null != Decode(WithoutThumbBit(known))) return (WithoutThumbBit(known), false);
        if (language.UsualStart is int usual)
        {
            if (null != Decode(usual)) return (usual, false);
            throw new ObjectFileException($"The file has no program at 0x{usual:X4}, where uCSim starts one.{language.LinkAdvice}");
        }
        if (RunOf(ResetVector) is { } vectors && vectors.Address + vectors.Bytes.Length > ResetVector + 1)
        {
            int at = ResetVector - vectors.Address, vector = vectors.Bytes[at] << 8 | vectors.Bytes[at + 1];
            if (null != Decode(vector)) return (vector, false);
        }
        int first = (runs.FirstOrDefault(run => IsProgram(run.Address)) ?? runs[0]).Address;
        return null != Decode(first) ? (first, true) : throw new ObjectFileException("The file has no instruction that the program could start with");
    }

    /// <summary>Whether everything that can run from an address on is an instruction.</summary>
    private bool IsProgram(int start)
    {
        var seen = new HashSet<int>();
        var waiting = new Stack<int>([start]);
        while (waiting.TryPop(out int address))
        {
            if (!seen.Add(address)) continue;
            if (Decode(address) is not { } instruction) return false;
            // A jump can leave the file, for a routine that the board has.
            if (instruction.Target is int target && null != RunOf(target)) waiting.Push(target);
            if (instruction.GoesOn) waiting.Push(address + instruction.Length);
        }
        return true;
    }

    private void FindInstructions(int start)
    {
        Follow(start);
        foreach (int address in runs.SelectMany(language.Pointers).Where(pointer => !owned.Contains(pointer.At)).Select(pointer => pointer.Address)) pointers.Enqueue(address);
        while (pointers.TryDequeue(out int pointer))
        {
            if (!owned.Contains(pointer) && IsProgram(pointer)) Follow(pointer);
        }
        foreach (var run in runs.Where(run => true == SectionOf(run.Address)?.IsCode))
        {
            int end = run.Address + run.Bytes.Length;
            for (int address = run.Address; end > address; ++address)
            {
                if (owned.Contains(address) || !IsRoutine(address, end)) { address = EndOfGap(address, end) - 1; continue; }
                Follow(address);
            }
        }
    }

    /// <summary>The first address of other content from a place on, or the place after it in what is known already.</summary>
    private int EndOfGap(int address, int end)
    {
        bool known = owned.Contains(address);
        do ++address;
        while (end > address && known == owned.Contains(address));
        return address;
    }

    /// <summary>Whether what is not yet known from an address on reads as instructions up to a jump or a return.</summary>
    private bool IsRoutine(int address, int end)
    {
        while (end > address && Decode(address) is { } instruction && !Enumerable.Range(address, instruction.Length).Any(owned.Contains))
        {
            if (!instruction.GoesOn) return true;
            address += instruction.Length;
        }
        return false;
    }

    /// <summary>Takes what can run from an address on as instructions.</summary>
    private void Follow(int start)
    {
        var waiting = new Stack<int>([start]);
        while (waiting.TryPop(out int address))
        {
            if (owned.Contains(address) || Decode(address) is not { } instruction || Enumerable.Range(address, instruction.Length).Any(owned.Contains)) continue;
            instructions[address] = instruction;
            owned.UnionWith(Enumerable.Range(address, instruction.Length));
            int next = address + instruction.Length;
            if (instruction.Skips && Decode(next) is { } skipped) waiting.Push(next + skipped.Length);
            if (instruction.GoesOn) waiting.Push(next);
            if (instruction.Target is int target) waiting.Push(target);
            if (instruction.Pointer is int pointer) pointers.Enqueue(pointer);
            if (instruction.Constant is int constant && RunOf(constant) is { } run && run.Address + run.Bytes.Length >= constant + 4 && !owned.Contains(constant))
            {
                constants.Add(constant);
                owned.UnionWith(Enumerable.Range(constant, 4));
                pointers.Enqueue(BitConverter.ToInt32(run.Bytes, constant - run.Address) & ~1);
            }
        }
    }

    // ------------------------------------------------------------------ the source

    private string Write(int start, bool isGuess, string fileName, Func<string, AssembledProgram> assemble)
    {
        var labels = new Dictionary<int, string>();
        foreach (var instruction in instructions.Values)
        {
            if (instruction.Target is int target && instructions.ContainsKey(target)) labels[target] = $"L_{target:X4}";
            if (instruction.Constant is int constant && constants.Contains(constant)) labels[constant] = $"C_{constant:X4}";
        }
        if (null != language.StartLabel) labels[start] = language.StartLabel;
        var items = Items(labels);
        for (int round = 0; MostRounds > round; ++round)
        {
            string source = Text(items, labels, start, isGuess, fileName);
            if (IsTheSame(assemble(source), items)) return source;
        }
        throw new ObjectFileException("uCSim could not write this program as assembly source");
    }

    private List<Item> Items(Dictionary<int, string> labels)
    {
        var items = new List<Item>();
        foreach (var run in runs)
        {
            int end = run.Address + run.Bytes.Length;
            byte[] Part(int address, int length) => run.Bytes[(address - run.Address)..(address - run.Address + length)];
            for (int address = run.Address; end > address; address += items[^1].Bytes.Length)
            {
                if (instructions.TryGetValue(address, out var instruction))
                {
                    byte[] bytes = Part(address, instruction.Length);
                    items.Add(new Item(address, bytes, true, WaysToWrite(instruction, bytes, labels)));
                    continue;
                }
                if (constants.Contains(address))
                {
                    items.Add(new Item(address, Part(address, 4), false, [(language.Word(BitConverter.ToUInt32(run.Bytes, address - run.Address)), false)]));
                    continue;
                }
                int length = 1;
                while (DataPerLine > length && end > address + length && !instructions.ContainsKey(address + length) && !constants.Contains(address + length)) ++length;
                if (0 == items.Count || items[^1].IsCode || items[^1].Address + items[^1].Bytes.Length != address) labels.TryAdd(address, $"D_{address:X4}");
                items.Add(new Item(address, Part(address, length), false, [(language.Data(Part(address, length)), false)]));
            }
        }
        return items;
    }

    private List<(string Text, bool KeepsLength)> WaysToWrite(ObjectInstruction instruction, byte[] bytes, Dictionary<int, string> labels)
    {
        var ways = new List<(string, bool)>();
        string? label = (instruction.Target ?? instruction.Constant) is int place ? labels.GetValueOrDefault(place) : null;
        string?[] texts = [null != label ? instruction.WithLabel?.Replace("{0}", label) : null, instruction.Text];
        foreach (string text in texts.OfType<string>())
        {
            ways.Add(("\t" + text, false));
            if (4 == bytes.Length && null != language.KeepLength) ways.Add(("\t" + text, true));
        }
        if (language.Number(bytes) is { } number) ways.Add(($"\t{number} {language.Comment} {instruction.Text}", false));
        return ways;
    }

    private string Text(List<Item> items, Dictionary<int, string> labels, int start, bool isGuess, string fileName)
    {
        var text = new StringBuilder();
        int line = 0;
        void Add(string written)
        {
            text.Append(written).Append('\n');
            ++line;
        }
        string comment = language.Comment;
        Add($"{comment} Made by uCSim from {fileName.ReplaceLineEndings(" ")}: the same bytes at the same addresses.");
        Add($"{comment} Such a file has no names and no comments. L_ is an instruction that another goes to, and D_ is data.");
        if (isGuess) Add($"{comment} The file does not say where the program starts. This is the first code in it.");
        foreach (string first in language.FirstLines) Add(first);
        foreach (var section in sections)
        {
            // A processor without sections starts at its first instruction, which comes first here.
            var inSection = items.Where(item => SectionOf(item.Address) == section).ToList();
            if (0 == inSection.Count) continue;
            inSection = null == section.Directive ? [.. inSection.SkipWhile(item => start != item.Address), .. inSection.TakeWhile(item => start != item.Address)]
                : [.. inSection.OrderBy(item => item.Address)];
            Add("");
            if (null != section.Directive) Add(section.Directive);
            int next = null == section.Directive ? -1 : section.Start;
            bool keepsLength = false;
            void Keep(bool keep)
            {
                if (keep != keepsLength && language.KeepLength is var (before, after)) Add(keep ? before : after);
                keepsLength = keep;
            }
            foreach (var item in inSection)
            {
                if (next != item.Address) Add(language.MoveTo(section, item.Address));
                Keep(item.Written.KeepsLength);
                if (start == item.Address) foreach (string before in language.StartLines) Add(before);
                string written = item.Written.Text;
                if (labels.TryGetValue(item.Address, out string? label)) written = language.Label(label) + written;
                Add(written);
                item.Line = line;
                next = item.Address + item.Bytes.Length;
            }
            Keep(false);
        }
        foreach (string after in language.EndLines) Add(after);
        return text.ToString();
    }

    /// <summary>Compares the assembled lines with the file. Writes those that differ in another way.</summary>
    private static bool IsTheSame(AssembledProgram program, List<Item> items)
    {
        if (0 < program.ErrorCount)
        {
            var itemAt = items.ToDictionary(item => item.Line);
            foreach (int line in program.Messages.Where(message => !message.IsWarning).Select(message => message.LineNumber).Distinct())
            {
                if (!itemAt.TryGetValue(line, out var item)) throw new ObjectFileException(program.Messages.First(message => !message.IsWarning).Text);
                item.TryNext();
            }
            return false;
        }
        var lines = program.Lines.ToDictionary(line => line.LineNumber);
        var wrongLength = items.Where(item => lines[item.Line].Bytes.Count != item.Bytes.Length).ToList();
        // What follows a line of another length is not at its place yet.
        var wrong = 0 < wrongLength.Count ? wrongLength : items.Where(item => !lines[item.Line].Bytes.SequenceEqual(item.Bytes)).ToList();
        foreach (var item in wrong) item.TryNext();
        if (0 < wrong.Count) return false;
        return items.All(item => lines[item.Line].Address == item.Address) ? true
            : throw new ObjectFileException("uCSim's assembler puts this program at other addresses than the file");
    }
}
