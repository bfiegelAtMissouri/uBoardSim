// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Esp32;
using UBoardSim.Esp32.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The Arduino Nano ESP32 in a design, run as the XIAO is (see CircuitSimulation.Esp.cs): the header pins wired to
/// something drive their nets from the ESP32-S3's pads and read them back, A0 to A7 read their nets' voltages, and the
/// Serial Monitor is the board's USB port. What the board itself has on its header pins is there too, where they are
/// wired (Arduino's schematic, ABX00083 V0.3): 976 kΩ from D13 to ground, 976 kΩ and an LED behind 499 Ω from 3V3 to B0
/// (red) and B1 (green), 499 Ω in series with TX (D1), and 5.1 kΩ from 3V3 to RST, which holds the chip in reset while low.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The Nano ESP32's resistors: the weak ones on the LEDs' pins, those in series with the LEDs and with TX, and
    /// RST's pull-up.</summary>
    public const double NanoWeakOhms = 976_000, NanoLedOhms = 499, NanoTxOhms = 499, NanoResetOhms = 5_100;

    // The RGB LED's forward voltages, as the RGB LED part's.
    private const double NanoRedVolts = 2.0, NanoGreenVolts = 3.2;

    /// <summary>An Arduino Nano ESP32 in the design.</summary>
    private sealed class NanoInCircuit(string id, ArduinoNanoEsp32 board) : S3InCircuit(id, board.Chip)
    {
        public ArduinoNanoEsp32 Board { get; } = board;

        /// <summary>The level of the RST pin's net, when something is wired to it.</summary>
        public DigitalSignal? ResetLine { get; init; }

        // A low RST resets the chip once, which frees its pins; the chip starts when RST is high again.
        private bool resetAsked;
        private double heldSeconds;

        public override double TimeSeconds => base.TimeSeconds + heldSeconds;

        public override BoardRadio Radio => Board.Radio;

        public override void PressReset() => Board.PressReset();

        protected override double SeriesOhms(int gpio) => ArduinoNanoEsp32.SerialTx == gpio ? NanoTxOhms : 0;

        public void ResetLineChanged(bool high) => resetAsked |= !high;

        protected override void RunRound()
        {
            if (resetAsked)
            {
                resetAsked = false;
                PressReset();
            }
            if (false == ResetLine?.Level)
            {
                heldSeconds += Math.Max(Limit - TimeSeconds, 1e-9);
                return;
            }
            base.RunRound();
        }

        public override void PowerOn()
        {
            heldSeconds = 0;
            base.PowerOn();
        }
    }

    private void AddNanoEsp32(PartInstance part)
    {
        if (espFirmware?.Invoke(FirmwareStore.Esp32S3Rom) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the ESP32-S3's mask ROM is not available, so the board does nothing. Running " +
                "the design downloads it.");
            return;
        }
        var board = new ArduinoNanoEsp32(rom, NextMac());
        if (null == part.Program)
        {
            Warnings.Add($"{part.Id} has no program. Program > Load program gives it one compiled for the Arduino Nano " +
                "ESP32 (Arduino's .ino.merged.bin, or ESP-IDF's flasher_args.json).");
        }
        else if (!File.Exists(ProgramPath(part.Program)))
        {
            Warnings.Add($"{part.Id}'s program {part.Program} was not found.");
        }
        else
        {
            try
            {
                var plan = FlashLoader.FromFile(ProgramPath(part.Program), EspChip.Esp32S3, ArduinoNanoEsp32.FlashSize);
                foreach (var flash in plan.Parts)
                {
                    board.LoadFlash(flash.Offset, flash.Data);
                }
                if (FirmwareSymbols.Beside(ProgramPath(part.Program)) is { } symbols)
                {
                    GiveRadio(part.Id, board.Radio, symbols);
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException)
            {
                Warnings.Add($"{part.Id}'s program {part.Program} cannot be loaded: {e.Message}");
            }
        }
        var resetPin = new PinRef(part.Id, "RST");
        DigitalSignal? resetLine = null;
        if (IsWired(resetPin))
        {
            var node = NodeOf(resetPin);
            Network.Add(new Driver(node)).Drive(Xiao3V3Volts, NanoResetOhms);
            resetLine = Esp32C3Gpio.Input(node);
        }
        var esp = new NanoInCircuit(part.Id, board) { ResetLine = resetLine };
        if (null != resetLine)
        {
            resetLine.Changed += signal => esp.ResetLineChanged(signal.Level);
        }
        esps[part.Id] = esp;
        RememberEspFlash(part, esp.Flash);
        roundBoards.Add(esp);
        behaviors[part.Id] = board;
        foreach (var (name, gpio) in ArduinoNanoEsp32.AnalogHeader.Concat(ArduinoNanoEsp32.DigitalHeader).Where(pin => 0 <= pin.Gpio))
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
            switch (gpio)
            {
                case ArduinoNanoEsp32.LedBuiltin:
                    Network.Add(new Driver(node)).Drive(0, NanoWeakOhms);
                    break;
                case ArduinoNanoEsp32.LedRed or ArduinoNanoEsp32.LedGreen:
                    Network.Add(new Driver(node)).Drive(Xiao3V3Volts, NanoWeakOhms);
                    Network.Add(new Diode(NodeOf(new PinRef(part.Id, "3V3")), node,
                        ArduinoNanoEsp32.LedRed == gpio ? NanoRedVolts : NanoGreenVolts, NanoLedOhms));
                    break;
            }
        }
        board.Chip.Rebooted += esp.Reconnect;
        // The Serial Monitor: the board's USB port, where a sketch's Serial is.
        var serial = new ByteSerialConnection(board.Type);
        board.UsbWritten += data =>
        {
            foreach (byte value in data)
            {
                serial.Receive(value);
            }
        };
        board.ConnectComputer();
        terminals[part.Id] = serial;
        Terminal ??= serial;
    }
}
