// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Esp32.Bluetooth;

/// <summary>
/// Gives a program running on an ESP32-S3, ESP32-C3, or ESP32-C6 a Bluetooth LE controller, in place of Espressif's, whose radio is not simulated.
/// The program's own host (NimBLE or Bluedroid, as Arduino, ESP-IDF, and CircuitPython build them) runs as it would, down to
/// the controller's functions in esp_bt.h: <c>esp_vhci_host_send_packet</c> and the rest pass the packets of the Host
/// Controller Interface to an <see cref="IHciController"/>, and its packets go to the function the host registered, on a task
/// of the controller's, as Espressif's does. The task is made at <c>esp_bt_controller_init</c>, with the name, priority, and
/// stack of Espressif's, and begins at its function, <c>btdm_controller_task</c>, which is not run.
/// <para>An ESP32-C6's controller is another library, with other functions: see BluetoothBridge.Transport.cs.</para>
/// This needs the program's symbol table (see <see cref="WifiBridge"/>).
/// </summary>
public sealed partial class BluetoothBridge
{
    private const uint InvalidState = 0x103; // ESP_ERR_INVALID_STATE

    // ESP_TASK_BT_CONTROLLER_PRIO and _STACK.
    private const uint TaskPriority = 23, TaskStack = 3584;

    // What the bridge keeps in the program's memory: the task's handle and name, and the packet being handed over.
    private const uint HandleAt = 0, NameAt = 4, PacketAt = 32, MemorySize = 32 + 1100;

    // esp_power_level_t: 3 dB a step; ESP_PWR_LVL_P9, what the controller starts with.
    private const uint StartPowerLevel = 11;

    /// <summary>esp_bt_controller_status_t.</summary>
    private enum ControllerStatus : uint { Idle, Initialized, Enabled }

    private readonly RadioChip chip;
    private readonly FirmwareHooks hooks;
    private readonly IHciController controller;
    private readonly uint malloc, free, createTask, deleteTask, createSemaphore, deleteSemaphore, give, take, taskFunction;
    private readonly Dictionary<uint, uint> powerLevels = [];
    private ControllerStatus status;
    private uint memory, semaphore, receive, sendAvailable;
    private bool ending, tookPacket;

    /// <summary>The symbols the bridge needs, of which the program's table lacks one or more; empty if it has them
    /// all. A program without Bluetooth lacks the first.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>Whether a program's table has the Bluetooth controller's functions: Bluetooth is in the program.</summary>
    public static bool IsIn(FirmwareSymbols symbols) => symbols.TryGet("esp_bt_controller_init", out _);

    /// <summary>Whether the program has started the controller.</summary>
    public bool Enabled => ControllerStatus.Enabled == status;

    /// <summary>The packets passed each way, for tests and the status line.</summary>
    public int PacketsFromHost { get; private set; }

    public int PacketsToHost { get; private set; }

    /// <summary>Each packet, with whether it goes to the host.</summary>
    public event Action<bool, byte[]>? Passed;

