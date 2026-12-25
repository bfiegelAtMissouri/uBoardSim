// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Bluetooth;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Circuit.Simulation;

/// <summary>The Wi-Fi and Bluetooth the design's ESP32 boards share.</summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The Wi-Fi and Bluetooth of every ESP32 board that runs, by part id.</summary>
    public IReadOnlyDictionary<string, BoardRadio> EspRadios => esps.Where(pair => null != pair.Value.Radio)
        .ToDictionary(pair => pair.Key, pair => pair.Value.Radio!);

    private WirelessNetwork? wifiNetwork;

    /// <summary>The Wi-Fi the design's boards share: a router that leads to this computer's network, under the design's
    /// network name and password (any, if it has none), and the boards' own access points.</summary>
    public WirelessNetwork WifiNetwork => wifiNetwork ??= new(
        Project.Wifi is { Name.Length: > 0 } wifi
            ? new VirtualAccessPoint { Ssid = wifi.Name, Password = 0 == wifi.Password.Length ? null : wifi.Password }
            : new VirtualAccessPoint());

    /// <summary>The Bluetooth LE radio channel the design's boards share.</summary>
    public BleAir BluetoothAir { get; } = new();

    /// <summary>The 802.15.4 band, for Zigbee and Thread, that the design's ESP32-C6 chips share.</summary>
    public Ieee802154Air Ieee802154Air { get; } = new();

    // A real radio, until the first board whose program has Bluetooth takes it.
    private IHciController? freeBluetoothRadio;

    /// <summary>The board that has the real Bluetooth radio, by part id; null for none.</summary>
    public string? BluetoothRadioBoard { get; private set; }

    /// <summary>Gives a board its Bluetooth controller: the real radio if it is free, else one on the design's air. Each
    /// function returns whether the board's program took it.</summary>
    private void GiveBluetooth(string id, Func<IHciController, bool> radio, Func<BleAir, bool> onAir)
    {
        if (freeBluetoothRadio is { } free && radio(free))
        {
            freeBluetoothRadio = null;
            BluetoothRadioBoard = id;
            return;
        }
        onAir(BluetoothAir);
    }

    /// <summary>Gives a compiled program Wi-Fi on the design's network and Bluetooth, as far as it has them, by its symbol
    /// table.</summary>
    private void GiveRadio(string id, BoardRadio board, FirmwareSymbols symbols)
    {
        board.EnableWifi(symbols, WifiNetwork);
        GiveBluetooth(id, radio => 0 == board.EnableBluetooth(symbols, radio).Count, air => 0 == board.EnableBluetooth(symbols, air).Count);
    }

    /// <summary>A MAC address for the next board, of its own; a chip uses four in a row.</summary>
    private byte[] NextMac() => [0x7C, 0xDF, 0xA1, 0x00, (byte)(esps.Count / 16), (byte)(esps.Count % 16 * 16 + 1)];

    /// <summary>Offers a board's Bluetooth services through this computer's own Bluetooth, for as long as the design runs or
    /// until the gateway is disposed.</summary>
    public BluetoothGateway OfferBluetooth(IComputerBluetooth computer)
    {
        var gateway = new BluetoothGateway(BluetoothAir, computer, address =>
            esps.Values.FirstOrDefault(esp => null != esp.Radio && address == esp.Radio.BluetoothAddress)?.PressReset());
        const double StepSeconds = 0.001;
        void Step()
        {
            if (!gateway.Disposed)
            {
                gateway.Run(Time);
                After(StepSeconds, Step);
            }
        }
        After(StepSeconds, Step);
        return gateway;
    }
}
