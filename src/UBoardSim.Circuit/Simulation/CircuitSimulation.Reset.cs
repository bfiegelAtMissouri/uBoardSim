// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Simulation;

/// <summary>The boards' reset buttons: a board stays in reset, with its pins free, while its button is down.</summary>
public sealed partial class CircuitSimulation
{
    private readonly HashSet<string> heldResets = [];

    /// <summary>Whether a board's reset button is down.</summary>
    public bool ResetHeld(string partId) => heldResets.Contains(partId);

    /// <summary>Holds a board's reset button down (true), or lets it go. False when the part is not a running board with a reset
    /// button.</summary>
    public bool HoldReset(string partId, bool down)
    {
        if (boards.TryGetValue(partId, out var avr)) avr.HoldResetPin(down);
        else if (NanoEverys.TryGetValue(partId, out var every)) every.HoldResetButton(down);
        else if (esps.TryGetValue(partId, out var esp)) esp.HoldResetButton(down);
        else return false;
        if (down) heldResets.Add(partId);
        else heldResets.Remove(partId);
        return true;
    }

    /// <summary>Whether a XIAO's BOOT button is down.</summary>
    public bool BootHeld(string partId) => esps.TryGetValue(partId, out var esp) && esp is XiaoInCircuit { BootHeld: true };

    /// <summary>Holds a XIAO's BOOT button down (true), or lets it go. False when the part is not a running XIAO.</summary>
    public bool HoldBoot(string partId, bool down)
    {
        if (!esps.TryGetValue(partId, out var esp) || esp is not XiaoInCircuit xiao) return false;
        xiao.HoldBootButton(down);
        return true;
    }
}
