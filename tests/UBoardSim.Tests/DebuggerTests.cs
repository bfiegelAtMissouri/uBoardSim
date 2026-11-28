// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Assembler;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Debugging;

namespace UBoardSim.Tests;

public class DebuggerTests
{
    // Main loop at 0x0000: counts r20 up through a subroutine, then waits in a loop with a BREAK on each pass.
    private const string Program = """
              ldi r16, 0x08       ; 0x00: SP = 0x08FF
              out 0x3E, r16
              ldi r16, 0xFF       ; 0x04
              out 0x3D, r16
              clr r20             ; 0x08
        loop:
              rcall increment     ; 0x0a
              sts 0x0100, r20     ; 0x0c: two words
              cpi r20, 3          ; 0x10
              brne loop           ; 0x12
              break               ; 0x14
              rjmp .-4            ; 0x16: back to the BREAK
        increment:
              inc r20             ; 0x18
              rcall nested        ; 0x1a
              ret                 ; 0x1c
        nested:
              nop                 ; 0x1e
              ret                 ; 0x20
        """;

    /// <summary>A cycle limit far above what any test needs, so a failing test stops instead of running forever.</summary>
    private const long Limit = 1_000_000;

    private static (ArduinoUno Uno, AvrDebugger Debugger) Create()
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble(Program);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        return (uno, new AvrDebugger(uno.Cpu, uno.Step));
    }

    [Fact(DisplayName = "Debugger: Run stops before the instruction at a breakpoint, and continues from it")]
    public void Breakpoint()
    {
        var (uno, debugger) = Create();
        debugger.AddBreakpoint(0x10);
        Assert.Equal(new StopInfo(StopReason.Breakpoint, 0x10), debugger.Run(Limit));
        Assert.Equal(1, uno.Cpu.Data[20]);
        Assert.Equal(new StopInfo(StopReason.Breakpoint, 0x10), debugger.Run(Limit));
        Assert.Equal(2, uno.Cpu.Data[20]);
        Assert.Equal("cpi\tr20, 0x03\t; 3", debugger.NextInstruction.Text);
    }

    [Fact(DisplayName = "Debugger: Run stops at a BREAK instruction, and the BREAK runs as NOP when continuing")]
    public void BreakInstruction()
    {
        var (uno, debugger) = Create();
        Assert.Equal(new StopInfo(StopReason.BreakInstruction, 0x14), debugger.Run(Limit));
        Assert.Equal(3, uno.Cpu.Data[20]);
        Assert.Equal(new StopInfo(StopReason.BreakInstruction, 0x14), debugger.Run(Limit));
    }

    [Fact(DisplayName = "Debugger: StepInstruction goes into a call, StepOver runs it, and StepOut returns from it")]
    public void Stepping()
    {
        var (uno, debugger) = Create();
        debugger.AddBreakpoint(0x0A);
        debugger.Run(Limit);

        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x18), debugger.StepInstruction()); // into increment
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x1A), debugger.StepInstruction());
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x1C), debugger.StepOver(Limit)); // over rcall nested
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x0C), debugger.StepOver(Limit)); // ret is a single step

        Assert.Equal(new StopInfo(StopReason.Breakpoint, 0x0A), debugger.Run(Limit));
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x0C), debugger.StepOver(Limit)); // over rcall increment
        Assert.Equal(2, uno.Cpu.Data[20]);

        debugger.Run(Limit); // to the breakpoint at 0x0a
        debugger.StepInstruction(); // into increment
        debugger.StepInstruction(); // inc
        debugger.StepInstruction(); // into nested
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x1C), debugger.StepOut(Limit)); // back in increment
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x0C), debugger.StepOut(Limit)); // back in the main loop
    }

    [Fact(DisplayName = "Debugger: StepOut runs through the calls the routine makes")]
    public void StepOutThroughCalls()
    {
        var (_, debugger) = Create();
        debugger.AddBreakpoint(0x1A); // in increment, before rcall nested
        debugger.Run(Limit);
        debugger.ClearBreakpoints();
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x0C), debugger.StepOut(Limit));
    }

    [Fact(DisplayName = "Debugger: StepOver a recursive call returns to the same stack depth")]
    public void StepOverRecursion()
    {
        var uno = new ArduinoUno();
        var result = AvrAssembler.Assemble("""
                  ldi r21, 4          ; 0x00
                  rcall recurse       ; 0x02
                  break               ; 0x04
            recurse:
                  dec r21             ; 0x06
                  breq done           ; 0x08
                  rcall recurse       ; 0x0a
            done:
                  ret                 ; 0x0c
            """);
        Assert.True(result.Succeeded, string.Join('\n', result.Errors));
        uno.LoadProgram(result.ToBinary());
        var debugger = new AvrDebugger(uno.Cpu, uno.Step);
        debugger.AddBreakpoint(0x0A);
        debugger.Run(Limit); // depth 1, about to call depth 2
        debugger.ClearBreakpoints();
        int stackPointer = uno.Cpu.SP;
        Assert.Equal(new StopInfo(StopReason.StepComplete, 0x0C), debugger.StepOver(Limit));
        Assert.Equal(stackPointer, uno.Cpu.SP);
        Assert.Equal(0, uno.Cpu.Data[21]);
    }

    [Fact(DisplayName = "Debugger: a watch stops a run when a register or SRAM byte changes")]
    public void Watches()
    {
        var (uno, debugger) = Create();
        debugger.AddWatch(0x0100);
        Assert.Equal(new StopInfo(StopReason.DataChanged, 0x10, 0x0100), debugger.Run(Limit));
        Assert.Equal(1, uno.Cpu.Data[0x100]);
        debugger.ClearWatches();
        debugger.AddWatch(20); // r20
        Assert.Equal(new StopInfo(StopReason.DataChanged, 0x1A, 20), debugger.Run(Limit));
        Assert.Equal(2, uno.Cpu.Data[20]);
    }

    [Fact(DisplayName = "Debugger: Run stops at the cycle limit, and Pause stops a run from another thread")]
    public async Task CycleLimitAndPause()
    {
        var uno = new ArduinoUno();
        uno.LoadProgram([0xFF, 0xCF]); // rjmp .-2
        var debugger = new AvrDebugger(uno.Cpu, uno.Step);
        Assert.Equal(new StopInfo(StopReason.CycleLimit, 0), debugger.Run(1000));
        Assert.InRange(uno.Cpu.Cycles, 1000, 1001);

        var running = Task.Run(() => debugger.Run(), TestContext.Current.CancellationToken);
        await Task.Delay(50, TestContext.Current.CancellationToken);
        debugger.Pause();
        var stop = await running.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(StopReason.Paused, stop.Reason);
    }

    [Fact(DisplayName = "Debugger: a breakpoint must be at an even address")]
    public void OddBreakpoint()
    {
        var (_, debugger) = Create();
        Assert.Throws<ArgumentException>(() => debugger.AddBreakpoint(0x11));
    }
}
