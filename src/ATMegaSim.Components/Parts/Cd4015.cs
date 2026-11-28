// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: CD4015B dual 4-stage static shift register datasheet (Texas Instruments), function table.

namespace ATMegaSim.Components;

/// <summary>
/// One 4-stage serial-in, parallel-out section of a CD4015B. On each low-to-high transition of CLOCK, Q1 takes DATA
/// and each later stage takes the one before it. RESET high clears all four outputs and holds them clear.
/// Propagation delays are not modeled.
/// </summary>
public sealed class Cd4015Section
{
    private readonly DigitalSignal clock;
    private readonly DigitalSignal data;
    private readonly DigitalSignal reset;
    private bool lastClock;

    /// <summary>Q1 to Q4, at index 0 to 3.</summary>
    public IReadOnlyList<DigitalSignal> Q { get; } = [new(), new(), new(), new()];

    public Cd4015Section(DigitalSignal clock, DigitalSignal data, DigitalSignal reset)
    {
        this.clock = clock;
        this.data = data;
        this.reset = reset;
        lastClock = clock.Level;
        clock.Changed += _ => OnClockChanged();
        reset.Changed += _ => ApplyReset();
        ApplyReset();
    }

    /// <summary>The outputs as a number: Q1 in bit 0 to Q4 in bit 3.</summary>
    public int Value =>
        (Q[0].Level ? 1 : 0) | (Q[1].Level ? 2 : 0) | (Q[2].Level ? 4 : 0) | (Q[3].Level ? 8 : 0);

    private void OnClockChanged()
    {
        bool rising = clock.Level && !lastClock;
        lastClock = clock.Level;
        if (!rising || reset.Level)
        {
            return;
        }
        bool[] next = [data.Level, Q[0].Level, Q[1].Level, Q[2].Level];
        for (int stage = 3; 0 <= stage; --stage)
        {
            Q[stage].Drive(next[stage]);
        }
    }

    private void ApplyReset()
    {
        if (reset.Level)
        {
            foreach (var output in Q)
            {
                output.Drive(false);
            }
        }
    }
}

/// <summary>A CD4015B: two independent 4-stage shift register sections, A and B.</summary>
public sealed class Cd4015(Cd4015Section sectionA, Cd4015Section sectionB)
{
    public Cd4015Section SectionA { get; } = sectionA;

    public Cd4015Section SectionB { get; } = sectionB;
}
