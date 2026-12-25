// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using UBoardSim.Circuit.Electrical;
using UBoardSim.Components;
using UBoardSim.Core.Boards;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// A project running: its microcontrollers (Arduino boards and bare ATmega328P chips), its parts, and the electrical
/// network of its nets. Every net is a node of the network; microcontroller pins, chip outputs, resistors, LEDs, and
/// switches are its elements, and each pin or chip input reads its node's voltage through its logic family's
/// thresholds. With more than one microcontroller, the one furthest behind in time always runs next, until it passes
/// the next one (by at most one instruction), a part's timer, or a capacitor step; so each sees another's pin change
/// within one of its own instructions, and a part times a microcontroller's pulses to its clock cycle. A pin's change
/// reaches the others through the network at once, so their TWIs, SPIs, and USARTs can talk over the wires.
/// </summary>
public sealed partial class CircuitSimulation
{
    /// <summary>An AVR output pin's resistance, from the ATmega328P's output voltage curves (about 0.5 V at 20 mA).</summary>
    public const double AvrOutputOhms = 25;

    /// <summary>The AVR's internal pull-up resistor (20 to 50 kΩ in the datasheet).</summary>
    public const double AvrPullUpOhms = 35_000;

    /// <summary>A CD4000B output's resistance at VDD = 5 V (about 0.4 V at 0.5 mA).</summary>
    public const double CmosOutputOhms = 800;

    /// <summary>The resistance between the Uno's USB serial chip and D0.</summary>
    public const double UnoSerialOhms = 1000;

    /// <summary>A closed switch or key.</summary>
    public const double ClosedOhms = 0.1;

    /// <summary>An open switch or key.</summary>
    public const double OpenOhms = 1e12;

    /// <summary>An LED counts as lit at this forward current or more.</summary>
    public const double LitAmps = 0.2e-3;

    public Project Project { get; }

    public Netlist Netlist { get; }

    public ElectricalNetwork Network { get; } = new();

    /// <summary>The first microcontroller: the first Arduino board, else the first chip. The Serial Monitor, the
    /// screen, and the reset button use it.</summary>
    public AvrBoard? Board { get; private set; }

    /// <summary>Every microcontroller that runs, by part id, in the project's order.</summary>
    public IReadOnlyDictionary<string, AvrBoard> Boards => boards;

    private readonly Dictionary<string, AvrBoard> boards = [];

    /// <summary>The Serial Monitor on the board's USB serial connection.</summary>
    public ISerialConnection? Terminal { get; private set; }

    /// <summary>Every Serial Monitor connection, by part id: an Arduino board's USB serial, and each bare chip whose
    /// Serial Monitor pins are set (<see cref="BoardKinds.SerialTxParam"/>). <see cref="Terminal"/> is the first
    /// board's, else the first chip's.</summary>
    public IReadOnlyDictionary<string, ISerialConnection> Terminals => terminals;

    private readonly Dictionary<string, ISerialConnection> terminals = [];

    /// <summary>Problems found while connecting the parts: a chip without power, a short between supplies.</summary>
    public List<string> Warnings { get; } = [];

    /// <summary>A message for each part of the circuit whose op-amps, transistors, or diodes the solver could not
    /// settle (<see cref="ElectricalNetwork.NotConverged"/>), once per run, in the order they happened.</summary>
    public IReadOnlyList<string> SolverWarnings => solverWarnings;

    private readonly List<string> solverWarnings = [];
    private readonly HashSet<string> unsettledNets = [];

    private readonly Node[] nodeOfNet;
    private readonly string? programDirectory;
    private readonly PartLibrary library;
    private readonly IReadOnlyDictionary<string, string>? programs;
    private readonly int serialBaud;

    /// <summary>An Intel HEX program of one instruction, RJMP to itself at address 0.</summary>
    private const string EmptyLoopHex = ":02000000FFCF30\n:00000001FF\n";

    /// <summary>A part's program path, relative to the design's folder unless rooted.</summary>
    private string ProgramPath(string program)
    {
        program = PortablePath(program);
        return Path.IsPathRooted(program) || null == programDirectory ? program : Path.Combine(programDirectory, program);
    }

    /// <summary>A path written on any system, with its separators as this system's: a design saved on Windows records
    /// backslashes, which macOS and Linux read as part of a name.</summary>
    public static string PortablePath(string path) =>
        '\\' == Path.DirectorySeparatorChar ? path.Replace('/', '\\') : path.Replace('\\', '/');
    private readonly Dictionary<string, object> behaviors = [];

