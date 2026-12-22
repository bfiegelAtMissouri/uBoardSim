// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Text;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// A real ESP32-S3 or ESP32-C3 board as a simulated board's Bluetooth radio, over USB: the packets of the Host Controller
/// Interface pass between the program and the board's own controller, which runs tools/bluetooth_radio. So phones see the
/// program's own name, advertising, services, and pairing, under the radio board's address. The radio keeps its own time: what the
/// simulated program is late for, it is late for on the air.
/// </summary>
public sealed class RadioBoard : IHciController, IDisposable
{
    // The sketch's marks: a packet for the host, the time one of the host's went to the controller, and a line of text.
    private const byte PacketMark = 0xA5, SentMark = 0xA6, TextMark = 0xA7;
    private const int MarkLength = 5; // the mark and a time of 4 bytes
    private const byte CommandPacket = 1, DataPacket = 2, EventPacket = 4;
    private const string Greeting = "uBoardSim Bluetooth radio 1;";
    private static readonly byte[] ResetCommand = [CommandPacket, 0x03, 0x0C, 0];
    private static readonly byte[] ResetAnswer = [EventPacket, 0x0E, 0x04];

    private readonly Stream port;
    private readonly ConcurrentQueue<byte[]> received = new();
    private readonly BlockingCollection<byte[]> outgoing = [];
    private readonly List<byte> buffer = [];
    private readonly TaskCompletionSource<string> greeted = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile bool closed, dropping;

    /// <summary>What the radio board says of itself (its chip and its libraries), once it answers. It fails with an
    /// <see cref="IOException"/> if the board does not run the radio's program.</summary>
    public Task<string> Description => greeted.Task;

    /// <summary>The radio board is gone after it had answered: unplugged, or its port failed.</summary>
    public event Action? Lost;

    /// <summary>Greets the board on an open port and starts its controller afresh. What the host sends meanwhile waits.
    /// </summary>
    /// <param name="patience">How long the board may take to answer; 4 seconds if null.</param>
    public RadioBoard(Stream port, TimeSpan? patience = null)
    {
        this.port = port;
        new Thread(Read) { IsBackground = true, Name = "Bluetooth radio, reading" }.Start();
        new Thread(() => Write(patience ?? TimeSpan.FromSeconds(4))) { IsBackground = true, Name = "Bluetooth radio, writing" }.Start();
        PowerOff();
    }

    public void Send(ReadOnlySpan<byte> packet)
    {
        if (!closed)
        {
            outgoing.Add(packet.ToArray());
        }
    }

    public bool TryReceive(out byte[] packet) => received.TryDequeue(out packet!);

    /// <summary>The radio runs by itself.</summary>
    public void Run(double seconds)
    {
    }

    /// <summary>Resets the controller: it stops advertising and leaves its connections. What it still sends of before is
    /// dropped.</summary>
    public void PowerOff()
    {
        dropping = true;
        received.Clear();
        Send(ResetCommand);
    }

    private void Read()
    {
        var bytes = new byte[4096];
        try
        {
            while (!closed)
            {
                int count = port.Read(bytes, 0, bytes.Length);
                if (0 == count)
                {
                    break;
                }
                buffer.AddRange(bytes.AsSpan(0, count));
                Take();
            }
        }
        catch (Exception problem) when (problem is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException
                                            or UnauthorizedAccessException)
        {
            // The port is gone.
        }
        if (!closed)
        {
            closed = true;
            if (!greeted.TrySetException(new IOException("The port closed.")))
            {
                Lost?.Invoke();
            }
        }
    }

    // Takes what has come whole out of the buffer.
    private void Take()
    {
        int at = 0;
        while (buffer.Count > at)
        {
            byte mark = buffer[at];
            if (mark is not (PacketMark or SentMark or TextMark))
            {
                ++at; // a board's boot messages, or the end of something begun before the port was opened
                continue;
            }
            int left = buffer.Count - at;
            if (MarkLength > left)
            {
                break;
            }
            if (SentMark == mark)
            {
                at += MarkLength;
                continue;
            }
            if (TextMark == mark)
            {
                int end = buffer.IndexOf((byte)'\n', at);
                if (0 > end)
                {
                    break;
                }
                string text = Encoding.ASCII.GetString([.. buffer.GetRange(at + MarkLength, end - at - MarkLength)]).Trim();
                at = end + 1;
                if (text.StartsWith(Greeting, StringComparison.Ordinal))
                {
                    greeted.TrySetResult(text[Greeting.Length..].Trim());
                }
                continue;
            }
            int header = at + MarkLength;
            if (MarkLength + 5 > left && !(MarkLength + 3 <= left && EventPacket == buffer[header]))
            {
                break;
            }
            int length = buffer[header] switch
            {
                EventPacket => 3 + buffer[header + 2],
                DataPacket => 5 + buffer[header + 3] + (buffer[header + 4] << 8),
                _ => 0,
            };
            if (0 == length)
            {
                ++at;
                continue;
            }
            if (MarkLength + length > left)
            {
                break;
            }
            byte[] packet = [.. buffer.GetRange(header, length)];
            at = header + length;
            if (!dropping)
            {
                received.Enqueue(packet);
            }
            else if (7 == packet.Length && packet.AsSpan().StartsWith(ResetAnswer) && 0x03 == packet[4] && 0x0C == packet[5])
            {
                dropping = false; // the reset is done: what follows is new
            }
        }
        buffer.RemoveRange(0, at);
    }

    private void Write(TimeSpan patience)
    {
        try
        {
            // A board that starts when its port is opened misses the first greetings.
            for (var until = DateTime.UtcNow + patience; !greeted.Task.IsCompleted;)
            {
                if (DateTime.UtcNow > until)
                {
                    greeted.TrySetException(new IOException("The board on this port does not run uBoardSim's Bluetooth radio program."));
                    return;
                }
                port.Write("V"u8);
                port.Flush();
                Task.WaitAny([greeted.Task], 300);
            }
            foreach (byte[] packet in outgoing.GetConsumingEnumerable())
            {
                port.Write(packet, 0, packet.Length);
                port.Flush();
            }
        }
        catch (Exception problem) when (problem is IOException or ObjectDisposedException or OperationCanceledException or InvalidOperationException
                                            or UnauthorizedAccessException)
        {
            // The reading side reports it.
        }
    }

    public void Dispose()
    {
        if (closed)
        {
            return;
        }
        if (greeted.Task.IsCompletedSuccessfully)
        {
            outgoing.Add(ResetCommand); // the radio is not to go on advertising
            outgoing.CompleteAdding();
            for (int i = 0; 20 > i && 0 < outgoing.Count; ++i)
            {
                Thread.Sleep(5);
            }
            Thread.Sleep(20);
        }
        greeted.TrySetException(new IOException("The port was closed."));
        _ = greeted.Task.Exception; // no one may be waiting for it
        closed = true;
        port.Dispose();
    }
}
