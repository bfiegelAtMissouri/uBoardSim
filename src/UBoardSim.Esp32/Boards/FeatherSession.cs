// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Components;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// A Feather ESP32-S3 TFT on a computer's USB port, with a sensor on its STEMMA QT connector of each kind the course
/// uses (a BME280, a VL53L1X, an LSM6DSOX, a PMSA003I, and an LTR-390UV). <see cref="CircuitPythonFeather"/> runs CircuitPython on it, and
/// <see cref="FirmwareFeather"/> runs a program compiled for it.
/// </summary>
public abstract class FeatherSession
{
    public FeatherEsp32S3Tft Board { get; }

    public UsbComputer Computer { get; }

    /// <summary>The BME280, timed by the board's emulated clock.</summary>
    public Bme280 Environment { get; }

    /// <summary>The VL53L1X, timed by the board's emulated clock.</summary>
    public Vl53l1x Distance { get; }

    public Lsm6dsox Motion { get; } = new();

    public Pmsa003i AirQuality { get; } = new();

    /// <summary>The LTR-390UV, timed by the board's emulated clock.</summary>
    public Ltr390 Light { get; }

    /// <summary>Emulated time since power-on, in seconds.</summary>
    public double Seconds { get; private set; }

    /// <summary>Text the program wrote to the computer over USB, as it arrives: as a USB serial device, and, for a
    /// compiled program, through the USB Serial/JTAG port (Arduino's "Hardware CDC" USB mode, where the ROM's boot
    /// messages also appear).</summary>
    public event Action<string>? SerialReceived;

    /// <summary>Text UART0 sent, as it arrives. The ROM and the ESP-IDF bootloader write their messages there, on
    /// GPIO43 by default.</summary>
    public event Action<string>? UartReceived;

    readonly Decoder usbDecoder = Encoding.UTF8.GetDecoder(), jtagDecoder = Encoding.UTF8.GetDecoder();

    /// <param name="romElf">The ESP32-S3 mask ROM (<see cref="FirmwareStore.Esp32S3Rom"/>).</param>
    /// <param name="prepare">Fills the flash before the board starts.</param>
    /// <param name="serialJtag">Whether <see cref="SerialReceived"/> includes what the USB Serial/JTAG port sends.
    /// CircuitPython does not use it; the USB port is its own serial device.</param>
    /// <param name="layout">Which Feather; null for the Feather ESP32-S3 TFT.</param>
    /// <param name="sensors">Whether the sensors are on the STEMMA QT connector; on a breadboard, the parts placed
    /// there are the board's company instead.</param>
    /// <param name="mac">The board's MAC address; null for the default.</param>
    protected FeatherSession(byte[] romElf, Action<FeatherEsp32S3Tft> prepare, bool serialJtag,
        FeatherLayout? layout = null, bool sensors = true, byte[]? mac = null)
    {
        Board = new FeatherEsp32S3Tft(romElf, mac, layout);
        double Now() => (double)Board.Chip.Cycles / Esp32S3Peripherals.CpuHz;
        Environment = new Bme280(now: Now);
        Distance = new Vl53l1x(now: Now);
        Light = new Ltr390(Now);
        prepare(Board);
        if (sensors)
        {
            Board.AddI2cDevice(Environment);
            Board.AddI2cDevice(Distance);
            Board.AddI2cDevice(Motion);
            Board.AddI2cDevice(AirQuality);
            Board.AddI2cDevice(Light);
        }
        Board.Chip.ConsoleWritten += b => UartReceived?.Invoke(((char)b).ToString());
        if (serialJtag) Board.Chip.UsbConsoleWritten += packet => Decode(jtagDecoder, packet);
        Computer = new UsbComputer { Received = bytes => Decode(usbDecoder, bytes) };
        Board.PlugIn(Computer);
    }

    void Decode(Decoder decoder, byte[] bytes)
    {
        var chars = new char[decoder.GetCharCount(bytes, false)];
        decoder.GetChars(bytes, chars, false);
        if (0 < chars.Length) SerialReceived?.Invoke(new string(chars));
    }

    public void Run(double seconds)
    {
        Board.RunSeconds(seconds);
        Seconds += seconds;
        Wifi?.Poll();
        Bluetooth?.Poll();
    }

    /// <summary>The access point the program joins as a Wi-Fi station, once <see cref="EnableWifi"/> has put it
    /// up.</summary>
    public Network.VirtualAccessPoint? AccessPoint { get; private set; }

    /// <summary>The computer that joins the program's own access point, if it starts one.</summary>
    public Network.VirtualStation? Station { get; private set; }

    public Network.WifiBridge? Wifi { get; private set; }