    /// <param name="programDirectory">The folder a relative program path starts from: the project file's.</param>
    /// <param name="programs">Intel HEX text by board part id, used in place of reading the part's program file
    /// (the app reads the files itself; the browser has no file paths).</param>
    /// <param name="picoRom">The boot ROM image of a Raspberry Pi board's chip, or null where it is not available.
    /// </param>
    /// <param name="binaryPrograms">UF2 files by Raspberry Pi board part id, used in place of reading the part's
    /// program file.</param>
    /// <param name="espFirmware">The mask ROM files of the ESP32 boards' chips, or null where one is not available.
    /// </param>
    /// <param name="bluetoothRadio">A real Bluetooth radio (<see cref="UBoardSim.Esp32.Bluetooth.RadioBoard"/>) for the first
    /// board whose program has Bluetooth; the others hear one another, and not that board. Null for none.</param>
    /// <param name="debugPython">Whether CircuitPython programs run as copies that a debugger can stop (see
    /// <see cref="PythonPrograms"/>).</param>
    /// <param name="memories">What the boards remember of an earlier run (<see cref="Memories"/>), by part id; null for new boards.
    /// </param>
    public CircuitSimulation(Project project, PartLibrary library, string? programDirectory = null,
        int serialBaud = 9600, IReadOnlyDictionary<string, string>? programs = null,
        Func<UBoardSim.Circuit.Boards.PicoModel, byte[]?>? picoRom = null, IReadOnlyDictionary<string, byte[]>? binaryPrograms = null,
        Func<UBoardSim.Esp32.Firmware.FirmwareFile, byte[]?>? espFirmware = null,
        UBoardSim.Esp32.Bluetooth.IHciController? bluetoothRadio = null, bool debugPython = false,
        IReadOnlyDictionary<string, BoardMemory>? memories = null)
    {
        freeBluetoothRadio = bluetoothRadio;
        this.library = library;
        this.programDirectory = programDirectory;
        this.picoRom = picoRom;
        this.espFirmware = espFirmware;
        this.debugPython = debugPython;
        this.memories = memories;
        this.serialBaud = serialBaud;
        // Packaged parts run as the parts inside them.
        var binaries = new Dictionary<string, byte[]>(binaryPrograms ?? new Dictionary<string, byte[]>());
        Packages.PartPackages.Register(library, project);
        project = Packages.PartPackages.Flatten(project, programs, out var allPrograms, binaries, Warnings);
        this.programs = allPrograms;
        this.binaryPrograms = binaries;
        Project = project;
        Netlist = Netlist.Build(project, library);
        nodeOfNet = Netlist.Nets.Select(net => Network.AddNode(string.Join(" ", net.Pins.Take(3)))).ToArray();
        Network.Clock = () => Time;
        Network.NotConverged += ReportNotConverged;
        FixSupplies();
        FixPicoSupplies();
        FixEspSupplies();
        FixBenchSupplies();
        // The Arduino boards first, so the first of them is Board.
        foreach (var part in project.Parts.Where(part => BoardKinds.IsBoard(part.Type))
                     .OrderBy(part => BoardKinds.SuppliesPower(part.Type) ? 0 : 1))
        {
            AddBoard(part);
        }
        foreach (var part in project.Parts.Where(part => UBoardSim.Circuit.Boards.PicoParts.IsPico(part.Type)))
        {
            AddPico(part);
        }
        foreach (var part in project.Parts.Where(part => UBoardSim.Circuit.Boards.EspParts.IsEsp(part.Type)))
        {
            AddEsp(part);
        }
        foreach (var part in project.Parts.Where(part => UBoardSim.Circuit.Boards.XtParts.IsXt(part.Type)))
        {
            if (UBoardSim.Circuit.Boards.XtParts.NanoEvery == part.Type) AddNanoEvery(part);
            else AddAtmega4809(part);
        }
        foreach (var part in project.Parts)
        {
            AddPart(part);
        }
        if (null != Board && BoardKinds.SuppliesPower(Project.Part(BoardId!).Type))
        {
            IBoard board = Board;
            var usbSerial = new NetPin("D0", Network.Add(new Driver(NodeOf(new PinRef(BoardId!, "D0")))),
                UnoSerialOhms);
            usbSerial.Apply(true); // the serial line idles high
            Terminal = new SerialTerminal(board, board.Pin("D1"), usbSerial, serialBaud);
            terminals[BoardId!] = Terminal;
        }
        foreach (var (id, chip) in boards)
        {
            var part = project.Part(id);
            if (BoardKinds.SuppliesPower(part.Type) || BoardKinds.TextParam(part, BoardKinds.SerialTxParam) is not
                { } txPin)
            {
                continue;
            }
            // The Serial Monitor on the chip's pins, as a USB serial adapter would be: it reads TX and drives RX
            // through the same resistance as the Uno's.
            string? rxPin = BoardKinds.TextParam(part, BoardKinds.SerialRxParam);
            string BoardPin(string partPin) => chip.PinNames.FirstOrDefault(name =>
                partPin == BoardKinds.PartPin(part.Type, name)) ?? throw new InvalidOperationException(
                $"{id}: the Serial Monitor pin {partPin} is not one of the chip's pins.");
            IDigitalPin rx = null == rxPin
                ? new NetPin("RX", Network.Add(new Driver(Network.AddNode($"{id} serial"))), UnoSerialOhms)
                : new NetPin(BoardPin(rxPin), Network.Add(new Driver(NodeOf(new PinRef(id, rxPin)))), UnoSerialOhms);
            rx.Apply(true); // the serial line idles high
            terminals[id] = new SerialTerminal(chip, chip.Pin(BoardPin(txPin)), rx, BoardKinds.SerialBaud(part));
            Terminal ??= terminals[id];
        }
        Network.SolveAll();
        // The chips set their outputs from their inputs as the power comes on.
        foreach (var chip in chips)
        {
            chip.Chip.Evaluate();
        }
        foreach (var update in analogUpdates)
        {
            update();
        }
        dynamics = Network.HasDynamics || 0 < clockedUpdates.Count;
    }

    private string? BoardId;

    /// <summary>Powers the microcontrollers on; each program starts after its reset time-out.</summary>
    public void PowerOn()
    {
        double was = Time;
        foreach (var board in boards.Values)
        {
            board.PowerOn();
        }
        foreach (var round in roundBoards)
        {
            round.PowerOn();
        }
        ownTime = 0;
        lastNetworkStep = 0;
        // The design's time starts again at 0: the timers keep their distance from it.
        var pending = new List<(Action, double)>();
        while (timers.TryDequeue(out var action, out double at))
        {
            pending.Add((action, at - was));
        }
        foreach (var (action, after) in pending)
        {
            timers.Enqueue(action, Math.Max(0, after));
        }
        Network.SolveAll();
    }

    /// <summary>The node of a pin's net.</summary>
    public Node NodeOf(PinRef pin) => nodeOfNet[Netlist.NetOf(pin).Index];

