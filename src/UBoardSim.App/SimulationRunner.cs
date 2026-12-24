// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Diagnostics;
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
    private double measuredSince;
    private double simulatedSince;
    private double lastWall;
    private double lastDebugged = double.NegativeInfinity;

    public CircuitSimulation Simulation { get; }

    /// <summary>Raised after each turn, or less often while the design is behind real time, for the views to redraw.</summary>
    public event Action? Ticked;

    /// <summary>Called at the start of each tick, before the design runs, and again while a debugger is stepping: the
    /// GDB servers handle their debuggers' packets here, on the thread that runs the design. Returns true when there
    /// were any.</summary>
    public Func<bool>? PollDebuggers { get; set; }

    /// <summary>Simulated time over real time, measured over about the last second (1 is real time).</summary>
    public double Speed { get; private set; } = 1;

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
        }, () => Ticked?.Invoke());
    }

    /// <summary>Raised when the simulation throws and stops; a crash report has been written.</summary>
    public event Action<Exception>? Failed;

    public void Start()
    {
        wall.Restart();
        lastWall = 0;
        lastDebugged = double.NegativeInfinity;
        measuredSince = 0;
        simulatedSince = simulatedMilliseconds;
        owedMilliseconds = 0;
        timer.Start();
    }

    public void Stop() => timer.Stop();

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
        if (1000 <= now - measuredSince)
        {
            Speed = (simulatedMilliseconds - simulatedSince) / (now - measuredSince);
            measuredSince = now;
            simulatedSince = simulatedMilliseconds;
        }
        return 1 <= owedMilliseconds;
    }
}
