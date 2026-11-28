// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace ATMegaSim.Components;

/// <summary>
/// A passive matrix keypad of SPST switches, each joining one row line to one column line. The lines joined through
/// pressed keys form one node, whose level comes from the pins on it: a pin driven low wins, then a pin driven
/// high, then an internal pull-up, then a pull-down. A line with nothing driving or pulling it reads high. Contact
/// resistance and bounce are not modeled.
/// </summary>
public sealed class MatrixKeypad
{
    private readonly IDigitalPin[] lines;
    private readonly int rowCount;
    private readonly char[,] keys;
    private readonly HashSet<(int Row, int Column)> pressed = [];

    /// <summary>The 4 x 4 keypad layout of the tic-tac-toe board: digits, START ('S'), STOP ('X'), and F1 to F4 ('A' to 'D').</summary>
    public static char[,] TicTacToeLayout => new[,]
    {
        { '1', '2', '3', 'A' },
        { '4', '5', '6', 'B' },
        { '7', '8', '9', 'C' },
        { 'S', '0', 'X', 'D' },
    };

    /// <summary>Raised when a key is pressed or released, with the key's character and true for a press.</summary>
    public event Action<char, bool>? KeyChanged;

    /// <param name="rowPins">The pins wired to rows R1, R2, and so on.</param>
    /// <param name="columnPins">The pins wired to columns C1, C2, and so on.</param>
    /// <param name="keys">The character of each key, by [row, column].</param>
    public MatrixKeypad(IReadOnlyList<IDigitalPin> rowPins, IReadOnlyList<IDigitalPin> columnPins, char[,] keys)
    {
        if (rowPins.Count != keys.GetLength(0) || columnPins.Count != keys.GetLength(1))
        {
            throw new ArgumentException("The key layout needs one row per row pin and one column per column pin.", nameof(keys));
        }
        lines = [.. rowPins, .. columnPins];
        rowCount = rowPins.Count;
        this.keys = keys;
        foreach (var line in lines)
        {
            line.DriveChanged += _ => Update();
        }
        Update();
    }

    /// <summary>The characters of the keys held down.</summary>
    public IEnumerable<char> PressedKeys => pressed.Select(key => keys[key.Row, key.Column]);

    /// <summary>Presses the key with character <paramref name="key"/> and holds it down.</summary>
    public void Press(char key)
    {
        if (pressed.Add(Find(key)))
        {
            Update();
            KeyChanged?.Invoke(key, true);
        }
    }

    /// <summary>Releases the key with character <paramref name="key"/>.</summary>
    public void Release(char key)
    {
        if (pressed.Remove(Find(key)))
        {
            Update();
            KeyChanged?.Invoke(key, false);
        }
    }

    public void ReleaseAll()
    {
        foreach (char key in PressedKeys.ToArray())
        {
            Release(key);
        }
    }

    private (int Row, int Column) Find(char key)
    {
        for (int row = 0; keys.GetLength(0) > row; ++row)
        {
            for (int column = 0; keys.GetLength(1) > column; ++column)
            {
                if (key == keys[row, column])
                {
                    return (row, column);
                }
            }
        }
        throw new ArgumentException($"The keypad has no key '{key}'.", nameof(key));
    }

    /// <summary>Applies to each line the level of the node it is on.</summary>
    private void Update()
    {
        // Group the lines into nodes joined by pressed keys (union-find over line indices).
        int[] node = Enumerable.Range(0, lines.Length).ToArray();
        int Root(int line)
        {
            while (node[line] != line)
            {
                line = node[line] = node[node[line]];
            }
            return line;
        }
        foreach (var (row, column) in pressed)
        {
            node[Root(row)] = Root(rowCount + column);
        }

        var nodeLevel = new Dictionary<int, bool>();
        var nodeStrength = new Dictionary<int, int>();
        for (int line = 0; lines.Length > line; ++line)
        {
            var (strength, level) = lines[line].Drive switch
            {
                PinDrive.Low => (4, false),
                PinDrive.High => (3, true),
                PinDrive.InputPullUp => (2, true),
                PinDrive.InputPullDown => (1, false),
                _ => (0, true),
            };
            int root = Root(line);
            if (!nodeStrength.TryGetValue(root, out int current) || strength > current)
            {
                nodeStrength[root] = strength;
                nodeLevel[root] = level;
            }
        }
        for (int line = 0; lines.Length > line; ++line)
        {
            lines[line].Apply(nodeLevel[Root(line)]);
        }
    }
}
