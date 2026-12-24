// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.Firmware;
using UBoardSim.Esp32.PythonDebug;

namespace UBoardSim.Tests;

/// <summary>Debugging a CircuitPython program in a design from an editor.</summary>
public sealed class PythonDebugTests
{
    private const string Import = "from _uboardsim_debug import _ubs_b,_ubs_s;";

    private static string At(int line, string rest) => $"_ubs_b[{32 + line}]and _ubs_s({line},{rest})";

    private static string[] Lines(string source) => new PythonInstrumenter(source).Program.Split('\n');

    [Fact(DisplayName = "CircuitPython debugging: each statement gets a check on its own line, and what is no statement, or cannot have one, stays")]
    public void Checks()
    {
        const string M = "\"\",globals()";
        string[] lines = Lines("""
            '''A docstring:
            x = 1'''
            import time  # a comment: with a colon
            @wrap
            def f(a, b=(1, 2), *rest, c: int = 3):
                "Says."
                total = 0
                for i, j in pairs(a in b):
                    total += i; k = 1
                else:
                    pass
                global g
                g = 2
                try:
                    with open(a) as file: return file
                except OSError as problem:
                    print(problem)
                return total
            while not f(1,
                        2):
                x, y = 1, \
                    2
            if (n := f(3)):
                del x
            class K:
                z = 1
            """);
        Assert.Equal("import time  # a comment: with a colon"[..11], lines[2][(Import + At(3, M) + ";").Length..][..11]);
        Assert.StartsWith(Import + At(3, M) + ";import time", lines[2]);
        Assert.Equal("@wrap", lines[3]);
        Assert.StartsWith("def f(", lines[4]);
        Assert.Equal("    \"Says.\"", lines[5]);
        const string Parameters = "\"f\",globals(),\"a\",a,\"b\",b,\"rest\",rest,\"c\",c";
        Assert.Equal("    " + At(7, Parameters) + ";total = 0", lines[6]);
        Assert.Equal("    for i, j in " + At(8, Parameters + ",\"total\",total") + "or  pairs(a in b):", lines[7]);
        Assert.Equal("        " + At(9, Parameters + ",\"total\",total,\"i\",i,\"j\",j") + ";total += i; k = 1", lines[8]);
        Assert.Equal("    else:", lines[9]);
        Assert.Equal("    global g", lines[11]);
        Assert.Equal("        with " + At(15, Parameters + ",\"total\",total") + "or  open(a) as file: return file", lines[14]);
        Assert.Equal("    except OSError as problem:", lines[15]);
        Assert.Equal("    " + At(18, Parameters + ",\"total\",total") + ";return total", lines[17]); // g is global
        Assert.Equal("while " + At(19, M) + "or  not f(1,", lines[18]);
        Assert.Equal("            2):", lines[19]);
        Assert.Equal("        2", lines[21]);
        Assert.Equal("if (n := f(3)):", lines[22]);
        Assert.Equal("    " + At(26, M) + ";z = 1", lines[25]);
    }

    [Fact(DisplayName = "CircuitPython debugging: a program that begins with a loop, an empty one, and one cut off anywhere are prepared, and keep their lines")]
    public void OddPrograms()
    {
        Assert.Equal(Import[..^1] + " # go", Lines("# go\nwhile True:\n    pass\n")[0]);
        Assert.Equal("while True:", Lines("while True:\n    pass\n")[0]);
        Assert.Equal("    " + Import + At(2, "\"\",globals()") + ";pass", Lines("while True:\n    pass\n")[1]);
        Assert.Equal("", new PythonInstrumenter("").Program);
        string whole = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Projects", "feather-i2c-sensors", "code.py")) + "x = '''a\\\nb''' + \"\\\"\" + r'\\'\r\ny = [1,\n  2]\n";
        for (int length = 0; whole.Length >= length; ++length)
        {
            string cut = whole[..length];
            Assert.Equal(cut.Count(c => '\n' == c), new PythonInstrumenter(cut).Program.Count(c => '\n' == c));
        }
    }

    /// <summary>An editor's side of the Debug Adapter Protocol. The design runs while it waits.</summary>
    private sealed class Editor : IDisposable
    {
        private readonly CircuitSimulation simulation;
        private readonly PythonDebugServer server;
        private readonly TcpClient client = new();
        private readonly List<byte> bytes = [];
        private readonly Queue<JsonObject> events = new();
        private int sequence;

        public Editor(CircuitSimulation simulation, PythonDebugServer server)
        {
            (this.simulation, this.server) = (simulation, server);
            client.Connect("127.0.0.1", server.Port);
        }

        public void Dispose() => client.Dispose();

        private JsonObject Next(Func<JsonObject?> wanted)
        {
            double end = simulation.Time + 15;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (end > simulation.Time && 240 > clock.Elapsed.TotalSeconds)
            {
                server.Poll();
                simulation.RunMilliseconds(1);
                if (simulation.Halted) Thread.Sleep(1);
                while (0 < client.Available) bytes.Add((byte)client.GetStream().ReadByte());
                while (Message() is { } message)
                {
                    events.Enqueue(message);
                }
                if (wanted() is { } found) return found;
            }
            throw new TimeoutException("The debugger did not answer.");
        }

