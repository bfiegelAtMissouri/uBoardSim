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
/// the Serial Monitor is its USB port, which a sketch's Serial uses. The bare ATmega4809 runs from whatever its VDD pins have, now, and its
/// Serial Monitor is on the pins that its properties name.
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

    /// <summary>Every ATmega4809 that runs, a Nano Every's or a bare one, by part id.</summary>
    public IReadOnlyDictionary<string, Atmega4809> XtChips => xtChips;

    private readonly Dictionary<string, Atmega4809> xtChips = [];

    /// <summary>The least supply an ATmega4809 works with, and the most that does not damage it (its absolute maximum).</summary>
    private const double LowestXtVolts = 1.8, HighestXtVolts = 6;

    /// <summary>The inputs' thresholds as fractions of the supply.</summary>
    private const double XtInputLow = 0.3, XtInputHigh = 0.7;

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
        xtChips[part.Id] = board.Chip;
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

    private void AddAtmega4809(PartInstance part)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        Node supply = N("VDD"), ground = N("GND"), analogSupply = N("AVDD");
        var chip = new Atmega4809(XtParts.Fuses(part));
        RememberEeprom(part, chip.EepromBackend);
        xtChips[part.Id] = chip;
        behaviors[part.Id] = chip;
        roundBoards.Add(new XtInCircuit(part.Id, chip));
        if (ProgramHex(part) is { } hex) chip.LoadHex(hex);

        double Supply() => IsWiredToOthers(new PinRef(part.Id, "GND")) && supply.Volts - ground.Volts is >= 0 and <= HighestXtVolts ? supply.Volts - ground.Volts : 0;
        chip.SupplyVolts = 0;
        supply.Changed += _ => chip.SupplyVolts = Supply();
        ground.Changed += _ => chip.SupplyVolts = Supply();
        string? serialTx = BoardKinds.TextParam(part, BoardKinds.SerialTxParam), serialRx = BoardKinds.TextParam(part, BoardKinds.SerialRxParam);
        var pins = new Dictionary<string, XtBoardPin>();
        foreach (string name in XtParts.Atmega4809Pins.Where(name => 3 == name.Length && 'P' == name[0]))
        {
            var chipPin = chip.Pin(name);
            var pin = pins[name] = new XtBoardPin(name, chipPin);
            if (!IsWired(new PinRef(part.Id, name)) && name != serialTx && name != serialRx) continue; // nothing on the net to drive or to read
            var node = N(name);
            ConnectXtPin(chipPin, Network.Add(new Driver(node)), chip);
            bool reset = "PF6" == name && chip.Fuses.ResetPinEnabled;
            if (reset) Pulled(Network.Add(new Driver(node)));
            bool? level = null;
            void Read()
            {
                double volts = node.Volts - ground.Volts;
                pin.SetVolts(volts);
                bool? now = XtInputHigh * chip.SupplyVolts <= volts ? true : XtInputLow * chip.SupplyVolts >= volts ? false : level;
                if (now == level) return;
                level = now;
                pin.Apply(true == level);
                if (reset) chip.HoldResetPin(false == level);
            }
            node.Changed += _ => Read();
            chip.SupplyChanged += Read;
            analogUpdates.Add(Read);
        }

        // The pull-up of the RESET pin.
        void Pulled(Driver driver)
        {
            void Update()
            {
                if (0 < chip.SupplyVolts) driver.Drive(ground.Volts + chip.SupplyVolts, AvrPullUpOhms);
                else driver.Release();
            }
            chip.SupplyChanged += Update;
            Update();
        }

        analogUpdates.Insert(0, () =>
        {
            chip.SupplyVolts = Supply();
            Network.SolveAll();
            double volts = supply.Volts - ground.Volts;
            if (!IsWiredToOthers(new PinRef(part.Id, "GND")) || LowestXtVolts > volts)
            {
                Warnings.Add($"{part.Id}: VDD has no 1.8 to 5.5 V or GND is not connected to GND, so the chip does nothing.");
            }
            else if (HighestXtVolts < volts) Warnings.Add($"{part.Id}: {volts:0.##} V on VDD would damage a real ATmega4809. Give it 1.8 to 5.5 V.");
            else if (GroundToleranceVolts < Math.Abs(analogSupply.Volts - supply.Volts))
            {
                Warnings.Add($"{part.Id}: AVDD (pin 17) is not at VDD's voltage. Wire it to VDD: the ADC and the pins of ports D and E take their supply from it.");
            }
        });
        if (null == serialTx) return;
        // The Serial Monitor on the chip's pins, as a USB serial adapter would be.
        IDigitalPin rx = null != serialRx
            ? new NetPin(serialRx, Network.Add(new Driver(N(serialRx))), UnoSerialOhms)
            : new NetPin("RX", Network.Add(new Driver(Network.AddNode($"{part.Id} serial"))), UnoSerialOhms);
        rx.Apply(true); // the serial line idles high
        terminals[part.Id] = new SerialTerminal(chip, pins[serialTx], rx, BoardKinds.SerialBaud(part));
        Terminal ??= terminals[part.Id];
    }

    private static void ConnectXtPin(XtPin pin, Driver driver, XtChip? bare = null)
    {
        double volts = NanoEveryVolts;
        void Update()
        {
            volts = bare?.SupplyVolts ?? volts;
            switch (pin.State)
            {
                case PinState.Low:
                    driver.Drive(0, AvrOutputOhms);
                    break;
                case PinState.High:
                    driver.Drive(volts, AvrOutputOhms);
                    break;
                case PinState.InputPullUp:
                    driver.Drive(volts, AvrPullUpOhms);
                    break;
                default:
                    driver.Release();
                    break;
            }
        }
        pin.StateChanged += Update;
        if (null != bare) bare.SupplyChanged += Update;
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