    public BluetoothBridge(RadioChip chip, FirmwareSymbols symbols, IHciController controller)
    {
        this.chip = chip;
        this.controller = controller;
        hooks = new FirmwareHooks(chip.Cores, chip.Read8);
        hooks.AddReturnCandidates(symbols, chip);
        var missing = new List<string>();
        uint Need(string name)
        {
            if (symbols.TryGet(name, out uint address)) return address;
            missing.Add(name);
            return 0;
        }
        // A program's build leaves out what it does not call.
        void Optional(string name, Func<HookContext, IEnumerable<FirmwareRequest>> routine)
        {
            if (symbols.TryGet(name, out uint address)) hooks.Hook(address, routine);
        }
        byTransport = symbols.TryGet(TransportSymbol, out _);
        uint init = Need(byTransport ? TransportSymbol : "esp_bt_controller_init"), enable = Need(byTransport ? "r_ble_controller_enable" : "esp_bt_controller_enable");
        uint send = Need(byTransport ? "r_ble_hci_trans_hs_cmd_tx" : "esp_vhci_host_send_packet");
        uint register = Need(byTransport ? "r_ble_hci_trans_cfg_hs" : "esp_vhci_host_register_callback");
        taskFunction = Need(byTransport ? "r_ble_ll_task" : "btdm_controller_task");
        malloc = Need("malloc");
        free = Need("free");
        createTask = Need("xTaskCreatePinnedToCore");
        deleteTask = Need("vTaskDelete");
        createSemaphore = Need("xQueueCreateCountingSemaphore");
        deleteSemaphore = Need("vQueueDelete");
        give = Need("xQueueGenericSend");
        take = Need("xQueueSemaphoreTake");
        if (byTransport)
        {
            allocateBuffer = Need("r_ble_hci_trans_buf_alloc");
            freeBuffer = Need("r_ble_hci_trans_buf_free");
            allocateChain = Need("r_os_msys_get_pkthdr");
            appendToChain = Need("r_os_mbuf_append");
            freeChain = Need("r_os_mbuf_free_chain");
        }
        Missing = missing;
        if (0 < missing.Count) return;
        hooks.Hook(init, Initialize);
        hooks.Hook(enable, Enable);
        hooks.Hook(taskFunction, RunTask);
        if (byTransport)
        {
            hooks.Hook(send, SendCommand);
            hooks.Hook(register, RegisterReceivers);
            Optional("r_ble_hci_trans_hs_acl_tx", SendData);
            Optional("r_ble_controller_disable", Disable);
            Optional("r_ble_ll_deinit", Deinitialize);
            Optional("r_esp_ble_ll_set_public_addr", _ => [HookContext.Return(0)]);
        }
        else
        {
            hooks.Hook(send, Send);
            hooks.Hook(register, Register);
            Optional("esp_bt_controller_disable", Disable);
            Optional("esp_bt_controller_deinit", Deinitialize);
            Optional("esp_bt_controller_get_status", _ => [HookContext.Return((uint)status)]);
            Optional("esp_vhci_host_check_send_available", _ => [HookContext.Return(Enabled ? 1u : 0u)]);
        }
        Optional("esp_ble_tx_power_set", context => SetPower(context, context.Arguments[1]));
        Optional("esp_ble_tx_power_get", GetPower);
        Optional("esp_ble_tx_power_set_enhanced", context => SetPower(context, context.Arguments[2]));
        Optional("esp_ble_tx_power_get_enhanced", GetPower);
        // Settings of the radio's that change nothing here, and would reach for the controller's own memory.
        foreach (string name in new[]
        {
            "esp_bt_sleep_enable", "esp_bt_sleep_disable", "esp_bt_controller_is_sleeping", "esp_bt_controller_wakeup_request",
            "esp_ble_scan_dupilcate_list_flush", "esp_ble_dis_privacy_err_report", "esp_ble_disable_adv_delay",
            "esp_ble_enable_scan_forever", "esp_ble_switch_phy_coded", "esp_bt_h4tl_eif_io_event_notify",
        })
        {
            Optional(name, _ => [HookContext.Return(0)]);
        }
        chip.OnReboot(() =>
        {
            hooks.Clear();
            controller.PowerOff();
            powerLevels.Clear();
            status = ControllerStatus.Idle;
            memory = semaphore = receive = sendAvailable = 0;
            ending = tookPacket = false;
            ForgetReceivers();
        });
    }

    /// <summary>Runs the radio up to the chip's time. Called about every millisecond of it.</summary>
    public void Poll()
    {
        if (Enabled) controller.Run(chip.Seconds());
    }

    // esp_bt_controller_init(esp_bt_controller_config_t *cfg)
    private IEnumerable<FirmwareRequest> Initialize(HookContext context)
    {
        if (ControllerStatus.Idle != status)
        {
            yield return HookContext.Return(InvalidState);
            yield break;
        }
        yield return HookContext.Call(malloc, MemorySize);
        memory = context.Result;
        if (0 == memory)
        {
            yield return HookContext.Return(0x101); // ESP_ERR_NO_MEM
            yield break;
        }
        yield return HookContext.Call(createSemaphore, 1, 0); // the most it counts, and what it starts with
        semaphore = context.Result;
        if (0 == semaphore)
        {
            yield return HookContext.Call(free, memory);
            yield return HookContext.Return(0x101);
            yield break;
        }
        chip.Write(memory + NameAt, "btController\0"u8);
        ending = false;
        // xTaskCreatePinnedToCore(function, name, stack, parameter, priority, handle, core)
        yield return HookContext.Call(createTask, taskFunction, memory + NameAt, TaskStack, 0, TaskPriority, memory + HandleAt, 0);
        if (1 != context.Result)
        {
            yield return HookContext.Call(deleteSemaphore, semaphore);
            yield return HookContext.Call(free, memory);
            yield return HookContext.Return(0x101);
            yield break;
        }
        status = ControllerStatus.Initialized;
        yield return HookContext.Return(0);
    }

