// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UBoardSim.Esp32.PythonDebug;

/// <summary>
/// Serves an editor's debugger for one CircuitPython program over the Debug Adapter Protocol, on a TCP port of this
/// computer. Visual Studio Code's Python extension connects with a launch.json entry of type "debugpy", request "attach",
/// and the port. One connection at a time. Background threads receive; <see cref="Poll"/>, called on the thread that runs the
/// simulation, answers.
/// </summary>
public sealed class PythonDebugServer : IDisposable
{
    private const int LocalsReference = 1, GlobalsReference = 2, LongestMessage = 1 << 20;

    private readonly PythonMailbox program;
    private readonly TcpListener listener;
    private readonly ConcurrentQueue<(Stream From, JsonObject? Request)> received = new();
    private Stream? editor;
    private int sequence;

    public int Port { get; }

    /// <summary>Whether an editor is connected.</summary>
    public bool Connected => null != editor;

    /// <param name="port">The TCP port on 127.0.0.1; 0 picks a free one (<see cref="Port"/>).</param>
    public PythonDebugServer(PythonMailbox program, int port)
    {
        this.program = program;
        listener = new(IPAddress.Loopback, port);
        listener.Start();
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        program.HasStopped += TellStopped;
        _ = Task.Run(Accept);
    }

    public void Dispose()
    {
        program.HasStopped -= TellStopped;
        listener.Stop();
        editor?.Dispose();
        editor = null;
    }

    private void TellStopped(string reason) => Send("event", new()
    {
        ["event"] = "stopped", ["body"] = new JsonObject { ["reason"] = reason, ["threadId"] = 1, ["allThreadsStopped"] = true },
    });

    private async Task Accept()
    {
        try
        {
            while (true)
            {
                var client = await listener.AcceptTcpClientAsync();
                client.NoDelay = true;
                _ = Task.Run(() => Receive(client.GetStream()));
            }
        }
        catch (Exception closed) when (closed is SocketException or ObjectDisposedException)
        {
        }
    }

    // Each message is "Content-Length: N", an empty line, and N bytes of JSON.
    private void Receive(Stream from)
    {
        try
        {
            while (true)
            {
                int length = 0;
                while (true)
                {
                    var line = new StringBuilder();
                    for (int value; '\n' != (value = from.ReadByte());)
                    {
                        if (0 > value || 1000 < line.Length) throw new EndOfStreamException();
                        if ('\r' != value) line.Append((char)value);
                    }
                    if (0 == line.Length) break;
                    var header = line.ToString().Split(':', 2);
                    if (2 == header.Length && header[0].Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) _ = int.TryParse(header[1], out length);
                }
                if (0 >= length || LongestMessage < length) throw new EndOfStreamException();
                var body = new byte[length];
                from.ReadExactly(body);
                if (JsonNode.Parse(body) is JsonObject request) received.Enqueue((from, request));
            }
        }
        catch (Exception ended) when (ended is IOException or ObjectDisposedException or JsonException)
        {
            received.Enqueue((from, null));
        }
    }

    /// <summary>Answers what arrived; call it on the simulation's thread, between runs. Returns true when something did: the
    /// editor is likely to send more at once.</summary>
    public bool Poll()
    {
        bool active = false;
        while (received.TryDequeue(out var item))
        {
            active = true;
            if (null != item.Request && null == editor) editor = item.From;
            if (item.From != editor)
            {
                item.From.Dispose(); // one editor at a time
                continue;
            }
            bool stays = false;
            try
            {
                stays = null != item.Request && Answer(item.Request);
            }
            catch (Exception odd) when (odd is InvalidOperationException or FormatException or NullReferenceException)
            {
                // Not a debugger's message.
            }
            if (stays) continue;
            editor?.Dispose();
            editor = null;
            Release();
        }
        return active;
    }

    // With no debugger, the program runs on.
    private void Release()
    {
        program.ClearBreakpoints();
        program.Continue();
    }

