// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Components;

/// <summary>
/// A board's serial connection to the computer, as the Serial Monitor sees it: the bytes the board sends, and text
/// sent to the board. <see cref="SerialTerminal"/> reads and drives a UART's pins bit by bit;
/// <see cref="ByteSerialConnection"/> passes whole bytes, as a USB serial port does.
/// </summary>
public interface ISerialConnection
{
    /// <summary>Raised for each byte received from the board.</summary>
    event Action<byte>? ByteReceived;

    /// <summary>Raised for each line received from the board, without its line feed (and carriage return).</summary>
    event Action<string>? LineReceived;

    /// <summary>Everything received from the board, as text.</summary>
    string ReceivedText { get; }

    /// <summary>Sends each character of <paramref name="text"/> to the board.</summary>
    void Send(string text);
}