    /// <summary>Puts up <paramref name="accessPoint"/> (by default one that takes any network name and password) for
    /// the program to join, and a computer to join the program's own access point if it starts one, using the
    /// program's symbol table (see <see cref="Network.WifiBridge"/>). Returns the names the table lacks, empty if the
    /// bridge is in place.</summary>
    public IReadOnlyList<string> EnableWifi(FirmwareSymbols symbols, Network.VirtualAccessPoint? accessPoint = null) =>
        EnableWifi(symbols, new Network.WirelessNetwork(accessPoint ?? new Network.VirtualAccessPoint()), new Network.VirtualStation());

    /// <summary>Puts the board on <paramref name="network"/>, which other boards may share, as the other overload puts
    /// it on one of its own. The computer joins the board's own access point only when something on it connects.</summary>
    public IReadOnlyList<string> EnableWifi(FirmwareSymbols symbols, Network.WirelessNetwork network) =>
        EnableWifi(symbols, network, new Network.VirtualStation { JoinsWhenAsked = true });

    private IReadOnlyList<string> EnableWifi(FirmwareSymbols symbols, Network.WirelessNetwork network, Network.VirtualStation station)
    {
        var bridge = new Network.WifiBridge(Network.RadioChip.Of(Board.Chip), symbols, network, station);
        if (0 < bridge.Missing.Count) return bridge.Missing;
        AccessPoint = network.Router;
        Station = station;
        Wifi = bridge;
        return [];
    }

    /// <summary>The board's Bluetooth, once <see cref="EnableBluetooth"/> has given it a controller.</summary>
    public Bluetooth.BluetoothBridge? Bluetooth { get; private set; }

    /// <summary>The board's Bluetooth address.</summary>
    public Bluetooth.BleAddress? BluetoothAddress { get; private set; }

    /// <summary>Gives the board's program a Bluetooth LE controller on <paramref name="air"/>, which other boards may share,
    /// using the program's symbol table. Returns the names the table lacks, empty if the controller is in place.</summary>
    public IReadOnlyList<string> EnableBluetooth(FirmwareSymbols symbols, Bluetooth.BleAir air)
    {
        if (!UBoardSim.Esp32.Bluetooth.BluetoothBridge.IsIn(symbols)) return ["esp_bt_controller_init"];
        // ESP-IDF gives Bluetooth the third of the chip's four addresses.
        byte[] address = [.. Network.RadioChip.Of(Board.Chip).Mac()];
        address[5] += 2;
        Array.Reverse(address);
        var missing = EnableBluetooth(symbols, new Bluetooth.BleController(air, address));
        if (0 == missing.Count) BluetoothAddress = UBoardSim.Esp32.Bluetooth.BleAddress.From(address, false);
        return missing;
    }

    /// <summary>Gives the board's program <paramref name="controller"/> as its Bluetooth LE controller: a radio of its own.
    /// </summary>
    public IReadOnlyList<string> EnableBluetooth(FirmwareSymbols symbols, Bluetooth.IHciController controller)
    {
        var bridge = new Bluetooth.BluetoothBridge(Network.RadioChip.Of(Board.Chip), symbols, controller);
        if (0 == bridge.Missing.Count) Bluetooth = bridge;
        return bridge.Missing;
    }

    /// <summary>Opens a TCP connection to the board's <paramref name="port"/>: from the access point the board joined,
    /// if it has, else from the computer on the board's own access point.</summary>
    public Network.VirtualTcp ConnectToBoard(ushort port) =>
        Network.WifiBridge.ConnectToBoard(Wifi!, AccessPoint!, Station!, port);

    /// <summary>Types text at the serial console (a Ctrl-C is "\x03"): to the program's USB serial device, and to the
    /// USB Serial/JTAG port, whichever the program reads.</summary>
    public void Type(string text)
    {
        Computer.Type(text);
        Board.Chip.Bus.Peripherals.UsbSerialJtag.HostInput(Encoding.UTF8.GetBytes(text));
    }
}

/// <summary>A Feather ESP32-S3 TFT running a program compiled for it: an Arduino sketch, a PlatformIO project, or an
/// ESP-IDF application, written into flash as <see cref="FlashLoader"/> plans.</summary>
public sealed class FirmwareFeather : FeatherSession
{
    public FlashPlan Plan { get; }

    /// <param name="layout">Which Feather; null for the Feather ESP32-S3 TFT.</param>
    /// <param name="sensors">Whether the sensors are on the STEMMA QT connector.</param>
    /// <param name="mac">The board's MAC address; null for the default.</param>
    public FirmwareFeather(byte[] romElf, FlashPlan plan, FeatherLayout? layout = null, bool sensors = true,
        byte[]? mac = null) : base(romElf, board =>
    {
        foreach (var part in plan.Parts) board.LoadFlash(part.Offset, part.Data);
    }, true, layout, sensors, mac) => Plan = plan;
}
