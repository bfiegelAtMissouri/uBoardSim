// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;

namespace UBoardSim.App;

/// <summary>Undo and redo as saved copies of the project file, one per finished edit.</summary>
public sealed class EditHistory
{
    private readonly List<string> states = [];
    private int current = -1;

    public bool CanUndo => 0 < current;

    public bool CanRedo => states.Count - 1 > current;

    /// <summary>Forgets the history and starts it at <paramref name="project"/>.</summary>
    public void Reset(Project project)
    {
        states.Clear();
        states.Add(project.ToJson());
        current = 0;
    }

    /// <summary>Records the project after an edit; an edit that changed nothing is not recorded.</summary>
    public void Record(Project project)
    {
        string json = project.ToJson();
        if (0 <= current && states[current] == json)
        {
            return;
        }
        states.RemoveRange(current + 1, states.Count - current - 1);
        states.Add(json);
        ++current;
    }

    public Project? Undo() => CanUndo ? Project.FromJson(states[--current]) : null;

    public Project? Redo() => CanRedo ? Project.FromJson(states[++current]) : null;
}
