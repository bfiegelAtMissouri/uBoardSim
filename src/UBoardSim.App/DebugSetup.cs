// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Encodings.Web;
using System.Text.Json;
using UBoardSim.Circuit.Boards;
using UBoardSim.Esp32.Firmware;

namespace UBoardSim.App;

/// <summary>
/// Writes the files with which VS Code and the Arduino IDE 2 debug a board's program in uBoardSim, into the folder of its
/// sketch: a configuration in .vscode/launch.json, and the board's entries in debug_custom.json, which the Arduino IDE reads.
/// What else is in those files stays.
/// </summary>
public static class DebugSetup
{
    /// <summary>The result: what to tell the user, and whether anything was written.</summary>
    public sealed record Result(bool Succeeded, string Message);

    /// <summary>A board's debugger: its program, where an Arduino platform keeps it (a package and a tool), and the names the
    /// Arduino IDE gives the board (its FQBN), without options.</summary>
    private readonly record struct Debugger(string Program, string Package, string Tool, string Fqbn);

    /// <summary>A Pico 2's debugger for a program of its RISC-V cores, a choice in the Arduino IDE's Tools menu. The IDE does
    /// not debug those programs: the platform (6.5.0) has it look for this debugger among the Arm tools.</summary>
    private static readonly Debugger Pico2RiscV = new("riscv32-unknown-elf-gdb", "rp2040", "pqt-gcc-riscv", "");

    /// <summary>For an AVR, avr-gdb, which no Arduino platform has, and which the Arduino IDE does not debug.</summary>
    private static Debugger DebuggerOf(string type) => type switch
    {
        PicoParts.Pico or PicoParts.Rp2040 => new("arm-none-eabi-gdb", "rp2040", "pqt-gcc", "rp2040:rp2040:rpipico"),
        PicoParts.Pico2 or PicoParts.Rp2350 => new("arm-none-eabi-gdb", "rp2040", "pqt-gcc", "rp2040:rp2040:rpipico2"),
        EspParts.XiaoEsp32C3 => new("riscv32-esp-elf-gdb", "esp32", "riscv32-esp-elf-gdb", "esp32:esp32:XIAO_ESP32C3"),
        EspParts.XiaoEsp32C6 => new("riscv32-esp-elf-gdb", "esp32", "riscv32-esp-elf-gdb", "esp32:esp32:XIAO_ESP32C6"),
        EspParts.FeatherS3Tft => new("xtensa-esp32s3-elf-gdb", "esp32", "xtensa-esp-elf-gdb", "esp32:esp32:adafruit_feather_esp32s3_tft"),
        EspParts.FeatherS3ReverseTft => new("xtensa-esp32s3-elf-gdb", "esp32", "xtensa-esp-elf-gdb", "esp32:esp32:adafruit_feather_esp32s3_reversetft"),
        var bare when BareEspChip.Of(bare) is { } chip => EspChip.Esp32S3 == chip.Kind
            ? new("xtensa-esp32s3-elf-gdb", "esp32", "xtensa-esp-elf-gdb", "esp32:esp32:esp32s3")
            : new("riscv32-esp-elf-gdb", "esp32", "riscv32-esp-elf-gdb", EspChip.Esp32C3 == chip.Kind ? "esp32:esp32:esp32c3" : "esp32:esp32:esp32c6"),
        EspParts.NanoEsp32 => new("xtensa-esp32s3-elf-gdb", "esp32", "xtensa-esp-elf-gdb", "esp32:esp32:nano_nora"),
        _ => new("avr-gdb", "", "", ""),
    };

    /// <summary>Arduino's folder of installed platforms and tools.</summary>
    public static string ArduinoFolder => OperatingSystem.IsWindows()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Arduino15")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), OperatingSystem.IsMacOS() ? "Library/Arduino15" : ".arduino15");

    /// <summary>Where a debugger that is not Arduino's is looked for: the PATH, and where Homebrew and MacPorts install, which
    /// an app started from the Finder does not have in its PATH.</summary>
    public static IEnumerable<string> ProgramFolders =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Concat(OperatingSystem.IsWindows() ? [] : ["/opt/homebrew/bin", "/usr/local/bin", "/opt/local/bin"]);

