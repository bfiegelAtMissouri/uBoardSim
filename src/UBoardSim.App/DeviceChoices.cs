// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Components;

namespace UBoardSim.App;

public enum DeviceKind
{
    Microphone,
    Speakers,
    Camera,
}

/// <summary>
/// Which of the computer's microphones, speakers, and cameras designs use. The choices belong to the computer and not to a design. The
/// earlier choices are kept too, newest first, and the newest one that is connected is used: a laptop that moves between two desks finds
/// each desk's devices again.
/// </summary>
public static class DeviceChoices
{
    private const int MostKept = 10;

    /// <summary>What stands for the device chosen in the system's own settings.</summary>
    public static ComputerDevice SystemDefault { get; } = new("", "System default");

    /// <summary>The file the choices are kept in, except in a browser.</summary>
    public static string Location { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "devices.txt");

    /// <summary>Reads the kept choices; null when there are none. The browser version has its own.</summary>
    public static Func<string?> Load { get; set; } = () =>
    {
        try
        {
            return File.Exists(Location) ? File.ReadAllText(Location) : null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    };

    /// <summary>Keeps the choices.</summary>
    public static Action<string> Save { get; set; } = text =>
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Location)!);
            File.WriteAllText(Location, text);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            // The choice is asked for again next time.
        }
    };

    /// <summary>The devices chosen, newest first.</summary>
    public static IReadOnlyList<ComputerDevice> Chosen(DeviceKind kind) => [.. Lines().Where(line => kind == line.Kind).Select(line => line.Device)];

    public static void Choose(DeviceKind kind, ComputerDevice device)
    {
        var chosen = Chosen(kind).Where(other => device.Id != other.Id).Prepend(device).Take(MostKept).Select(one => (Kind: kind, Device: one));
        Save(string.Concat(Lines().Where(line => kind != line.Kind).Concat(chosen)
            .Select(line => $"{line.Kind}\t{line.Device.Id}\t{line.Device.Name.ReplaceLineEndings(" ")}\n")));
    }

    /// <summary>The device to use of those that are connected.</summary>
    public static ComputerDevice Pick(DeviceKind kind, IReadOnlyList<ComputerDevice> connected)
    {
        foreach (var device in Chosen(kind))
        {
            if (SystemDefault.Id == device.Id) break;
            // A browser lists nothing until its user allows a device, and then takes another if the chosen one is gone.
            if (OperatingSystem.IsBrowser() && 0 == connected.Count) return device;
            if (connected.FirstOrDefault(other => device.Id == other.Id) is { } found) return found;
        }
        return SystemDefault;
    }

    private static List<(DeviceKind Kind, ComputerDevice Device)> Lines()
    {
        var lines = new List<(DeviceKind, ComputerDevice)>();
        foreach (string line in (Load() ?? "").Split('\n'))
        {
            string[] fields = line.Split('\t');
            if (3 == fields.Length && Enum.TryParse(fields[0], out DeviceKind kind)) lines.Add((kind, new ComputerDevice(fields[1], fields[2].TrimEnd('\r'))));
        }
        return lines;
    }
}
