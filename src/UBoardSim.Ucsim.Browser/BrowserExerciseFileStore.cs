// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using UBoardSim.Ucsim.App;

/// <summary>
/// Browser store: exercises.json on the web site that hosts the app (put it next to index.html), else the last exercise
/// file opened in this browser (kept in the browser's local storage).
/// </summary>
[SupportedOSPlatform("browser")]
internal sealed partial class BrowserExerciseFileStore : IExerciseFileStore
{
    private const string Key = "hc11sim.exercises";

    [JSImport("globalThis.localStorage.getItem")]
    private static partial string? GetItem(string key);

    [JSImport("globalThis.localStorage.setItem")]
    private static partial void SetItem(string key, string value);

    public async Task<string?> LoadDefaultAsync()
    {
        try
        {
            string href = JSHost.GlobalThis.GetPropertyAsJSObject("location")!.GetPropertyAsString("href")!;
            using var http = new HttpClient();
            using var response = await http.GetAsync(new Uri(new Uri(href), "exercises.json"));
            if (response.IsSuccessStatusCode) return await response.Content.ReadAsStringAsync();
        }
        catch (Exception) { /* no exercises.json on the site */ }
        try { return GetItem(Key); }
        catch (Exception) { return null; }   // local storage can be unavailable (private browsing)
    }

    public void Remember(string json)
    {
        try { SetItem(Key, json); }
        catch (Exception) { }
    }
}
