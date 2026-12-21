// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using UBoardSim.Ucsim.Checking;

namespace UBoardSim.Ucsim.App.ViewModels;

/// <summary>One checked program in the results list.</summary>
public sealed record BatchRowViewModel(CheckedSubmission Result, string Submitter, string Checks, string Cases, string Failed);

/// <summary>
/// "Check many programs" on the Check Exercise tab: checks a .zip of programs or several .asm files against the
/// selected exercise and shows which checks each program passes. An optional reference solution supplies the expected
/// outputs for cases without expected values (random cases).
/// </summary>
public sealed partial class BatchCheckViewModel : ObservableObject
{
    private const string NoReference = "No reference solution (cases without expected values are skipped).";

    private readonly ExerciseCheckViewModel exerciseCheck;
    private readonly List<Submission> submissions = new();
    private string? reference;
    private List<CheckedSubmission> results = new();
    private ExerciseSpec? checkedExercise;
    private CancellationTokenSource? cancel;

    public BatchCheckViewModel(ExerciseCheckViewModel exerciseCheck)
    {
        this.exerciseCheck = exerciseCheck;
        exerciseCheck.ExerciseChanged += () => { CheckAllCommand.NotifyCanExecuteChanged(); UpdateExerciseText(); };
        UpdateExerciseText();
    }

    [ObservableProperty] private string exerciseText = "";
    [ObservableProperty] private string submissionsText = "No programs open.";
    [ObservableProperty] private string referenceText = NoReference;
    [ObservableProperty] private string statusText = "";
    [ObservableProperty] private string reportText = "";
    [ObservableProperty] [NotifyCanExecuteChangedFor(nameof(CheckAllCommand))] private bool isChecking;
    [ObservableProperty] private BatchRowViewModel? selectedRow;
    [ObservableProperty] private bool hasResults;
    [ObservableProperty] private int seed = 1;

    public ObservableCollection<BatchRowViewModel> Rows { get; } = new();

    public string CheckButtonText => IsChecking ? "Stop" : "Check all";

    partial void OnIsCheckingChanged(bool value) => OnPropertyChanged(nameof(CheckButtonText));

    partial void OnSelectedRowChanged(BatchRowViewModel? value) =>
        ReportText = null == value || null == checkedExercise ? "" : ExerciseChecker.Format(value.Result.Report, checkedExercise);

    private void UpdateExerciseText() =>
        ExerciseText = exerciseCheck.SelectedExercise is { } exercise ? $"Exercise: {exercise.Title}" : "Choose an exercise above.";

    /// <summary>Uses these programs: .zip files (every .asm file inside) and .asm files.</summary>
    public void SetSubmissions(IEnumerable<(string Name, byte[] Bytes)> files)
    {
        submissions.Clear();
        var problems = new List<string>();
        foreach (var (name, bytes) in files)
        {
            if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                try { submissions.AddRange(BatchChecker.ReadZip(new MemoryStream(bytes))); }
                catch (InvalidDataException) { problems.Add($"{name} is not a readable .zip"); }
            }
            else submissions.Add(new Submission(name, bytes));
        }
        submissions.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
        SubmissionsText = $"{submissions.Count} program(s)" + (0 < problems.Count ? "; " + string.Join("; ", problems) : "");
        CheckAllCommand.NotifyCanExecuteChanged();
    }

    public void SetReference(string text, string name)
    {
        reference = text;
        ReferenceText = $"Reference: {name}";
        if (exerciseCheck.SelectedExercise is { } exercise)
        {
            var problems = BatchChecker.ReferenceProblems(exercise, text, Seed, exerciseCheck.NewProcessor);
            if (0 < problems.Count)
                ReferenceText += $" (it fails {problems.Count} case(s) of this exercise: " +
                                 string.Join("; ", problems.Take(3).Select(p => $"{p.Name}: {p.Detail}")) + ")";
        }
    }

    [RelayCommand]
    private void ClearReference()
    {
        reference = null;
        ReferenceText = NoReference;
    }

    private bool CanCheckAll() => IsChecking || (0 < submissions.Count && null != exerciseCheck.SelectedExercise);

    [RelayCommand(CanExecute = nameof(CanCheckAll))]
    private async Task CheckAll()
    {
        if (IsChecking)
        {
            cancel?.Cancel();
            return;
        }
        var exercise = exerciseCheck.SelectedExercise!;
        IsChecking = true;
        cancel = new CancellationTokenSource();
        Rows.Clear();
        HasResults = false;
        ReportText = "";
        int total = submissions.Count;
        var progress = new Progress<int>(n => StatusText = $"Checked {n} of {total}...");
        try
        {
            results = await BatchChecker.CheckAsync(exercise, submissions.ToList(), reference, Seed, progress, cancel.Token, exerciseCheck.NewProcessor);
            checkedExercise = exercise;
            foreach (var g in results)
            {
                var r = g.Report;
                string submitter = 0 < g.SubmitterName.Length ? g.SubmitterName : Path.GetFileName(r.FileName);
                if (null != r.AuthorName) submitter += $" ({r.AuthorName})";
                Rows.Add(new BatchRowViewModel(g, submitter, $"{r.Checks.Count(c => CheckStatus.Pass == c.Status)}/{r.Checks.Count}",
                    $"{r.CasesPassed}/{r.Cases.Count}", string.Join(", ", r.Failed.Select(c => c.Id))));
            }
            HasResults = 0 < Rows.Count;
            StatusText = $"Checked {results.Count} program(s) against {exercise.Title}" +
                         (null == reference && exercise.Cases.Any(c => 0 == c.Expect.Count) ? "; cases without expected values were skipped (no reference)." : ".");
            SelectedRow = Rows.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            StatusText = "Stopped.";
        }
        finally
        {
            IsChecking = false;
        }
    }

    /// <summary>The pass/fail table for the last run, or null.</summary>
    public string? ResultsCsv => null == checkedExercise ? null : BatchChecker.Csv(results);

    /// <summary>A .zip with results.csv and every report, or null.</summary>
    public byte[]? ReportsZip => null == checkedExercise ? null : BatchChecker.ReportsZip(checkedExercise, results);

    public string ReportsZipName => $"{checkedExercise?.Id ?? "exercise"}-check-results.zip";
}