        private JsonObject? Message()
        {
            string text = Encoding.Latin1.GetString([.. bytes]);
            int body = text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4;
            if (4 > body) return null;
            int length = int.Parse(text["Content-Length: ".Length..(body - 4)]);
            if (body + length > bytes.Count) return null;
            var message = JsonNode.Parse(Encoding.UTF8.GetString([.. bytes.Skip(body).Take(length)]))!.AsObject();
            bytes.RemoveRange(0, body + length);
            return message;
        }

        private JsonObject? Take(Func<JsonObject, bool> is_)
        {
            for (int i = events.Count; 0 < i; --i)
            {
                var message = events.Dequeue();
                if (is_(message)) return message;
                events.Enqueue(message);
            }
            return null;
        }

        public JsonNode Ask(string command, JsonObject? arguments = null)
        {
            int number = ++sequence;
            byte[] body = Encoding.UTF8.GetBytes(new JsonObject { ["seq"] = number, ["type"] = "request", ["command"] = command, ["arguments"] = arguments ?? [] }.ToJsonString());
            client.GetStream().Write([.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body]);
            var answer = Next(() => Take(message => "response" == (string)message["type"]! && number == (int)message["request_seq"]!));
            return (bool)answer["success"]! ? answer["body"]! : (string)answer["message"]!;
        }

        /// <summary>Waits for a stop: "reason line function".</summary>
        public string Stopped()
        {
            var stop = Next(() => Take(message => "event" == (string)message["type"]! && "stopped" == (string)message["event"]!));
            var frame = Ask("stackTrace")["stackFrames"]![0]!;
            return $"{stop["body"]!["reason"]} {frame["line"]} {frame["name"]}";
        }

        public string Go(string command)
        {
            Ask(command);
            return Stopped();
        }

        public int[] Break(string path, params int[] lines) => BreakWhen(path, [.. lines.Select(line => (line, (string?)null))]);

        public int[] BreakWhen(string path, params (int Line, string? Condition)[] lines) => [.. Ask("setBreakpoints", new()
        {
            ["source"] = new JsonObject { ["path"] = path },
            ["breakpoints"] = new JsonArray([.. lines.Select(line => new JsonObject { ["line"] = line.Line, ["condition"] = line.Condition })]),
        })["breakpoints"]!.AsArray().Select(set => (bool)set!["verified"]! ? (int)set["line"]! : 0)];

        public string Variables(int scope) => string.Join(" ", Ask("variables", new() { ["variablesReference"] = scope })["variables"]!.AsArray()
            .Select(variable => $"{variable!["name"]}={variable["value"]}"));
    }

