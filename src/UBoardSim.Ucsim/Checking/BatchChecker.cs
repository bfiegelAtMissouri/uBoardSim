// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.IO.Compression;
using System.Text;

namespace UBoardSim.Ucsim.Checking;

/// <summary>One program to check: its file name (as downloaded) and its bytes.</summary>
public sealed record Submission(string FileName, byte[] Bytes);

/// <summary>One checked program, with the submitter name taken from its file name.</summary>
public sealed record CheckedSubmission(Submission Submission, ExerciseReport Report, string SubmitterName);

/// <summary>Checks many programs against one exercise, and writes a pass/fail table and the reports.</summary>
public static class BatchChecker
{
    /// <summary>Reads a program as UTF-8, or as Latin-1 when it is not valid UTF-8 (files saved by older Windows editors).</summary>
    public static string DecodeSource(byte[] bytes)
    {
        try { return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿'); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    /// <summary>The assembly files (.asm, .S, and .s) in a .zip (such as a download of all submissions from a learning management system), sorted by name.</summary>
    public static List<Submission> ReadZip(Stream zipStream)
    {
        var result = new List<Submission>();
        using var zip = new ZipArchive(zipStream, ZipArchiveMode.Read);
        foreach (var entry in zip.Entries.Where(e => Path.GetExtension(e.FullName).ToLowerInvariant() is ".asm" or ".s"))
        {
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            result.Add(new Submission(entry.FullName, ms.ToArray()));
        }
        result.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>
    /// The submitter's name from a downloaded file name. Some learning management systems name downloads
    /// "lastfirst_[LATE_]userid_submissionid_original.asm"; this is the part before the first '_' (empty when there is none).
    /// </summary>
    public static string SubmitterName(string fileName)
    {
        string name = Path.GetFileName(fileName);
        int underscore = name.IndexOf('_');
        return 0 < underscore ? name[..underscore] : "";
    }

    /// <summary>The test cases with expected values that the reference solution fails; empty when it passes them all.
    /// <paramref name="newProcessor"/> makes the processor (the 68HC11 when null), as for <see cref="ExerciseChecker"/>.</summary>
    public static List<CaseResult> ReferenceProblems(ExerciseSpec spec, string reference, int seed, Func<Processors.IProcessor>? newProcessor = null) =>
        new ExerciseChecker(spec, reference, seed, newProcessor).Check(reference, "reference").Cases.Where(c => !c.Passed).ToList();

    /// <summary>
    /// Checks every program. The same seed gives every program the same random values. Progress reports the
    /// number checked so far. The method yields between programs so a user interface stays responsive (also in the
    /// browser, which has one thread).
    /// </summary>
    public static async Task<List<CheckedSubmission>> CheckAsync(ExerciseSpec spec, IReadOnlyList<Submission> submissions, string? reference,
        int seed = 1, IProgress<int>? progress = null, CancellationToken cancel = default, Func<Processors.IProcessor>? newProcessor = null)
    {
        var done = new List<CheckedSubmission>();
        foreach (var sub in submissions)
        {
            cancel.ThrowIfCancellationRequested();
            var report = await Task.Run(() => new ExerciseChecker(spec, reference, seed, newProcessor).Check(DecodeSource(sub.Bytes), sub.FileName), cancel);
            done.Add(new CheckedSubmission(sub, report, SubmitterName(sub.FileName)));
            progress?.Report(done.Count);
            await Task.Yield();
        }
        return done;
    }

    /// <summary>A table with one row per program and one pass/fail column per check.</summary>
    public static string Csv(IReadOnlyList<CheckedSubmission> results)
    {
        var sb = new StringBuilder();
        var checkIds = results.SelectMany(g => g.Report.Checks.Select(c => c.Id)).Distinct().ToList();
        sb.AppendLine(string.Join(",", new[] { "file", "submitter", "header_name", "header_id", "assembled", "cases_passed", "cases_run", "checks_failed" }
            .Concat(checkIds)));
        foreach (var g in results)
        {
            var r = g.Report;
            var row = new List<string>
            {
                r.FileName, g.SubmitterName, r.AuthorName ?? "", r.AuthorId ?? "", r.Assembled ? "yes" : "no",
                r.CasesPassed.ToString(), r.Cases.Count.ToString(), r.Failed.Count().ToString(),
            };
            foreach (var id in checkIds)
            {
                var c = r.Checks.FirstOrDefault(x => x.Id == id);
                row.Add(null == c ? "" : c.Status switch { CheckStatus.Pass => "pass", CheckStatus.Fail => "FAIL", _ => "not checked" });
            }
            sb.AppendLine(string.Join(",", row.Select(Field)));
        }
        return sb.ToString();

        static string Field(string v) => 0 <= v.IndexOfAny([',', '"', '\n']) ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
    }

    /// <summary>A .zip with results.csv and one text report per program.</summary>
    public static byte[] ReportsZip(ExerciseSpec spec, IReadOnlyList<CheckedSubmission> results)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "results.csv", Csv(results));
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var g in results)
            {
                string stem = Path.GetFileNameWithoutExtension(Path.GetFileName(g.Report.FileName));
                string name = stem + ".txt";
                for (int n = 2; !used.Add(name); ++n) name = $"{stem}-{n}.txt";
                Write(zip, "reports/" + name, ExerciseChecker.Format(g.Report, spec));
            }
        }
        return ms.ToArray();

        static void Write(ZipArchive zip, string name, string text)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false));
            w.Write(text);
        }
    }
}