    /// <param name="id">The board's part id.</param>
    /// <param name="type">Its part type.</param>
    /// <param name="programPath">Its program's file.</param>
    /// <param name="port">Its GDB server's port while the design runs.</param>
    public static Result Write(string id, string type, string programPath, int port, string? arduinoFolder = null, IEnumerable<string>? programFolders = null)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(programPath))!;
        if (FindElf(folder, Path.GetFileName(programPath)) is not { } elf)
        {
            return new(false, $"{Path.GetFileName(programPath)} has no .elf file beside it, which names the program's lines and variables. In the " +
                "Arduino IDE, turn on Sketch > Optimize for Debugging, choose Sketch > Export Compiled Binary, and load the program from " +
                "the sketch's build folder.");
        }
        var debugger = type is PicoParts.Pico2 or PicoParts.Rp2350 && IsRiscV(elf) ? Pico2RiscV : DebuggerOf(type);
        if (FindDebugger(debugger, arduinoFolder ?? ArduinoFolder, programFolders ?? ProgramFolders) is not { } gdb)
        {
            return new(false, 0 < debugger.Package.Length
                ? $"{debugger.Program} was not found in {Path.Combine(arduinoFolder ?? ArduinoFolder, "packages", debugger.Package)}. Install the board's " +
                  "platform in the Arduino IDE's Boards Manager."
                : "avr-gdb was not found. Debugging an AVR board needs it, and the Arduino IDE does not come with it. Install it, and choose this again.");
        }
        string sketch = SketchFolder(folder);
        string name = $"uBoardSim: {id}";
        string launch = $$"""
                    {
                        "name": {{Quoted(name)}},
                        "type": "cppdbg",
                        "request": "launch",
                        "program": {{Quoted("${workspaceFolder}/" + Path.GetRelativePath(sketch, elf).Replace('\\', '/'))}},
                        "cwd": "${workspaceFolder}",
                        "MIMode": "gdb",
                        "miDebuggerPath": {{Quoted(gdb)}},
                        "miDebuggerServerAddress": "localhost:{{port}}",
                        "stopAtEntry": false,
                        "externalConsole": false
                    }
            """;
        var changes = new List<(string Path, string Text)>();
        string launchPath = Path.Combine(sketch, ".vscode", "launch.json");
        if (JsonList.Set(ReadOr(launchPath, "{\n    \"version\": \"0.2.0\",\n    \"configurations\": [\n    ]\n}\n"), "configurations", "name", name, launch) is not { } launchText)
        {
            return new(false, $"{launchPath} is not a launch.json that can be read. Correct it or move it away, and choose this again.");
        }
        changes.Add((launchPath, launchText));
        bool arduinoIde = 0 < debugger.Fqbn.Length && File.Exists(Path.Combine(sketch, Path.GetFileName(sketch) + ".ino"));
        if (arduinoIde)
        {
            string customPath = Path.Combine(sketch, "debug_custom.json");
            string? custom = ReadOr(customPath, "[\n]\n");
            foreach (string configuration in Configurations(ExportedFqbn(folder) ?? debugger.Fqbn))
            {
                // "server" is what the IDE starts, and it puts it in place of a "servertype" given here.
                string item = $"  {{ \"configId\": {Quoted(configuration)}, \"server\": \"external\", \"gdbTarget\": \"localhost:{port}\" }}";
                custom = null == custom ? null : JsonList.Set(custom, null, "configId", configuration, item);
            }
            if (null == custom)
            {
                return new(false, $"{customPath} is not a list that can be read. Correct it or move it away, and choose this again.");
            }
            changes.Add((customPath, custom));
        }
        foreach (var (path, text) in changes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
        return new(true, $"Ready to debug {id} from {sketch}. Run the design here first. In VS Code (with Microsoft's C/C++ extension), open that " +
            $"folder, set a breakpoint, and start \"{name}\" in Run and Debug." + (arduinoIde
                ? " In the Arduino IDE, press Start Debugging; while debug_custom.json is in the folder, that debugs the board here, not a real one."
                : 0 < debugger.Fqbn.Length ? ""
                : 0 < debugger.Package.Length ? " The Arduino IDE does not debug a Pico 2's RISC-V programs." : " The Arduino IDE does not debug AVR boards.") +
            " After changing the sketch, export and load it again.");
    }

    /// <summary>Writes the launch.json with which VS Code's Python extension debugs a board's CircuitPython program.</summary>
    /// <param name="port">Its <see cref="UBoardSim.Esp32.PythonDebug.PythonDebugServer"/>'s port while the design runs.</param>
    public static Result WritePython(string id, string programPath, int port)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(programPath))!, name = $"uBoardSim: {id} (CircuitPython)";
        string launch = $$"""
                    {
                        "name": {{Quoted(name)}},
                        "type": "debugpy",
                        "request": "attach",
                        "connect": { "host": "127.0.0.1", "port": {{port}} }
                    }
            """;
        string launchPath = Path.Combine(folder, ".vscode", "launch.json");
        if (JsonList.Set(ReadOr(launchPath, "{\n    \"version\": \"0.2.0\",\n    \"configurations\": [\n    ]\n}\n"), "configurations", "name", name, launch) is not { } text)
        {
            return new(false, $"{launchPath} is not a launch.json that can be read. Correct it or move it away, and choose this again.");
        }
        Directory.CreateDirectory(Path.GetDirectoryName(launchPath)!);
        File.WriteAllText(launchPath, text);
        return new(true, $"Ready to debug {id}'s {Path.GetFileName(programPath)}. Press Run here first (again, if the design is running). In VS Code (with Microsoft's Python " +
            $"extension), open the folder {folder}, click left of a line's number to set a breakpoint, and start \"{name}\" in Run and Debug. To stop at a line that " +
            "runs once at the start, press the board's RESET here after VS Code connects. Program > Pause CircuitPython code at breakpoints turns this off, and the " +
            "program runs at its full speed again.");
    }

    /// <summary>The ELF file of a program: beside it, with the name of its sketch or project.</summary>
    private static string? FindElf(string folder, string program)
    {
        for (string name = program; 0 < name.Length; name = Path.GetFileNameWithoutExtension(name))
        {
            foreach (string elf in new[] { name, name + ".elf" })
            {
                if (elf.EndsWith(".elf", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(folder, elf)))
                {
                    return Path.Combine(folder, elf);
                }
            }
            if (!Path.HasExtension(name))
            {
                break;
            }
        }
        var all = Directory.GetFiles(folder, "*.elf");
        return 1 == all.Length ? all[0] : null;
    }

    /// <summary>Whether an ELF file's program is for RISC-V: its e_machine, the half word at 18, is 243.</summary>
    private static bool IsRiscV(string elf)
    {
        const int machineOffset = 18, riscV = 243;
        using var file = File.OpenRead(elf);
        byte[] header = new byte[machineOffset + 2];
        return header.Length == file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)
            && riscV == BitConverter.ToUInt16(header, machineOffset);
    }

    /// <summary>The newest installed version of a board's debugger.</summary>
    private static string? FindDebugger(Debugger debugger, string arduinoFolder, IEnumerable<string> programFolders)
    {
        string file = OperatingSystem.IsWindows() ? debugger.Program + ".exe" : debugger.Program;
        if (0 == debugger.Package.Length)
        {
            return programFolders.Select(folder => Path.Combine(folder, file)).FirstOrDefault(File.Exists);
        }
        string tools = Path.Combine(arduinoFolder, "packages", debugger.Package, "tools", debugger.Tool);
        return !Directory.Exists(tools) ? null : Directory.GetDirectories(tools).Select(version => Path.Combine(version, "bin", file))
            .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).ThenByDescending(path => path, StringComparer.Ordinal).FirstOrDefault();
    }

    /// <summary>The folder an editor opens: the one above the program that holds the sketch (NAME/NAME.ino), or a PlatformIO or
    /// ESP-IDF project; or the program's own.</summary>
    private static string SketchFolder(string programFolder)
    {
        string? Above(Func<DirectoryInfo, bool> holds)
        {
            for (var folder = new DirectoryInfo(programFolder); null != folder; folder = folder.Parent)
            {
                if (holds(folder))
                {
                    return folder.FullName;
                }
            }
            return null;
        }
        // The sketch first: an ESP32 sketch's export has ESP-IDF's sdkconfig in it.
        return Above(folder => File.Exists(Path.Combine(folder.FullName, folder.Name + ".ino")))
            ?? Above(folder => File.Exists(Path.Combine(folder.FullName, "platformio.ini")))
            ?? Above(folder => File.Exists(Path.Combine(folder.FullName, "sdkconfig"))) ?? programFolder;
    }

    /// <summary>The board a sketch was exported for: the Arduino IDE exports to build/PACKAGE.ARCHITECTURE.BOARD.</summary>
    private static string? ExportedFqbn(string programFolder)
    {
        string name = Path.GetFileName(programFolder);
        return 3 == name.Split('.').Length && "build" == Path.GetFileName(Path.GetDirectoryName(programFolder)) ? name.Replace('.', ':') : null;
    }

    /// <summary>The names the Arduino IDE has for a board when it debugs: its FQBN with the options that matter to a debugger,
    /// and the programmer if one is chosen.</summary>
    private static string[] Configurations(string fqbn) => fqbn.StartsWith("esp32:", StringComparison.Ordinal)
        ? [fqbn, fqbn + ":programmer=esptool"] : [fqbn, fqbn + ":uploadmethod=picotool"];

    private static string ReadOr(string path, string text) => File.Exists(path) ? File.ReadAllText(path) : text;

    private static string Quoted(string text) => $"\"{JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping)}\"";
}
