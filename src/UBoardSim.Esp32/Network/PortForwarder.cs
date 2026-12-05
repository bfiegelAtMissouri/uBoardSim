// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// Makes the board's TCP ports reachable from this computer: each forwarded port listens on the loopback address, and
/// each connection a program (a web browser) makes there becomes a <see cref="VirtualTcp"/> connection to the same
/// port on the board, from a <see cref="VirtualStation"/> on the board's access point or from the
/// <see cref="VirtualAccessPoint"/> the board joined. A port that cannot be had on this computer (in use, or
/// refused) is offered at 8000 more than its number instead. Bytes move on background threads; the connections'
/// frames move on the board's thread.
/// </summary>
public sealed class PortForwarder : IDisposable
{
    private readonly Func<ushort, VirtualTcp> connect;
    private readonly List<TcpListener> listeners = [];
    private readonly CancellationTokenSource stopping = new();
    private readonly ConcurrentDictionary<VirtualTcp, Socket> open = new();

    /// <summary>The ports on this computer, by board port.</summary>
    public IReadOnlyDictionary<ushort, int> LocalPorts { get; }

    /// <summary>The board ports that could not be offered at all.</summary>
    public IReadOnlyList<ushort> Failed { get; }

    public PortForwarder(VirtualStation station, params ushort[] boardPorts) : this(station.Connect, boardPorts)
    {
    }

    public PortForwarder(VirtualAccessPoint accessPoint, params ushort[] boardPorts)
        : this(accessPoint.ConnectToBoard, boardPorts)
    {
    }

    /// <param name="connect">Opens a connection to the board's port.</param>
    public PortForwarder(Func<ushort, VirtualTcp> connect, params ushort[] boardPorts)
    {
        this.connect = connect;
        var local = new Dictionary<ushort, int>();
        var failed = new List<ushort>();
        foreach (ushort port in boardPorts)
        {
            TcpListener? listener = null;
            foreach (int candidate in new[] { (int)port, port + 8000 })
            {
                try
                {
                    var trying = new TcpListener(IPAddress.Loopback, candidate);
                    trying.Start();
                    listener = trying;
                    local[port] = candidate;
                    break;
                }
                catch (Exception exception) when (exception is SocketException or PlatformNotSupportedException)
                {
                }
            }
            if (null == listener)
            {
                failed.Add(port);
                continue;
            }
            listeners.Add(listener);
            _ = AcceptAsync(listener, port);
        }
        LocalPorts = local;
        Failed = failed;
    }

    private async Task AcceptAsync(TcpListener listener, ushort boardPort)
    {
        while (!stopping.IsCancellationRequested)
        {
            Socket socket;
            try
            {
                socket = await listener.AcceptSocketAsync(stopping.Token);
            }
            catch (Exception exception) when (exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
                return;
            }
            socket.NoDelay = true;
            var connection = connect(boardPort);
            open[connection] = socket;
            var toSocket = new BlockingCollection<byte[]>();
            connection.Received += bytes => toSocket.Add(bytes);
            connection.Closed += () =>
            {
                toSocket.CompleteAdding();
                open.TryRemove(connection, out _);
            };
            int ended = 0;
            void End()
            {
                if (2 == Interlocked.Increment(ref ended)) socket.Dispose();
            }
            _ = Task.Run(() =>
            {
                FromBoard(socket, toSocket);
                End();
            });
            _ = Task.Run(() =>
            {
                ToBoard(socket, connection);
                End();
            });
        }
    }

    private static void FromBoard(Socket socket, BlockingCollection<byte[]> bytes)
    {
        try
        {
            foreach (var chunk in bytes.GetConsumingEnumerable()) socket.Send(chunk);
            socket.Shutdown(SocketShutdown.Send);
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
    }

    private static void ToBoard(Socket socket, VirtualTcp connection)
    {
        var buffer = new byte[16 * 1024];
        try
        {
            while (true)
            {
                int count = socket.Receive(buffer);
                if (0 == count) break;
                connection.Send(buffer.AsSpan(0, count));
            }
        }
        catch (Exception exception) when (exception is SocketException or ObjectDisposedException)
        {
        }
        connection.Close();
    }

    public void Dispose()
    {
        stopping.Cancel();
        foreach (var listener in listeners) listener.Stop();
        foreach (var socket in open.Values) socket.Dispose();
        stopping.Dispose();
    }
}
