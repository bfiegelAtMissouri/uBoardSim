// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: Adafruit's schematic and board files of the OV5640 camera breakout; OmniVision's OV5640 data sheet, table 6-7 (DVP timing).

using UBoardSim.Circuit.Electrical;
using UBoardSim.Circuit.Modules;
using UBoardSim.Components.Camera;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Circuit.Simulation;

public sealed partial class CircuitSimulation
{
    private readonly List<CameraModule> cameras = [];

    public IReadOnlyList<CameraModule> Cameras => cameras;

    private void AddCamera(PartInstance part, ModuleSpec spec, Func<string, Node> node)
    {
        var camera = new CameraModule(this, part.Id, node, "int" == TextSetting(part, spec, CameraModule.ClockParam))
        {
            Source = CameraModule.SourceNamed(TextSetting(part, spec, CameraModule.SourceParam)),
        };
        AddI2cModule(part, camera.Chip, "3V", "GND");
        cameras.Add(camera);
        behaviors[part.Id] = camera;
        analogUpdates.Add(camera.Start);
    }

    /// <summary>The ESP32-S3 board that alone is wired to a pin, and its GPIO there; null for any other net.</summary>
    private (S3InCircuit Board, int Gpio)? OnlyS3On(PinRef pin)
    {
        var others = Netlist.NetOf(pin).Pins.Where(other => pin != other && true != Project.TryPart(other.Part)?.Type.StartsWith("breadboard", StringComparison.Ordinal)).ToArray();
        if (1 != others.Length || !esps.TryGetValue(others[0].Part, out var esp) || esp is not S3InCircuit board) return null;
        var node = NodeOf(pin);
        foreach (var (gpio, driver, _) in board.WiredPins)
            if (node == driver.Node) return (board, gpio);
        return null;
    }

    /// <summary>What a camera's parallel port gives an ESP32-S3 that alone listens to its clock and data lines.</summary>
    public sealed class CameraPort
    {
        private readonly S3InCircuit board;
        private readonly sbyte[] lineOfPin = new sbyte[64];

        private CameraPort(S3InCircuit board)
        {
            this.board = board;
            Array.Fill(lineOfPin, (sbyte)-1);
        }

        /// <summary>The port of a camera whose clock and data pins go to one ESP32-S3 and nowhere else; null for another circuit.</summary>
        internal static CameraPort? Find(CircuitSimulation simulation, string camera)
        {
            if (simulation.OnlyS3On(new PinRef(camera, "PC")) is not var (board, clock)) return null;
            var port = new CameraPort(board);
            port.lineOfPin[clock] = LcdCam.PixelClockLine;
            for (int line = 0; 8 > line; ++line)
            {
                var pin = new PinRef(camera, $"D{line + 2}");
                if (!simulation.IsWired(pin)) continue;
                if (simulation.OnlyS3On(pin) is not var (other, gpio) || board != other) return null;
                port.lineOfPin[gpio] = (sbyte)line;
            }
            foreach (var (gpio, driver, _) in board.WiredPins)
            {
                if (simulation.NodeOf(new PinRef(camera, "VS")) == driver.Node) port.lineOfPin[gpio] = LcdCam.FrameSyncLine;
                if (simulation.NodeOf(new PinRef(camera, "HS")) == driver.Node) port.lineOfPin[gpio] = LcdCam.LineSyncLine;
            }
            return port;
        }

        internal void Take(bool frameSync, bool lineSync, byte[] data, int idle, double time) =>
            board.TakeCameraClocks(lineOfPin, frameSync, lineSync, data, idle, time);

        /// <summary>The levels of VS and HS while only the clock runs.</summary>
        internal void Rest(bool frameSync, bool lineSync, double time) => board.RestCamera(lineOfPin, frameSync, lineSync, time);

        /// <summary>The levels change, or the clock stands.</summary>
        internal void Move(double time) => board.RestCamera(null, false, false, time);
    }

    /// <summary>The frequency on a net that one ESP32-S3's clock output alone drives, kept out of the circuit; null for another net.</summary>
    internal Func<double>? ClockOn(PinRef pin)
    {
        if (OnlyS3On(pin) is not var (board, gpio)) return null;
        board.KeepClock(gpio);
        return () => board.ClockHertz(gpio);
    }
}

public enum CameraSource { Scene, Computer, File }

