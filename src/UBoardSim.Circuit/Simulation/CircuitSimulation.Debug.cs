// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Debugging;

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    /// <summary>GDB's protocol for each microcontroller of the design, by part id and in its order: the AVRs, the Raspberry Pi
    /// boards, and the ESP32s. While a debugger holds one halted, the whole design waits.</summary>
    public IReadOnlyList<(string Id, IGdbStub Stub)> DebugStubs() =>
    [
        .. boards.Select(entry => (entry.Key, (IGdbStub)new AvrGdbStub(entry.Value)))
            .Concat(nanoEverys.Select(entry => (entry.Key, (IGdbStub)new AvrGdbStub(entry.Value.Chip))))
            .Concat(Picos.Select(entry => (entry.Key, entry.Value.NewGdbStub())))
            .Concat(esps.Select(entry => (entry.Key, entry.Value.NewGdbStub())))
            .OrderBy(entry => entry.Key, StringComparer.Ordinal),
    ];
}
