// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: GDB's remote serial protocol (the GDB manual, appendix "GDB Remote Serial Protocol", sections "Overview"
// (packets, checksums, and acknowledgments) and "Interrupts" (the 0x03 byte)).

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace UBoardSim.Core.Debugging;

/// <summary>
/// The framing of GDB's remote serial protocol: packets "$payload#checksum", each acknowledged with '+', and the
/// interrupt byte 0x03. <see cref="Feed"/> takes received bytes and returns what they complete.
/// </summary>
public sealed class GdbPacketReader
{
    private readonly StringBuilder payload = new();
    private int checksumDigits = -1; // -1: outside a packet; 0: in the payload; 1 and 2: reading the checksum

    /// <summary>A received item: a packet's payload, or null for the interrupt byte.</summary>
    public readonly record struct Item(string? Packet);

    /// <summary>Takes received bytes and returns the packets and interrupts they complete, in order. Acknowledgments
    /// ('+' and '-') outside packets are skipped.</summary>
    public IReadOnlyList<Item> Feed(ReadOnlySpan<byte> bytes)
    {
        var items = new List<Item>();
        foreach (byte value in bytes)
        {
            char character = (char)value;
            if (-1 == checksumDigits)
            {
                if ('$' == character)
                {
                    payload.Clear();
                    checksumDigits = 0;
                }
                else if (0x03 == value)
                {
                    items.Add(new Item(null));
                }
                continue;
            }
            if (0 == checksumDigits)
            {
                if ('#' == character)
                {
                    checksumDigits = 1;
                }
                else
                {
                    payload.Append(character);
                }
                continue;
            }
            if (2 == ++checksumDigits)
            {
                continue;
            }
            checksumDigits = -1;
            items.Add(new Item(payload.ToString()));
        }
        return items;
    }

    /// <summary>Frames a reply payload: "$payload#checksum", with '$', '#', '}', and '*' escaped.</summary>
    public static string Frame(string reply)
    {
        var escaped = new StringBuilder(reply.Length + 4);
        foreach (char character in reply)
        {
            if (character is '$' or '#' or '}' or '*')
            {
                escaped.Append('}').Append((char)(character ^ 0x20));
            }
            else
            {
                escaped.Append(character);
            }
        }
        int sum = 0;
        foreach (char character in escaped.ToString())
        {
            sum += character;
        }
        return $"${escaped}#{sum & 0xFF:x2}";
    }
}

/// <summary>GDB's remote serial protocol for one target, without the transport.</summary>
public interface IGdbStub
{
    /// <summary>Attaches the debugger and halts the target, as GDB expects of a target it connects to.</summary>
    void Attach();

    /// <summary>Detaches the debugger: no breakpoints, and the target runs.</summary>
    void Detach();

    /// <summary>GDB's interrupt (Ctrl-C): halts a running target.</summary>
    void Interrupt();

    /// <summary>Handles a packet's payload and returns the reply's, or null when the reply waits for a halt.</summary>
    string? Handle(string packet);

    /// <summary>The stop reply owed for a continue or a step, once the target has halted; otherwise null.</summary>
    string? TakeStopReply();
}

/// <summary>
/// A GDB server on a local TCP port: avr-gdb (for an AVR board) or arm-none-eabi-gdb (for an RP2040 or RP2350; for
/// an RP2350 with its RISC-V cores, riscv32-unknown-elf-gdb)
/// connects with "target remote localhost:PORT". One connection at a time. A background thread receives;
/// <see cref="Poll"/>, called on the thread that runs the simulation, handles what arrived and sends the replies,
/// including the stop reply when the target halts after a continue or a step. A new connection attaches the debugger
/// and halts the target; closing it detaches the debugger and lets the target run.
/// </summary>
public sealed class GdbServer : IDisposable
{
    private readonly IGdbStub stub;
    private readonly TcpListener listener;
    private readonly ConcurrentQueue<byte[]> received = new();
    private readonly GdbPacketReader reader = new();
    private readonly CancellationTokenSource stopping = new();
    private TcpClient? client;
    private NetworkStream? stream;
    private volatile bool connected, disconnected;

    /// <param name="stub">The protocol, for the target to debug.</param>
    /// <param name="port">The TCP port on 127.0.0.1; 0 picks a free one (<see cref="Port"/>).</param>
    public GdbServer(IGdbStub stub, int port)
    {
        this.stub = stub;
        listener = new TcpListener(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoop);
    }

    /// <summary>The TCP port the server listens on.</summary>
    public int Port { get; }

    /// <summary>True while a debugger is connected.</summary>
    public bool Connected => null != stream && !disconnected;

    private async Task AcceptLoop()
    {
        while (!stopping.IsCancellationRequested)
        {
            TcpClient accepted;
            try
            {
                accepted = await listener.AcceptTcpClientAsync(stopping.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException
                                                  or SocketException)
            {
                return;
            }
            if (null != client)
            {
                accepted.Dispose(); // one debugger at a time
                continue;
            }
            accepted.NoDelay = true;
            client = accepted;
            connected = true;
            _ = Task.Run(() => ReceiveLoop(accepted));
        }
    }

    private async Task ReceiveLoop(TcpClient accepted)
    {
        var buffer = new byte[4096];
        var networkStream = accepted.GetStream();
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                int count = await networkStream.ReadAsync(buffer, stopping.Token);
                if (0 == count)
                {
                    break;
                }
                received.Enqueue(buffer[..count]);
            }
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException
                                              or ObjectDisposedException or SocketException)
        {
        }
        disconnected = true;
    }

    /// <summary>Handles what arrived and sends the replies; call it on the simulation's thread, between runs. Returns
    /// true when a packet arrived or a stop reply went out: the debugger is likely to send more at once.</summary>
    public bool Poll()
    {
        bool active = false;
        if (connected)
        {
            connected = false;
            stream = client!.GetStream();
            stub.Attach();
        }
        if (null == stream)
        {
            return false;
        }
        while (received.TryDequeue(out var bytes))
        {
            active = true;
            foreach (var item in reader.Feed(bytes))
            {
                if (null == item.Packet)
                {
                    stub.Interrupt();
                    continue;
                }
                Send("+");
                if (stub.Handle(item.Packet) is { } reply)
                {
                    Send(GdbPacketReader.Frame(reply));
                }
            }
        }
        if (stub.TakeStopReply() is { } stop)
        {
            Send(GdbPacketReader.Frame(stop));
            active = true;
        }
        if (disconnected)
        {
            stub.Detach();
            stream.Dispose();
            client?.Dispose();
            stream = null;
            client = null;
            disconnected = false;
        }
        return active;
    }

    private void Send(string text)
    {
        try
        {
            stream?.Write(Encoding.ASCII.GetBytes(text));
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            disconnected = true;
        }
    }

    public void Dispose()
    {
        stopping.Cancel();
        listener.Stop();
        stream?.Dispose();
        client?.Dispose();
        if (null != stream)
        {
            stub.Detach();
        }
    }
}
