// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using System.Text.Json.Serialization;
using UBoardSim.Hc11;
using UBoardSim.Mc68hc11;

namespace UBoardSim.Ucsim.App;

/// <summary>
/// Settings kept between runs (Wookie's Window, Load/Save Settings, done automatically): the window's place and size,
/// the processor, the processor mode, the behavior, strict syntax, the code font size, the tab width, showing tabs and spaces, the columns of panels, their widths and order, the Program panel's height, which panels are expanded, and the recently opened files. They are kept
/// in settings.json in the user's application-data folder (on Windows, %APPDATA%\uCSim). Reading or writing never
/// stops the program: a missing or damaged file gives the defaults.
/// </summary>
public sealed class AppSettings
{
    /// <summary>The most recent files kept in <see cref="RecentFiles"/>.</summary>
    public const int RecentFileLimit = 8;

    public double? WindowX { get; set; }
    public double? WindowY { get; set; }
    public double? WindowWidth { get; set; }
    public double? WindowHeight { get; set; }
    public bool WindowMaximized { get; set; }
    /// <summary>The chosen processor's id (<see cref="UBoardSim.Ucsim.Processors.ProcessorInfo.Id"/>).</summary>
    public string Processor { get; set; } = UBoardSim.Ucsim.Processors.ProcessorCatalog.DefaultId;

    /// <summary>The peripherals open in the I/O Registers panel, by processor id.</summary>
    public Dictionary<string, List<string>> OpenPeripherals { get; set; } = new();

    public int ModeIndex { get; set; } = (int)ProcessorMode.RugWarriorExpanded;
    public int BehaviorIndex { get; set; } = (int)Hc11Behavior.Specification;
    public bool StrictSyntax { get; set; }
    public bool StopEndsProgram { get; set; } = true;
    public bool PeripheralsInReset { get; set; }
    public double CodeFontSize { get; set; } = 14;
    public bool ShowWhitespace { get; set; }
    public int TabWidth { get; set; } = 8;
    public int RegisterBase { get; set; }
    public bool ShowCycles { get; set; }
    public int RunSpeedIndex { get; set; }
    public int WatchBase { get; set; }
    public bool MemoryDecimal { get; set; }

    /// <summary>The panels in each column, left to right, each column top to bottom (null: the default layout).</summary>
    public List<List<string>>? PanelColumns { get; set; }

    /// <summary>The width of each column in <see cref="PanelColumns"/> (0: the default width).</summary>
    public List<double>? PanelColumnWidths { get; set; }

    /// <summary>The Program panel's height when other panels share its column (null: the default).</summary>
    public double? CodePanelHeight { get; set; }

    /// <summary>The panels that are expanded (null: the defaults).</summary>
    public List<string>? ExpandedSections { get; set; }

    /// <summary>Full paths of the source files opened or saved most recently, newest first.</summary>
    public List<string> RecentFiles { get; set; } = [];

    /// <summary>The folder that holds settings.json and the remembered exercise file: uCSim in the user's
    /// application-data folder. Tests set another, so they never touch the user's settings.</summary>
    public static string Folder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "uCSim");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppSettingsJson.Default.AppSettings) ?? new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException) { }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, AppSettingsJson.Default.AppSettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) { }
    }

    /// <summary>Puts a file at the top of <see cref="RecentFiles"/>.</summary>
    public void AddRecentFile(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, path);
        if (RecentFiles.Count > RecentFileLimit) RecentFiles.RemoveRange(RecentFileLimit, RecentFiles.Count - RecentFileLimit);
        Save();
    }

    public void RemoveRecentFile(string path)
    {
        RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        Save();
    }
}

/// <summary>JSON code generated at build time, so the settings also work in trimmed builds (Android, browser).</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class AppSettingsJson : JsonSerializerContext;
