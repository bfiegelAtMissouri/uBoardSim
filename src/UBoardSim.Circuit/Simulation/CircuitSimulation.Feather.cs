// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The Adafruit Feather ESP32-S3 TFT and Reverse TFT in a design, run as the XIAO is (see CircuitSimulation.Esp.cs):
/// the header pins wired to something drive their nets from the ESP32-S3's pads and read them back, A0 to A5 and the
/// other ADC pins read their nets' voltages, and the Serial Monitor is the board's USB serial port. Its program is a
/// CircuitPython file (code.py, with a lib folder beside it copied to the CIRCUITPY drive), run by CircuitPython
/// 10.3.2 for the board, or a program compiled for the board (Arduino's .ino.merged.bin, ESP-IDF's flasher_args.json).
/// The board's TFT, NeoPixel, buttons, and pull-ups on SCL and SDA are the part's own; nothing is on its STEMMA QT
/// connector.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>A Feather ESP32-S3 board in the design.</summary>
    private sealed class FeatherInCircuit(string id, FeatherSession session) : EspInCircuit(id)
    {
        public FeatherSession Session { get; } = session;

        private ulong origin;

        private Esp32S3 Chip => Session.Board.Chip;

        public override double TimeSeconds => (Chip.Cycles - origin) / (double)Esp32S3Peripherals.CpuHz - EdgeAge;

        public override bool Halted => Chip.Execution.Halted;

        protected override UBoardSim.Esp32.Peripherals.Gpio Gpio => Chip.Bus.Peripherals.Gpio;

        protected override uint Pad(int gpio) => Chip.Bus.Peripherals.IoMux.Read(0x04 + 4 * (uint)gpio);

        protected override int DriveMilliamps(int gpio) => Chip.Bus.Peripherals.DriveMilliamps(gpio);

        protected override void MarkInterrupts() => Chip.Bus.InterruptsDirty = true;

        protected override void BringPeripheralsUp() => Chip.Bus.FlushTicks();

        // The access point's and its clients' timers (DHCP, TCP) and Bluetooth's connections, in the board's time.
        private const ulong RadioPollCycles = Esp32S3Peripherals.CpuHz / 1000;

        private ulong nextRadioPoll;

        protected override void RunRound()
        {
            // An idle chip skips no further than its turn, and one whose LEDC waves are on the nets moves them each turn.
            double left = (Limit - TimeSeconds) * Esp32S3Peripherals.CpuHz;
            Chip.IdleChunk = (ulong)Math.Clamp(left, 64, 4096);
            Chip.RunRound();
            if (nextRadioPoll <= Chip.Cycles)
            {
                nextRadioPoll = Chip.Cycles + RadioPollCycles;
                bool waves = false;
                for (uint channel = 0; Chip.Bus.Peripherals.Ledc.Layout.Channels > channel && !waves; ++channel)
                {
                    waves = Gpio.Watched(Chip.Bus.Peripherals.Ledc.Layout.Signal0 + channel);
                }
                Chip.PeripheralsEveryTurn = waves;
                Session.Wifi?.Poll();
                Session.Bluetooth?.Poll();
            }
        }

        /// <summary>The board's 10 kΩ pull-ups on SCL and SDA, where those pins are wired: powered by the regulator that
        /// TFT_I2C_POWER switches on (Adafruit's schematics).</summary>
        public readonly List<Driver> I2cPullUps = [];

        private bool? pullUpsOn;

        protected override void UpdateBoardParts()
        {
            if (0 == I2cPullUps.Count)
            {
                return;
            }
            bool on = true == Session.Board.OutputLevel(Session.Board.Layout.TftI2cPower);
            if (on == pullUpsOn)
            {
                return;
            }
            pullUpsOn = on;
            foreach (var pullUp in I2cPullUps)
            {
                if (on)
                {
                    pullUp.Drive(Xiao3V3Volts, FeatherI2cPullUpOhms);
                }
                else
                {
                    pullUp.Release();
                }
            }
        }

        public override void PowerOn()
        {
            origin = Chip.Cycles;
            Reconnect();
        }
    }

    private UBoardSim.Esp32.Network.WirelessNetwork? wifiNetwork;

    /// <summary>The Wi-Fi the design's boards share: a router that leads to this computer's network, under the design's
    /// network name and password (any, if it has none), and the boards' own access points.</summary>
    public UBoardSim.Esp32.Network.WirelessNetwork WifiNetwork => wifiNetwork ??= new(
        Project.Wifi is { Name.Length: > 0 } wifi
            ? new UBoardSim.Esp32.Network.VirtualAccessPoint { Ssid = wifi.Name, Password = 0 == wifi.Password.Length ? null : wifi.Password }
            : new UBoardSim.Esp32.Network.VirtualAccessPoint());

    /// <summary>The Bluetooth LE radio channel the design's boards share.</summary>
    public UBoardSim.Esp32.Bluetooth.BleAir BluetoothAir { get; } = new();

    // A real radio, until the first board whose program has Bluetooth takes it.
    private UBoardSim.Esp32.Bluetooth.IHciController? freeBluetoothRadio;

    /// <summary>The board that has the real Bluetooth radio, by part id; null for none.</summary>
    public string? BluetoothRadioBoard { get; private set; }

    /// <summary>Gives a board its Bluetooth controller: the real radio if it is free, else one on the design's air. Each
    /// function returns whether the board's program took it.</summary>
    private void GiveBluetooth(string id, Func<UBoardSim.Esp32.Bluetooth.IHciController, bool> radio, Func<UBoardSim.Esp32.Bluetooth.BleAir, bool> onAir)
    {
        if (freeBluetoothRadio is { } free && radio(free))
        {
            freeBluetoothRadio = null;
            BluetoothRadioBoard = id;
            return;
        }
        onAir(BluetoothAir);
    }

    /// <summary>Offers a board's Bluetooth services through this computer's own Bluetooth, for as long as the design runs or
    /// until the gateway is disposed.</summary>
    public UBoardSim.Esp32.Bluetooth.BluetoothGateway OfferBluetooth(UBoardSim.Esp32.Bluetooth.IComputerBluetooth computer)
    {
        var gateway = new UBoardSim.Esp32.Bluetooth.BluetoothGateway(BluetoothAir, computer, address =>
            Feathers.Values.FirstOrDefault(session => address == session.BluetoothAddress)?.Board.PressReset());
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

    /// <summary>The Feathers' pull-up resistors on SCL and SDA.</summary>
    public const double FeatherI2cPullUpOhms = 10_000;

    /// <summary>The CircuitPython release for a Feather.</summary>
    public static FirmwareFile CircuitPythonFor(FeatherLayout layout) => FeatherLayout.ReverseTft == layout
        ? FirmwareStore.CircuitPythonFeatherS3ReverseTft
        : FirmwareStore.CircuitPythonFeatherS3Tft;

    /// <summary>Whether a program file is CircuitPython code rather than a compiled program.</summary>
    public static bool IsCircuitPythonCode(string program) =>
        program.EndsWith(".py", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    private void AddFeather(PartInstance part, FeatherLayout layout)
    {
        string boardName = layout.Name;
        if (espFirmware?.Invoke(FirmwareStore.Esp32S3Rom) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the ESP32-S3's mask ROM is not available, so the board does nothing. Running " +
                "the design downloads it.");
            return;
        }
        // Each board has a MAC address of its own; a chip uses four in a row.
        byte[] mac = [0x7C, 0xDF, 0xA1, 0x00, (byte)(esps.Count / 16), (byte)(esps.Count % 16 * 16 + 1)];
        FeatherSession? session = null;
        if (null == part.Program)
        {
            Warnings.Add($"{part.Id} has no program. Program > Load program gives it a CircuitPython code.py, or a " +
                $"program compiled for the {boardName} (Arduino's .ino.merged.bin, or ESP-IDF's flasher_args.json).");
        }
        else if (!File.Exists(ProgramPath(part.Program)))
        {
            Warnings.Add($"{part.Id}'s program {part.Program} was not found.");
        }
        else if (IsCircuitPythonCode(part.Program))
        {
            var firmware = CircuitPythonFor(layout);
            if (espFirmware.Invoke(firmware) is not { } image)
            {
                Warnings.Add($"{part.Id}: {firmware.Description} is not available, so the board does nothing. Running " +
                    "the design downloads it.");
                return;
            }
            try
            {
                session = new CircuitPythonFeather(rom, image, DriveFiles(ProgramPath(part.Program)), null, layout, false, mac);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Warnings.Add($"{part.Id}'s program {part.Program} cannot be loaded: {e.Message}");
            }
        }
        else
        {
            try
            {
                var plan = FlashLoader.FromFile(ProgramPath(part.Program), EspChip.Esp32S3, FeatherEsp32S3Tft.FlashSize);
                session = new FirmwareFeather(rom, plan, layout, false, mac);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
            {
                Warnings.Add($"{part.Id}'s program {part.Program} cannot be loaded: {e.Message}");
            }
        }
        // With no program, the chip runs its ROM over an erased flash, as a blank board does.
        session ??= new FirmwareFeather(rom, new FlashPlan([], "an erased flash"), layout, false, mac);
        // The board's Wi-Fi, on the design's network, and its Bluetooth. A compiled program needs its symbol table beside it (sketch.ino.elf).
        if (session is CircuitPythonFeather python)
        {
            python.EnableWifi(WifiNetwork);
            GiveBluetooth(part.Id, python.EnableBluetooth, python.EnableBluetooth);
        }
        else if (null != part.Program && FirmwareSymbols.Beside(ProgramPath(part.Program)) is { } symbols)
        {
            session.EnableWifi(symbols, WifiNetwork);
            GiveBluetooth(part.Id, radio => 0 == session.EnableBluetooth(symbols, radio).Count, air => 0 == session.EnableBluetooth(symbols, air).Count);
        }
        var board = session.Board;
        var esp = new FeatherInCircuit(part.Id, session);
        esps[part.Id] = esp;
        roundBoards.Add(esp);
        behaviors[part.Id] = session;
        foreach (var (name, gpio) in layout.HeaderPins)
        {
            var partPin = new PinRef(part.Id, name);
            if (!IsWired(partPin))
            {
                continue; // nothing on the net to drive or to read
            }
            var node = NodeOf(partPin);
            var level = Esp32C3Gpio.Input(node);
            esp.WiredPins.Add((gpio, Network.Add(new Driver(node)), level));
            level.Changed += signal => esp.Apply(gpio, signal.Level);
            node.Changed += changed => board.SetVoltage(gpio, changed.Volts);
            analogUpdates.Add(() => board.SetVoltage(gpio, node.Volts));
            if (layout.Scl == gpio || layout.Sda == gpio)
            {
                esp.I2cPullUps.Add(Network.Add(new Driver(node)));
            }
        }
        board.Chip.Rebooted += esp.Reconnect;
        // The Serial Monitor: the board's USB port, where CircuitPython's REPL and an Arduino sketch's Serial are.
        var serial = new ByteSerialConnection(text => session.Type(text));
        session.SerialReceived += text =>
        {
            foreach (byte value in Encoding.UTF8.GetBytes(text))
            {
                serial.Receive(value);
            }
        };
        terminals[part.Id] = serial;
        Terminal ??= serial;
    }

    /// <summary>
    /// The CIRCUITPY drive's files for a CircuitPython program: the program as code.py, and settings.toml (the Wi-Fi
    /// network's name and password, among others) and the files of the lib folder beside it, as a student's copy of the
    /// drive holds them.
    /// </summary>
    private static Dictionary<string, byte[]> DriveFiles(string program)
    {
        var files = new Dictionary<string, byte[]> { ["code.py"] = File.ReadAllBytes(program) };
        string folder = Path.GetDirectoryName(Path.GetFullPath(program)) ?? "";
        string settings = Path.Combine(folder, "settings.toml");
        if (File.Exists(settings))
        {
            files["settings.toml"] = File.ReadAllBytes(settings);
        }
        string lib = Path.Combine(folder, "lib");
        if (Directory.Exists(lib))
        {
            foreach (string path in Directory.EnumerateFiles(lib, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(Path.GetDirectoryName(lib)!, path).Replace('\\', '/');
                files[relative] = File.ReadAllBytes(path);
            }
        }
        return files;
    }
}
