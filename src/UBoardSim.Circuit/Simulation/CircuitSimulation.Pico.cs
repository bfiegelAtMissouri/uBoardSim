// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The Raspberry Pi Pico and Pico 2 in a design. Each runs with the other microcontrollers in turns (see the class
/// summary), a round of its chip at a time. After each round the pads of the header pins that something is wired to
/// drive their nets: an output through the resistance of its drive strength, a pull-up or pull-down through its
/// resistor. Each net's voltage reaches its pin through the GPIO input thresholds, and GP26 to GP28 also reach the
/// ADC. The board's 3V3, VBUS, and VSYS supply the design while the USB cable powers it.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>The GPIO input thresholds at IOVDD = 3.3 V: VIL at most 0.8 V and VIH at least 2.0 V (RP2040
    /// datasheet, IO electrical characteristics). The RP2350 uses the same values here.</summary>
    public static readonly LogicFamily RpGpio = new("RP2040", 0.8, 2.0);

    /// <summary>A pad's pull-up or pull-down resistor: 50 to 80 kΩ in the RP2040 datasheet.</summary>
    public const double RpPullOhms = 65_000;

    /// <summary>The output resistance of a pad at its drive strength: the datasheet guarantees VOL at most 0.5 V (and
    /// VOH at least IOVDD - 0.62 V) at a current equal to the drive strength, so 0.5 V over that current.</summary>
    public static double RpOutputOhms(int milliamps) => 500.0 / milliamps;

    /// <summary>The 3V3 pin's voltage: the board's regulator output.</summary>
    public const double Pico3V3Volts = 3.3;

    /// <summary>The resistor between 3V3 and ADC_VREF on the board (the Pico datasheet's schematic: 200 Ω).</summary>
    public const double PicoAdcVrefOhms = 200;

    /// <summary>Every Raspberry Pi board that runs, by part id.</summary>
    public IReadOnlyDictionary<string, PicoBoard> Picos => picos.ToDictionary(entry => entry.Key, entry => entry.Value.Board);

    private readonly Dictionary<string, PicoInCircuit> picos = [];

    private readonly Func<PicoModel, byte[]?>? picoRom;
    private readonly IReadOnlyDictionary<string, byte[]>? binaryPrograms;

    /// <summary>Whether the microcontrollers run in turns: more than one, or a board that runs in rounds of its chip
    /// rather than in AVR clock cycles.</summary>
    private bool InTurns => 1 < boards.Count || 0 < roundBoards.Count;

    /// <summary>A Raspberry Pi board in the design, and its time.</summary>
    private sealed class PicoInCircuit(string id, PicoBoard board) : RoundBoard(id)
    {
        public PicoBoard Board { get; } = board;

        /// <summary>The header GPIOs wired to something, each with its driver on its net.</summary>
        public readonly List<(int Gpio, Driver Driver)> WiredPins = [];

        /// <summary>The voltage the pads drive high: the board's 3V3, or a bare chip's IOVDD.</summary>
        public double IoVolts { get; private set; } = Pico3V3Volts;

        /// <summary>False while a bare chip has no supply: its pads then drive nothing.</summary>
        public bool Powered { get; private set; } = true;

        /// <summary>Called after each round of the chip.</summary>
        public Action? RoundEnded { get; set; }

        private readonly PicoBoard.PadDrive?[] applied = new PicoBoard.PadDrive?[PicoBoard.GpioPins];
        private ulong origin;
        private double heldSeconds, roundStart, lastEdge;
        private ulong roundStartCycle;
        private bool held;

        private double RoundTime => (Board.Picoseconds - origin) / 1e12 + heldSeconds;

        /// <summary>The time of the last round, or of an edge on a pin after it, within the round that runs.</summary>
        public override double TimeSeconds => inEdge ? lastEdge : Math.Max(RoundTime, lastEdge);

        public override double SleepsUntil => held ? double.MaxValue : TimeSeconds + Board.SleepPicoseconds / 1e12;

        public override bool Halted => Board.Halted;

        public override void PowerOn()
        {
            Board.Reset();
            origin = Board.Picoseconds;
            heldSeconds = lastEdge = 0;
            UpdatePins();
        }

        /// <summary>Has each wired pin's net follow its pad at once, at the edge's own time in the round, as SPI and PIO outputs need.</summary>
        public void FollowEdges()
        {
            var wired = new Driver?[PicoBoard.GpioPins];
            ulong mask = 0;
            foreach (var (gpio, driver) in WiredPins)
            {
                wired[gpio] = driver;
                mask |= 1UL << gpio;
            }
            Board.PinChanged += (gpio, _) => Follow(gpio);
            Board.PadChanged += Follow;
            Board.WatchedPins = mask;

            void Follow(int gpio)
            {
                if (held || wired[gpio] is not { } driver) return;
                if (!running)
                {
                    // Another board's edge changed it, as a target's or a device's answer: it happens at that edge.
                    UpdatePin(gpio, driver);
                    return;
                }
                ulong cycle = Board.PinChangeCycle;
                double time = roundStart + (roundStartCycle < cycle ? (cycle - roundStartCycle) / (double)Board.SystemHz : 0);
                (lastEdge, inEdge) = (Math.Max(lastEdge, time), true);
                UpdatePin(gpio, driver);
                inEdge = false;
            }
        }

        private bool running, inEdge;

        /// <summary>Whether RUN is held low or the supply is missing: the chip is in reset, its pads at their reset settings, and
        /// starts again when this ends.</summary>
        public bool Held
        {
            get => held;
            set
            {
                if (value == held)
                {
                    return;
                }
                held = value;
                Board.Reset();
                UpdatePins();
            }
        }

        /// <summary>Sets a bare chip's supply: IOVDD's voltage, and whether the chip can run from its supplies.</summary>
        public void Supply(bool powered, double ioVolts)
        {
            if (powered == Powered && ioVolts == IoVolts)
            {
                return;
            }
            (Powered, IoVolts) = (powered, ioVolts);
            Array.Clear(applied);
            UpdatePins();
        }

        public override void RunTo(double limit)
        {
            Limit = limit;
            do
            {
                if (held)
                {
                    heldSeconds += Math.Max(Limit - TimeSeconds, 1e-9);
                    return;
                }
                Board.OutsideDeadlinePicoseconds = origin + (ulong)Math.Max(0, (Limit - heldSeconds) * 1e12);
                (roundStart, roundStartCycle, running) = (RoundTime, Board.SystemCycles, true);
                Board.RunRound();
                running = false;
                UpdatePins();
                RoundEnded?.Invoke();
                if (Board.Halted)
                {
                    return;
                }
            }
            while (TimeSeconds < Limit - 1e-12);
        }

        /// <summary>Drives each wired pin's net as its pad drives the pin, where that changed.</summary>
        public void UpdatePins()
        {
            foreach (var (gpio, driver) in WiredPins)
            {
                UpdatePin(gpio, driver);
            }
        }

        private void UpdatePin(int gpio, Driver driver)
        {
            if (!Powered)
            {
                driver.Release();
                return;
            }
            var pad = Board.Pad(gpio);
            bool keeper = pad is { Enable: false, PullUp: true, PullDown: true };
            if (!keeper && applied[gpio] == pad)
            {
                return;
            }
            applied[gpio] = pad;
            if (pad.Enable)
            {
                driver.Drive(pad.Output ? IoVolts : 0, RpOutputOhms(pad.Milliamps));
            }
            else if (keeper)
            {
                // Both pulls on: a bus keeper, which holds the level the pin has.
                driver.Drive(Board.Level(gpio) ? IoVolts : 0, RpPullOhms);
            }
            else if (pad.PullUp)
            {
                driver.Drive(IoVolts, RpPullOhms);
            }
            else if (pad.PullDown)
            {
                driver.Drive(0, RpPullOhms);
            }
            else
            {
                driver.Release();
            }
        }
    }

    /// <summary>The supplies of the Raspberry Pi boards, powered from USB: 3V3 from the regulator, VBUS at 5 V, VSYS at
    /// VBUS less the drop of the Schottky diode between them, ground at 0 V, and ADC_VREF from 3V3 through the board's
    /// filter resistor.</summary>
    private void FixPicoSupplies()
    {
        foreach (var part in Project.Parts.Where(part => PicoParts.IsBoard(part.Type)))
        {
            foreach (var definition in library.Definition(part.Type).Pins)
            {
                string pin = definition.Name;
                double? supply = pin switch
                {
                    "3V3" => Pico3V3Volts,
                    "VBUS" => 5.0,
                    "VSYS" => PicoBoard.UsbPoweredVsys,
                    _ when pin.StartsWith("GND", StringComparison.Ordinal) || "AGND" == pin => 0,
                    _ => null,
                };
                if (supply is not { } volts)
                {
                    continue;
                }
                var node = NodeOf(new PinRef(part.Id, pin));
                if (null != node.FixedVolts && volts != node.FixedVolts)
                {
                    Warnings.Add($"{part.Id}: {pin} is connected to the {node.FixedVolts} V supply: a short circuit.");
                    continue;
                }
                Network.Fix(node, volts);
            }
            Network.Add(new Driver(NodeOf(new PinRef(part.Id, "ADC_VREF")))).Drive(Pico3V3Volts, PicoAdcVrefOhms);
        }
    }

    private void AddPico(PartInstance part)
    {
        var model = PicoParts.Model(part.Type);
        string chipName = PicoParts.ChipName(model);
        if (picoRom?.Invoke(model) is not { } rom)
        {
            Warnings.Add($"{part.Id}: the {chipName}'s boot ROM is not available, so the board does nothing. The " +
                "Pico window (Boards > Raspberry Pi Pico and Pico 2) fetches or chooses it.");
            return;
        }
        bool bare = PicoParts.IsBareChip(part.Type);
        var flash = bare ? FlashOf(part) : null;
        var board = new PicoBoard(model, rom, bare ? null == flash ? FlashSector : FlashBytes(flash) : null);
        byte[]? program = null;
        if (null != binaryPrograms && binaryPrograms.TryGetValue(part.Id, out byte[]? loaded))
        {
            program = loaded;
        }
        else if (null != part.Program && File.Exists(ProgramPath(part.Program)))
        {
            program = File.ReadAllBytes(ProgramPath(part.Program));
        }
        if (null == program)
        {
            Warnings.Add(null == part.Program
                ? $"{part.Id} has no program, so its boot ROM waits as a USB drive. Program > Load program gives it a " +
                    "UF2 file."
                : $"{part.Id}'s program {part.Program} was not found, so its boot ROM waits as a USB drive.");
        }
        else if (bare && null == flash)
        {
            // Nowhere to put the program: the chip has no flash of its own. WireBareRp says what is missing.
        }
        else if (bare && !Fits(program, board.Flash.Length))
        {
            Warnings.Add($"{part.Id}'s program does not fit in the {board.Flash.Length >> 20} MB of {flash!.Id}.");
        }
        else if (0 == board.LoadUf2(program))
        {
            Warnings.Add($"{part.Id}'s program holds no UF2 blocks for the {chipName}: build it for the " +
                $"{(PicoModel.Pico == model ? "pico" : "pico2")} board.");
        }
        else
        {
            RememberPicoFlash(part, board.Flash, program);
        }
        var pico = new PicoInCircuit(part.Id, board);
        picos[part.Id] = pico;
        roundBoards.Add(pico);
        behaviors[part.Id] = board;
        foreach (int gpio in bare ? Enumerable.Range(0, PicoBoard.GpioPins) : PicoParts.HeaderGpios)
        {
            var partPin = new PinRef(part.Id, bare ? $"GPIO{gpio}" : $"GP{gpio}");
            if (!IsWired(partPin))
            {
                continue; // nothing on the net to drive or to read
            }
            var node = NodeOf(partPin);
            pico.WiredPins.Add((gpio, Network.Add(new Driver(node))));
            var level = RpGpio.Input(node);
            int pin = gpio;
            level.Changed += signal => board.Drive(pin, signal.Level);
            board.Drive(pin, level.Level);
            if (26 <= gpio && !bare)
            {
                int channel = gpio - 26;
                node.Changed += changed => board.SetAdcVoltage(channel, changed.Volts);
                analogUpdates.Add(() => board.SetAdcVoltage(channel, node.Volts));
            }
        }
        pico.FollowEdges();
        // RUN: the chip's pull-up (the RP2040 datasheet's RUN pin has one), and the line held low from outside holding
        // the chip in reset.
        var run = NodeOf(new PinRef(part.Id, "RUN"));
        var runPullUp = Network.Add(new Driver(run));
        var runLevel = RpGpio.Input(run);
        if (bare)
        {
            WireBareRp(part, pico, flash, runPullUp, runLevel);
        }
        else
        {
            runPullUp.Drive(Pico3V3Volts, RpPullOhms);
            runLevel.Changed += line => pico.Held = !line.Level;
            pico.Held = !runLevel.Level;
        }
        // The Serial Monitor: the board's USB serial port and UART0, as the Pico window shows them.
        var serial = new ByteSerialConnection(board.Type);
        board.UsbWritten += data =>
        {
            foreach (byte value in data)
            {
                serial.Receive(value);
            }
        };
        board.UartWritten += serial.Receive;
        terminals[part.Id] = serial;
        Terminal ??= serial;
    }

    /// <summary>Whether a pin's net holds a pin of another part, breadboard holes aside. A chip's own second ground pin does not ground it.</summary>
    private bool IsWiredToOthers(PinRef pin) => Netlist.NetOf(pin).Pins.Any(other => other.Part != pin.Part
        && Project.TryPart(other.Part) is { } part && !part.Type.StartsWith("breadboard", StringComparison.Ordinal));

    /// <summary>Whether a pin's net holds anything besides the pin and breadboard holes.</summary>
    private bool IsWired(PinRef pin)
    {
        foreach (var other in Netlist.NetOf(pin).Pins)
        {
            if (other == pin)
            {
                continue;
            }
            var part = Project.TryPart(other.Part);
            if (null != part && !part.Type.StartsWith("breadboard", StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }
}