    /// <summary>The behavior object of a part (a <see cref="Keypad"/>, an <see cref="LedState"/>, a
    /// <see cref="SevenSegmentState"/>, an <see cref="St7789Display"/>).</summary>
    public T Part<T>(string id) where T : class => behaviors.TryGetValue(id, out var behavior) && behavior is T typed
        ? typed
        : throw new ArgumentException($"Part \"{id}\" is not a {typeof(T).Name}.", nameof(id));

    /// <summary>
    /// Runs the design for <paramref name="milliseconds"/>. With capacitors that can charge, the board runs in steps
    /// of <see cref="StepSeconds"/> and the capacitors advance after each; a design without a board runs on its own
    /// clock.
    /// </summary>
    public void RunMilliseconds(double milliseconds)
    {
        double end = Time + milliseconds / 1000;
        while (!Halted)
        {
            RunTimers(Time);
            double next = timers.TryPeek(out _, out double at) ? Math.Min(at, end) : end;
            double before = Time;
            if (next - before > 1e-12)
            {
                RunSpan((next - before) * 1000);
            }
            if (Halted)
            {
                return; // a debugger halted a microcontroller: the design waits with it
            }
            if (Time <= before)
            {
                // Too short a span for a clock cycle: what is due by then happens now.
                RunTimers(next);
                if (next >= end)
                {
                    return;
                }
            }
            if (end - Time <= 1e-12)
            {
                RunTimers(Time);
                return;
            }
        }
    }

    private readonly PriorityQueue<Action, double> timers = new();

    /// <summary>Runs <paramref name="action"/> <paramref name="seconds"/> from now, in the design's time.</summary>
    public void After(double seconds, Action action)
    {
        timers.Enqueue(action, Time + Math.Max(0, seconds));
        // A microcontroller running (alone, or furthest behind) runs a whole span at once: its clock stops it when
        // the timer is due.
        if (null != runningRound)
        {
            runningRound.Limit = Math.Min(runningRound.Limit, Time + Math.Max(0, seconds));
            return;
        }
        var running = InTurns ? runningBoard : Board;
        if (null != running)
        {
            running.Cpu.Events.Add(() => RunTimers(Time),
                Math.Max(1, (long)Math.Ceiling(Math.Max(0, seconds) * running.Clock.Frequency)));
        }
    }

    /// <summary>Runs the timers due by <paramref name="time"/>, within a nanosecond. With several microcontrollers
    /// and none running, each runs at its own time.</summary>
    private void RunTimers(double time)
    {
        while (timers.TryPeek(out var action, out double at) && at <= time + 1e-9)
        {
            timers.Dequeue();
            if (InTurns && null == runningBoard && null == runningRound)
            {
                double now = ownTime;
                ownTime = at;
                action();
                ownTime = now;
            }
            else
            {
                action();
            }
        }
    }

    private void RunSpan(double milliseconds)
    {
        if (InTurns)
        {
            RunInTurns(milliseconds);
            return;
        }
        if (!dynamics)
        {
            if (null == Board)
            {
                ownTime += milliseconds / 1000;
            }
            else
            {
                Board.RunMilliseconds(milliseconds);
            }
            return;
        }
        double end = Time + milliseconds / 1000;
        while (end - Time > 1e-12)
        {
            double step = Math.Min(StepSeconds, end - Time);
            if (null == Board)
            {
                ownTime += step;
            }
            else
            {
                Board.RunCycles(Math.Max(1, (long)Math.Round(step * Board.Clock.Frequency)));
                if (Board.Execution.Halted)
                {
                    return;
                }
            }
            Network.Step();
            foreach (var update in clockedUpdates)
            {
                update(step);
            }
        }
    }

    /// <summary>The least time a board runs past the others in its turn, about what an awake board's round takes. Without it, boards
    /// that all sleep would pass each other a picosecond at a time.</summary>
    private const double ShortestTurnSeconds = 1e-7;

    /// <summary>The time before which no microcontroller of the design does anything: 0 while one works.</summary>
    private double AllSleepUntil()
    {
        if (0 < boards.Count) return 0;
        double until = double.MaxValue;
        foreach (var round in roundBoards)
        {
            double sleeps = round.SleepsUntil;
            if (sleeps <= round.TimeSeconds) return 0;
            until = Math.Min(until, sleeps);
        }
        return until;
    }

    /// <summary>
    /// Runs several microcontrollers (see the class summary): the one furthest behind runs until it passes the next
    /// one, the next timer, the next capacitor step, or the end; then the one furthest behind runs, and so on.
    /// </summary>
    private void RunInTurns(double milliseconds)
    {
        double end = ownTime + milliseconds / 1000;
        while (true)
        {
            AvrBoard? behind = null;
            RoundBoard? behindRound = null;
            double first = double.MaxValue, second = double.MaxValue;
            foreach (var board in boards.Values)
            {
                double time = board.TimeSeconds;
                if (time < first)
                {
                    second = first;
                    first = time;
                    behind = board;
                }
                else if (time < second)
                {
                    second = time;
                }
            }
            foreach (var round in roundBoards)
            {
                double time = round.TimeSeconds;
                if (time < first)
                {
                    second = first;
                    first = time;
                    behind = null;
                    behindRound = round;
                }
                else if (time < second)
                {
                    second = time;
                }
            }
            if (null == behind && null == behindRound)
            {
                ownTime = end; // no microcontroller runs (a board without its boot ROM)
                RunTimers(ownTime);
                return;
            }
            ownTime = Math.Max(ownTime, first);
            if (dynamics)
            {
                while (lastNetworkStep + StepSeconds <= ownTime + 1e-12)
                {
                    lastNetworkStep += StepSeconds;
                    Network.Step();
                    foreach (var update in clockedUpdates)
                    {
                        update(StepSeconds);
                    }
                }
            }
            RunTimers(ownTime);
            if (end - ownTime <= 1e-12)
            {
                ownTime = end;
                return;
            }
            double limit = second;
            if (first + ShortestTurnSeconds > second) limit = Math.Max(first + ShortestTurnSeconds, null != behindRound ? AllSleepUntil() : 0);
            limit = Math.Min(limit, end);
            if (timers.TryPeek(out _, out double due))
            {
                limit = Math.Min(limit, due);
            }
            if (dynamics)
            {
                limit = Math.Min(limit, lastNetworkStep + StepSeconds);
            }
            if (null != behindRound)
            {
                runningRound = behindRound;
                try
                {
                    behindRound.RunTo(limit);
                }
                finally
                {
                    runningRound = null;
                }
                if (behindRound.Halted)
                {
                    return;
                }
                continue;
            }
            long cycles = Math.Max(1, (long)Math.Ceiling((limit - first) * behind!.Clock.Frequency - 1e-6));
            runningBoard = behind;
            try
            {
                behind.RunCycles(cycles);
            }
            finally
            {
                runningBoard = null;
            }
            if (behind.Execution.Halted)
            {
                return;
            }
        }
    }

