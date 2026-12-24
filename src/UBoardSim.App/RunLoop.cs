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

    /// <summary>How many more turns the simulations may take, or null for no limit. Tests that run all the jobs that wait
    /// (Dispatcher.RunJobs) set it: a simulation that cannot keep up always has its next turn waiting, and the jobs would never come
    /// to an end.</summary>
    public static int? TurnsLeft { get; set; }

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
        if (!timer.IsEnabled || TurnsLeft is <= 0) return;
        --TurnsLeft;
        bool behind = run();
        if (!behind || BehindDrawMilliseconds <= sinceDrawn.Elapsed.TotalMilliseconds)
        {
            sinceDrawn.Restart();
            draw();
        }
        // A browser draws the page only between the program's turns, which its own timer keeps apart.
        if (!behind || !timer.IsEnabled || OperatingSystem.IsBrowser()) return;
        turnPosted = true;
        // Posted from another thread, after this turn's job has ended. That thread must not ask for Dispatcher.UIThread itself: in a
        // test, whose window may be gone by then, it would become the user-interface thread.
        var dispatcher = Dispatcher.UIThread;
        ThreadPool.QueueUserWorkItem(_ => dispatcher.Post(() =>
        {
            turnPosted = false;
            Turn();
        }, DispatcherPriority.Background));
    }
}
