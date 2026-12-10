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
    public const double BudgetMilliseconds = 12;

    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch wall = new();
    private double owedMilliseconds;
    private double simulatedMilliseconds;
    private double measuredSince;
    private double simulatedSince;
    private double lastWall;

    public CircuitSimulation Simulation { get; }

    /// <summary>Raised after each tick, for the views to redraw.</summary>
    public event Action? Ticked;

    /// <summary>Raised at the start of each tick, before the design runs: the GDB servers handle their debuggers'
    /// packets here, on the thread that runs the design.</summary>
    public event Action? Polling;

    /// <summary>Simulated time over real time, measured over about the last second (1 is real time).</summary>
    public double Speed { get; private set; } = 1;

    /// <summary>The simulated time since the board was powered on.</summary>
    public double SimulatedMilliseconds => simulatedMilliseconds;

    public bool Running => timer.IsEnabled;

    public SimulationRunner(CircuitSimulation simulation)
    {
        Simulation = simulation;
        timer.Tick += (_, _) =>
        {
            try
            {
                Tick();
            }
            catch (Exception exception)
            {
                // A failure in the simulation would repeat on every tick: stop, report it once, and leave the design
                // as it is.
                timer.Stop();
                CrashLog.Report(exception, $"the simulation at {simulatedMilliseconds} ms of simulated time");
                Failed?.Invoke(exception);
            }
        };
    }

    /// <summary>Raised when the simulation throws and stops; a crash report has been written.</summary>
    public event Action<Exception>? Failed;

    public void Start()
    {
        wall.Restart();
        lastWall = 0;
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

    private void Tick()
    {
        Polling?.Invoke();
        double now = wall.Elapsed.TotalMilliseconds;
        owedMilliseconds = Math.Min(owedMilliseconds + now - lastWall, 50);
        lastWall = now;
        if (Simulation.Halted)
        {
            owedMilliseconds = 0; // a debugger holds a microcontroller halted: the design waits
        }
        var budget = Stopwatch.StartNew();
        while (1 <= owedMilliseconds && BudgetMilliseconds > budget.Elapsed.TotalMilliseconds)
        {
            if (Simulation.Halted)
            {
                owedMilliseconds = 0;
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
        Ticked?.Invoke();
    }
}
