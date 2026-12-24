// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using Avalonia.Threading;

namespace UBoardSim.App;

/// <summary>
/// Runs a simulation in turns on the user-interface thread. A simulation that keeps up runs once a tick of a timer. One that is
/// behind real time runs its next turn as soon as the window has handled its input and drawn: a timer's ticks can come twice as
/// far apart as asked (Windows counts them in steps of about 16 ms), and the time between turns would be lost.
/// </summary>
public sealed class RunLoop
{
    /// <summary>How long a turn may take before the window handles its input, in milliseconds.</summary>
    public const double BudgetMilliseconds = 12;

    public const double BehindDrawMilliseconds = 33;

    /// <summary>How far behind real time a simulation can fall and still catch up, in milliseconds: a program's slow moments are
    /// made up in its waits.</summary>
    public const double LongestCatchUpMilliseconds = 1000;

    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    readonly Func<bool> run;
    readonly Action draw;
    readonly Stopwatch sinceDrawn = new();
    bool turnPosted;

    /// <param name="run">Runs a turn; returns whether the simulation is still behind.</param>
    /// <param name="draw">Shows the simulation's state: after each turn of one that keeps up, and
    /// <see cref="BehindDrawMilliseconds"/> apart at least for one that is behind, whose time is better spent running.</param>
    public RunLoop(Func<bool> run, Action draw)
    {
        (this.run, this.draw) = (run, draw);
        timer.Tick += (_, _) =>
        {
            if (!turnPosted) Turn();
        };
    }

    public bool IsEnabled => timer.IsEnabled;

    public void Start()
    {
        sinceDrawn.Restart();
        timer.Start();
    }

    public void Stop() => timer.Stop();

    void Turn()
    {
        if (!timer.IsEnabled) return;
        bool behind = run();
        if (!behind || BehindDrawMilliseconds <= sinceDrawn.Elapsed.TotalMilliseconds)
        {
            sinceDrawn.Restart();
            draw();
        }
        // A browser draws the page only between the program's turns, which its own timer keeps apart.
        if (!behind || !timer.IsEnabled || OperatingSystem.IsBrowser()) return;
        turnPosted = true;
        // Posted from another thread, so that running all the jobs that wait (Dispatcher.RunJobs) comes to an end between turns.
        ThreadPool.QueueUserWorkItem(_ => Dispatcher.UIThread.Post(() =>
        {
            turnPosted = false;
            Turn();
        }, DispatcherPriority.Background));
    }
}