    [Fact(DisplayName = "CircuitPython debugging: an editor stops a program in a design at breakpoints, steps into, over, and out of functions, sees variables, pauses it, and goes on after a reset, a save, and a disconnect")]
    public void Session()
    {
        string? romPath = CircuitPythonFirmware.RomPath, imagePath = CircuitPythonFirmware.ImagePath;
        Assert.SkipUnless(null != romPath && File.Exists(romPath), "The ESP32-S3 mask ROM is not available.");
        Assert.SkipUnless(null != imagePath && File.Exists(imagePath), "CircuitPython for the board is not available.");
        byte[] rom = File.ReadAllBytes(romPath), image = File.ReadAllBytes(imagePath);
        string folder = Directory.CreateTempSubdirectory("uboardsim-python").FullName, code = Path.Combine(folder, "code.py");
        const string Source = """
            import time, helper

            def down(n):
                if n == 0:
                    return "end"
                deeper = down(n - 1)
                return deeper + "é"

            count = 0
            while True:
                word = down(2)
                count += 1
                print("count", count, word, helper.more(1))
                time.sleep(0.05)

            """;
        try
        {
            File.WriteAllText(code, Source);
            File.WriteAllText(Path.Combine(folder, "helper.py"), "TIMES = 3\ndef more(value):\n    result = value * TIMES\n    return result\n");
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "feather", Type = UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, X = 0, Y = 0, Program = code });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: file => FirmwareStore.Esp32S3Rom == file ? rom : image, debugPython: true);
            Assert.Empty(simulation.Warnings);
            var said = new StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            var program = simulation.PythonPrograms["feather"];
            using var server = new PythonDebugServer(program, 0);
            simulation.PowerOn();
            using (var editor = new Editor(simulation, server))
            {
                editor.Ask("initialize");
                editor.Ask("attach");
                Assert.Equal([12, 13, 0], editor.Break(code, 12, 13, 99));
                Assert.Equal([0], editor.Break(Path.Combine(folder, "other.py"), 3));
                editor.Ask("configurationDone");
                Assert.Equal("breakpoint 12 <module>", editor.Stopped());
                Assert.Equal("count=0 word='endéé'", editor.Variables(2));
                Assert.True(simulation.Halted);
                double time = simulation.Time;
                simulation.RunMilliseconds(10);
                Assert.Equal(time, simulation.Time);

                editor.Break(code);
                Assert.Equal("step 13 <module>", editor.Go("next"));
                Assert.Equal("step 14 <module>", editor.Go("next"));
                Assert.Equal("step 10 <module>", editor.Go("next"));
                Assert.Equal("step 11 <module>", editor.Go("next"));
                Assert.Equal("step 4 down", editor.Go("stepIn"));
                Assert.Equal("n=2", editor.Variables(1));
                Assert.Equal("step 6 down", editor.Go("next"));
                Assert.Equal("step 7 down", editor.Go("next")); // over the calls inside
                Assert.Equal("n=2 deeper='endé'", editor.Variables(1));
                Assert.Equal("step 12 <module>", editor.Go("next"));
                editor.Break(code, 5);
                Assert.Equal("breakpoint 5 down", editor.Go("continue"));
                Assert.Equal("n=0", editor.Variables(1));
                editor.Break(code);
                Assert.Equal("step 7 down", editor.Go("stepOut"));
                Assert.Equal("n=1 deeper='end'", editor.Variables(1));
                Assert.Equal("2", (string)editor.Ask("evaluate", new() { ["expression"] = "count" })["result"]!);
                string Look(string expression) => editor.Ask("evaluate", new() { ["expression"] = expression }) is JsonObject value ? (string)value["result"]! : "failed";
                Assert.Equal("11", Look("n * 3 + helper.more(1) + len(word)"));
                Assert.Equal("failed", Look("missing + 1"));
                Assert.Equal("failed", Look("1 +"));
                Assert.Equal("n=1 deeper='end'", editor.Variables(1));
                Assert.Equal("'ab'", (string)editor.Ask("setVariable", new() { ["variablesReference"] = 2, ["name"] = "word", ["value"] = "'a' + 'b'" })["value"]!);
                Assert.Contains("word='ab'", editor.Variables(2));
                Assert.Equal("Only a global variable's value can be changed.", (string)editor.Ask("setVariable", new() { ["variablesReference"] = 1, ["name"] = "n", ["value"] = "7" })!);
                editor.Ask("setVariable", new() { ["variablesReference"] = 2, ["name"] = "count", ["value"] = "20" });
                // A condition, and a module of the student's own.
                editor.BreakWhen(code, (12, "count == 23"));
                Assert.Equal("breakpoint 12 <module>", editor.Go("continue"));
                Assert.Equal("count=23 word='endéé'", editor.Variables(2));
                editor.Break(code);
                string helper = Path.Combine(folder, "helper.py");
                Assert.Equal([3], editor.Break(helper, 3));
                Assert.Equal("breakpoint 3 more", editor.Go("continue"));
                Assert.Equal("helper.py", (string)editor.Ask("stackTrace")["stackFrames"]![0]!["source"]!["name"]!);
                Assert.Equal(("value=1", "TIMES=3"), (editor.Variables(1), editor.Variables(2)));
                Assert.Equal("step 4 more", editor.Go("next"));
                Assert.Equal("step 14 <module>", editor.Go("stepOut"));
                editor.Break(helper);
                editor.BreakWhen(code, (14, "1 / 0")); // a condition that fails stops
                Assert.Equal("breakpoint 14 <module>", editor.Go("continue"));
                editor.Break(code, 14); // long after the computer has opened the port
                for (int i = 0; 60 > i && !said.ToString().Contains("count"); ++i) editor.Go("continue");
                said.Clear();
                string count = "count " + editor.Ask("evaluate", new() { ["expression"] = "count" })["result"];
                editor.Break(code, 13);
                Assert.Equal("breakpoint 13 <module>", editor.Go("continue"));
                Assert.Equal("step 14 <module>", editor.Go("next"));
                Assert.Contains($"count {int.Parse(count[6..]) + 1} endéé", said.ToString());
                editor.Break(code);

                editor.Ask("continue");
                editor.Ask("pause");
                Assert.StartsWith("pause ", editor.Stopped());

                // RESET while it is stopped: the breakpoints stay, and the count starts over.
                editor.Break(code, 9);
                simulation.Feathers["feather"].Board.PressReset();
                Assert.False(program.Paused);
                Assert.Equal("breakpoint 9 <module>", editor.Stopped());

                // A saved change while it is stopped.
                editor.Break(code, 10);
                var board = (UBoardSim.Esp32.Boards.CircuitPythonFeather)simulation.Feathers["feather"];
                File.WriteAllText(code, "import time\n" + Source.Replace("count = 0", "count = 100"));
                program.Replace(CircuitPythonFolder.Prepare(code));
                board.SaveFiles(program.Program.DriveFiles);
                Assert.Equal("breakpoint 10 <module>", editor.Stopped());
                Assert.Equal("", editor.Variables(2));
                Assert.Equal("step 11 <module>", editor.Go("next"));
                Assert.Equal("count=100", editor.Variables(2));
                said.Clear();
            }
            for (int i = 0; 3000 > i && !said.ToString().Contains("count 105"); ++i)
            {
                server.Poll();
                simulation.RunMilliseconds(1);
                if (simulation.Halted) Thread.Sleep(1);
            }
            Assert.Contains("count 105", said.ToString());
            Assert.False(server.Connected);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
