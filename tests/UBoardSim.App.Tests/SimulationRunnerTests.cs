// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Threading;
using UBoardSim.App;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Tests;

/// <summary>The loop that runs a design in the window.</summary>
public class SimulationRunnerTests
{
    [Fact(DisplayName = "Runner: a debugger that steps again after each stop makes many steps in a tick, and a halted design stands still")]
    public void DebuggerSteps() => Gui.Run(_ =>
    {
        string program = Path.GetTempFileName();
        SimulationRunner? runner = null;
        try
        {
            File.WriteAllText(program, ":02000000FFCF30\n:00000001FF\n"); // RJMP to itself
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 0, Program = program });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin());
            simulation.PowerOn();
            var stub = simulation.DebugStubs()[0].Stub;
            stub.Attach();
            Assert.True(simulation.Halted);
            int steps = 0, ticks = 0;
            bool stepping = true, waiting = false;
            runner = new SimulationRunner(simulation);
            RunLoop.TurnsLeft = null;
            int until = 0;
            DispatcherFrame? frame = null;
            runner.Ticked += () =>
            {
                if (until <= ++ticks && null != frame)
                {
                    frame.Continue = false;
                }
            };
            runner.PollDebuggers = () =>
            {
                if (!stepping || (waiting && null == stub.TakeStopReply()))
                {
                    return false;
                }
                Assert.Null(stub.Handle("s"));
                waiting = true;
                ++steps;
                return true;
            };
            runner.Start();
            // A computer busy with other work can slow some ticks to a step or none; a runner that takes one step a tick never passes.
            bool many = false;
            for (int attempt = 0; 20 > attempt && !many; ++attempt)
            {
                int stepsBefore = steps, ticksBefore = ticks;
                Ticks(5);
                many = 5 * (ticks - ticksBefore) <= steps - stepsBefore;
            }
            Assert.True(many, $"{steps} steps in {ticks} ticks");
            stepping = false;
            Ticks(2);
            Assert.True(simulation.Halted);
            double time = runner.SimulatedMilliseconds;
            Ticks(5);
            Assert.Equal(time, runner.SimulatedMilliseconds);

            void Ticks(int count)
            {
                until = ticks + count;
                frame = new DispatcherFrame();
                Dispatcher.UIThread.PushFrame(frame);
            }
        }
        finally
        {
            runner?.Stop();
            File.Delete(program);
        }
    });

    [Fact(DisplayName = "Runner: running the jobs that wait comes to an end while a simulation cannot keep up")]
    public void JobsEnd() => Gui.Run(window =>
    {
        const int Most = 100;
        int turns = 0;
        var loop = new RunLoop(() =>
        {
            for (var turn = System.Diagnostics.Stopwatch.StartNew(); RunLoop.BehindDrawMilliseconds > turn.Elapsed.TotalMilliseconds;) { }
            return Most > ++turns;
        }, () =>
        {
            window.View.Board.InvalidateVisual();
            // Drawing that takes longer than posting the next turn from another thread.
            Dispatcher.UIThread.Post(() => Thread.Sleep(5), DispatcherPriority.Render);
        });
        loop.Start();
        Thread.Sleep(20);
        Dispatcher.UIThread.Post(() => { }); // the timers are looked at when a job runs
        Gui.Settle();
        loop.Stop();
        Assert.InRange(turns, 1, Gui.SettleTurns);
    });

    [Fact(DisplayName = "Runner: a simulation that is behind real time runs nearly all the time, draws less often, and leaves the window its input")]
    public void BehindRealTime() => Gui.Run(_ =>
    {
        const double Milliseconds = 300, Turn = 5;
        RunLoop.TurnsLeft = null;
        // A computer busy with other work can take the time between turns; a loop that waits for its timer never passes.
        double share = 0, longestWait = 0;
        for (int attempt = 0; 10 > attempt && (0.6 > share || 100 < longestWait); ++attempt)
        {
            var wall = System.Diagnostics.Stopwatch.StartNew();
            double ran = 0;
            longestWait = 0;
            int draws = 0;
            var frame = new DispatcherFrame();
            var loop = new RunLoop(() =>
            {
                double from = wall.Elapsed.TotalMilliseconds;
                while (Turn > wall.Elapsed.TotalMilliseconds - from) { }
                ran += wall.Elapsed.TotalMilliseconds - from;
                // Input that arrives during a turn comes before the next.
                double sent = wall.Elapsed.TotalMilliseconds;
                Dispatcher.UIThread.Post(() => longestWait = Math.Max(longestWait, wall.Elapsed.TotalMilliseconds - sent), DispatcherPriority.Input);
                frame.Continue = Milliseconds > from;
                return true;
            }, () => ++draws);
            loop.Start();
            Dispatcher.UIThread.PushFrame(frame);
            loop.Stop();
            double total = wall.Elapsed.TotalMilliseconds;
            share = ran / total;
            Assert.InRange(draws, 1, total / RunLoop.BehindDrawMilliseconds + 1);
        }
        Assert.InRange(share, 0.6, 1); // 0.31 with a turn at each tick of the timer
        Assert.InRange(longestWait, 0, 100);
    });
}