/// <summary>
/// Adafruit's OV5640 camera breakout. The sensor (<see cref="Ov5640"/>) sends its frames on VS (VSYNC), HS (HREF), PC (PCLK), and D2 to D9.
/// VS and HS change on their nets at their times. PC and the data lines change there too while anything but one ESP32-S3 is on them, or a
/// recorder follows them; otherwise the ESP32-S3's camera controller gets each line's clocks at the line's end, since a circuit cannot be solved
/// 16 million times a second. PC runs during the lines and for some clocks after each change of VS and HS, not without end as on a real one.
/// </summary>
public sealed class CameraModule
{
    public const string SourceParam = "source", FileParam = "file", ClockParam = "clock";

    private const double LeastSupplyVolts = 2.8, OutputOhms = 50, LookSeconds = 0.002, OscillatorHertz = 24_000_000;

    /// <summary>The clocks after a change of VS or HS: more than any filter of a receiver waits for.</summary>
    private const int IdleClocks = 16;

    private static readonly LogicFamily Inputs = new("OV5640", 1.0, 2.3);

    private readonly CircuitSimulation simulation;
    private readonly Node supply, ground;
    private readonly Driver frameSync, lineSync, pixelClock;
    private readonly Driver[] data = new Driver[8];
    private readonly PinRef[] fastPins;
    private readonly Components.DigitalSignal powerDown, reset;
    private readonly bool oscillator;
    private Func<double>? clock;
    private CircuitSimulation.CameraPort? port;
    private bool frameLevel, lineLevel, started;
    private long edges;
    private double edgesFrom, edgeHertz;

    public CameraModule(CircuitSimulation simulation, string id, Func<string, Node> node, bool oscillator)
    {
        (this.simulation, this.oscillator, Id) = (simulation, oscillator, id);
        (supply, ground) = (node("3V"), node("GND"));
        Driver Output(string pin) => simulation.Network.Add(new Driver(node(pin)));
        (frameSync, lineSync, pixelClock) = (Output("VS"), Output("HS"), Output("PC"));
        for (int line = 0; 8 > line; ++line) data[line] = Output($"D{line + 2}");
        fastPins = [new PinRef(id, "PC"), .. Enumerable.Range(2, 8).Select(line => new PinRef(id, $"D{line}"))];
        simulation.Network.Add(new Conductance(supply, node("RT"), 10_000));
        simulation.Network.Add(new Conductance(node("PD"), ground, 10_000));
        (powerDown, reset) = (Inputs.Input(node("PD")), Inputs.Input(node("RT")));
        powerDown.Changed += _ => Enable();
        reset.Changed += _ =>
        {
            if (!reset.Level) Chip.Reset();
            Enable();
        };
        Chip.ClockHertz = () => ClockHertz;
        supply.Changed += _ => Enable();
        if (!oscillator) clockNode = node("XC");
    }

    private readonly Node? clockNode;

    public string Id { get; }

    public Ov5640 Chip { get; } = new();

    public CameraSource Source { get; set; }

    /// <summary>The picture file's picture, for that source.</summary>
    public CameraPicture? File { get; set; }

    /// <summary>The computer's camera's newest picture, for that source, while the camera is open.</summary>
    public CameraPicture? Computer { get; set; }

    /// <summary>The frames it has sent, and the size of the last one in bytes.</summary>
    public int Frames { get; private set; }

    public int FrameBytes { get; private set; }

    public bool On => Chip.Enabled;

    public bool Streaming => On && Chip.Streaming;

    /// <summary>What it sees now. While its source has no picture, it is dark.</summary>
    public CameraPicture Seen => Source switch
    {
        CameraSource.Computer => Computer ?? Dark,
        CameraSource.File => File ?? Dark,
        _ => DrawnScene.At(simulation.Time),
    };

    private static readonly CameraPicture Dark = new(4, 3, new byte[4 * 3 * 3]);

    public static CameraSource SourceNamed(string name) => name switch
    {
        "computer" => CameraSource.Computer,
        "file" => CameraSource.File,
        _ => CameraSource.Scene,
    };

    private double ClockHertz => oscillator ? OscillatorHertz : clock?.Invoke() ?? 0;

    private void Enable()
    {
        Chip.Enabled = LeastSupplyVolts <= supply.Volts - ground.Volts && !powerDown.Level && reset.Level;
        if (!Chip.Enabled) Release();
    }

    /// <summary>Starts it once the circuit is there.</summary>
    public void Start()
    {
        if (started) return;
        started = true;
        port = CircuitSimulation.CameraPort.Find(simulation, Id);
        if (null != clockNode)
        {
            clock = simulation.ClockOn(new PinRef(Id, "XC"));
            if (null == clock) CountClock(clockNode);
        }
        Enable();
        Next(Frame().GetEnumerator());
    }