    private void Send(string type, JsonObject message)
    {
        if (editor is not { } to) return;
        message["type"] = type;
        message["seq"] = ++sequence;
        byte[] body = Encoding.UTF8.GetBytes(message.ToJsonString());
        try
        {
            to.Write([.. Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n"), .. body]);
        }
        catch (Exception gone) when (gone is IOException or ObjectDisposedException)
        {
            // Receive notices too, and reports the end.
        }
    }

    private void AnswerLater(JsonObject request, PythonVariable? value, string? problem, string valueIs)
    {
        var response = new JsonObject { ["request_seq"] = (int)request["seq"]!, ["command"] = (string)request["command"]!, ["success"] = null != value };
        if (null == value) response["message"] = problem;
        else response["body"] = new JsonObject { [valueIs] = value.Value, ["type"] = value.Type, ["variablesReference"] = 0 };
        Send("response", response);
    }

    private bool Answer(JsonObject request)
    {
        string command = (string)request["command"]!;
        var arguments = request["arguments"] as JsonObject;
        JsonObject body = [];
        Action? after = null;
        switch (command)
        {
            case "initialize":
                body["supportsConfigurationDoneRequest"] = true;
                body["supportsConditionalBreakpoints"] = true;
                body["supportsSetVariable"] = true;
                body["supportsEvaluateForHovers"] = true;
                break;
            case "attach" or "launch":
                after = () => Send("event", new() { ["event"] = "initialized" });
                break;
            case "setBreakpoints":
                var file = (string?)arguments?["source"]?["path"] is { } path ? program.Program.Find(path) : null;
                var asked = (arguments?["breakpoints"] as JsonArray ?? []).Select(breakpoint => ((int)breakpoint!["line"]!, (string?)breakpoint["condition"])).ToList();
                // A breakpoint on a line that has no statement goes to the next that does.
                var set = asked.Select(wanted => file?.Code.Lines.Where(candidate => candidate >= wanted.Item1).DefaultIfEmpty(0).Min() ?? 0).ToList();
                if (null != file)
                {
                    program.SetBreakpoints(file, set.Zip(asked).Where(pair => 0 < pair.First).GroupBy(pair => pair.First)
                        .ToDictionary(same => same.Key, same => same.Any(pair => string.IsNullOrWhiteSpace(pair.Second.Item2)) ? null : same.First().Second.Item2!.Trim()));
                }
                body["breakpoints"] = new JsonArray([.. set.Select((line, i) => new JsonObject { ["verified"] = 0 < line, ["line"] = 0 < line ? line : asked[i].Item1 })]);
                break;
            case "threads":
                body["threads"] = new JsonArray(new JsonObject { ["id"] = 1, ["name"] = Path.GetFileName(program.Program.Sources[0].Local) });
                break;
            case "stackTrace":
                var frames = new JsonArray();
                if (program.Stop is { } stop)
                {
                    frames.Add(new JsonObject
                    {
                        ["id"] = 1, ["name"] = 0 == stop.Function.Length ? "<module>" : stop.Function, ["line"] = stop.Line, ["column"] = 1,
                        ["source"] = new JsonObject { ["name"] = Path.GetFileName(stop.File.Local), ["path"] = stop.File.Local },
                    });
                }
                body["stackFrames"] = frames;
                body["totalFrames"] = frames.Count;
                break;
            case "scopes":
                var scopes = new JsonArray();
                if (0 < program.Stop?.Function.Length) scopes.Add(new JsonObject { ["name"] = "Locals", ["variablesReference"] = LocalsReference, ["expensive"] = false });
                scopes.Add(new JsonObject { ["name"] = "Globals", ["variablesReference"] = GlobalsReference, ["expensive"] = false });
                body["scopes"] = scopes;
                break;
            case "variables":
                var variables = LocalsReference == (int?)arguments?["variablesReference"] ? program.Stop?.Locals : program.Stop?.Globals;
                body["variables"] = new JsonArray([.. (variables ?? []).Select(variable => new JsonObject
                {
                    ["name"] = variable.Name, ["value"] = variable.Value, ["type"] = variable.Type, ["variablesReference"] = 0,
                })]);
                break;
            case "evaluate": // the editor's hover, Watch, and Debug Console
                string expression = ((string?)arguments?["expression"] ?? "").Trim();
                if ((program.Stop?.Locals.Concat(program.Stop.Globals))?.FirstOrDefault(variable => variable.Name == expression) is { } found)
                {
                    body["result"] = found.Value;
                    body["type"] = found.Type;
                    body["variablesReference"] = 0;
                    break;
                }
                program.Ask(expression, null, (value, problem) => AnswerLater(request, value, problem, "result"));
                return true;
            case "setVariable":
                string name = (string)arguments!["name"]!;
                if (GlobalsReference != (int?)arguments["variablesReference"])
                {
                    AnswerLater(request, null, "Only a global variable's value can be changed.", "value");
                    return true;
                }
                program.Ask((string)arguments["value"]!, name, (value, problem) =>
                {
                    if (null != value) program.NoteGlobal(value with { Name = name });
                    AnswerLater(request, value, problem, "value");
                });
                return true;
            case "continue":
                body["allThreadsContinued"] = true;
                after = program.Continue;
                break;
            case "next":
                after = program.StepOver;
                break;
            case "stepIn":
                after = program.StepInto;
                break;
            case "stepOut":
                after = program.StepOut;
                break;
            case "disconnect" or "terminate": // the editor closes the connection itself
                after = Release;
                break;
            case "pause":
                after = program.Pause;
                break;
        }
        Send("response", new() { ["request_seq"] = (int)request["seq"]!, ["command"] = command, ["success"] = true, ["body"] = body });
        after?.Invoke();
        return true;
    }
}
