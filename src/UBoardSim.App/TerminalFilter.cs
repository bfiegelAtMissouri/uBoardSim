// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.App;

/// <summary>
/// Leaves a terminal's control sequences out of a Serial Monitor, which shows plain text: CircuitPython sends its status for a
/// terminal's title bar (ESC ] ... ESC \), and other programs send colors and cursor moves (ESC [ ...).
/// </summary>
public sealed class TerminalFilter
{
    private const char Escape = '\x1B', Bell = '\x07';

    // A sequence longer than this, or one with a line's end in it, is not one: what follows is shown again.
    private const int LongestSequence = 256;

    private enum State { Text, Escaped, Control, Title, TitleEscaped }

    private State state = State.Text;
    private int length;

    /// <summary>Whether to show <paramref name="next"/>, the next character received.</summary>
    public bool Shows(char next)
    {
        if (State.Text != state && ('\n' == next || LongestSequence < ++length))
        {
            state = State.Text;
        }
        switch (state)
        {
            case State.Text:
                if (Escape != next)
                {
                    return true;
                }
                length = 0;
                state = State.Escaped;
                return false;
            case State.Escaped:
                state = next switch { '[' => State.Control, ']' => State.Title, _ => State.Text };
                return false;
            case State.Control:
                if (next is >= '@' and <= '~')
                {
                    state = State.Text;
                }
                return false;
            case State.Title:
                state = next switch { Bell => State.Text, Escape => State.TitleEscaped, _ => State.Title };
                return false;
            default:
                state = '\\' == next ? State.Text : State.Title;
                return false;
        }
    }

    /// <summary>The part of <paramref name="received"/> to show.</summary>
    public string Text(string received) => string.Concat(received.Where(Shows));
}
