// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
using System.Globalization;
using Avalonia.Threading;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App;

/// <summary>
/// Runs a design at real time on the user-interface thread, about 60 times a second: each tick runs the board for
/// the time that passed, in 1 ms slices, for at most <see cref="BudgetMilliseconds"/> of the tick, so the window stays
/// responsive when the simulation can't keep up. The same loop serves the desktop and the browser, which has one
/// thread.
/// </summary>
public sealed class SimulationRunner
{
    /// <summary>How long after a debugger's packet a halted design keeps answering within a tick, in milliseconds. A
    /// debugger steps a source line one instruction at a time, with about three packets for each; answering once a
    /// tick would take 50 ms an instruction.</summary>
    private const double DebuggerActiveMilliseconds = 50;

    private readonly RunLoop timer;
    private readonly Stopwatch wall = new();
    private double owedMilliseconds;
    private double simulatedMilliseconds;
    private readonly SpeedMeter speed = new();
    private double lastWall;
    private double lastDebugged = double.NegativeInfinity;

    public CircuitSimulation Simulation { get; }

    /// <summary>Raised after each turn, or less often while the design is behind real time, for the views to redraw.</summary>
    public event Action? Ticked;

    /// <summary>Called at the start of each tick, before the design runs, and again while a debugger is stepping: the
    /// GDB servers handle their debuggers' packets here, on the thread that runs the design. Returns true when there
    /// were any.</summary>
    public Func<bool>? PollDebuggers { get; set; }

    /// <summary>The simulated time, and the speed while the design cannot keep up, for the status line.</summary>
    public string TimeText => speed.Text(simulatedMilliseconds / 1000);

    private double simulatingMilliseconds, drawingMilliseconds;

    /// <summary>
    /// Where the run's time went, to tell a slow processor from a slow window: the simulated time against the clock, the shares
    /// of the clock's time spent simulating and updating the views, the rest (the window's own drawing, input, and waiting),
    /// and how long a simulated second took to compute.
    /// </summary>
    public string Performance
    {
        get
        {
            double clock = wall.Elapsed.TotalMilliseconds;
            if (1000 > clock || 0 == simulatedMilliseconds)
            {
                return "The run was too short to measure.";
            }
            double simulating = 100 * simulatingMilliseconds / clock, updating = 100 * drawingMilliseconds / clock;
            return string.Create(CultureInfo.InvariantCulture,
                $"{simulatedMilliseconds / 1000:0} s simulated in {clock / 1000:0} s ({100 * simulatedMilliseconds / clock:0} % of real time). " +
                $"Simulating took {simulating:0} % of the time, updating the views {updating:0} %, and the rest {Math.Max(0, 100 - simulating - updating):0} %. " +
                $"A simulated second takes {simulatingMilliseconds / simulatedMilliseconds:0.00} s to compute.");
        }
    }

    /// <summary>The simulated time since the board was powered on.</summary>
    public double SimulatedMilliseconds => simulatedMilliseconds;

    public bool Running => timer.IsEnabled;

    public SimulationRunner(CircuitSimulation simulation)
    {
        Simulation = simulation;
        timer = new RunLoop(() =>
        {
            try
            {
                return Tick();
            }
            catch (Exception exception)
            {
                // A failure in the simulation would repeat on every tick: stop, report it once, and leave the design
                // as it is.
                timer.Stop();
                CrashLog.Report(exception, $"the simulation at {simulatedMilliseconds} ms of simulated time");
                Failed?.Invoke(exception);
                return false;
            }
        }, () =>
        {
            var drawing = Stopwatch.StartNew();
            Ticked?.Invoke();
            drawingMilliseconds += drawing.Elapsed.TotalMilliseconds;
        });
    }

    /// <summary>Raised when the simulation throws and stops; a crash report has been written.</summary>
    public event Action<Exception>? Failed;

    public void Start()
    {
        wall.Restart();
        lastWall = 0;
        lastDebugged = double.NegativeInfinity;
        speed.Restart(0, simulatedMilliseconds / 1000);
        owedMilliseconds = 0;
        timer.Start();
    }

    public void Stop()
    {
        timer.Stop();
        wall.Stop();
    }

    /// <summary>Runs <paramref name="milliseconds"/> of simulated time at once and updates the views, as tests do.</summary>
    public void Advance(double milliseconds)
    {
        for (double done = 0; milliseconds > done; ++done)
        {
            Simulation.RunMilliseconds(1);
            simulatedMilliseconds += 1;
        }
        Ticked?.Invoke();
    }

    private bool Poll()
    {
        if (true != PollDebuggers?.Invoke())
        {
            return false;
        }
        lastDebugged = wall.Elapsed.TotalMilliseconds;
        return true;
    }

    /// <summary>Runs the design for a turn of the window's loop; returns whether it is behind real time.</summary>
    private bool Tick()
    {
        Poll();
        double now = wall.Elapsed.TotalMilliseconds;
        owedMilliseconds = Math.Min(owedMilliseconds + now - lastWall, RunLoop.LongestCatchUpMilliseconds);
        lastWall = now;
        if (Simulation.Halted)
        {
            owedMilliseconds = 0; // a debugger holds a microcontroller halted: the design waits
        }
        var budget = Stopwatch.StartNew();
        while (RunLoop.BudgetMilliseconds > budget.Elapsed.TotalMilliseconds)
        {
            if (Simulation.Halted)
            {
                owedMilliseconds = 0;
                if (DebuggerActiveMilliseconds < wall.Elapsed.TotalMilliseconds - lastDebugged)
                {
                    break;
                }
                if (!Poll())
                {
                    Thread.Sleep(1);
                }
                else if (!Simulation.Halted)
                {
                    owedMilliseconds = 1; // a step or a continue: it starts now
                }
                continue;
            }
            if (1 > owedMilliseconds)
            {
                break;
            }
            Simulation.RunMilliseconds(1);
            simulatedMilliseconds += 1;
            owedMilliseconds -= 1;
        }
        simulatingMilliseconds += budget.Elapsed.TotalMilliseconds;
        if (speed.Sample(now, simulatedMilliseconds / 1000) && Simulation.Halted)
        {
            speed.Restart(now, simulatedMilliseconds / 1000);
        }
        return 1 <= owedMilliseconds;
    }
}