    /// <summary>True while a debugger holds a microcontroller halted: the design does not run.</summary>
    public bool Halted => boards.Values.Any(board => board.Execution.Halted) ||
        roundBoards.Any(round => round.Halted);

    /// <summary>The microcontroller running now, with more than one: the design's time is its time.</summary>
    private AvrBoard? runningBoard;

    /// <summary>The design's time of the last capacitor step, with more than one microcontroller.</summary>
    private double lastNetworkStep;

    /// <summary>Parts that keep time themselves (a VCO): each is called after every time step with its length.</summary>
    private readonly List<Action<double>> clockedUpdates = [];

    /// <summary>The time step for capacitors.</summary>
    public double StepSeconds { get; set; } = 10e-6;

    private void ReportNotConverged(IReadOnlyList<Node> nodes)
    {
        // Where the tries agree in the end, the voltages are as good as known.
        if (!nodes.Any(node => node.Unknown)) return;
        string nets = string.Join("; ", nodes.Where(node => node.Unknown).Take(3).Select(node => node.Name));
        if (unsettledNets.Add(nets))
        {
            string at = Time.ToString("0.000", CultureInfo.InvariantCulture);
            solverWarnings.Add(
                $"At {at} s the op-amps, transistors, or diodes on the nets {nets} found no consistent state in " +
                $"{ElectricalNetwork.MaxIterations} tries, so the voltages there are unknown, and the parts on them keep the last known ones. A circuit whose parts " +
                "switch each other back and forth instantly (with no resistor or capacitor to slow them) does this.");
        }
    }

    /// <summary>The design's time: the board's with one microcontroller; with more, the running one's, else the
    /// design's own.</summary>
    public double Time => !InTurns && 1 == boards.Count ? Board!.TimeSeconds
        : runningBoard?.TimeSeconds ?? runningRound?.TimeSeconds ?? ownTime;

    private double ownTime;
    private bool dynamics;

    private readonly Dictionary<Node, (AvrDigitalPin Pin, AvrBoard Board)> directPins = [];

    /// <summary>Parts whose pins read a board pin's level straight from the board, not through the network.</summary>
    private static readonly Dictionary<string, string[]> DigitalReaders = new()
    {
        ["st7789-240x320"] = ["SDA", "SCL", "CS", "DC"],
    };

    /// <summary>
    /// Whether every other pin on a board pin's net is a breadboard hole, a capacitor's lead, or a pin that reads the
    /// board pin directly (the screen's SPI, CS, and DC). D0 is never such a pin: the USB serial chip drives it.
    /// </summary>
    /// <summary>The nets that a microcontroller's CLKO drives with its clock, and the microcontroller.</summary>
    private readonly Dictionary<Node, AvrBoard> clockNets = [];

    private bool OnlyReadDigitally(PinRef boardPin)
    {
        // The Uno's D0 and a chip's Serial Monitor RX pin take the Serial Monitor's drive through the network.
        if ("D0" == boardPin.Pin
            || boardPin.Pin == BoardKinds.TextParam(Project.Part(boardPin.Part), BoardKinds.SerialRxParam))
        {
            return false;
        }
        foreach (var other in Netlist.NetOf(boardPin).Pins)
        {
            if (other == boardPin)
            {
                continue;
            }
            var part = Project.TryPart(other.Part);
            if (null == part || part.Type.StartsWith("breadboard", StringComparison.Ordinal) || "capacitor" == part.Type)
            {
                continue;
            }
            if (DigitalReaders.TryGetValue(part.Type, out var pins) && pins.Contains(other.Pin))
            {
                continue;
            }
            return false;
        }
        return true;
    }

    /// <summary>Whether the circuit has no known voltage at a pin now (<see cref="SolverWarnings"/>); <see cref="Volts"/> then
    /// gives the last known one.</summary>
    public bool IsUnknown(PinRef pin)
    {
        var node = NodeOf(pin);
        return !directPins.ContainsKey(node) && node.Unknown;
    }

    /// <summary>A pin's voltage: its net's node, or for a net outside the network, what the board pin drives
    /// (an undriven input reads 0 V).</summary>
    public double Volts(PinRef pin)
    {
        var node = NodeOf(pin);
        return directPins.TryGetValue(node, out var direct)
            ? direct.Pin.Drive switch
            {
                PinDrive.High or PinDrive.InputPullUp => direct.Board.SupplyVolts,
                _ => 0,
            }
            : node.Volts;
    }

