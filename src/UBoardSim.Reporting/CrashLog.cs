// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace UBoardSim.Reporting;

/// <summary>A crash report: the file it was saved in (null when it could not be written) and its text.</summary>
public sealed record CrashReport(string? Path, string Text);

/// <summary>
/// The session log and crash reports of uBoardSim and uCSim. Each run writes a session log (its recent actions and the
/// framework's warnings) to <see cref="Folder"/>; an exception that nothing caught writes a crash report there with
/// the build, the platform, the exception with its source lines, and the last <see cref="RecentLimit"/> actions, and
/// saves the open work beside it as a recovery file. A crash that ends the app is shown the next time it starts
/// (<see cref="PreviousCrash"/>). The folder keeps the newest <see cref="KeptFiles"/> files of each kind. In the
/// browser, which has no files that outlast the page, nothing is written to files: the open work is kept by the work
/// store (<see cref="WorkKeeping"/>), and the report of a crash that ends the page is kept there for the next visit.
/// The user's home folder is written as ~ in reports, so a report can be posted without naming the user.
/// </summary>
public static class CrashLog
{
    /// <summary>How many recent actions a crash report lists.</summary>
    public const int RecentLimit = 300;

    /// <summary>How many session logs, crash reports, and recovery files the folder keeps, each kind.</summary>
    public const int KeptFiles = 20;

    /// <summary>Where users report problems: the project's new-issue page on GitHub.</summary>
    public const string IssuesUrl = "https://github.com/bfiegelAtMissouri/uBoardSim/issues/new";

    /// <summary>The longest issue address <see cref="IssueUrl"/> makes; browsers and GitHub refuse much longer ones.</summary>
    public const int IssueUrlLimit = 7000;

    /// <summary>Names the report of a crash that ended the app, until the next run shows it.</summary>
    private const string PendingFile = "pending-crash.txt";

    private static readonly object Gate = new();
    private static readonly Queue<string> Recent = new();
    private static readonly List<DateTime> ReportTimes = [];
    private static StreamWriter? session;
    private static bool catching;

    /// <summary>The app's name, as reports and the log folder give it.</summary>
    public static string AppName { get; private set; } = "uBoardSim";

    /// <summary>The folder for logs: AppName/logs in the user's local application data.</summary>
    public static string Folder { get; private set; } = DefaultFolder("uBoardSim");

    /// <summary>The session log's path, once <see cref="Start"/> has run.</summary>
    public static string? SessionPath { get; private set; }

    /// <summary>The report of a crash that ended the previous run, or null.</summary>
    public static CrashReport? PreviousCrash { get; private set; }

    /// <summary>Gives <see cref="PreviousCrash"/> once, so the app shows it in one window only.</summary>
    public static CrashReport? TakePreviousCrash()
    {
        var report = PreviousCrash;
        PreviousCrash = null;
        return report;
    }

    /// <summary>Gives the open work to save with a crash report: the file extension (".ubsim", ".asm") and the text.</summary>
    public static Func<(string Extension, string Text)?>? Recovery { get; set; }

    /// <summary>Raised after a crash report is written, with the report and whether the app goes on.</summary>
    public static event Action<CrashReport, bool>? Reported;

    /// <summary>The build: the version (the date and time it was built) and the commit it was built from.</summary>
    public static string Build
    {
        get
        {
            var assembly = Assembly.GetEntryAssembly() ?? Assembly.GetExecutingAssembly();
            string version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";
            string? commit = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(attribute => "SourceRevision" == attribute.Key)?.Value;
            return string.IsNullOrEmpty(commit) ? version : $"{version}, commit {commit[..Math.Min(12, commit.Length)]}";
        }
    }

    /// <summary>The operating system, processor, and .NET version.</summary>
    public static string Platform =>
        $"{RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}), .NET {Environment.Version}";

    /// <summary>Whether logs and reports go to files: everywhere but the browser (tests set it).</summary>
    internal static bool Files { get; set; } = !OperatingSystem.IsBrowser();

