// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text.Json;
using UBoardSim.App;
using UBoardSim.Circuit.Boards;

namespace UBoardSim.App.Tests;

/// <summary>The editors' debugging files that Program > Set up debugging writes.</summary>
public sealed class DebugSetupTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("uboardsim-debug-").FullName;

    public void Dispose() => Directory.Delete(folder, true);

    private string File(string path, string text = "")
    {
        string full = Path.Combine(folder, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, text);
        return full;
    }

    private string Read(string path) => System.IO.File.ReadAllText(Path.Combine(folder, path));

    private static string Program(string name) => OperatingSystem.IsWindows() ? name + ".exe" : name;

    private static JsonElement Parse(string text) =>
        JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }).RootElement;

    [Fact(DisplayName = "Debugging setup: a list in a settings file gets an item, or a new one in place of its own, and keeps its comments and the rest")]
    public void Lists()
    {
        const string Text = """
            {
                // Mine
                "version": "0.2.0", "other": { "configurations": [1] },
                "configurations": [
                    { "name": "a", "args": ["]"], }, // first
                    { "name": "b" },
                ],
                "compounds": []
            }
            """;
        string added = JsonList.Set(Text, "configurations", "name", "c", "{ \"name\": \"c\" }")!;
        Assert.Equal(["c", "a", "b"], Parse(added).GetProperty("configurations").EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.Contains("// Mine", added);
        Assert.Contains("// first", added);
        string replaced = JsonList.Set(added, "configurations", "name", "a", "{ \"name\": \"a\", \"new\": 1 }")!;
        Assert.Equal(1, Parse(replaced).GetProperty("configurations")[1].GetProperty("new").GetInt32());
        Assert.Equal(3, Parse(replaced).GetProperty("configurations").GetArrayLength());
        Assert.Equal("[\n{},\n{}]".Length, JsonList.Set(JsonList.Set("[]", null, "x", "y", "{}")!, null, "x", "y", "{}")!.Length);
        Assert.Null(JsonList.Set("{ \"configurations\": [ }", "configurations", "name", "a", "{}"));
        Assert.Null(JsonList.Set("[]", "configurations", "name", "a", "{}"));
        Assert.Null(JsonList.Set("", null, "name", "a", "{}"));
    }

    [Fact(DisplayName = "Debugging setup: a Feather's exported sketch gets a launch.json and a debug_custom.json with the newest installed debugger; again, with another port, changes only its own")]
    public void ArduinoSketch()
    {
        File("Blink/Blink.ino");
        string program = File("Blink/build/esp32.esp32.adafruit_feather_esp32s3_tft/Blink.ino.merged.bin");
        File("Blink/build/esp32.esp32.adafruit_feather_esp32s3_tft/Blink.ino.elf");
        File("Blink/build/esp32.esp32.adafruit_feather_esp32s3_tft/sdkconfig"); // as the ESP32 platform exports
        File("Blink/.vscode/launch.json", "{ \"version\": \"0.2.0\", \"configurations\": [ { \"name\": \"mine\" } ] }");
        string tool = Path.Combine("arduino", "packages", "esp32", "tools", "xtensa-esp-elf-gdb");
        string older = File(Path.Combine(tool, "9", "bin", Program("xtensa-esp32s3-elf-gdb"))), newer = File(Path.Combine(tool, "10", "bin", Program("xtensa-esp32s3-elf-gdb")));
        System.IO.File.SetLastWriteTimeUtc(older, DateTime.UtcNow.AddYears(-1));
        string arduino = Path.Combine(folder, "arduino");
        var result = DebugSetup.Write("feather", EspParts.FeatherS3Tft, program, 3334, arduino, []);
        Assert.True(result.Succeeded, result.Message);
        Assert.True(DebugSetup.Write("feather", EspParts.FeatherS3Tft, program, 3335, arduino, []).Succeeded);

        var configurations = Parse(Read("Blink/.vscode/launch.json")).GetProperty("configurations");
        Assert.Equal(["uBoardSim: feather", "mine"], configurations.EnumerateArray().Select(item => item.GetProperty("name").GetString()));
        Assert.Equal("${workspaceFolder}/build/esp32.esp32.adafruit_feather_esp32s3_tft/Blink.ino.elf", configurations[0].GetProperty("program").GetString());
        Assert.Equal(newer, configurations[0].GetProperty("miDebuggerPath").GetString());
        Assert.Equal("localhost:3335", configurations[0].GetProperty("miDebuggerServerAddress").GetString());
        var custom = Parse(Read("Blink/debug_custom.json")).EnumerateArray().ToList();
        Assert.Equal(["esp32:esp32:adafruit_feather_esp32s3_tft", "esp32:esp32:adafruit_feather_esp32s3_tft:programmer=esptool"],
            custom.Select(item => item.GetProperty("configId").GetString()).Order(StringComparer.Ordinal));
        Assert.All(custom, item => Assert.Equal(("external", "localhost:3335"), (item.GetProperty("server").GetString(), item.GetProperty("gdbTarget").GetString())));
    }

    [Fact(DisplayName = "Debugging setup: an Uno uses avr-gdb from the computer, and VS Code alone; what is missing is said and nothing written")]
    public void AvrAndMissing()
    {
        File("S/S.ino");
        string program = File("S/build/S.ino.hex");
        Assert.Contains("Optimize for Debugging", DebugSetup.Write("uno", "arduino-uno-r3", program, 3333, folder, []).Message);
        File("S/build/S.ino.elf");
        Assert.Contains("avr-gdb was not found", DebugSetup.Write("uno", "arduino-uno-r3", program, 3333, folder, []).Message);
        Assert.Contains("Boards Manager", DebugSetup.Write("pico", PicoParts.Pico, program, 3333, folder, []).Message);
        Assert.False(Directory.Exists(Path.Combine(folder, "S", ".vscode")));
        string gdb = File(Path.Combine("bin", Program("avr-gdb")));
        Assert.True(DebugSetup.Write("uno", "arduino-uno-r3", program, 3333, folder, [Path.Combine(folder, "bin")]).Succeeded);
        Assert.Equal(gdb, Parse(Read("S/.vscode/launch.json")).GetProperty("configurations")[0].GetProperty("miDebuggerPath").GetString());
        Assert.False(System.IO.File.Exists(Path.Combine(folder, "S", "debug_custom.json")));
        File("S/.vscode/launch.json", "not json");
        Assert.False(DebugSetup.Write("uno", "arduino-uno-r3", program, 3333, folder, [Path.Combine(folder, "bin")]).Succeeded);
        Assert.Equal("not json", Read("S/.vscode/launch.json"));
    }

    [Fact(DisplayName = "Debugging setup: a Pico 2's RISC-V program gets the RISC-V debugger, in VS Code alone")]
    public void Pico2RiscV()
    {
        File("S/S.ino");
        string program = File("S/build/S.ino.uf2");
        byte[] header = new byte[52];
        header[18] = 243; // e_machine: RISC-V
        System.IO.File.WriteAllBytes(File("S/build/S.ino.elf"), header);
        string tools = Path.Combine("arduino", "packages", "rp2040", "tools");
        File(Path.Combine(tools, "pqt-gcc", "5", "bin", Program("arm-none-eabi-gdb")));
        string gdb = File(Path.Combine(tools, "pqt-gcc-riscv", "5", "bin", Program("riscv32-unknown-elf-gdb")));
        var result = DebugSetup.Write("pico", PicoParts.Pico2, program, 3333, Path.Combine(folder, "arduino"), []);
        Assert.True(result.Succeeded, result.Message);
        Assert.Contains("does not debug a Pico 2's RISC-V programs", result.Message);
        Assert.Equal(gdb, Parse(Read("S/.vscode/launch.json")).GetProperty("configurations")[0].GetProperty("miDebuggerPath").GetString());
        Assert.False(System.IO.File.Exists(Path.Combine(folder, "S", "debug_custom.json")));
    }

    [Fact(DisplayName = "App: Program > Set up debugging gives the second board's port and says what to do next")]
    public void Command() => Gui.Run(window =>
    {
        var view = window.View;
        File("S/S.ino");
        File("S/build/S.ino.elf");
        string program = File("S/build/S.ino.uf2");
        string arduino = Path.Combine(folder, "arduino");
        File(Path.Combine("arduino", "packages", "rp2040", "tools", "pqt-gcc", "5", "bin", Program("arm-none-eabi-gdb")));
        Assert.False(view.SetUpDebugging(arduino));
        var project = new UBoardSim.Circuit.Project();
        project.Parts.Add(new UBoardSim.Circuit.PartInstance { Id = "b", Type = PicoParts.Pico, X = 0, Y = 40, Program = program });
        project.Parts.Add(new UBoardSim.Circuit.PartInstance { Id = "a", Type = "arduino-uno-r3", X = 0, Y = 0 });
        view.Show(project, "two boards", null);
        Assert.True(view.SetUpDebugging(arduino));
        Assert.Contains("localhost:3334", Read("S/.vscode/launch.json"));
        Assert.Contains("\"server\": \"external\"", Read("S/debug_custom.json"));
    });

    [Fact(DisplayName = "Debugging setup: a CircuitPython program gets a launch.json for VS Code's Python extension, in its own folder; again, with another port, changes only its own")]
    public void CircuitPython()
    {
        string program = File("drive/code.py", "pass");
        File("drive/.vscode/launch.json", "{ \"version\": \"0.2.0\", \"configurations\": [ { \"name\": \"mine\" } ] }");
        Assert.True(DebugSetup.WritePython("feather", program, 3433).Succeeded);
        var result = DebugSetup.WritePython("feather", program, 3434);
        Assert.True(result.Succeeded, result.Message);
        var configurations = Parse(Read("drive/.vscode/launch.json")).GetProperty("configurations");
        Assert.Equal(2, configurations.GetArrayLength());
        var ours = configurations.EnumerateArray().Single(item => "mine" != item.GetProperty("name").GetString());
        Assert.Equal("debugpy", ours.GetProperty("type").GetString());
        Assert.Equal("attach", ours.GetProperty("request").GetString());
        Assert.Equal(3434, ours.GetProperty("connect").GetProperty("port").GetInt32());
        File("drive/.vscode/launch.json", "nothing");
        Assert.False(DebugSetup.WritePython("feather", program, 3433).Succeeded);
    }
}
