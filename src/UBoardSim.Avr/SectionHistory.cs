// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Using as (the GNU assembler's manual), sections "Section", "PushSection", and "Previous".

namespace UBoardSim.Avr;

/// <summary>The section an assembler puts bytes in, and those that .previous and .popsection return to.</summary>
public sealed class SectionHistory<TSection> where TSection : struct
{
    private readonly TSection first;
    private readonly Stack<(TSection Current, TSection Previous)> saved = new();
    private TSection previous;

    public TSection Current { get; set; }

    /// <param name="first">The section that a program starts in.</param>
    public SectionHistory(TSection first)
    {
        this.first = first;
        Restart();
    }

    public void Restart()
    {
        saved.Clear();
        (Current, previous) = (first, first);
    }

    public void SwitchTo(TSection section) => (Current, previous) = (section, Current);

    /// <summary>Carries out a directive that changes the section; false for another. <paramref name="named"/> gives the section
    /// that the directive's operands name.</summary>
    public bool Directive(string directive, Func<TSection> named)
    {
        switch (directive)
        {
            case ".section":
                SwitchTo(named());
                return true;
            case ".pushsection":
                saved.Push((Current, previous));
                SwitchTo(named());
                return true;
            case ".popsection":
                if (0 == saved.Count)
                {
                    throw new AssemblerException(".popsection with no .pushsection");
                }
                (Current, previous) = saved.Pop();
                return true;
            case ".previous":
                (Current, previous) = (previous, Current);
                return true;
            default:
                return false;
        }
    }
}
