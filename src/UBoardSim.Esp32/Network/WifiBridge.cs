// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Esp32.Network;

/// <summary>
/// Joins a <see cref="VirtualStation"/> to the Wi-Fi access point of a program running on a classic ESP32, at the
/// edge of Espressif's Wi-Fi driver, whose radio is not simulated. The driver's own code runs as it would, up to
/// starting the access point; from there, the frames the program's network stack sends to the driver
/// (<c>esp_wifi_internal_tx</c> or <c>esp_wifi_internal_tx_by_ref</c>) go to the station instead, and the station's frames go to the program as the driver
/// would hand them over: into memory from the program's <c>malloc</c>, to the receive function the program registered
/// (<c>esp_wifi_internal_reg_rxcb</c>), freed by <c>free</c> when the stack is done with them
/// (<c>esp_wifi_internal_free_rx_buffer</c>). Frames go in when a task next waits on a network-stack mailbox
/// (<c>sys_arch_mbox_fetch</c>), which the stack's own thread does at least every second. This needs the program's
/// symbol table (FluidNC's firmware.addrinfo, or an ELF file) and ESP-IDF 4.4's driver interface.
/// </summary>
public sealed class WifiBridge
{
    /// <summary>ESP-IDF's wifi_interface_t for the access point.</summary>
    public const uint AccessPointInterface = 1;

    private const int FramesPerVisit = 8;

    private readonly Classic.Esp32 chip;
    private readonly VirtualStation station;
    private readonly FirmwareHooks hooks;
    private readonly ConcurrentQueue<byte[]> toBoard = new();
    private readonly HashSet<uint> buffers = [];
    private readonly uint malloc, free;
    private uint receive;

    /// <summary>The symbols the bridge needs, of which the program's table lacks one or more; empty if it has them
    /// all.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>Whether the program has registered its access point's receive function, so frames can go in.</summary>
    public bool AccessPointUp => 0 != receive;

    /// <summary>Frames sent each way, for tests and the status line.</summary>
    public int FramesFromBoard { get; private set; }

    public int FramesToBoard { get; private set; }

    public WifiBridge(Classic.Esp32 chip, FirmwareSymbols symbols, VirtualStation station)
    {
        this.chip = chip;
        this.station = station;
        hooks = new FirmwareHooks(chip.Cores, chip.Bus.Read8);
        foreach (var (address, size) in symbols.Sized)
            if (8 <= size && 24 >= size && 0x4008_0000 <= address && 0x400A_0000 > address) hooks.AddReturnCandidate(address, size);
        var missing = new List<string>();
        uint Need(string name)
        {
            if (symbols.TryGet(name, out uint address)) return address;
            missing.Add(name);
            return 0;
        }
        uint register = Need("esp_wifi_internal_reg_rxcb");
        uint transmit = Need("esp_wifi_internal_tx");
        // Builds with zero-copy transmission (as FluidNC's) send through this one instead.
        symbols.TryGet("esp_wifi_internal_tx_by_ref", out uint transmitByReference);
        uint release = Need("esp_wifi_internal_free_rx_buffer");
        uint fetch = Need("sys_arch_mbox_fetch");
        malloc = Need("malloc");
        free = Need("free");
        Missing = missing;
        if (0 < missing.Count) return;
        station.Transmit = toBoard.Enqueue;
        hooks.Hook(register, Register);
        hooks.Hook(transmit, Transmit);
        if (0 != transmitByReference) hooks.Hook(transmitByReference, Transmit);
        hooks.Hook(release, Release);
        hooks.Hook(fetch, Deliver);
        chip.Rebooted += () =>
        {
            hooks.Clear();
            receive = 0;
            buffers.Clear();
            toBoard.Clear();
        };
    }

    private double Now => (double)chip.Cycles / Classic.Esp32Peripherals.ReferenceHz;

    // esp_wifi_internal_reg_rxcb(wifi_interface_t ifx, wifi_rxcb_t fn): noted, then the driver's own runs.
    private IEnumerable<FirmwareRequest> Register(HookContext context)
    {
        if (AccessPointInterface == context.Arguments[0]) receive = context.Arguments[1];
        yield break;
    }

    // esp_wifi_internal_tx(wifi_interface_t ifx, void *buffer, uint16_t len), and esp_wifi_internal_tx_by_ref (the same
    // and the network stack's buffer, which the driver would reference and free again, so it is left alone): the
    // frame goes to the station.
    private IEnumerable<FirmwareRequest> Transmit(HookContext context)
    {
        if (AccessPointInterface == context.Arguments[0])
        {
            uint buffer = context.Arguments[1];
            int length = (int)(context.Arguments[2] & 0xFFFF);
            var frame = new byte[length];
            for (int i = 0; length > i; ++i) frame[i] = chip.Bus.Read8(buffer + (uint)i);
            ++FramesFromBoard;
            station.Receive(frame, Now);
        }
        yield return HookContext.Return(0);
    }

    // esp_wifi_internal_free_rx_buffer(void *buffer): a buffer the bridge allocated goes back to the heap.
    private IEnumerable<FirmwareRequest> Release(HookContext context)
    {
        uint buffer = context.Arguments[0];
        if (!buffers.Remove(buffer)) yield break;
        yield return HookContext.Call(free, buffer);
        yield return HookContext.Return(0);
    }

    // sys_arch_mbox_fetch(...): before the task waits, the station's frames go in.
    private IEnumerable<FirmwareRequest> Deliver(HookContext context)
    {
        station.Poll(Now);
        if (0 == receive) yield break;
        for (int i = 0; FramesPerVisit > i && toBoard.TryPeek(out var frame); ++i)
        {
            yield return HookContext.Call(malloc, (uint)frame.Length);
            uint buffer = context.Result;
            if (0 == buffer) yield break; // the heap is full: try again later
            toBoard.TryDequeue(out _);
            for (int j = 0; frame.Length > j; ++j) chip.Bus.Write8(buffer + (uint)j, frame[j]);
            buffers.Add(buffer);
            ++FramesToBoard;
            yield return HookContext.Call(receive, buffer, (uint)frame.Length, buffer);
        }
    }

    /// <summary>Runs the station's timers; the board calls this between runs, as well as the bridge on its
    /// own.</summary>
    public void Poll() => station.Poll(Now);
}