    private static string DefaultFolder(string appName) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), appName, "logs");

    /// <summary>
    /// Opens the session log in <paramref name="folder"/> (by default AppName/logs in local application data), reads
    /// the report of a crash that ended the last run, and catches exceptions that no code catches, on any thread.
    /// </summary>
    public static void Start(string appName, string? folder = null)
    {
        AppName = appName;
        Folder = folder ?? DefaultFolder(appName);
        PreviousCrash = null;
        if (Files)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                Prune("session-*.log");
                Prune("crash-*.txt");
                Prune("recovery-*.*");
                string pending = Path.Combine(Folder, PendingFile);
                if (File.Exists(pending))
                {
                    string reportPath = File.ReadAllText(pending).Trim();
                    File.Delete(pending);
                    if (File.Exists(reportPath)) PreviousCrash = new CrashReport(reportPath, File.ReadAllText(reportPath));
                }
                SessionPath = Path.Combine(Folder, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                session = new StreamWriter(SessionPath, false, Encoding.UTF8) { AutoFlush = true };
                session.WriteLine($"{AppName} {Build} on {Platform}");
                // The framework logs its warnings to Trace (LogToTrace); they go to the session log too.
                Trace.Listeners.Add(new TextWriterTraceListener(session));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                session = null;
            }
        }
        else if (WorkKeeping.Store?.TakePendingCrash() is { Length: > 0 } text)
        {
            PreviousCrash = new CrashReport(null, text);
        }
        if (catching) return;
        catching = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception) Report(exception, "a background thread (the app ends)", fatal: true);
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Report(e.Exception, "a task nobody waited for");
            e.SetObserved();
        };
    }

    /// <summary>Records an action in the session log and the list a crash report shows.</summary>
    public static void Note(string action)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} {Anonymize(action)}";
        lock (Gate)
        {
            Recent.Enqueue(line);
            while (RecentLimit < Recent.Count) Recent.Dequeue();
            try
            {
                session?.WriteLine(line);
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException)
            {
                session = null;
            }
        }
    }

    /// <summary>
    /// Writes a crash report for an exception and saves the open work beside it. <paramref name="fatal"/>: the app
    /// ends. When the app ends (fatal, or a failure that repeats), the next run shows the report. Returns the report and whether the caller may go on: false once ten
    /// reports have come within five seconds, which means the same failure is repeating.
    /// </summary>
    public static (CrashReport Report, bool MayContinue) Report(Exception exception, string where, bool fatal = false)
    {
        string stamp = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}";
        bool mayContinue;
        string[] recent;
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            ReportTimes.Add(now);
            ReportTimes.RemoveAll(time => TimeSpan.FromSeconds(5) < now - time);
            mayContinue = !fatal && 10 > ReportTimes.Count;
            recent = [.. Recent];
        }
        string? recoveryPath = null;
        try
        {
            if (Files && Recovery?.Invoke() is { } work)
            {
                Directory.CreateDirectory(Folder);
                recoveryPath = Path.Combine(Folder, $"recovery-{stamp}{work.Extension}");
                File.WriteAllText(recoveryPath, work.Text);
            }
        }
        catch (Exception saveFailure)
        {
            recoveryPath = $"(not saved: {saveFailure.GetType().Name}: {saveFailure.Message})";
        }
        var text = new StringBuilder();
        text.AppendLine($"{AppName} crash report, {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"Build: {Build}");
        text.AppendLine($"Platform: {Platform}");
        text.AppendLine($"Thrown on: {where}");
        text.AppendLine($"Work saved as: {recoveryPath ?? (Files ? "(nothing open)" : "(kept by the browser for the next visit)")}");
        text.AppendLine();
        text.AppendLine(exception.ToString());
        text.AppendLine();
        text.AppendLine($"The last {recent.Length} actions, oldest first:");
        foreach (string line in recent) text.AppendLine(line);
        string? path = null;
        // The app ends after a report that may not continue, so the next run shows it.
        if (Files)
        {
            try
            {
                Directory.CreateDirectory(Folder);
                path = Path.Combine(Folder, $"crash-{stamp}.txt");
                File.WriteAllText(path, Anonymize(text.ToString()));
                if (!mayContinue) File.WriteAllText(Path.Combine(Folder, PendingFile), path);
            }
            catch (Exception writeFailure) when (writeFailure is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                path = null;
            }
        }
        else if (!mayContinue)
        {
            try
            {
                WorkKeeping.Store?.KeepPendingCrash(Anonymize(text.ToString()));
            }
            catch (Exception)
            {
                // The report is still shown now; only the next visit's copy is lost.
            }
        }
        Note($"CRASH on {where}: {exception.GetType().Name}: {exception.Message} (report {path ?? "not written"})");
        var report = new CrashReport(path, Anonymize(text.ToString()));
        try
        {
            Reported?.Invoke(report, mayContinue);
        }
        catch (Exception)
        {
            // A failure while telling the user must not hide the report already written.
        }
        return (report, mayContinue);
    }

    /// <summary>Writes the user's home folder as ~, so a report or log line does not carry the user's name.</summary>
    public static string Anonymize(string text)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return 3 < home.Length ? text.Replace(home, "~", StringComparison.OrdinalIgnoreCase) : text;
    }

    /// <summary>
    /// The address of a new GitHub issue for a report, or for a problem the user reports when <paramref name="report"/>
    /// is null. The issue holds the build, the platform, and as much of the report as fits in an address; the rest of
    /// it is in the report file (or on the clipboard), and the issue asks for it.
    /// </summary>
    public static string IssueUrl(CrashReport? report)
    {
        string title = $"{AppName}: " + (report is null ? "" : FirstExceptionLine(report.Text));
        string intro = "**What were you doing when it happened?**\n\n\n\n" +
            (report is null
                ? $"Build: {Build}\nPlatform: {Platform}\n"
                : $"The report ({AppName} copied the whole report to the clipboard; if it is cut off below, paste it " +
                  "here or attach the file named under it):\n\n");
        string tail = report is null ? "" : $"\n```\n\nReport file: {report.Path ?? "(not saved)"}\n";
        string Url(string body) => $"{IssuesUrl}?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(body)}";
        if (report is null) return Url(intro);
        // Keep as many lines of the report as fit, at whole lines.
        string[] lines = report.Text.Replace("\r", "").Split('\n');
        int count = lines.Length;
        string url = Url(intro + "```\n" + string.Join('\n', lines) + tail);
        while (IssueUrlLimit < url.Length && 1 < count)
        {
            count = count * 3 / 4;
            url = Url(intro + "```\n" + string.Join('\n', lines[..count]) + "\n(cut off here)" + tail);
        }
        return url;
    }

    /// <summary>"InvalidOperationException: the message", from a report's text.</summary>
    private static string FirstExceptionLine(string text)
    {
        var lines = text.Replace("\r", "").Split('\n');
        int blank = Array.IndexOf(lines, "");
        string line = 0 <= blank && blank + 1 < lines.Length ? lines[blank + 1] : "crash";
        line = line.Replace("System.", "");
        return 120 < line.Length ? line[..117] + "..." : line;
    }

    /// <summary>Opens the log folder in the platform's file browser.</summary>
    public static void OpenFolder()
    {
        Directory.CreateDirectory(Folder);
        string program = OperatingSystem.IsWindows() ? "explorer.exe" : OperatingSystem.IsMacOS() ? "open" : "xdg-open";
        Process.Start(new ProcessStartInfo(program, $"\"{Folder}\"") { UseShellExecute = false });
    }

    /// <summary>Deletes the oldest files matching a pattern beyond <see cref="KeptFiles"/>.</summary>
    private static void Prune(string pattern)
    {
        foreach (var old in new DirectoryInfo(Folder).GetFiles(pattern).OrderByDescending(file => file.LastWriteTimeUtc)
                     .Skip(KeptFiles))
        {
            try
            {
                old.Delete();
            }
            catch (IOException)
            {
                // A file in use stays until a later run.
            }
        }
    }
}
