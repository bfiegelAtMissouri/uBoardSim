// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Tests;

/// <summary>The manual (docs/manual): its first design and programs do what its pages say, and its links lead somewhere.</summary>
public partial class ManualTests
{
    private static string Repository { get; } = FindRepository();

    private static string FindRepository()
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "GAPS.md")))
        {
            folder = Path.GetDirectoryName(folder) ?? throw new DirectoryNotFoundException("The repository's folder was not found.");
        }
        return folder;
    }

    private static string Manual(string file) => Path.Combine(Repository, "docs", "manual", file);

    /// <summary>The code block of a manual page in the language given.</summary>
    private static string CodeBlock(string page, string language)
    {
        var block = Regex.Match(File.ReadAllText(Manual(page)).ReplaceLineEndings("\n"), $"```{language}\n(.*?)```", RegexOptions.Singleline);
        Assert.True(block.Success, $"{page} has no {language} code");
        return block.Groups[1].Value;
    }

    [Fact(DisplayName = "Manual: the first circuit's button lights its LED, with the program the page gives")]
    public void FirstCircuit()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-manual").FullName;
        try
        {
            File.Copy(romPath!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
            File.Copy(imagePath!, Path.Combine(folder, CircuitSimulation.CircuitPythonFor(EspParts.FeatherLayout(EspParts.FeatherS3Tft)!).Name));
            string code = Path.Combine(folder, "code.py");
            File.WriteAllText(code, CodeBlock("first-circuit.md", "python"));
            Gui.Run(window =>
            {
                var view = window.View;
                view.Firmware = new(folder);
                var project = Project.FromJson(File.ReadAllText(Manual("files/first-circuit.ubsim")));
                view.Show(project, "first-circuit.ubsim", null);
                // The holes the page names, and the wires of its table.
                foreach (var (leg, hole) in new[] { (new PinRef("r1", "1"), "b10"), (new PinRef("r1", "2"), "b14"), (new PinRef("led1", "A"), "a14"),
                             (new PinRef("led1", "K"), "a15"), (new PinRef("pb1", "1"), "e21"), (new PinRef("pb1", "3"), "e23"),
                             (new PinRef("feather", "D5"), "a10"), (new PinRef("feather", "D6"), "a21"), (new PinRef("feather", "GND"), "a23"),
                             (new PinRef("led1", "K"), "b23") })
                {
                    Assert.True(view.Board.Nets!.Connected(leg, new PinRef("bb", hole)), $"{leg} is not in {hole}");
                }
                Assert.DoesNotContain(view.Board.Nets!.UnconnectedLegs, leg => "feather" != leg.Part);
                Assert.True(view.SetEspProgram(project.Part("feather"), "code.py", code));
                view.Board.FitToView();
                Gui.Settle();
                view.Run();
                Assert.NotNull(view.Runner);
                Assert.Empty(view.Runner!.Simulation.Warnings);
                var led = view.Runner.Simulation.Part<LedState>("led1");
                view.Board.Run!.Pushbutton("pb1")!.Press();
                double started = 0;
                while (10_000 > started && !led.IsOn)
                {
                    view.Runner.Advance(100);
                    started += 100;
                }
                Assert.True(led.IsOn);
                Gui.Screenshot(window, "manual-first-circuit");
                view.Board.Run!.Pushbutton("pb1")!.Release();
                view.Runner.Advance(100);
                Assert.False(led.IsOn);
                view.Stop();
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "Manual: blink.S is the program the page shows, and inverts the Uno's pin 13 every half second")]
    public void Blink()
    {
        string source = File.ReadAllText(Manual("files/blink.S")).ReplaceLineEndings("\n");
        Assert.EndsWith(CodeBlock("first-circuit.md", "asm"), source);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 0 });
        Gui.Run(window =>
        {
            var view = window.View;
            view.Show(project, "blink.ubsim", null);
            Assert.True(view.SetProgram(project.Part("uno"), "blink.S", source, null));
            view.Run();
            Assert.NotNull(view.Runner);
            var pin = new PinRef("uno", "D13");
            var levels = new List<bool>();
            view.Runner!.Advance(250);
            for (int half = 0; 4 > half; ++half)
            {
                levels.Add(2.5 < view.Board.Run!.Volts(pin));
                view.Runner.Advance(507.9); // 31 x 65,536 x 4 cycles at 16 MHz
            }
            Assert.Equal([true, false, true, false], levels);
            view.Stop();
        });
    }

    [GeneratedRegex(@"\]\((?!https?:|mailto:)([^)#\s]*)(?:#([^)\s]+))?\)")]
    private static partial Regex Link();

    /// <summary>A heading's anchor, as GitHub makes it.</summary>
    private static string Anchor(string heading) =>
        Regex.Replace(Regex.Replace(heading.Trim().ToLowerInvariant(), @"[^\w\- ]", ""), " ", "-");

    private static IEnumerable<string> Prose(string file)
    {
        bool code = false;
        foreach (string line in File.ReadLines(file))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                code = !code;
            }
            else if (!code)
            {
                yield return line;
            }
        }
    }

    [Fact(DisplayName = "Manual: every link in the README, the manual, and the reference names a file and a heading that exist")]
    public void Links()
    {
        var pages = Directory.GetFiles(Path.Combine(Repository, "docs"), "*.md", SearchOption.AllDirectories).Append(Path.Combine(Repository, "README.md"));
        var broken = new List<string>();
        foreach (string page in pages)
        {
            foreach (Match link in Prose(page).SelectMany(line => Link().Matches(Regex.Replace(line, "`[^`]*`", ""))))
            {
                string file = link.Groups[1].Value, target = 0 == file.Length ? page : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(page)!, file));
                bool found = File.Exists(target) || Directory.Exists(target);
                if (found && link.Groups[2].Success)
                {
                    found = Prose(target).Where(line => line.StartsWith('#')).Any(line => link.Groups[2].Value == Anchor(line.TrimStart('#')));
                }
                if (!found)
                {
                    broken.Add($"{Path.GetFileName(page)}: {link.Value}");
                }
            }
        }
        Assert.Empty(broken);
    }
}
