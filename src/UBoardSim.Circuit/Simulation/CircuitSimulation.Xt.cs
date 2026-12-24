// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega4808/4809 data sheet (Microchip document DS40002173C), "I/O Pin Characteristics"; Arduino's schematic of the
// Nano Every (NANOEveryV3.0).

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;
using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The Arduino Nano Every in a design. It runs with the other microcontrollers in turns (see the class summary), and its pins drive
/// their nets at the cycle in which the chip changes them. Each of the chip's two pins on A4 and on A5 drives the net and reads it.
/// The board's LED, with its resistor, is a load on D13. Its 5V and 3V3 pins supply the design while the USB cable powers it, and
/// the Serial Monitor is its USB port, which a sketch's Serial uses.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The input thresholds at 5 V: low at most 0.3 VDD, and high at least 0.7 VDD.</summary>
    public static readonly LogicFamily XtInputs = new("AVRxt", 1.5, 3.5);

    /// <summary>The supply of the Nano Every's chip, and the pull-up resistor of its RESET line.</summary>
    private const double NanoEveryVolts = 5, NanoEveryResetOhms = 100_000;

    /// <summary>The forward voltage of the Nano Every's yellow LED.</summary>
    private const double NanoEveryLedVolts = 2.0;

    /// <summary>Every Arduino Nano Every that runs, by part id.</summary>
    public IReadOnlyDictionary<string, ArduinoNanoEvery> NanoEverys => nanoEverys;

    private readonly Dictionary<string, ArduinoNanoEvery> nanoEverys = [];

    /// <summary>A board in the design whose chip has the AVRxt core.</summary>
    private sealed class XtInCircuit(string id, XtChip chip) : RoundBoard(id)
    {
        public override double TimeSeconds => chip.TimeSeconds;

        public override bool Halted => chip.Execution.Halted;

        public override void PowerOn() => chip.PowerOn();

        public override void RunTo(double limit)
        {
            Limit = limit;
            do
            {
                chip.StepTowards(Limit * 1e9);
            }
            while (TimeSeconds < Limit - 1e-12 && !Halted);
        }
    }

    private void AddNanoEvery(PartInstance part)
    {
        var board = new ArduinoNanoEvery();
        RememberEeprom(part, board.Chip.EepromBackend);
        nanoEverys[part.Id] = board;
        behaviors[part.Id] = board;
        roundBoards.Add(new XtInCircuit(part.Id, board.Chip));
        board.Chip.LoadHex(BoardHex(part));
        foreach (var (name, pin) in board.Pins)
        {
            var partPin = new PinRef(part.Id, name);
            bool led = "D13" == name;
            if (!led && !IsWired(partPin))
            {
                continue; // nothing on the net to drive or to read
            }
            var node = NodeOf(partPin);
            foreach (var chipPin in pin.ChipPins)
            {
                ConnectXtPin(chipPin, Network.Add(new Driver(node)));
            }
            var level = XtInputs.Input(node);
            level.Changed += signal => pin.Apply(signal.Level);
            pin.Apply(level.Level);
            node.Changed += changed => pin.SetVolts(changed.Volts);
            analogUpdates.Add(() => pin.SetVolts(node.Volts));
            if (led)
            {
                Network.Add(new Diode(node, NodeOf(new PinRef(part.Id, "GND1")), NanoEveryLedVolts, ArduinoNanoEvery.LedOhms));
            }
        }
        ConnectReset(part, board);
        terminals[part.Id] = new SerialTerminal(board.Chip, board.UsbTx, board.UsbRx, serialBaud);
        Terminal ??= terminals[part.Id];
    }

    private static void ConnectXtPin(XtPin pin, Driver driver)
    {
        void Update()
        {
            switch (pin.State)
            {
                case PinState.Low:
                    driver.Drive(0, AvrOutputOhms);
                    break;
                case PinState.High:
                    driver.Drive(NanoEveryVolts, AvrOutputOhms);
                    break;
                case PinState.InputPullUp:
                    driver.Drive(NanoEveryVolts, AvrPullUpOhms);
                    break;
                default:
                    driver.Release();
                    break;
            }
        }
        pin.StateChanged += Update;
        Update();
    }

    /// <summary>The RESET line: the board's pull-up resistor and the chip's, the button, and what a wire does with it.</summary>
    private void ConnectReset(PartInstance part, ArduinoNanoEvery board)
    {
        var node = NodeOf(new PinRef(part.Id, "RESET"));
        Network.Add(new Driver(node)).Drive(NanoEveryVolts, NanoEveryResetOhms);
        Network.Add(new Driver(node)).Drive(NanoEveryVolts, AvrPullUpOhms);
        var button = Network.Add(new Driver(node));
        board.ResetLine.Changed += line =>
        {
            if (line.Level)
            {
                button.Release();
            }
            else
            {
                button.Drive(0, ClosedOhms);
            }
        };
        var level = XtInputs.Input(node);
        level.Changed += line => board.HoldReset(!line.Level);
        board.HoldReset(!level.Level);
    }
}
