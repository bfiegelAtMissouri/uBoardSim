// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>A processor's serial port with a terminal on the other end of its two pins.</summary>
public interface ISerialPort
{
    /// <summary>The port's name in the chip's documentation, with its pins. The part before the colon tells it from the processor's other
    /// ports.</summary>
    string Name { get; }

    /// <summary>Whether bytes take the time of a baud rate; not over USB.</summary>
    bool HasBaudRate => true;

    /// <summary>What the program has set: which directions are on, the baud rate, and the frame.</summary>
    string Settings { get; }

    /// <summary>The bytes the program has sent, oldest first; the oldest are dropped when there are many.</summary>
    IReadOnlyList<byte> Sent { get; }

    /// <summary>Sends bytes to the processor's receive pin, one after another at the baud rate the program has set. The
    /// program has to have its receiver on, and to read each byte in time, as on the chip. Returns why nothing can be
    /// received now, or null.</summary>
    string? Send(IReadOnlyList<byte> bytes);
}
