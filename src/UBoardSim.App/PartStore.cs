// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using UBoardSim.Circuit;

namespace UBoardSim.App;

/// <summary>
/// The user's packaged parts ("My parts"): .ubpart files in a folder of the user's application data, one per part
/// type, listed in the parts list of every design. A part placed from here is copied into the design.
/// </summary>
public static class PartStore
{
    /// <summary>The folder the parts are kept in. The environment variable UBOARDSIM_PARTS names another (the tests
    /// use their own).</summary>
    public static string Folder { get; set; } = Environment.GetEnvironmentVariable("UBOARDSIM_PARTS") ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "parts");

    /// <summary>The packaged parts in the folder; files that don't read as one are skipped.</summary>
    public static List<Project> Load()
    {
        var parts = new List<Project>();
        if (!Directory.Exists(Folder))
        {
            return parts;
        }
        foreach (string path in Directory.EnumerateFiles(Folder, "*.ubpart").Order(StringComparer.Ordinal))
        {
            try
            {
                var design = Project.FromJson(File.ReadAllText(path));
                if (null != design.Package)
                {
                    parts.Add(design);
                }
            }
            catch (Exception exception) when (exception is JsonException or FormatException or IOException)
            {
                // Not a part this version reads.
            }
        }
        return parts;
    }

    /// <summary>Keeps <paramref name="design"/> in the folder, replacing the part of the same type.</summary>
    public static void Save(Project design)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, design.Package!.Type + ".ubpart"), design.ToJson());
    }
}