    /// <summary>The supply nets: a board's 5V, 3V3, and GND pins fix their nets' voltages.</summary>
    private void FixSupplies()
    {
        foreach (var part in Project.Parts.Where(part => BoardKinds.PowersDesign(part.Type) || UsbConnector == part.Type))
        {
            foreach (var definition in library.Definition(part.Type).Pins)
            {
                string pin = definition.Name;
                double? supply = pin.StartsWith("5V", StringComparison.Ordinal) || "VBUS" == pin ? 5.0
                    : pin.StartsWith("3V3", StringComparison.Ordinal) ? 3.3
                    : pin.StartsWith("GND", StringComparison.Ordinal) ? 0
                    : null;
                if (supply is not { } volts)
                {
                    continue;
                }
                if (UsbConnector == part.Type && "VBUS" == pin && !UsbCableIn(part)) volts = 0;
                var node = NodeOf(new PinRef(part.Id, pin));
                if (null != node.FixedVolts && volts != node.FixedVolts)
                {
                    Warnings.Add($"{part.Id}: {pin} is connected to the {node.FixedVolts} V supply: a short circuit.");
                    continue;
                }
                Network.Fix(node, volts);
            }
        }
    }

    /// <summary>The Intel HEX text of a part's program, or null where it has none or its file is missing.</summary>
    private string? ProgramHex(PartInstance part) =>
        null != programs && programs.TryGetValue(part.Id, out string? hex) ? hex
        : null != part.Program && File.Exists(ProgramPath(part.Program)) ? File.ReadAllText(ProgramPath(part.Program))
        : null;

    /// <summary>The program of an Arduino board. One with no program runs an empty loop, as an Uno does with an empty sketch: its
    /// pins stay inputs, and its power pins still supply the design.</summary>
    private string BoardHex(PartInstance part)
    {
        if (ProgramHex(part) is { } hex)
        {
            return hex;
        }
        if (null != part.Program)
        {
            Warnings.Add($"{part.Id}'s program {part.Program} was not found, so it runs an empty loop with its pins " +
                "as inputs; its power pins still supply the design. Program > Load HEX or assembly gives it one.");
        }
        return EmptyLoopHex;
    }

    private void AddBoard(PartInstance part)
    {
        bool chip = !BoardKinds.SuppliesPower(part.Type);
        double supply = 5.0;
        if (chip)
        {
            // A bare chip runs from its VCC net (1.8 to 5.5 V), with GND at 0 V.
            var vcc = NodeOf(new PinRef(part.Id, "VCC"));
            var ground = NodeOf(new PinRef(part.Id, "GND"));
            if (vcc.FixedVolts is not { } volts || 1.8 > volts || 5.5 < volts || 0 != ground.FixedVolts)
            {
                Warnings.Add($"{part.Id}: VCC is not connected to a 1.8 to 5.5 V supply or GND is not connected to " +
                    "GND, so the chip does nothing.");
                return;
            }
            supply = volts;
        }
        var uno = BoardKinds.Create(part);
        if (chip)
        {
            uno.SupplyVolts = supply;
        }
        Board ??= uno;
        BoardId ??= part.Id;
        boards[part.Id] = uno;
        behaviors[part.Id] = uno;
        RememberEeprom(part, uno.EepromBackend);
        if ((chip ? ProgramHex(part) : BoardHex(part)) is { } hex)
        {
            uno.LoadHex(hex);
        }
        // SDA and SCL are wires: the TWI reads a slave elsewhere on them, and a board's own pull-up resistors (the
        // Mega's 10 kΩ) are resistors in the network.
        bool boardPullUps = false;
        if (null != uno.I2cBus)
        {
            uno.I2cBus.WiredToCircuit = true;
            boardPullUps = uno.I2cBus.PullUpResistors;
            uno.I2cBus.PullUpResistors = false;
        }
        var family = new LogicFamily("AVR", 0.3 * supply, 0.6 * supply);
        foreach (string name in uno.PinNames)
        {
            var pin = (AvrDigitalPin)uno.Pin(name);
            var partPin = new PinRef(part.Id, BoardKinds.PartPin(part.Type, name));
            var node = NodeOf(partPin);
            bool i2cLine = null != uno.Twi && ((pin.Port, pin.Bit) == uno.Twi.Sda || (pin.Port, pin.Bit) == uno.Twi.Scl);
            if (boardPullUps && i2cLine)
            {
                Network.Add(new Driver(node)).Drive(supply, 10_000);
            }
            else if (ReferenceEquals(pin, uno.ClockOutputPin))
            {
                // CLKO with CKOUT programmed: a square wave at the system clock, two edges in every CPU cycle, finer
                // than the simulation's step. The net carries its average, half the supply, and a logic analyzer draws
                // its edges from the frequency (ClockNets).
                var clockDriver = Network.Add(new Driver(node));
                void UpdateClock() => clockDriver.Drive(0 < uno.ClockOutputHz ? uno.SupplyVolts / 2 : 0, AvrOutputOhms);
                uno.ClockOutputChanged += UpdateClock;
                UpdateClock();
                clockNets[node] = uno;
                continue;
            }
            else if (OnlyReadDigitally(partPin))
            {
                // Nothing on the net draws current or reads a voltage: skip the network, whose solving would cost
                // time on every edge of a fast signal such as SPI's clock. Its voltage comes from the pin's drive.
                directPins[node] = (pin, uno);
                continue;
            }
            var driver = Network.Add(new Driver(node));
            void Update()
            {
                switch (pin.Drive)
                {
                    case PinDrive.Low:
                        driver.Drive(0, AvrOutputOhms);
                        break;
                    case PinDrive.High:
                        driver.Drive(uno.SupplyVolts, AvrOutputOhms);
                        break;
                    case PinDrive.InputPullUp:
                        driver.Drive(uno.SupplyVolts, AvrPullUpOhms);
                        break;
                    default:
                        driver.Release();
                        break;
                }
            }
            pin.DriveChanged += _ => Update();
            Update();
            var level = family.Input(node);
            level.Changed += signal => pin.Apply(signal.Level);
            // The signal reports changes only, so a net that is low from the start (a pin wired to GND, or a button
            // held through reset) would never reach the pin, which would read its own pull-up instead.
            pin.Apply(level.Level);
            // An ADC input or an analog comparator input reads the net's voltage.
            if (uno.AnalogInputOf(name) is { } analogInput)
            {
                node.Changed += changed => uno.SetAnalogVoltage(analogInput, changed.Volts);
                analogUpdates.Add(() => uno.SetAnalogVoltage(analogInput, node.Volts)); // a net that never changes
            }
        }
        // Analog-only inputs (the Nano's A6 and A7, the ATtiny85's ADC0 on RESET): the ADC reads their nets.
        foreach (string name in uno.AnalogOnlyInputs)
        {
            var node = NodeOf(new PinRef(part.Id, BoardKinds.PartPin(part.Type, name)));
            node.Changed += changed => uno.SetAnalogVoltage(name, changed.Volts);
            analogUpdates.Add(() => uno.SetAnalogVoltage(name, node.Volts));
        }
        var reset = NodeOf(new PinRef(part.Id, "RESET"));
        if (chip && uno.Fuses.ResetDisabled)
        {
            return; // RSTDISBL: RESET is a port pin (PC6 on the ATmega328P), wired with the others
        }
        if (chip)
        {
            // RESET: the chip's internal pull-up (30 to 60 kΩ), and the line held low from outside holding the chip
            // in reset. With DWEN programmed it is the debugWIRE line, pulled up, which does not reset the chip.
            Network.Add(new Driver(reset)).Drive(supply, 45_000);
            if (uno.Fuses.DebugWireEnabled)
            {
                return;
            }
            var resetLevel = family.Input(reset);
            resetLevel.Changed += line => uno.HoldResetPin(!line.Level);
            if (!resetLevel.Level)
            {
                uno.HoldResetPin(true);
            }
            return;
        }
        // RESET: the board's 10 kΩ pull-up, and the reset button (or a programmer) pulling the line low.
        Network.Add(new Driver(reset)).Drive(5.0, 10_000);
        var button = Network.Add(new Driver(reset));
        uno.ResetLine.Changed += line =>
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
    }

