// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>One of the computer's own microphones, speakers, or cameras.</summary>
/// <param name="Id">The system's name for it, the same each time it is connected to this computer.</param>
/// <param name="Name">Its name as the system shows it to the user.</param>
public sealed record ComputerDevice(string Id, string Name);
