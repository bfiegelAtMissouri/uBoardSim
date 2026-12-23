// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>A Bluetooth controller as a host sees it, over the Host Controller Interface. A packet is a type (1 command, 2
/// ACL data, 4 event) and the packet, as the Bluetooth Core Specification's UART transport has it (volume 4, part A).</summary>
public interface IHciController
{
    /// <summary>Takes a packet from the host.</summary>
    void Send(ReadOnlySpan<byte> packet);

    /// <summary>The next packet for the host, if there is one.</summary>
    bool TryReceive(out byte[] packet);

    /// <summary>Whether a connection event is going on, whose next packet may follow within a millisecond.</summary>
    bool InEvent => false;

    /// <summary>Runs the radio up to <paramref name="seconds"/> of the host's time.</summary>
    void Run(double seconds);

    /// <summary>The controller loses its power or is started again: whoever it was connected to hears nothing more.</summary>
    void PowerOff();
}