    /// <summary>A coil, with its inductance and its winding's resistance.</summary>
    public const string Inductor = "inductor", HenriesParam = "henries", WindingOhmsParam = "ohms";

    /// <summary>The coil that Raspberry Pi gives an RP2350: 3.3 µH.</summary>
    public const double DefaultHenries = 3.3e-6, DefaultWindingOhms = 0.1;

    private void AddPart(PartInstance part)
    {
        Node N(string pin) => NodeOf(new PinRef(part.Id, pin));
        switch (part.Type)
        {
            case "resistor":
                var resistor = Network.Add(new Conductance(N("1"), N("2"), Param(part, "ohms", 1000)));
                currentElements[part.Id] = (() => resistor.Amps, (new PinRef(part.Id, "1"), new PinRef(part.Id, "2")));
                break;
            case "capacitor":
                Network.Add(new Capacitor(N("1"), N("2"), Param(part, "farads", 1e-7)));
                break;
            case "capacitor-electrolytic":
                Network.Add(new Capacitor(N("+"), N("-"), Param(part, "farads", 1e-5)));
                break;
            case Inductor:
                var coil = Network.Add(new Electrical.Inductor(N("1"), N("2"), Param(part, HenriesParam, DefaultHenries), Param(part, WindingOhmsParam, DefaultWindingOhms)));
                currentElements[part.Id] = (() => coil.Amps, (new PinRef(part.Id, "1"), new PinRef(part.Id, "2")));
                break;
            case "dc-motor":
                var motor = new MotorState(Network.Add(new DcMotor(N("+"), N("-"), DcMotorSpec.Rf300fa)), () => Time);
                behaviors[part.Id] = motor;
                currentElements[part.Id] = (() => motor.Motor.Amps, (new PinRef(part.Id, "+"), new PinRef(part.Id, "-")));
                break;
            case var type when Analog.AnalogCatalog.IsAnalog(type):
                AddAnalog(part, Analog.AnalogCatalog.Spec(type));
                break;
            case var type when Analog.DiscreteCatalog.IsDiscrete(type):
                AddDiscrete(part, Analog.DiscreteCatalog.Spec(type));
                break;
            case "led":
                var led = new LedState(Network.Add(new Diode(N("A"), N("K"), ForwardVolts(part))));
                behaviors[part.Id] = led;
                currentElements[part.Id] = (() => led.Diode.Amps, (new PinRef(part.Id, "A"), new PinRef(part.Id, "K")));
                break;
            case "potentiometer":
                behaviors[part.Id] = new PotentiometerState(Network, N("1"), N("W"), N("3"), Param(part, "ohms", 10_000),
                    Param(part, "position", 0.5));
                break;
            case "pushbutton":
                behaviors[part.Id] = new PushbuttonState(new SwitchContact(this, Network.Add(new Conductance(N("1"), N("3"), OpenOhms)), ClosedOhms)
                {
                    Bounces = 0.5 <= Param(part, SwitchContact.BounceParam, 0),
                });
                break;
            case "keypad-4x4":
                behaviors[part.Id] = new Keypad(this, [N("R1"), N("R2"), N("R3"), N("R4")],
                    [N("C1"), N("C2"), N("C3"), N("C4")], MatrixKeypad.TicTacToeLayout)
                {
                    Bounces = 0.5 <= Param(part, SwitchContact.BounceParam, 0),
                };
                break;
            case "kyx-3102as":
                var common = N("COM");
                var segments = new[] { "a", "b", "c", "d", "e", "f", "g", "DP" }
                    .Select(name => Network.Add(new Diode(N(name), common, 1.8))).ToList();
                behaviors[part.Id] = new SevenSegmentState(segments);
                break;
            case "kyx-3101b":
                // Common anode: each segment's LED runs from COM (pins 3 and 14) to its own pin. The right decimal
                // point is DP's bit; the left one follows it.
                var anode = N("COM");
                var anodeSegments = new[] { "a", "b", "c", "d", "e", "f", "g", "RDP", "LDP" }
                    .Select(name => Network.Add(new Diode(anode, N(name), 1.8))).ToList();
                behaviors[part.Id] = new SevenSegmentState(anodeSegments);
                break;
            case "st7789-240x320":
                AddScreen(part);
                break;
            case var type when Chips.ChipCatalog.IsChip(type):
                AddChip(part, Chips.ChipCatalog.Spec(type));
                break;
            case var type when Modules.ModuleCatalog.Find(type) is { } module:
                AddModule(part, module);
                break;
        }
    }

