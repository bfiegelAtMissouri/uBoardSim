// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.CompilerServices;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>Runs a measurement's sketch on a simulated Feather ESP32-S3 TFT, for comparison with what a real one printed.</summary>
static class FeatherMeasurement
{
    /// <summary>The lines of a printout in tools/measurements.</summary>
    public static string[] Printed(string folder, string file, [CallerFilePath] string source = "") =>
        File.ReadAllLines(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "tools", "measurements", folder, file));

    /// <summary>What the sketch that the environment variable names prints, from the line that is <paramref name="first"/> to "end".
    /// The test is skipped without the sketch or the mask ROM.</summary>
    public static List<string> Run(string variable, string first)
    {
        string? program = Environment.GetEnvironmentVariable(variable);
        Assert.SkipUnless(null != program && File.Exists(program), $"{variable} does not name the built sketch.");
        return RunProgram(program!, first);
    }

    /// <summary>As <see cref="Run"/>, for a program by its path, to the line that is <paramref name="last"/>.</summary>
    public static List<string> RunProgram(string program, string first, string last = "end")
    {
        string? rom = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF");
        Assert.SkipUnless(null != rom && File.Exists(rom), "UBOARDSIM_ESP32S3_ROM_ELF does not name the mask ROM.");
        byte[] romImage = File.ReadAllBytes(rom!);
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "board", Type = EspParts.FeatherS3Tft, X = 0, Y = 0, Program = program });
        var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => romImage);
        var said = new List<string>();
        simulation.Terminal!.LineReceived += line => said.Add(line.TrimEnd());
        simulation.PowerOn();
        for (int t = 0; 200 > t && !said.Contains(last); ++t) simulation.RunMilliseconds(100);
        return [.. said.SkipWhile(line => first != line)];
    }
}