    private IEnumerable<FirmwareRequest> Enable(HookContext context)
    {
        if (ControllerStatus.Initialized != status)
        {
            yield return HookContext.Return(InvalidState);
            yield break;
        }
        status = ControllerStatus.Enabled;
        yield return HookContext.Return(0);
    }

    private IEnumerable<FirmwareRequest> Disable(HookContext context)
    {
        if (ControllerStatus.Enabled != status)
        {
            yield return HookContext.Return(InvalidState);
            yield break;
        }
        controller.PowerOff();
        status = ControllerStatus.Initialized;
        yield return HookContext.Return(0);
    }

    private IEnumerable<FirmwareRequest> Deinitialize(HookContext context)
    {
        if (ControllerStatus.Initialized != status)
        {
            yield return HookContext.Return(InvalidState);
            yield break;
        }
        ending = true; // the task frees its memory and ends
        status = ControllerStatus.Idle;
        yield return HookContext.Call(give, semaphore, 0, 0, 0);
        yield return HookContext.Return(0);
    }

    // esp_vhci_host_register_callback(const esp_vhci_host_callback_t *callback): two functions, for "you may send again" and
    // for a packet to the host.
    private IEnumerable<FirmwareRequest> Register(HookContext context)
    {
        uint callback = context.Arguments[0];
        if (!Enabled || 0 == callback)
        {
            yield return HookContext.Return(0xFFFF_FFFF); // ESP_FAIL
            yield break;
        }
        sendAvailable = chip.Read32(callback);
        receive = chip.Read32(callback + 4);
        yield return HookContext.Return(0);
    }

    // esp_vhci_host_send_packet(uint8_t *data, uint16_t len)
    private IEnumerable<FirmwareRequest> Send(HookContext context)
    {
        if (Enabled)
        {
            TakeFromHost(chip.Read(context.Arguments[0], (int)(context.Arguments[1] & 0xFFFF)));
            yield return HookContext.Call(give, semaphore, 0, 0, 0);
        }
        yield return HookContext.Return(0);
    }

    private void TakeFromHost(byte[] packet)
    {
        ++PacketsFromHost;
        Passed?.Invoke(false, packet);
        controller.Run(chip.Seconds());
        controller.Send(packet);
        tookPacket = true;
    }

    private const double LongestHold = 0.0015;

    private double heldFrom = double.PositiveInfinity;

    // The controller's task: it waits for a packet of the host's, or a tick, and hands over what the controller has.
    private IEnumerable<FirmwareRequest> RunTask(HookContext context)
    {
        uint own = memory, wake = semaphore;
        while (!ending)
        {
            Poll();
            // Whoever sent the last packet may send another: NimBLE waits for that before each.
            if (tookPacket && Enabled && 0 != sendAvailable)
            {
                tookPacket = false;
                yield return HookContext.Call(sendAvailable);
            }
            // A real controller hands over each packet as it comes, 0.5 ms apart in one connection event. This task looks once a
            // tick, so a program would have up to a whole tick between two of them: they are handed over together.
            double now = chip.Seconds();
            if (!controller.InEvent) heldFrom = double.PositiveInfinity;
            else if (now < heldFrom) heldFrom = now;
            bool held = controller.InEvent && LongestHold > now - heldFrom;
            if (byTransport && !held)
                foreach (var request in HandOver(context)) yield return request;
            while (!held && Enabled && 0 != receive && controller.TryReceive(out var packet))
            {
                ++PacketsToHost;
                Passed?.Invoke(true, packet);
                chip.Write(own + PacketAt, packet);
                yield return HookContext.Call(receive, own + PacketAt, (uint)packet.Length);
            }
            yield return HookContext.Call(take, wake, 1); // for a tick at most
        }
        yield return HookContext.Call(deleteSemaphore, wake);
        yield return HookContext.Call(free, own);
        yield return HookContext.Call(deleteTask, 0);
    }

    private IEnumerable<FirmwareRequest> SetPower(HookContext context, uint level)
    {
        powerLevels[context.Arguments[0]] = level;
        yield return HookContext.Return(0);
    }

    private IEnumerable<FirmwareRequest> GetPower(HookContext context)
    {
        yield return HookContext.Return(powerLevels.GetValueOrDefault(context.Arguments[0], StartPowerLevel));
    }
}
