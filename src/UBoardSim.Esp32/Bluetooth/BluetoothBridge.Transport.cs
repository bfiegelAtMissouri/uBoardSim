// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ESP-IDF v5.5 components/bt/controller/esp32c6/bt.c and components/bt/porting/transport (the order of the calls and what
// their arguments are).

using UBoardSim.Esp32.Network;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// An ESP32-C6's edge between host and controller. Its <c>esp_bt_controller_init</c> and the library's <c>r_ble_controller_init</c>
/// also set up what the host needs (the porting layer's queues, the message buffers, and the packets' buffers), so they run, and what
/// they call for the radio is stood in for: <c>r_ble_ll_init</c>, <c>r_ble_ll_deinit</c>, <c>r_ble_controller_enable</c>, and
/// <c>r_ble_controller_disable</c>. Commands and data come through <c>r_ble_hci_trans_hs_cmd_tx</c> and
/// <c>r_ble_hci_trans_hs_acl_tx</c>, and events and data go to the two functions that <c>r_ble_hci_trans_cfg_hs</c> registers. A
/// command and an event are buffers without the byte that says which they are, from <c>r_ble_hci_trans_buf_alloc</c>; data is a chain
/// of the host's message buffers (os_mbuf).
/// </summary>
public sealed partial class BluetoothBridge
{
    private const string TransportSymbol = "r_ble_ll_init";

    // HCI's packet indicators, and where its packets say their length: a command after its code (2 bytes), an event after its code.
    private const byte Command = 1, Data = 2;
    private const int CommandLengthAt = 2;

    // What r_ble_hci_trans_buf_alloc is asked for: a buffer for an event.
    private const uint EventBuffer = 1;

    // os_mbuf: the address of its data (at 0), its length (16 bits, at 6), and the next in the chain (at 12). The space
    // ESP-IDF leaves before a packet's data.
    private const uint ChainLengthAt = 6, ChainNextAt = 12, LeadingSpace = 4;

    private readonly bool byTransport;
    private readonly uint allocateBuffer, freeBuffer, allocateChain, appendToChain, freeChain;
    private uint receiveEvent, eventArgument, receiveData, dataArgument;

    // A packet for the host that found no message buffer free.
    private byte[]? waiting;

    private void ForgetReceivers()
    {
        receiveEvent = eventArgument = receiveData = dataArgument = 0;
        waiting = null;
    }

    // r_ble_hci_trans_cfg_hs(event function, its argument, data function, its argument): noted; then the library's own runs.
    private IEnumerable<FirmwareRequest> RegisterReceivers(HookContext context)
    {
        receiveEvent = context.Arguments[0];
        eventArgument = context.Arguments[1];
        receiveData = context.Arguments[2];
        dataArgument = context.Arguments[3];
        yield break;
    }

    // r_ble_hci_trans_hs_cmd_tx(uint8_t *command): the controller frees it.
    private IEnumerable<FirmwareRequest> SendCommand(HookContext context)
    {
        uint buffer = context.Arguments[0];
        if (Enabled) TakeFromHost([Command, .. chip.Read(buffer, CommandLengthAt + 1 + chip.Read8(buffer + CommandLengthAt))]);
        yield return HookContext.Call(freeBuffer, buffer);
        if (Enabled) yield return HookContext.Call(give, semaphore, 0, 0, 0);
        yield return HookContext.Return(0);
    }

    // r_ble_hci_trans_hs_acl_tx(struct os_mbuf *data): the controller frees it.
    private IEnumerable<FirmwareRequest> SendData(HookContext context)
    {
        uint chain = context.Arguments[0];
        if (Enabled)
        {
            var packet = new List<byte> { Data };
            for (uint part = chain; 0 != part; part = chip.Read32(part + ChainNextAt))
                packet.AddRange(chip.Read(chip.Read32(part), chip.Read8(part + ChainLengthAt) | chip.Read8(part + ChainLengthAt + 1) << 8));
            TakeFromHost([.. packet]);
        }
        yield return HookContext.Call(freeChain, chain);
        if (Enabled) yield return HookContext.Call(give, semaphore, 0, 0, 0);
        yield return HookContext.Return(0);
    }

    /// <summary>Hands the host what the controller has for it, on the controller's task.</summary>
    private IEnumerable<FirmwareRequest> HandOver(HookContext context)
    {
        while (Enabled && 0 != receiveEvent && (null != waiting || controller.TryReceive(out waiting)))
        {
            var packet = waiting;
            uint length = (uint)packet.Length - 1;
            bool isData = Data == packet[0];
            if (isData) yield return HookContext.Call(allocateChain, length, LeadingSpace);
            else yield return HookContext.Call(allocateBuffer, EventBuffer);
            uint buffer = context.Result;
            if (0 == buffer) yield break; // none is free: try again at the next tick
            waiting = null;
            ++PacketsToHost;
            Passed?.Invoke(true, packet);
            if (isData)
            {
                chip.Write(memory + PacketAt, packet.AsSpan(1));
                yield return HookContext.Call(appendToChain, buffer, memory + PacketAt, length);
                yield return HookContext.Call(receiveData, buffer, dataArgument);
            }
            else
            {
                chip.Write(buffer, packet.AsSpan(1));
                yield return HookContext.Call(receiveEvent, buffer, eventArgument);
            }
        }
    }
}