    private readonly List<ChipBinding> chips = [];

    /// <summary>
    /// A catalog chip, working when its supply pin's net is held at a supply voltage and its ground pin's net at
    /// 0 V; a 74LS chip also needs 4.75 to 5.25 V.
    /// </summary>
    private void AddChip(PartInstance part, Chips.ChipSpec spec)
    {
        var supply = NodeOf(new PinRef(part.Id, spec.Supply));
        var ground = NodeOf(new PinRef(part.Id, spec.Ground));
        if (supply.FixedVolts is not { } volts || 0 >= volts || 0 != ground.FixedVolts)
        {
            Warnings.Add($"{part.Id}: {spec.Supply} is not connected to a supply or {spec.Ground} is not connected to " +
                "GND, so the chip does nothing.");
            return;
        }
        if (Chips.ChipFamily.Hc == spec.Family && (2.0 > volts || 6.0 < volts))
        {
            Warnings.Add($"{part.Id}: a 74HC chip needs 2 to 6 V on VCC; it has {volts} V, so it does nothing.");
            return;
        }
        if (Chips.ChipFamily.Ttl == spec.Family && (4.75 > volts || 5.25 < volts))
        {
            Warnings.Add($"{part.Id}: a 74LS chip needs 4.75 to 5.25 V on VCC; it has {volts} V, so it does nothing.");
            return;
        }
        double switchVolts = volts;
        if (spec.Pins.Contains("VEE"))
        {
            if (NodeOf(new PinRef(part.Id, "VEE")).FixedVolts is { } negativeVolts)
            {
                switchVolts -= negativeVolts;
            }
            else
            {
                Warnings.Add($"{part.Id}: VEE is not connected to a supply or GND; it is taken as connected to VSS. A real " +
                    "chip's switches do not work reliably without it.");
            }
            if (volts > switchVolts || 20 < switchVolts)
            {
                Warnings.Add($"{part.Id}: VEE must be at VSS or below it, and at most 20 V below VDD, so the chip does nothing.");
                return;
            }
        }
        var binding = new ChipBinding(Network, pin => NodeOf(new PinRef(part.Id, pin)), spec, volts, switchVolts, chips.Count);
        chips.Add(binding);
        behaviors[part.Id] = binding.Chip;
    }

    /// <summary>
    /// The ST7789V module on the board's SPI: its SDA must share a net with the board's MOSI (D11 on the Uno and Nano,
    /// D51 on the Mega) and its SCL with SCK (D13, or D52). It reads CS and DC from the board pins on those nets, and
    /// RST from its net. In a design without one of those boards or their chips it reads its nets, whatever drives them.
    /// </summary>
    private void AddScreen(PartInstance part)
    {
        if (null == Board && 0 < roundBoards.Count)
        {
            var wired = new St7789Display(null, InputPin(part, "CS"), InputPin(part, "DC"), InputSignal(part, "RST"));
            AddSpi(part, wired, "SDA", "SCL", "CS", null);
            behaviors[part.Id] = wired;
            return;
        }
        if (null == Board || null == BoardId)
        {
            Warnings.Add($"{part.Id}: the screen needs a board.");
            return;
        }
        string boardType = Project.Part(BoardId).Type;
        bool Joined(string screenPin, string boardPin) =>
            Netlist.Connected(new PinRef(part.Id, screenPin), new PinRef(BoardId, BoardKinds.PartPin(boardType, boardPin)));
        string? BoardPinOn(string screenPin) => Board.PinNames.FirstOrDefault(name => Joined(screenPin, name));
        var (mosi, sck) = BoardKinds.SpiPins(boardType);
        if (!Joined("SDA", mosi) || !Joined("SCL", sck))
        {
            Warnings.Add($"{part.Id}: SDA and SCL must go to {mosi} (MOSI) and {sck} (SCK), the board's SPI pins.");
            return;
        }
        string? cs = BoardPinOn("CS"), dc = BoardPinOn("DC");
        if (null == cs || null == dc)
        {
            Warnings.Add($"{part.Id}: CS and DC must each go to a board pin.");
            return;
        }
        IBoard board = Board;
        var reset = LogicFamily.Cmos4000.Input(NodeOf(new PinRef(part.Id, "RST")));
        behaviors[part.Id] = new St7789Display(board.Spi, board.Pin(cs), board.Pin(dc), reset);
    }

    internal static double Param(PartInstance part, string name, double fallback) =>
        null != part.Params && part.Params.TryGetValue(name, out var value) ? value.GetDouble() : fallback;

