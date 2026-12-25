// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.PythonDebug;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The Adafruit Feather ESP32-S3 TFT and Reverse TFT in a design, run as the XIAO is (see CircuitSimulation.Esp.cs):
/// the header pins wired to something drive their nets from the ESP32-S3's pads and read them back, A0 to A5 and the
/// other ADC pins read their nets' voltages, and the Serial Monitor is the board's USB serial port. Its program is a
/// CircuitPython file (code.py, with a lib folder beside it copied to the CIRCUITPY drive), run by CircuitPython
/// 10.3.2 for the board, or a program compiled for the board (Arduino's .ino.merged.bin, ESP-IDF's flasher_args.json).
/// The board's TFT, NeoPixel, buttons, and pull-ups on SCL and SDA are the part's own; its STEMMA QT
/// socket takes a cable, whose power comes from the regulator that TFT_I2C_POWER turns on.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>A Feather ESP32-S3 board in the design.</summary>
    private sealed class FeatherInCircuit(string id, FeatherSession session) : S3InCircuit(id, session.Board.Chip)
    {
        public FeatherSession Session { get; } = session;

        public override bool Halted => base.Halted || true == Python?.Paused;

        /// <summary>The debugger of the board's CircuitPython program, when it has one.</summary>
        public PythonMailbox? Python { get; init; }

        public override BoardRadio Radio => Session.Radio;

        public override void PressReset() => Session.Board.PressReset();

        protected override bool LooksAtEachRound => null != Python;

        protected override void RunRound()
        {
            base.RunRound();
            Python?.Poll();
        }

        /// <summary>The board's 10 kΩ pull-ups on SCL and SDA, where those pins are wired: powered by the regulator that
        /// TFT_I2C_POWER switches on (Adafruit's schematics).</summary>
        public readonly List<Driver> I2cPullUps = [];

        /// <summary>The STEMMA QT socket's supply, from the same regulator, where a cable is in the socket.</summary>
        public Driver? SocketSupply { get; set; }

        private bool? regulatorOn;

        protected override void UpdateBoardParts()
        {
            if (0 == I2cPullUps.Count && null == SocketSupply)
            {
                return;
            }
            bool on = Powered && true == Session.Board.OutputLevel(Session.Board.Layout.TftI2cPower);
            if (on == regulatorOn)
            {
                return;
            }
            regulatorOn = on;
            if (on) SocketSupply?.Drive(Xiao3V3Volts, FeatherSocketSupplyOhms);
            else SocketSupply?.Release();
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
    }

    /// <summary>The output resistance taken for the regulator of a Feather's STEMMA QT socket.</summary>
    public const double FeatherSocketSupplyOhms = 0.1;

    /// <summary>The Feathers' pull-up resistors on SCL and SDA.</summary>
    public const double FeatherI2cPullUpOhms = 10_000;

    /// <summary>The CircuitPython release for a Feather.</summary>
    public static FirmwareFile CircuitPythonFor(FeatherLayout layout) => FeatherLayout.ReverseTft == layout
        ? FirmwareStore.CircuitPythonFeatherS3ReverseTft
        : FirmwareStore.CircuitPythonFeatherS3Tft;

    /// <summary>Whether a program file is CircuitPython code rather than a compiled program.</summary>
    public static bool IsCircuitPythonCode(string program) =>
        program.EndsWith(".py", StringComparison.OrdinalIgnoreCase) || program.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    private readonly bool debugPython;

    private readonly Dictionary<string, PythonMailbox> pythonPrograms = [];

    /// <summary>The CircuitPython programs a debugger can stop, by board part id.</summary>
    public IReadOnlyDictionary<string, PythonMailbox> PythonPrograms => pythonPrograms;

    private void AddFeather(PartInstance part, FeatherLayout layout)
    {
        string boardName = layout.Name;
        if (espFirmware?.Invoke(FirmwareStore.Esp32S3Rom) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the ESP32-S3's mask ROM is not available, so the board does nothing. Running " +
                "the design downloads it.");
            return;
        }
        byte[] mac = NextMac();
        FeatherSession? session = null;
        PythonMailbox? python = null;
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
                string path = ProgramPath(part.Program);
                var files = DriveFiles(path);
                var prepared = debugPython ? CircuitPythonFolder.Prepare(path) : null;
                if (null != prepared)
                {
                    foreach (var (name, bytes) in prepared.DriveFiles) files[name] = bytes;
                }
                session = new CircuitPythonFeather(rom, image, files, null, layout, false, mac);
                if (null != prepared)
                {
                    python = new PythonMailbox(session, prepared);
                    pythonPrograms[part.Id] = python;
                }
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
        if (session is CircuitPythonFeather circuitPython)
        {
            circuitPython.EnableWifi(WifiNetwork);
            GiveBluetooth(part.Id, circuitPython.EnableBluetooth, circuitPython.EnableBluetooth);
        }
        else if (null != part.Program && FirmwareSymbols.Beside(ProgramPath(part.Program)) is { } symbols)
        {
            GiveRadio(part.Id, session.Radio, symbols);
        }
        var board = session.Board;
        var esp = new FeatherInCircuit(part.Id, session) { Python = python };
        esps[part.Id] = esp;
        RememberEspFlash(part, esp.Flash);
        roundBoards.Add(esp);
        behaviors[part.Id] = session;
        foreach (var (name, gpio) in layout.HeaderPins)
        {
            var partPin = new PinRef(part.Id, name);
            AddTouchPad(partPin, board.Chip, gpio);
            if (!IsWired(partPin))
            {
                continue; // nothing on the net to drive or to read
            }
            var node = NodeOf(partPin);
            var level = Esp32C3Gpio.Input(node);
            esp.WiredPins.Add((gpio, Network.Add(new Driver(node)), level));
            level.Changed += signal => esp.Apply(gpio, signal.Level, Time);
            node.Changed += changed => board.SetVoltage(gpio, changed.Volts);
            analogUpdates.Add(() => board.SetVoltage(gpio, node.Volts));
            if (layout.Scl == gpio || layout.Sda == gpio)
            {
                esp.I2cPullUps.Add(Network.Add(new Driver(node)));
            }
        }
        var socketSupply = new PinRef(part.Id, CableSocket.SwitchedSupply);
        if (IsWired(socketSupply)) esp.SocketSupply = Network.Add(new Driver(NodeOf(socketSupply)));
        PowerFeather(part, esp, session);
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

    /// <summary>The CIRCUITPY drive's files for a CircuitPython program (see <see cref="CircuitPythonFolder"/>).</summary>
    private static Dictionary<string, byte[]> DriveFiles(string program)
    {
        var paths = CircuitPythonFolder.Files(program);
        long size = paths.Sum(file => new FileInfo(file.Local).Length);
        if (FeatherEsp32S3Tft.FlashSize < size)
        {
            throw new IOException($"the files it uses take {size / 1048576.0:0.0} MB, more than the board's drive holds.");
        }
        var files = paths.ToDictionary(file => file.Drive, file => File.ReadAllBytes(file.Local));
        files["code.py"] = File.ReadAllBytes(program);
        return files;
    }
}
