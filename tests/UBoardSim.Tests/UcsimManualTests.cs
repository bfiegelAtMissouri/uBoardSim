// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Ucsim.Checking;
using UBoardSim.Ucsim.Processors;

namespace UBoardSim.Tests;

/// <summary>uCSim's pages of the manual (docs/manual/ucsim*.md): each program there assembles without a message and does what
/// its page says.</summary>
public class UcsimManualTests
{
    private static string Page(string file)
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "GAPS.md")))
        {
            folder = Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException("The repository's folder was not found.");
        }
        return File.ReadAllText(Path.Combine(folder, "docs", "manual", file)).ReplaceLineEndings("\n");
    }

    private static string[] Blocks(string file, string language) =>
        Regex.Matches(Page(file), $"```{language}\n(.*?)```", RegexOptions.Singleline).Select(m => m.Groups[1].Value).ToArray();

    /// <summary>Loads a page's program and runs it to its end, or as far as <paramref name="instructions"/> when it has none.</summary>
    private static IProcessor Run(string processorId, string source, int instructions = 1_000_000, bool ends = true, int mode = -1)
    {
        var processor = ProcessorCatalog.Create(processorId)!;
        if (0 <= mode) processor.ModeIndex = mode;
        var program = processor.Assemble(source);
        Assert.Empty(program.Messages.Select(m => m.Text));
        processor.Load(program);
        Assert.Null(processor.UnmappedProgramWarning);
        var outcome = processor.Run(instructions);
        Assert.True((ends ? RunOutcome.Stopped : RunOutcome.Running) == outcome, $"{outcome}: {processor.LastError}");
        return processor;
    }

    private static int Variable(IProcessor processor, string name) =>
        processor.ReadVariable(processor.Program!.Variables.First(v => name == v.Name));

    [Fact(DisplayName = "Manual: uCSim's first program adds 20 and 22")]
    public void FirstProgram() => Assert.Equal(42, Variable(Run("hc11", Assert.Single(Blocks("ucsim.md", "asm"))), "SUM"));

    [Fact(DisplayName = "Manual: the 68HC11 page's programs find the largest value, double a number, write HC11 on the display, pulse STRB eight times, count four interrupts, send a greeting, and measure a voltage")]
    public void Hc11()
    {
        var programs = Blocks("ucsim-68hc11.md", "asm");
        Assert.Equal(7, programs.Length);
        Assert.Equal(91, Variable(Run("hc11", programs[0]), "BIGGEST"));

        // As the page says: 200 is the largest compared unsigned, and not with BGE.
        string large = programs[0].Replace("91", "200");
        Assert.Equal(200, Variable(Run("hc11", large), "BIGGEST"));
        Assert.NotEqual(200, Variable(Run("hc11", large.Replace("BHS", "BGE")), "BIGGEST"));

        var doubled = Run("hc11", programs[1]);
        Assert.Equal(42, Variable(doubled, "RESULT"));
        Assert.Equal(7, doubled.ReadRegister(doubled.Registers.ToList().FindIndex(r => "B" == r.ShortName)));

        int briefcase = ProcessorCatalog.Create("hc11")!.Modes.ToList().FindIndex(m => "Briefcase" == m.Name);
        var display = Assert.IsType<Hc11Processor>(Run("hc11", programs[2], mode: briefcase));
        Assert.Equal("HC11", Encoding.ASCII.GetString(display.Simulator.Ports.Display));

        var strobes = Run("hc11", programs[3], mode: briefcase);
        var strb = strobes.PinEdges(strobes.ScopePins.ToList().IndexOf("STRB"), 0);
        Assert.Equal(1 + 8, strb.Count(edge => !edge.Level)); // low before CLR PIOC, too
        Assert.All(strb.Skip(2).Chunk(2), pulse => Assert.Equal(2, pulse[1].Cycle - pulse[0].Cycle));

        var ticks = Run("hc11", programs[4]);
        Assert.Equal(4, Variable(ticks, "TICKS"));
        Assert.InRange(ticks.Cycles, 4 * 8192, 4 * 8192 + 200);

        Assert.Equal("Hello", Encoding.ASCII.GetString(Run("hc11", programs[5]).Serial!.Sent.ToArray()));
        Assert.Equal(0, Variable(Run("hc11", programs[6]), "RESULT"));
    }

    [Fact(DisplayName = "Manual: the other processors' page adds a table on each, makes 1 kHz on PD6, sends a greeting, sets GPIO15 and GPIO10 high, adds with a macro and through a structure, and counts its starts through deep sleep and through resets")]
    public void OtherProcessors()
    {
        var programs = Blocks("ucsim-gnu.md", "asm");
        Assert.Equal(13, programs.Length);
        Assert.Equal(67, Variable(Run("avr", programs[0]), "sum"));
        Assert.Equal(67, Variable(Run("rv32imc", programs[1]), "sum"));
        Assert.Equal(67, Variable(Run("cortex-m0plus", programs[2]), "sum"));

        var wave = Run("avr", programs[3], 100_000, ends: false);
        var edges = wave.PinEdges(wave.ScopePins.ToList().FindIndex(p => p.StartsWith("PD6", StringComparison.Ordinal)), 0);
        Assert.Equal(16_000, edges[^1].Cycle - edges[^3].Cycle);

        Assert.Equal("Hello from uCSim", Encoding.ASCII.GetString([.. Run("avr", programs[4]).Serial!.Sent]));

        foreach (var (id, program, pin) in new[] { ("cortex-m0plus", programs[5], "GPIO15"), ("rv32imc", programs[6], "GPIO10") })
        {
            var processor = Run(id, program);
            Assert.True(processor.PinEdges(processor.ScopePins.ToList().FindIndex(p => p.StartsWith(pin, StringComparison.Ordinal)), 0)[^1].Level);
        }

        Assert.Equal(67, Variable(Run("rv32imc", programs[7]), "sum"));
        Assert.Equal(67, Variable(Run("avr", programs[8]), "sum"));
        Assert.Equal(67, Variable(Run("rv32imc", programs[9]), "total"));
        Assert.Equal(67, Variable(Run("rv32imc", programs[10]), "sum"));
        var slept = Run("rv32imc", programs[11]);
        Assert.Equal((3, 1), (Variable(slept, "starts"), Variable(slept, "fresh")));
        Assert.Equal(3, Variable(Run("rv32imc", programs[12]), "starts"));
    }

    [Fact(DisplayName = "Manual: the exercise page's file checks the 68HC11 page's first program, and all its checks pass")]
    public void Exercise()
    {
        var exercise = Assert.Single(ExerciseSpec.LoadFile(Assert.Single(Blocks("ucsim-exercises.md", "json"))).Exercises);
        var report = new ExerciseChecker(exercise).Check(Blocks("ucsim-68hc11.md", "asm")[0], "largest.asm");
        Assert.Empty(report.Failed.Select(c => c.Title));
        Assert.Equal(2, report.CasesPassed);
    }
}
