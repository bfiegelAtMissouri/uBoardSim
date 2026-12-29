// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Hc11;

namespace UBoardSim.Mc68hc11;

public sealed partial class Simulator
{
    private readonly RegisterValues values = new();

    private CpuState Registers => new(Cpu.A, Cpu.B, Cpu.X, Cpu.Y, Cpu.SP, Cpu.PC, Cpu.CCR);

    /// <summary>
    /// True (the default): stop at an instruction that uses a register or a condition code before the program gave it a value, and at
    /// data that runs as an instruction. A 68HC11 does neither, and Wookie does not either, so Wookie behavior turns both off.
    /// </summary>
    public bool CheckMistakes { get; set; } = true;

    /// <summary>True after a STOP ended the program.</summary>
    public bool AtStop { get; private set; }

    /// <summary>Takes a register as set after a person typed a value in it: A, B, D, X, Y, SP, PC, or CCR, by its place in that list.</summary>
    public void RegisterSet(int index) => values.Set(index);

    /// <summary>Records a use of a register without a value, or data that ran as an instruction, for <see cref="Step"/> to report.</summary>
    private void CheckUse(Hc11StepInfo info, CpuState before, bool wasWaiting)
    {
        if (null != info.Interrupt)
        {
            if (!wasWaiting) values.AllPushed(Cpu.SP, Registers);
            else values.Changed(Registers);
            return;
        }
        if (null == info.Instruction) return;
        string? used = values.Executed(info.Instruction, before, Registers, reads);
        if (!CheckMistakes || Hc11Behavior.Wookie == Behavior) return;
        if (null != used) pendingError = $"{info.Instruction.Mnemonic} uses {used}, which has no value yet";
        else if (null != Program && Program.Image.ContainsKey(info.Address) && !Program.LineOfAddress.ContainsKey(info.Address))
            pendingError ??= $"This is data, not an instruction, and it ran as {info.Instruction.Mnemonic}";
    }
}
