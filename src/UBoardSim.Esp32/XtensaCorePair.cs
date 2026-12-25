// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32;

/// <summary>What a chip does between the instructions of its <see cref="XtensaCorePair"/>.</summary>
interface IXtensaPairHost
{
    /// <summary>Gives the cores their interrupt lines anew, if a register access or a device may have changed them.</summary>
    void DeliverInterrupts();

    /// <summary>The core whose instructions run next; null when neither does.</summary>
    int? RunningCore { set; }

    /// <summary>Whether the turn ends with the instruction that just ran, since it changed the cores' clock or which of them run.
    /// </summary>
    bool EndsTurn { get; }
}

/// <summary>The two cores of an ESP32 or an ESP32-S3, which run at the same time and share memory and registers.</summary>
/// <param name="attention">Wanted once an access may have changed the interrupt lines.</param>
sealed class XtensaCorePair(XtensaCpu[] cores, CoreExecutionControl execution, XtensaAttention attention, IXtensaPairHost host)
{
    // The most cycles by which a core that computes runs ahead of the other one: an interrupt from that one can come so late.
    const int MostAhead = 16;

    /// <summary>The cycles by which each core's last instruction passed the end of its turn, which its next turn is shorter by.
    /// </summary>
    public int[] Ahead { get; } = new int[2];

    /// <summary>Forgets where the cores were, after a reset.</summary>
    public void Clear() => Array.Clear(Ahead);

    /// <summary>
    /// Runs the cores for a turn of <paramref name="turn"/> cycles, less the cycles by which their last turns went past their ends:
    /// the core that is behind, up to its first instruction after the other one's time that reaches memory, registers, or pins; then
    /// the core that is behind now, and so on. So the instructions through which the cores can meet run in the order of their
    /// cycles. A core that waits follows the other one, and sees what that one's instruction did when the instruction ends.
    /// Returns the cycles the turn took.
    /// </summary>
    public int RunTurn(bool core0Running, bool core1Running, int turn)
    {
        while (!execution.Halted)
        {
            // The cycles in which a core waited come before what the other one did at their end.
            if (core0Running && core1Running)
            {
                if (Ahead[0] < Ahead[1] && cores[0].Waiting) Ahead[0] += cores[0].SkipWait(Math.Min(turn, Ahead[1]) - Ahead[0]);
                else if (Ahead[1] < Ahead[0] && cores[1].Waiting) Ahead[1] += cores[1].SkipWait(Math.Min(turn, Ahead[0]) - Ahead[1]);
            }
            host.DeliverInterrupts();
            bool left0 = core0Running && turn > Ahead[0], left1 = core1Running && turn > Ahead[1];
            if (!left0 && !left1) break;
            bool waits0 = left0 && cores[0].Waiting && !cores[0].InterruptPending;
            bool waits1 = left1 && cores[1].Waiting && !cores[1].InterruptPending;
            if (left0 == waits0 && left1 == waits1)
            {
                int until = turn;
                if (waits0) until = (int)Math.Min(until, Ahead[0] + (long)cores[0].CyclesUntilTimer);
                if (waits1) until = (int)Math.Min(until, Ahead[1] + (long)cores[1].CyclesUntilTimer);
                if (waits0) Ahead[0] += cores[0].SkipWait(until - Ahead[0]);
                if (waits1) Ahead[1] += cores[1].SkipWait(until - Ahead[1]);
                continue;
            }
            if (left0 && left1 && !waits0 && !waits1 && !execution.Attached)
            {
                int ran = RunBoth(turn);
                if (attention.Wanted && host.EndsTurn) turn = Math.Clamp(Ahead[ran], 1, turn);
                continue;
            }
            int c = left1 && !waits1 && (!left0 || waits0 || Ahead[1] < Ahead[0]) ? 1 : 0, other = 1 - c, end = turn;
            var core = cores[c];
            if (0 == c ? waits1 : waits0) end = (int)Math.Min(end, Ahead[other] + (long)cores[other].CyclesUntilTimer);
            else if (0 == c ? left1 : left0) end = Math.Min(end, Ahead[other] + 1); // a debugger's steps
            attention.Wanted = false;
            host.RunningCore = c;
            if (!execution.Attached) Ahead[c] += core.Run(Math.Max(1, end - Ahead[c]), attention);
            else
            {
                if (execution.HaltBefore(c, core.Pc)) break;
                long before = core.Cycles;
                core.Step();
                Ahead[c] += (int)(core.Cycles - before);
                host.RunningCore = null;
                execution.AfterStep(c);
            }
            if (attention.Wanted && host.EndsTurn) turn = Math.Clamp(Ahead[c], 1, turn);
        }
        host.RunningCore = null;
        for (int c = 0; 2 > c; ++c) Ahead[c] = Math.Max(0, Ahead[c] - turn);
        return turn;
    }

    /// <summary>Runs both cores until one of them waits or passes the end of the turn, or an access may have changed the interrupt
    /// lines. Returns the core that ran last.</summary>
    int RunBoth(int turn)
    {
        XtensaCpu core0 = cores[0], core1 = cores[1];
        int ahead0 = Ahead[0], ahead1 = Ahead[1], last;
        attention.Wanted = false;
        do
        {
            if (ahead1 < ahead0)
            {
                core1.SharedUntil = core1.Cycles + ahead0 - ahead1 - 1;
                host.RunningCore = last = 1;
                Ahead[1] = ahead1 += core1.Run(Math.Min(turn, ahead0 + MostAhead) - ahead1, attention);
                if (core1.Waiting) break;
            }
            else
            {
                core0.SharedUntil = core0.Cycles + ahead1 - ahead0;
                host.RunningCore = last = 0;
                Ahead[0] = ahead0 += core0.Run(Math.Min(turn, ahead1 + MostAhead) - ahead0, attention);
                if (core0.Waiting) break;
            }
        }
        while (!attention.Wanted && turn > ahead0 && turn > ahead1);
        core0.SharedUntil = core1.SharedUntil = long.MaxValue;
        return last;
    }
}
