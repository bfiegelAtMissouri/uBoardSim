// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Debugging;

namespace UBoardSim.App;

/// <summary>
/// The GDB server of a board window (the Pico, the Feather, the DLC32, and the XIAO ESP32C3): on port 3333, or the
/// next free port when another window or a running design has that one. It serves the chip the window runs; a new chip
/// gets a new server. Not in the browser, which has no TCP server.
/// </summary>
public sealed class WindowGdbServer
{
    /// <summary>The first TCP port tried.</summary>
    public const int FirstPort = 3333;

    private const int PortsToTry = 8;

    private object? target;

    /// <summary>The server, or null before the window's board runs.</summary>
    public GdbServer? Server { get; private set; }

    /// <summary>Serves <paramref name="chip"/>, starting a server with the stub <paramref name="stub"/> makes unless one
    /// already serves that chip.</summary>
    public void Serve(object chip, Func<IGdbStub> stub)
    {
        if (ReferenceEquals(target, chip) && null != Server)
        {
            return;
        }
        Stop();
        if (OperatingSystem.IsBrowser())
        {
            return;
        }
        for (int port = FirstPort; FirstPort + PortsToTry > port; ++port)
        {
            try
            {
                Server = new GdbServer(stub(), port);
                target = chip;
                return;
            }
            catch (System.Net.Sockets.SocketException)
            {
            }
        }
    }

    /// <summary>Closes the server, which detaches a connected debugger and lets the chip run.</summary>
    public void Stop()
    {
        Server?.Dispose();
        Server = null;
        target = null;
    }

    /// <summary>Handles what the debugger sent; call it on the thread that runs the board.</summary>
    public void Poll() => Server?.Poll();

    /// <summary>"   GDB on 3333 (connected)": where the server listens, for a status line.</summary>
    public string Text => null == Server
        ? ""
        : $"   GDB on {Server.Port}{(Server.Connected ? " (connected)" : "")}";
}