    /// <summary>An LED's forward voltage from its color: red 1.8 V, yellow and green 2.0 V, blue and white 3.0 V.</summary>
    private static double ForwardVolts(PartInstance part)
    {
        string color = null != part.Params && part.Params.TryGetValue("color", out var value)
            ? value.GetString() ?? "red"
            : "red";
        return color switch
        {
            "red" => 1.8,
            "yellow" or "green" => 2.0,
            _ => 3.0,
        };
    }

    /// <summary>A pin of the board seen through the network: applying a level drives the pin's net through a
    /// resistance, as the Uno's USB serial chip drives D0.</summary>
    private sealed class NetPin(string name, Driver driver, double ohms) : IDigitalPin
    {
        public string Name { get; } = name;

        public PinDrive Drive => PinDrive.Input;

        public event Action<IDigitalPin>? DriveChanged
        {
            add { }
            remove { }
        }

        public void Apply(bool high) => driver.Drive(high ? 5.0 : 0, ohms);
    }
}

/// <summary>An LED in a running circuit.</summary>
public sealed class LedState(Diode diode)
{
    public Diode Diode { get; } = diode;

    public bool IsOn => Diode.Amps >= CircuitSimulation.LitAmps;

    public double Milliamps => Diode.Amps * 1000;
}

/// <summary>A DC motor in a running circuit: its speed, current, and how far it has turned, for the canvas and the
/// hover readout.</summary>
public sealed class MotorState(DcMotor motor, Func<double> clock)
{
    public DcMotor Motor { get; } = motor;

    /// <summary>The speed in revolutions per minute, positive with current from + to −.</summary>
    public double Rpm => Motor.Rpm;

    public double Milliamps => Motor.Amps * 1000;

    /// <summary>The revolutions turned by the simulation's time now.</summary>
    public double Turns => Motor.Turns(clock());
}

/// <summary>A 7-segment display in a running circuit: segments a to g and DP as LEDs to the common cathode.</summary>
public sealed class SevenSegmentState(IReadOnlyList<Diode> segments)
{
    public IReadOnlyList<Diode> Segments { get; } = segments;

    /// <summary>The lit segments: a in bit 0 to g in bit 6, DP in bit 7 (the right one), and a left decimal point,
    /// where the display has one, in bit 8.</summary>
    public int LitSegments
    {
        get
        {
            int lit = 0;
            for (int i = 0; Segments.Count > i; ++i)
            {
                if (Segments[i].Amps >= CircuitSimulation.LitAmps)
                {
                    lit |= 1 << i;
                }
            }
            return lit;
        }
    }

    /// <summary>The digit the lit segments a to g show, or null.</summary>
    public char? Digit => SevenSegmentDisplay.DigitOf(LitSegments);
}

/// <summary>A 4x4 matrix keypad in a running circuit: each key closes a switch between its row and column lines.</summary>
public sealed class Keypad : IBouncingPart
{
    private readonly Dictionary<char, SwitchContact> switches = [];

    /// <summary>The key characters by row and column, as the program's keymap names them.</summary>
    public char[,] Layout { get; }

    public Keypad(CircuitSimulation simulation, IReadOnlyList<Node> rows, IReadOnlyList<Node> columns, char[,] layout)
    {
        Layout = layout;
        for (int row = 0; rows.Count > row; ++row)
        {
            for (int column = 0; columns.Count > column; ++column)
            {
                switches[layout[row, column]] = new SwitchContact(simulation, simulation.Network.Add(
                    new Conductance(rows[row], columns[column], CircuitSimulation.OpenOhms)), CircuitSimulation.ClosedOhms);
            }
        }
    }

    public bool Bounces
    {
        get;
        set
        {
            field = value;
            foreach (var contact in switches.Values) contact.Bounces = value;
        }
    }

    public void Press(char key) => switches[key].Set(true);

    public void Release(char key) => switches[key].Set(false);

    public bool IsPressed(char key) => switches[key].Closed;
}

/// <summary>
/// A potentiometer in a running circuit: its resistance split between the ends at the wiper's position, 0 at end 1 and
/// 1 at end 3. Each side keeps at least <see cref="CircuitSimulation.ClosedOhms"/>.
/// </summary>
public sealed class PotentiometerState
{
    private readonly Conductance first, second;

    public double Ohms { get; }

    public PotentiometerState(ElectricalNetwork network, Node end1, Node wiper, Node end3, double ohms, double position)
    {
        Ohms = ohms;
        first = network.Add(new Conductance(end1, wiper, CircuitSimulation.OpenOhms));
        second = network.Add(new Conductance(wiper, end3, CircuitSimulation.OpenOhms));
        Position = position;
    }

    /// <summary>The wiper's position from end 1 (0) to end 3 (1).</summary>
    public double Position
    {
        get;
        set
        {
            field = Math.Clamp(value, 0, 1);
            first.SetOhms(Math.Max(CircuitSimulation.ClosedOhms, Ohms * field));
            second.SetOhms(Math.Max(CircuitSimulation.ClosedOhms, Ohms * (1 - field)));
        }
    }
}

/// <summary>A pushbutton in a running circuit: pressed, it joins legs 1 and 2 to legs 3 and 4.</summary>
public sealed class PushbuttonState(SwitchContact contact) : IBouncingPart
{
    public bool Bounces { get => contact.Bounces; set => contact.Bounces = value; }

    public void Press() => contact.Set(true);

    public void Release() => contact.Set(false);

    public bool IsPressed => contact.Closed;
}

/// <summary>A part whose contacts can be made to bounce while it runs.</summary>
public interface IBouncingPart
{
    /// <summary>Whether its contacts bounce (see <see cref="SwitchContact"/>).</summary>
    bool Bounces { get; set; }
}
