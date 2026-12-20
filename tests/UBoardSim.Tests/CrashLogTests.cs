// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Reporting;

namespace UBoardSim.Tests;

/// <summary>Crash reports: what a report holds, the report of a crash that ended the last run, and the GitHub issue address.</summary>
public class CrashLogTests
{
    private static string NewFolder() => Path.Combine(Path.GetTempPath(), "crashlog-" + Guid.NewGuid().ToString("N"));

    private static Exception Thrown()
    {
        try
        {
            throw new InvalidOperationException("the test's failure");
        }
        catch (InvalidOperationException exception)
        {
            return exception;
        }
    }

    [Fact(DisplayName = "Crash log: a report holds the build, the platform, the exception, and the actions; the build names its commit; the work is saved; the home folder is ~")]
    public void ReportContents()
    {
        string folder = NewFolder();
        CrashLog.Start("uCSim", folder);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        CrashLog.Note($"open {Path.Combine(home, "lab3.asm")}");
        CrashLog.Recovery = () => (".asm", "\tLDAA #1\n");
        try
        {
            var (report, mayContinue) = CrashLog.Report(Thrown(), "the test");
            Assert.True(mayContinue);
            Assert.NotNull(report.Path);
            Assert.Equal(report.Text, File.ReadAllText(report.Path!));
            Assert.StartsWith("uCSim crash report", report.Text);
            Assert.Contains("Build: ", report.Text);
            Assert.Matches("commit [0-9a-f]{12}", CrashLog.Build);
            Assert.Contains("Platform: ", report.Text);
            Assert.Contains("Thrown on: the test", report.Text);
            Assert.Contains("InvalidOperationException: the test's failure", report.Text);
            Assert.Contains("CrashLogTests.Thrown()", report.Text);
            Assert.Contains($"open {Path.Combine("~", "lab3.asm")}", report.Text);
            Assert.DoesNotContain(home, report.Text);
            var recovery = Directory.GetFiles(folder, "recovery-*.asm").Single();
            Assert.Equal("\tLDAA #1\n", File.ReadAllText(recovery));
            Assert.Null(CrashLog.PreviousCrash);
        }
        finally
        {
            CrashLog.Recovery = null;
        }
    }

    [Fact(DisplayName = "Crash log: a crash that ends the app is shown once, the next time it starts")]
    public void PreviousCrash()
    {
        string folder = NewFolder();
        CrashLog.Start("uBoardSim", folder);
        var (report, mayContinue) = CrashLog.Report(Thrown(), "a background thread (the app ends)", fatal: true);
        Assert.False(mayContinue);
        CrashLog.Start("uBoardSim", folder);
        Assert.Equal(report.Text, CrashLog.TakePreviousCrash()?.Text);
        Assert.Null(CrashLog.TakePreviousCrash());
        CrashLog.Start("uBoardSim", folder);
        Assert.Null(CrashLog.PreviousCrash);
    }

    [Fact(DisplayName = "Crash log: the GitHub issue address names the exception, holds the report, and stays short enough to open")]
    public void IssueAddress()
    {
        CrashLog.Start("uBoardSim", NewFolder());
        for (int i = 0; CrashLog.RecentLimit > i; ++i) CrashLog.Note($"action {i} with some words to make the line longer");
        var (report, _) = CrashLog.Report(Thrown(), "the test");
        string url = CrashLog.IssueUrl(report);
        Assert.StartsWith(CrashLog.IssuesUrl + "?title=", url);
        Assert.True(CrashLog.IssueUrlLimit >= url.Length, $"{url.Length} characters");
        string decoded = Uri.UnescapeDataString(url);
        Assert.Contains("uBoardSim: InvalidOperationException: the test's failure", decoded);
        Assert.Contains("Build: ", decoded);
        Assert.Contains("(cut off here)", decoded);
        Assert.Contains("Report file: ", decoded);
        string problem = Uri.UnescapeDataString(CrashLog.IssueUrl(null));
        Assert.Contains("Build: ", problem);
        Assert.Contains("Platform: ", problem);
    }

    private sealed class MemoryWorkStore : IWorkStore
    {
        public string? Pending { get; private set; }
        public (string Text, string FileName)? Load() => null;
        public bool Save(string text, string fileName) => true;
        public void KeepPendingCrash(string report) => Pending = report;
        public string? TakePendingCrash()
        {
            string? report = Pending;
            Pending = null;
            return report;
        }
    }

    [Fact(DisplayName = "Crash log: in the browser, nothing is written to files, and a crash that ends the page is kept by the work store for the next visit")]
    public void BrowserKeepsCrash()
    {
        string folder = NewFolder();
        var store = new MemoryWorkStore();
        CrashLog.Files = false;
        WorkKeeping.Store = store;
        try
        {
            CrashLog.Start("uBoardSim", folder);
            var (report, mayContinue) = CrashLog.Report(Thrown(), "the user interface thread", fatal: true);
            Assert.False(mayContinue);
            Assert.Null(report.Path);
            Assert.False(Directory.Exists(folder));
            Assert.Equal(report.Text, store.Pending);
            Assert.Contains("Work saved as: (kept by the browser for the next visit)", report.Text);
            CrashLog.Start("uBoardSim", folder);
            Assert.Equal(report.Text, CrashLog.TakePreviousCrash()?.Text);
            Assert.Null(store.Pending);
        }
        finally
        {
            CrashLog.Files = true;
            WorkKeeping.Store = null;
        }
    }
}
