// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.Bluetooth;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Esp32.Boards;

/// <summary>An ESP32 board's Wi-Fi and Bluetooth: what stands in for its radio, at the functions of the program that lead to
/// it, found in the program's symbol table.</summary>
public sealed class BoardRadio(RadioChip chip)
{
    /// <summary>The access point the program joins as a Wi-Fi station, once <see cref="EnableWifi(FirmwareSymbols,
    /// VirtualAccessPoint?)"/> has put it up.</summary>
    public VirtualAccessPoint? AccessPoint { get; private set; }

    /// <summary>The computer that joins the program's own access point, if it starts one.</summary>
    public VirtualStation? Station { get; private set; }

    public WifiBridge? Wifi { get; private set; }

    /// <summary>The board's Bluetooth, once <see cref="EnableBluetooth(FirmwareSymbols, BleAir)"/> has given it a
    /// controller.</summary>
    public BluetoothBridge? Bluetooth { get; private set; }

    /// <summary>The board's Bluetooth address.</summary>
    public BleAddress? BluetoothAddress { get; private set; }

    /// <summary>Runs both up to the chip's time. Called about every millisecond of it.</summary>
    public void Poll()
    {
        Wifi?.Poll();
        Bluetooth?.Poll();
    }

    /// <summary>Puts up <paramref name="accessPoint"/> (by default one that takes any network name and password) for
    /// the program to join, and a computer to join the program's own access point if it starts one, using the
    /// program's symbol table (see <see cref="WifiBridge"/>). Returns the names the table lacks, empty if the
    /// bridge is in place.</summary>
    public IReadOnlyList<string> EnableWifi(FirmwareSymbols symbols, VirtualAccessPoint? accessPoint = null) =>
        EnableWifi(symbols, new WirelessNetwork(accessPoint ?? new VirtualAccessPoint()), new VirtualStation());

    /// <summary>Puts the board on <paramref name="network"/>, which other boards may share, as the other overload puts
    /// it on one of its own. The computer joins the board's own access point only when something on it connects.</summary>
    public IReadOnlyList<string> EnableWifi(FirmwareSymbols symbols, WirelessNetwork network) =>
        EnableWifi(symbols, network, new VirtualStation { JoinsWhenAsked = true });

    private IReadOnlyList<string> EnableWifi(FirmwareSymbols symbols, WirelessNetwork network, VirtualStation station)
    {
        var bridge = new WifiBridge(chip, symbols, network, station);
        if (0 < bridge.Missing.Count) return bridge.Missing;
        AccessPoint = network.Router;
        Station = station;
        Wifi = bridge;
        return [];
    }

    /// <summary>Gives the board's program a Bluetooth LE controller on <paramref name="air"/>, which other boards may share,
    /// using the program's symbol table. Returns the names the table lacks, empty if the controller is in place.</summary>
    public IReadOnlyList<string> EnableBluetooth(FirmwareSymbols symbols, BleAir air)
    {
        if (!BluetoothBridge.IsIn(symbols)) return ["esp_bt_controller_init"];
        // ESP-IDF gives Bluetooth the third of the chip's four addresses.
        byte[] address = [.. chip.Mac()];
        address[5] += 2;
        Array.Reverse(address);
        var missing = EnableBluetooth(symbols, new BleController(air, address));
        if (0 == missing.Count) BluetoothAddress = BleAddress.From(address, false);
        return missing;
    }

    /// <summary>Gives the board's program <paramref name="controller"/> as its Bluetooth LE controller: a radio of its own.
    /// </summary>
    public IReadOnlyList<string> EnableBluetooth(FirmwareSymbols symbols, IHciController controller)
    {
        var bridge = new BluetoothBridge(chip, symbols, controller);
        if (0 == bridge.Missing.Count) Bluetooth = bridge;
        return bridge.Missing;
    }

    /// <summary>Opens a TCP connection to the board's <paramref name="port"/>: from the access point the board joined,
    /// if it has, else from the computer on the board's own access point.</summary>
    public VirtualTcp ConnectToBoard(ushort port) => WifiBridge.ConnectToBoard(Wifi!, AccessPoint!, Station!, port);
}
