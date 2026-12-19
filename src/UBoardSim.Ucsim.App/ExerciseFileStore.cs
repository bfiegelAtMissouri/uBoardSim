// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.App;

/// <summary>
/// Where the app finds an exercise file without asking: each platform supplies one. The browser version reads exercises.json
/// from the web site that hosts it and remembers the last file opened in the browser; the desktop version reads
/// exercises.json next to the program and remembers the last file in the user's application-data folder.
/// </summary>
public interface IExerciseFileStore
{
    /// <summary>The exercise file to load at startup (JSON text), or null when there is none.</summary>
    Task<string?> LoadDefaultAsync();

    /// <summary>Keeps an exercise file the user opened, so it loads at the next start.</summary>
    void Remember(string json);
}

/// <summary>Desktop store: exercises.json next to the program, else the copy kept in the application-data folder.</summary>
public sealed class DesktopExerciseFileStore : IExerciseFileStore
{
    private static string RememberedPath => Path.Combine(AppSettings.Folder, "exercises.json");

    public async Task<string?> LoadDefaultAsync()
    {
        foreach (var path in new[] { Path.Combine(AppContext.BaseDirectory, "exercises.json"), RememberedPath })
        {
            try
            {
                if (File.Exists(path)) return await File.ReadAllTextAsync(path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }

    public void Remember(string json)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(RememberedPath)!);
            File.WriteAllText(RememberedPath, json);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
