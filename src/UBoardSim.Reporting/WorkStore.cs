// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Reporting;

/// <summary>
/// A place that keeps the open work between visits, so a student's design or program survives a reload or a closed
/// tab in the browser versions. The browser hosts provide one backed by the browser's local storage
/// (<see cref="BrowserWorkStore"/>); the desktop versions have none, and keep work only in the files the user saves.
/// </summary>
public interface IWorkStore
{
    /// <summary>The work last kept and its file name; null when nothing is kept.</summary>
    (string Text, string FileName)? Load();

    /// <summary>Keeps the work. Returns false when the store refused it (it is full, or the browser blocks storage).</summary>
    bool Save(string text, string fileName);

    /// <summary>Keeps the report of a crash that ends the app, so the next visit can show it.</summary>
    void KeepPendingCrash(string report);

    /// <summary>The report kept by <see cref="KeepPendingCrash"/>, removed from the store; null when there is none.</summary>
    string? TakePendingCrash();
}

/// <summary>The host's work store, set before the app starts.</summary>
public static class WorkKeeping
{
    /// <summary>Where the open work is kept between visits, or null when the host keeps nothing (the desktop).</summary>
    public static IWorkStore? Store { get; set; }

    /// <summary>How often the apps check for changes to keep.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);
}
