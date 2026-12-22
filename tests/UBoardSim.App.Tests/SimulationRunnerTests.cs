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
            Ticks(5);
            Assert.InRange(steps, 5 * ticks, int.MaxValue);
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
}