    /// <summary>Counts the edges of a clock from something else than an ESP32-S3.</summary>
    private void CountClock(Node node)
    {
        var level = Inputs.Input(node);
        level.Changed += _ => ++edges;
        clock = () =>
        {
            double seconds = simulation.Time - edgesFrom;
            if (1e-4 > seconds) return edgeHertz;
            edgeHertz = edges / 2.0 / seconds;
            (edges, edgesFrom) = (0, simulation.Time);
            return edgeHertz;
        };
    }

    /// <summary>Goes through the steps of <see cref="Frame"/>, each when the one before has said.</summary>
    private void Next(IEnumerator<double> steps)
    {
        steps.MoveNext();
        simulation.After(steps.Current, () => Next(steps));
    }

    /// <summary>The camera's work, without end: the seconds from each step to the next.</summary>
    private IEnumerable<double> Frame()
    {
        while (true)
        {
            if (!Streaming)
            {
                Release();
                yield return LookSeconds;
                continue;
            }
            var timing = Chip.Timing;
            double from = simulation.Time, end = from + timing.Line * timing.Lines, pixel = 1 / timing.PixelClockHertz;
            (frameLevel, lineLevel) = (Chip.FrameLevel, !Chip.LineLevel);
            DriveSync();
            foreach (double step in Clocks([], IdleClocks, pixel)) yield return step;
            yield return Until(from + Ov5640.SyncLines * timing.Line);
            frameLevel = !frameLevel;
            DriveSync();
            foreach (double step in Clocks([], IdleClocks, pixel)) yield return step;
            var frame = Chip.Capture(Seen);
            for (int row = 0; frame.Rows.Length > row && Streaming; ++row)
            {
                yield return Until(from + (frame.FirstLine + row * frame.LinesEach) * timing.Line);
                lineLevel = !lineLevel;
                DriveSync();
                foreach (double step in Clocks(frame.Rows[row], 0, pixel)) yield return step;
                lineLevel = !lineLevel;
                DriveSync();
                foreach (double step in Clocks([], IdleClocks, pixel)) yield return step;
            }
            FrameBytes = frame.Rows.Sum(row => row.Length);
            ++Frames;
            yield return Until(end);
        }
    }

    private double Until(double time) => Math.Max(0, time - simulation.Time);

    private void DriveSync()
    {
        Drive(frameSync, Chip.FrameSyncEnabled, frameLevel);
        Drive(lineSync, Chip.LineSyncEnabled, lineLevel);
    }

    private void Drive(Driver pin, bool enabled, bool level)
    {
        if (enabled && Chip.Enabled) pin.Drive(ground.Volts + (level ? supply.Volts - ground.Volts : 0), OutputOhms);
        else pin.Release();
    }

    private void Release()
    {
        port?.Move(simulation.Time);
        frameSync.Release();
        lineSync.Release();
        pixelClock.Release();
        foreach (var pin in data) pin.Release();
    }

    /// <summary>Clocks with data, and then some without.</summary>
    private IEnumerable<double> Clocks(byte[] bytes, int idle, double pixel)
    {
        int enabled = Chip.DataEnabled;
        port?.Move(simulation.Time);
        if (null != port && !fastPins.Any(simulation.IsWatched))
        {
            if (0 < bytes.Length) yield return bytes.Length * pixel;
            if (!Chip.ClockEnabled) yield break;
            if (0xFF != enabled) bytes = Array.ConvertAll(bytes, value => (byte)(value & enabled));
            port.Take(frameLevel, lineLevel, bytes, idle, simulation.Time);
            if (0 < idle) port.Rest(frameLevel, lineLevel, simulation.Time);
            yield break;
        }
        for (int n = 0; bytes.Length + idle > n; ++n)
        {
            // The data changes while PCLK is low, and is taken where it rises.
            Drive(pixelClock, Chip.ClockEnabled, false);
            int value = bytes.Length > n ? bytes[n] : 0;
            for (int line = 0; 8 > line; ++line) Drive(data[line], 0 != (enabled & 1 << line), 0 != (value & 1 << line));
            yield return pixel / 2;
            Drive(pixelClock, Chip.ClockEnabled, true);
            yield return pixel / 2;
        }
        Drive(pixelClock, Chip.ClockEnabled, false);
        if (0 < idle && Chip.ClockEnabled) port?.Rest(frameLevel, lineLevel, simulation.Time);
    }
}
