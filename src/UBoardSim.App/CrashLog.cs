// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace UBoardSim.App;

/// <summary>
/// The session log and crash reports. Each run writes a session log (its recent actions and the framework's warnings)
/// to <see cref="Folder"/>; an exception that nothing caught writes a crash report there with the exception, the
/// last <see cref="RecentLimit"/> actions, and the version and platform, and saves the open design beside it as a
/// recovery file. The folder keeps the newest <see cref="KeptFiles"/> files of each kind.
/// </summary>
public static class CrashLog
{
    /// <summary>How many recent actions a crash report lists.</summary>
    public const int RecentLimit = 300;

    /// <summary>How many session logs, crash reports, and recovery files the folder keeps, each kind.</summary>
    public const int KeptFiles = 20;

    private static readonly object Gate = new();
    private static readonly Queue<string> Recent = new();
    private static readonly List<DateTime> ReportTimes = [];
    private static StreamWriter? session;

    /// <summary>The folder for logs: uBoardSim/logs in the user's local application data.</summary>
    public static string Folder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "uBoardSim", "logs");

    /// <summary>The session log's path, once <see cref="Start"/> has run.</summary>
    public static string? SessionPath { get; private set; }

    /// <summary>Gives the open design as JSON, for the recovery file; set by the main view.</summary>
    public static Func<string?>? DesignJson { get; set; }

    /// <summary>Raised after a crash report is written, with its path and the exception.</summary>
    public static event Action<string, Exception>? Reported;

    /// <summary>The version the app reports.</summary>
    public static string Version => Assembly.GetExecutingAssembly()
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    /// <summary>Opens the session log and catches exceptions that no code catches, on any thread.</summary>
    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            Prune("session-*.log");
            Prune("crash-*.txt");
            Prune("recovery-*.ubsim");
            SessionPath = Path.Combine(Folder, $"session-{DateTime.Now:yyyyMMdd-HHmmss}.log");
            session = new StreamWriter(SessionPath, false, Encoding.UTF8) { AutoFlush = true };
            session.WriteLine($"uBoardSim {Version} on {RuntimeInformation.OSDescription} " +
                $"({RuntimeInformation.ProcessArchitecture}), .NET {Environment.Version}");
            // The framework logs its warnings to Trace (LogToTrace); they go to the session log too.
            Trace.Listeners.Add(new TextWriterTraceListener(session));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            session = null;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception exception) Report(exception, "a background thread (the app ends)");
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
        string line = $"{DateTime.Now:HH:mm:ss.fff} {action}";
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
    /// Writes a crash report for an exception and saves the design beside it. Returns the report's path, or null
    /// when it could not be written. Returns whether the caller may go on: false once ten reports have come within
    /// five seconds, which means the same failure is repeating.
    /// </summary>
    public static (string? Path, bool MayContinue) Report(Exception exception, string where)
    {
        string stamp = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}";
        bool mayContinue;
        string[] recent;
        lock (Gate)
        {
            var now = DateTime.UtcNow;
            ReportTimes.Add(now);
            ReportTimes.RemoveAll(time => TimeSpan.FromSeconds(5) < now - time);
            mayContinue = 10 > ReportTimes.Count;
            recent = [.. Recent];
        }
        string? recoveryPath = null;
        try
        {
            if (DesignJson?.Invoke() is { } json)
            {
                recoveryPath = Path.Combine(Folder, $"recovery-{stamp}.ubsim");
                File.WriteAllText(recoveryPath, json);
            }
        }
        catch (Exception saveFailure)
        {
            recoveryPath = $"(not saved: {saveFailure.GetType().Name}: {saveFailure.Message})";
        }
        var text = new StringBuilder();
        text.AppendLine($"uBoardSim {Version} crash report, {DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}");
        text.AppendLine($"Platform: {RuntimeInformation.OSDescription} ({RuntimeInformation.ProcessArchitecture}), " +
            $".NET {Environment.Version}");
        text.AppendLine($"Thrown on: {where}");
        text.AppendLine($"Design saved as: {recoveryPath ?? "(no design open)"}");
        text.AppendLine();
        text.AppendLine(exception.ToString());
        text.AppendLine();
        text.AppendLine($"The last {recent.Length} actions, oldest first:");
        foreach (string line in recent) text.AppendLine(line);
        string? path = null;
        try
        {
            Directory.CreateDirectory(Folder);
            path = Path.Combine(Folder, $"crash-{stamp}.txt");
            File.WriteAllText(path, text.ToString());
        }
        catch (Exception exception2) when (exception2 is IOException or UnauthorizedAccessException)
        {
            path = null;
        }
        Note($"CRASH on {where}: {exception.GetType().Name}: {exception.Message} (report {path ?? "not written"})");
        if (null != path)
        {
            try
            {
                Reported?.Invoke(path, exception);
            }
            catch (Exception)
            {
                // A failure while telling the user must not hide the report already written.
            }
        }
        return (path, mayContinue);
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
