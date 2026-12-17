// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;

namespace UBoardSim.Components;

/// <summary>
/// A serial connection that passes whole bytes, such as a board's USB serial port: the board reports each byte it
/// sends through <see cref="Receive"/>, and <see cref="Send"/> hands text to <see cref="Sent"/>.
/// </summary>
public sealed class ByteSerialConnection(Action<string> sent) : ISerialConnection
{
    private readonly StringBuilder line = new();
    private readonly StringBuilder received = new();

    public event Action<byte>? ByteReceived;

    public event Action<string>? LineReceived;

    public string ReceivedText => received.ToString();

    /// <summary>Takes a byte from the board.</summary>
    public void Receive(byte value)
    {
        received.Append((char)value);
        ByteReceived?.Invoke(value);
        if ('\n' == value)
        {
            LineReceived?.Invoke(line.ToString().TrimEnd('\r'));
            line.Clear();
        }
        else
        {
            line.Append((char)value);
        }
    }

    public void Send(string text) => sent(text);
}
