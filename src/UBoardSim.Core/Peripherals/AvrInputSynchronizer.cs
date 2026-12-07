// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// The synchronizer of an asynchronous input (a timer's Tn or ICPn pin, or the analog comparator's output): the input is
/// sampled with the system clock a number of cycles after it changes, and a change that the sample sees reaches the
/// peripheral a further number of cycles later. A change that is undone before the sample is not seen, so the input
/// must hold each level at least a cycle. The samples are clock events in the peripheral's clock domain, so they wait
/// while its clock is stopped.
/// </summary>
/// <param name="read">Reads the input as it is now.</param>
/// <param name="changed">Called with the new level when a change reaches the peripheral.</param>
public sealed class AvrInputSynchronizer(AvrCpu cpu, ClockDomain domain, int sampleCycles, int delayCycles,
    Func<bool> read, Action<bool> changed)
{
    private bool sampled;
    private bool samplePending;
    private int generation;

    /// <summary>The level the synchronizer passes on.</summary>
    public bool Level { get; private set; }

    /// <summary>Takes the input as it is now, with no change (at a reset, and when the input is first watched).</summary>
    public void Reset()
    {
        ++generation;
        samplePending = false;
        sampled = read();
        Level = sampled;
    }

    /// <summary>The input may have changed: samples it at the next sample time.</summary>
    public void InputChanged()
    {
        if (samplePending)
        {
            return;
        }
        samplePending = true;
        int sampleGeneration = generation;
        cpu.AddClockEvent(() =>
        {
            if (sampleGeneration != generation)
            {
                return;
            }
            samplePending = false;
            bool level = read();
            if (level == sampled)
            {
                return; // changed back before the sample: not seen
            }
            sampled = level;
            if (0 == delayCycles)
            {
                Level = level;
                changed(level);
                return;
            }
            cpu.AddClockEvent(() =>
            {
                if (sampleGeneration == generation)
                {
                    Level = level;
                    changed(level);
                }
            }, delayCycles, domain);
        }, sampleCycles, domain);
    }
}
