// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// Makes the board's TCP ports reachable from this computer, and from other devices on its network if asked to: each
/// forwarded port listens on the loopback address, or on all of this computer's addresses for other devices, and
/// each connection a program (a web browser) makes there becomes a <see cref="VirtualTcp"/> connection to the same
/// port on the board, from a <see cref="VirtualStation"/> on the board's access point or from the
/// <see cref="VirtualAccessPoint"/> the board joined. A port that cannot be had on this computer (in use, or
/// refused) is offered at 8000 more than its number instead, or at one of the next ones, so that several boards'
/// same port can be. Bytes move on background threads; the connections'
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
    public PortForwarder(Func<ushort, VirtualTcp> connect, params ushort[] boardPorts) : this(connect, boardPorts, false)
    {
    }

    /// <summary>This computer's address on its local network, where another device reaches it: of the network adapter
    /// that leads to a router, if several are up; null if there is none.</summary>
    public static IPAddress? ComputerAddress()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => OperationalStatus.Up == adapter.OperationalStatus &&
                    NetworkInterfaceType.Loopback != adapter.NetworkInterfaceType && NetworkInterfaceType.Tunnel != adapter.NetworkInterfaceType)
                .Select(adapter => adapter.GetIPProperties())
                .OrderByDescending(properties => properties.GatewayAddresses.Any(gateway =>
                    AddressFamily.InterNetwork == gateway.Address.AddressFamily && !IPAddress.Any.Equals(gateway.Address)))
                .SelectMany(properties => properties.UnicastAddresses).Select(unicast => unicast.Address)
                .FirstOrDefault(address => AddressFamily.InterNetwork == address.AddressFamily && !IPAddress.IsLoopback(address)
                    && !address.ToString().StartsWith("169.254.", StringComparison.Ordinal));
        }
        catch (Exception exception) when (exception is NetworkInformationException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    /// <param name="connect">Opens a connection to the board's port.</param>
    /// <param name="boardPorts">The board's ports.</param>
    /// <param name="otherDevices">Whether other devices on this computer's network may connect, at
    /// <see cref="ComputerAddress"/>; false for this computer only.</param>
    public PortForwarder(Func<ushort, VirtualTcp> connect, IReadOnlyList<ushort> boardPorts, bool otherDevices)
    {
        this.connect = connect;
        var local = new Dictionary<ushort, int>();
        var failed = new List<ushort>();
        foreach (ushort port in boardPorts)
        {
            TcpListener? listener = null;
            foreach (int candidate in Enumerable.Range(port + 8000, 10).Prepend(port))
            {
                try
                {
                    var trying = new TcpListener(otherDevices ? IPAddress.Any : IPAddress.Loopback, candidate);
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
