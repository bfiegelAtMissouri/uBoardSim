// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Components;
using UBoardSim.Esp32.Usb;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// A Feather ESP32-S3 TFT running CircuitPython on a computer's USB port, with a sensor on its STEMMA QT connector of
/// each kind the course uses (a BME280, a VL53L1X, and an LSM6DSOX). The CIRCUITPY drive starts with the given files
/// (by default a <c>code.py</c> that blinks the red LED), so every student starts from the same files. Saving a file
/// while CircuitPython runs writes it over USB, as an editor on the computer does, and CircuitPython reloads.
/// </summary>
public sealed class CircuitPythonFeather
{
    /// <summary>The <c>code.py</c> a new board starts with.</summary>
    public const string StarterCode = """
        import time
        import board
        import digitalio
        import microcontroller

        led = digitalio.DigitalInOut(board.LED)
        led.direction = digitalio.Direction.OUTPUT

        print("Hello from the Feather ESP32-S3 TFT!")
        while True:
            led.value = not led.value
            print("CPU temperature:", microcontroller.cpu.temperature)
            time.sleep(1)

        """;

    /// <summary>The program file names CircuitPython looks for in CIRCUITPY's root folder, in its order: it runs the
    /// first one it finds.</summary>
    public static readonly IReadOnlyList<string> ProgramNames = ["code.txt", "code.py", "main.txt", "main.py"];

    public FeatherEsp32S3Tft Board { get; }

    public UsbComputer Computer { get; }

    public Bme280 Environment { get; } = new();

    public Vl53l1x Distance { get; } = new();

    public Lsm6dsox Motion { get; } = new();

    /// <summary>Emulated time since power-on, in seconds.</summary>
    public double Seconds { get; private set; }

    /// <summary>Text CircuitPython wrote to the USB serial port, as it arrives.</summary>
    public event Action<string>? SerialReceived;

    readonly Decoder decoder = Encoding.UTF8.GetDecoder();

    /// <param name="romElf">The ESP32-S3 mask ROM (<see cref="Firmware.FirmwareStore.Esp32S3Rom"/>).</param>
    /// <param name="firmware">The CircuitPython flash image.</param>
    /// <param name="files">The CIRCUITPY drive's starting files by path; null for <see cref="StarterCode"/> alone.</param>
    public CircuitPythonFeather(byte[] romElf, byte[] firmware, IReadOnlyDictionary<string, byte[]>? files = null)
    {
        Board = new FeatherEsp32S3Tft(romElf);
        Board.LoadFlash(0, firmware);
        var drive = Board.OpenFatPartition() ?? throw new InvalidDataException("The firmware has no CIRCUITPY partition.");
        drive.Format();
        foreach (var (path, bytes) in files ?? new Dictionary<string, byte[]> { ["code.py"] = Encoding.UTF8.GetBytes(StarterCode) })
        {
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
            if (0 < folder.Length) drive.CreateDirectory(folder);
            drive.WriteAllBytes(path, bytes);
        }
        Board.AddI2cDevice(Environment);
        Board.AddI2cDevice(Distance);
        Board.AddI2cDevice(Motion);
        Computer = new UsbComputer { Received = Receive };
        Board.PlugIn(Computer);
    }

    void Receive(byte[] bytes)
    {
        var chars = new char[decoder.GetCharCount(bytes, false)];
        decoder.GetChars(bytes, chars, false);
        if (0 < chars.Length) SerialReceived?.Invoke(new string(chars));
    }

    public void Run(double seconds)
    {
        Board.RunSeconds(seconds);
        Seconds += seconds;
    }

    /// <summary>Types text at the serial console (a Ctrl-C is "\x03").</summary>
    public void Type(string text) => Computer.Type(text);

    /// <summary>Saves a file to the CIRCUITPY drive: straight into flash before the board has run, over USB after;
    /// <paramref name="done"/> reports whether the write succeeded.</summary>
    public void SaveFile(string path, string text, Action<bool>? done = null)
    {
        if (0 == Seconds)
        {
            Board.OpenFatPartition()!.WriteAllText(path, text);
            done?.Invoke(true);
            return;
        }
        Computer.EditDrive(drive => drive.WriteAllText(path, text), done);
    }

    /// <summary>
    /// The program files on the CIRCUITPY drive, in <see cref="ProgramNames"/> order (read over USB once the board has
    /// run): the first is the one CircuitPython runs; an empty list if there is none.
    /// </summary>
    public void FindPrograms(Action<IReadOnlyList<string>> done)
    {
        static IReadOnlyList<string> Present(Storage.FatVolume drive) => ProgramNames.Where(drive.FileExists).ToArray();
        if (0 == Seconds)
        {
            done(Present(Board.OpenFatPartition()!));
            return;
        }
        Computer.ReadDrive(drive => done(Present(drive)));
    }

    /// <summary>Reads a file from the CIRCUITPY drive (over USB once the board has run); null if it is missing.</summary>
    public void ReadFile(string path, Action<string?> done)
    {
        if (0 == Seconds)
        {
            var drive = Board.OpenFatPartition()!;
            done(drive.FileExists(path) ? drive.ReadAllText(path) : null);
            return;
        }
        Computer.ReadDrive(drive => done(drive.FileExists(path) ? drive.ReadAllText(path) : null));
    }
}
