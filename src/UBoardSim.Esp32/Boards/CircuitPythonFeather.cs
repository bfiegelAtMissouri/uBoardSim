// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Components.Storage;

namespace UBoardSim.Esp32.Boards;

/// <summary>
/// A Feather ESP32-S3 TFT running CircuitPython on a computer's USB port (see <see cref="FeatherSession"/>). The
/// CIRCUITPY drive starts with the given files
/// (by default a <c>code.py</c> that blinks the red LED), so every student starts from the same files, or with a drive
/// saved from an earlier session (<see cref="DriveImage"/>). Changing the drive while CircuitPython runs goes over USB,
/// as a computer's editor or file manager does, and CircuitPython reloads.
/// </summary>
public sealed class CircuitPythonFeather : FeatherSession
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

    /// <param name="romElf">The ESP32-S3 mask ROM (<see cref="Firmware.FirmwareStore.Esp32S3Rom"/>).</param>
    /// <param name="firmware">The CircuitPython flash image.</param>
    /// <param name="files">The CIRCUITPY drive's starting files by path; null for <see cref="StarterCode"/> alone. With
    /// <paramref name="drive"/>, files written over the saved drive's.</param>
    /// <param name="drive">A CIRCUITPY drive saved with <see cref="DriveImage"/>; ignored unless it is the partition's
    /// size.</param>
    /// <param name="layout">Which Feather; null for the Feather ESP32-S3 TFT. The firmware must be built for it.</param>
    /// <param name="sensors">Whether the sensors are on the STEMMA QT connector.</param>
    /// <param name="mac">The board's MAC address; null for the default.</param>
    public CircuitPythonFeather(byte[] romElf, byte[] firmware, IReadOnlyDictionary<string, byte[]>? files = null,
        byte[]? drive = null, FeatherLayout? layout = null, bool sensors = true, byte[]? mac = null)
        : base(romElf, board => Prepare(board, firmware, files, drive), false, layout, sensors, mac)
    {
        string digest = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(firmware));
        bool Is(Firmware.FirmwareFile release) => string.Equals(digest, release.Sha256, StringComparison.OrdinalIgnoreCase);
        symbols = Is(Firmware.FirmwareStore.CircuitPythonFeatherS3Tft) ? Firmware.FirmwareSymbols.CircuitPythonFeatherS3Tft
            : Is(Firmware.FirmwareStore.CircuitPythonFeatherS3ReverseTft) ? Firmware.FirmwareSymbols.CircuitPythonFeatherS3ReverseTft
            : null;
    }

    readonly Func<Firmware.FirmwareSymbols>? symbols;

    /// <summary>Whether the firmware is <see cref="Firmware.FirmwareStore.CircuitPythonFeatherS3Tft"/> or
    /// <see cref="Firmware.FirmwareStore.CircuitPythonFeatherS3ReverseTft"/>, whose symbol tables the simulator keeps, so
    /// that it can have Wi-Fi.</summary>
    public bool KnownRelease => null != symbols;

    /// <summary>Puts up an access point for CircuitPython to join (see <see cref="BoardRadio.EnableWifi(Firmware.FirmwareSymbols, Network.WirelessNetwork)"/>).
    /// Returns false, doing nothing, unless the firmware is <see cref="KnownRelease"/>.</summary>
    public bool EnableWifi(Network.VirtualAccessPoint? accessPoint = null) =>
        null != symbols && 0 == Radio.EnableWifi(symbols(), accessPoint).Count;

    /// <summary>Puts CircuitPython on <paramref name="network"/>, as the other overload does on one of its own.</summary>
    public bool EnableWifi(Network.WirelessNetwork network) => null != symbols && 0 == Radio.EnableWifi(symbols(), network).Count;

    /// <summary>Gives CircuitPython a Bluetooth LE controller on <paramref name="air"/> (see
    /// <see cref="BoardRadio.EnableBluetooth(Firmware.FirmwareSymbols, Bluetooth.BleAir)"/>). Returns whether it could: it needs a release the app ships.</summary>
    public bool EnableBluetooth(Bluetooth.BleAir air) => null != symbols && 0 == Radio.EnableBluetooth(symbols(), air).Count;

    /// <summary>Gives CircuitPython a Bluetooth LE controller of its own.</summary>
    public bool EnableBluetooth(Bluetooth.IHciController controller) => null != symbols && 0 == Radio.EnableBluetooth(symbols(), controller).Count;

    /// <summary>The file that CircuitPython keeps in a new drive's folder for a microSD card.</summary>
    public const string CardFolderNote = "sd/placeholder.txt";

    static void Prepare(FeatherEsp32S3Tft board, byte[] firmware, IReadOnlyDictionary<string, byte[]>? files, byte[]? drive)
    {
        board.LoadFlash(0, firmware);
        var (offset, size) = board.FatPartition() ?? throw new InvalidDataException("The firmware has no CIRCUITPY partition.");
        var volume = board.OpenFatPartition()!;
        if (null != drive && size == drive.Length)
        {
            drive.CopyTo(board.Chip.Bus.Flash, offset);
            volume = board.OpenFatPartition()!;
        }
        else
        {
            volume.Format();
            // A new drive has a lib folder for libraries, as CircuitPython makes on a board it formats, and the folder that a program
            // mounts a microSD card at, which CircuitPython requires.
            volume.CreateDirectory("lib");
            volume.CreateDirectory("sd");
            volume.WriteAllText(CardFolderNote, "SD cards mounted at /sd will hide this file from Python.\n");
            files ??= new Dictionary<string, byte[]> { ["code.py"] = Encoding.UTF8.GetBytes(StarterCode) };
        }
        foreach (var (path, bytes) in files ?? new Dictionary<string, byte[]>())
        {
            string folder = Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
            if (0 < folder.Length) volume.CreateDirectory(folder);
            volume.WriteAllBytes(path, bytes);
        }
    }

    /// <summary>A copy of the CIRCUITPY partition as it is in flash, to give a later board as its drive. (What
    /// CircuitPython still holds in its write cache is not in it.)</summary>
    public byte[] DriveImage()
    {
        var (offset, size) = Board.FatPartition()!.Value;
        return Board.Chip.Bus.Flash.AsSpan(offset, size).ToArray();
    }

    /// <summary>The size of the CIRCUITPY partition in bytes.</summary>
    public int DriveSize => Board.FatPartition()!.Value.Size;

    /// <summary>
    /// Uses the CIRCUITPY drive: straight in flash before the board has run, over USB after, as the computer's file
    /// manager does (while the board runs; requests wait while it is paused). <paramref name="done"/> reports whether
    /// it worked. A request that fails (the drive is full, or a path names a file where a folder must be) changes
    /// nothing.
    /// </summary>
    public void UseDrive(Action<FatVolume> use, bool write, Action<bool>? done = null)
    {
        if (0 == Board.Chip.Cycles)
        {
            // Changes go to a copy, which replaces the partition only if they all worked.
            var (offset, size) = Board.FatPartition()!.Value;
            var copy = DriveImage();
            bool worked = true;
            try
            {
                use(new FatVolume(copy, 0, size));
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException)
            {
                worked = false;
            }
            if (worked && write) copy.CopyTo(Board.Chip.Bus.Flash, offset);
            done?.Invoke(worked);
            return;
        }
        if (write) Computer.EditDrive(use, done);
        else Computer.ReadDrive(use, done);
    }

    /// <summary>Saves a file to the CIRCUITPY drive (see <see cref="UseDrive"/>).</summary>
    public void SaveFile(string path, string text, Action<bool>? done = null) =>
        UseDrive(drive => drive.WriteAllText(path, text), true, done);

    /// <summary>Saves files to the CIRCUITPY drive by path, making the folders they need.</summary>
    public void SaveFiles(IReadOnlyList<(string Path, byte[] Bytes)> files, Action<bool>? done = null) => ChangeFiles(files, [], done);

    /// <summary>Saves files to the CIRCUITPY drive as <see cref="SaveFiles"/> does, and deletes others.</summary>
    public void ChangeFiles(IReadOnlyList<(string Path, byte[] Bytes)> files, IReadOnlyList<string> deleted, Action<bool>? done = null) =>
        UseDrive(drive =>
        {
            foreach (string path in deleted)
                if (drive.FileExists(path)) drive.Delete(path);
            foreach (var (path, bytes) in files)
            {
                int slash = path.LastIndexOf('/');
                if (0 < slash) drive.CreateDirectory(path[..slash]);
                drive.WriteAllBytes(path, bytes);
            }
        }, true, done);

    /// <summary>Reads a file from the CIRCUITPY drive; null if it is missing.</summary>
    public void ReadFile(string path, Action<string?> done)
    {
        string? text = null;
        UseDrive(drive => text = drive.FileExists(path) ? drive.ReadAllText(path) : null, false, _ => done(text));
    }

    /// <summary>Reads a file's bytes from the CIRCUITPY drive; null if it is missing.</summary>
    public void ReadBytes(string path, Action<byte[]?> done)
    {
        byte[]? bytes = null;
        UseDrive(drive => bytes = drive.FileExists(path) ? drive.ReadAllBytes(path) : null, false, _ => done(bytes));
    }

    /// <summary>
    /// The program files on the CIRCUITPY drive, in <see cref="ProgramNames"/> order: the first is the one CircuitPython
    /// runs; an empty list if there is none.
    /// </summary>
    public void FindPrograms(Action<IReadOnlyList<string>> done)
    {
        IReadOnlyList<string> found = [];
        UseDrive(drive => found = Programs(drive), false, _ => done(found));
    }

    /// <summary>The program files in a drive's root, in <see cref="ProgramNames"/> order.</summary>
    public static IReadOnlyList<string> Programs(FatVolume drive) => ProgramNames.Where(drive.FileExists).ToArray();
}
