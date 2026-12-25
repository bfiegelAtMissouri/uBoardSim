// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Boards;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Network;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32-C6's 802.15.4 radio. The sketches are tests/Sketches/ThreadRadioBoards, and the Zigbee_On_Off_Light and
/// Zigbee_On_Off_Switch examples of Arduino's Zigbee library and the LeaderNode and RouterNode examples of its OpenThread library,
/// built for the XIAO ESP32C6, and tools/measurements/c6_radio154/Radio154Times, in one folder
/// (UBOARDSIM_THREAD_RADIO_SKETCHES). Skipped without them or the mask ROM.
/// </summary>
public class ThreadRadioTests
{
    private const ulong Address = 0xACDE_4800_0000_0001;
    private static readonly byte[] Key = Convert.FromHexString("C0C1C2C3C4C5C6C7C8C9CACBCCCDCECF");

    [Theory(DisplayName = "802.15.4 security: the example frames of the standard's Annex C, a beacon with a 64-bit code, encrypted data without one, and a command with both")]
    [InlineData("08D0842143010000000048DEAC020500000055CF000051525354", 26, "", "223BC1EC841AB553")]
    [InlineData("69DC842143020000000048DEAC010000000048DEAC0405000000", 26, "61626364", "D43E022B")]
    [InlineData("2BDC842143020000000048DEACFFFF010000000048DEAC060500000001", 29, "CE", "D84FDE529061F9C6F1")]
    public void Security(string clear, int payload, string secret, string secured)
    {
        byte[] frame = Convert.FromHexString(clear + secret.PadRight(secured.Length, '0'));
        Assert.True(Ieee802154Frame.Secure(frame, payload, Key, Address));
        Assert.Equal(clear + secured, Convert.ToHexString(frame));
    }

    [Fact(DisplayName = "802.15.4 headers: addresses, PAN compression of the 2003 and 2015 versions, a missing sequence number, and a request for data")]
    public void Headers()
    {
        byte[] bytes = Convert.FromHexString("61880ACDAB78563412");
        var frame = new Ieee802154Frame(bytes);
        Assert.True(frame is { Complete: true, Type: Ieee802154FrameType.Data, AcknowledgmentRequested: true, Sequence: 0x0A, AddressedLength: 9 });
        Assert.True(frame is { DestinationPan: 0xABCD, DestinationShort: 0x5678, SourcePan: null, SourceShort: 0x1234 });
        Assert.False(frame.RequestsData(bytes));

        frame = new Ieee802154Frame(Convert.FromHexString("41ED0000000000000001" + "0000000000000002"));
        Assert.True(frame is { Version: 2, Sequence: null, DestinationPan: null, SourcePan: null, AddressedLength: 18 });
        Assert.Equal(0x0100_0000_0000_0000ul, frame.DestinationExtended);

        bytes = Convert.FromHexString("63880BCDAB0000341204");
        Assert.True(new Ieee802154Frame(bytes).RequestsData(bytes));
        Assert.False(new Ieee802154Frame(bytes.AsSpan(0, 7)).Complete);
    }

    /// <summary>A radio with memory of its own, and what it does to a frame.</summary>
    private sealed class Radio
    {
        public const uint Command = 0x00, Configuration = 0x04, ShortAddress = 0x08, Pan = 0x0C, Channel = 0x48, EventEnable = 0x60, Events = 0x64,
            ReceiveAborts = 0x68, SendAborts = 0x78, Status = 0x80, SendAt = 0xD0, ReceiveAt = 0xE0;
        public const uint Send = 0x41, Receive = 0x42, Assess = 0x43, Stop = 0x45;
        public const uint Sent = 1 << 0, Received = 1 << 1, AcknowledgmentSent = 1 << 2, Acknowledged = 1 << 3, ReceiveAborted = 1 << 4, SendAborted = 1 << 5;
        private const uint Outgoing = Esp32C6Bus.SramLow + 0x100, Incoming = Esp32C6Bus.SramLow + 0x200;
        private const int TicksPerMicrosecond = 80;

        private readonly Esp32C6Bus memory = new(1 << 20, new byte[6]);
        private readonly Esp32C6Ieee802154 device = new();

        public Radio(Ieee802154Air air, ushort address)
        {
            device.Air = air;
            device.Memory = memory;
            this[Configuration] = 1u << 0 | 1u << 3 | 1u << 28;
            this[ShortAddress] = address;
            this[Pan] = 0xABCD;
            this[Channel] = 23;
            this[EventEnable] = 0x07FF;
            this[ReceiveAborts] = this[SendAborts] = 0x7FFF_FFFF;
            this[SendAt] = Outgoing;
            this[ReceiveAt] = Incoming;
        }

        public uint this[uint offset]
        {
            get => device.Read(offset);
            set => device.Write(offset, value);
        }

        /// <summary>Why the last abort was.</summary>
        public uint Reason => this[Status] >> 4 & 0x1F;

        public void Begin(string frame, uint command = Send)
        {
            byte[] bytes = Convert.FromHexString(frame);
            memory.Write8(Outgoing, (byte)(bytes.Length + 2));
            for (int i = 0; bytes.Length > i; ++i) memory.Write8(Outgoing + 1 + (uint)i, bytes[i]);
            this[Command] = command;
        }

        public byte[] Heard() => [.. Enumerable.Range(0, memory.Read8(Incoming)).Select(i => memory.Read8(Incoming + 1 + (uint)i))];

        /// <summary>Runs radios side by side.</summary>
        public static void Run(double microseconds, params Radio[] radios)
        {
            for (int i = 0; microseconds > i; ++i)
                foreach (var radio in radios) radio.device.Tick(TicksPerMicrosecond);
        }
    }

    private const string ToSecond = "61880ACDAB02000100C0FFEE", ToNobody = "61880ACDAB09000100C0FFEE";

    [Fact(DisplayName = "802.15.4 radio: a frame reaches the radio it is addressed to, with its strength behind it, and the acknowledgment comes back")]
    public void Delivery()
    {
        var air = new Ieee802154Air();
        Radio first = new(air, 1), second = new(air, 2), third = new(air, 3);
        second[Radio.Command] = third[Radio.Command] = Radio.Receive;
        Radio.Run(200, first, second, third);
        first.Begin(ToSecond);
        Radio.Run(750, first, second, third);
        Assert.Equal((Radio.ReceiveAborted, 5u), (third[Radio.Events], third.Reason));
        Radio.Run(1250, first, second, third);
        Assert.Equal(Radio.Sent | Radio.Acknowledged, first[Radio.Events]);
        Assert.Equal(Radio.Received | Radio.AcknowledgmentSent, second[Radio.Events]);
        // The acknowledgment, which it did not wait for.
        Assert.Equal(8u, third.Reason);
        byte[] heard = second.Heard();
        Assert.Equal(ToSecond, Convert.ToHexString(heard.AsSpan(0, heard.Length - 2)));
        // The power after a reset, 20 dBm, less what the way takes.
        Assert.Equal(20 - air.PathLossDb, (sbyte)heard[^2]);
        first[Radio.Events] = Radio.Sent;
        Assert.Equal(Radio.Acknowledged, first[Radio.Events]);
    }

    [Fact(DisplayName = "802.15.4 radio: no acknowledgment, a busy channel, frames that overlap, a stopped frame, and another channel are what the program is told")]
    public void Failures()
    {
        var air = new Ieee802154Air();
        Radio first = new(air, 1), second = new(air, 2), third = new(air, 3);
        first.Begin(ToNobody);
        Radio.Run(3000, first, second, third);
        Assert.Equal(Radio.Sent | Radio.SendAborted, first[Radio.Events]);
        Assert.Equal(16u, first.Reason);

        // Channel assessment while another frame is on the air.
        first.Begin(ToNobody);
        Radio.Run(150, first, second, third);
        second.Begin(ToNobody, Radio.Assess);
        Radio.Run(400, first, second, third);
        Assert.Equal(Radio.SendAborted, second[Radio.Events]);
        Assert.Equal(25u, second.Reason);
        Radio.Run(3000, first, second, third);
        foreach (var radio in new[] { first, second, third }) radio[Radio.Events] = 0x1FFF;

        // Two frames at once: the third radio's check sequence is wrong.
        second[Radio.Command] = Radio.Receive;
        Radio.Run(200, first, second, third);
        first.Begin(ToSecond);
        Radio.Run(300, first, second, third);
        third.Begin(ToSecond);
        Radio.Run(3000, first, second, third);
        Assert.Equal(Radio.ReceiveAborted, second[Radio.Events]);
        Assert.Equal(3u, second.Reason);
        Assert.Equal(Radio.Sent | Radio.SendAborted, first[Radio.Events]);
        foreach (var radio in new[] { first, second, third }) radio[Radio.Events] = 0x1FFF;

        // A frame stopped in its middle.
        first.Begin(ToSecond);
        Radio.Run(400, first, second, third);
        first[Radio.Command] = Radio.Stop;
        Assert.Equal((Radio.SendAborted, 17u), (first[Radio.Events], first.Reason));
        Radio.Run(1000, first, second, third);
        Assert.Equal((Radio.ReceiveAborted, 3u), (second[Radio.Events], second.Reason));
        second[Radio.Events] = 0x1FFF;

        second[Radio.Channel] = 28;
        first.Begin(ToSecond);
        Radio.Run(3000, first, second, third);
        Assert.Equal(0u, second[Radio.Events]);
    }

    [Fact(DisplayName = "802.15.4 radio: the events, times, and abort reasons of frames, waits, scans, and timers are those an ESP32-C6 printed")]
    public void Measured()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32C6_ROM_ELF");
        Assert.SkipUnless(File.Exists(romPath), "UBOARDSIM_ESP32C6_ROM_ELF does not name a file.");
        var chip = new Esp32C6();
        chip.LoadRom(File.ReadAllBytes(romPath!));
        chip.LoadFlash(0, File.ReadAllBytes(Sketch("Radio154Times")));
        chip.Reset();
        for (int i = 0; 60 > i && !chip.UsbConsole.ToString().Contains("== end"); ++i) chip.RunSeconds(0.1);
        // The noise on the channel is the room's, and the first frames show the reason of the abort before them.
        static string[] Lines(IEnumerable<string> printed) =>
            [.. printed.Select(line => line.TrimEnd()).SkipWhile(line => "== start" != line).TakeWhile(line => "== end" != line).Where(line => !line.StartsWith("  ed_cfg"))
                .Select(line => Regex.IsMatch(line, "^send 12(7)? bytes:") ? Regex.Replace(line, ", rx [^]]*", "") : line)];
        string[] board = Lines(FeatherMeasurement.Printed("c6_radio154", "measured_esp32c6.txt")), simulated = Lines(chip.UsbConsole.ToString().Split('\n'));
        // The times, and what the timers read.
        const string Number = @"(?<=at )\d+\.\d+(?= us)|(?<=value |after 500 us |stopped |later )\d+$|(?<=after 500 us |stopped )\d+(?=,)";
        Assert.Equal(board.Select(line => Regex.Replace(line, Number, "#")), simulated.Select(line => Regex.Replace(line, Number, "#")));
        for (int i = 0; board.Length > i; ++i)
        {
            var pairs = Regex.Matches(board[i], Number).Zip(Regex.Matches(simulated[i], Number));
            foreach (var (real, ours) in pairs)
                Assert.True(1.01 > Math.Abs(double.Parse(real.Value, CultureInfo.InvariantCulture) - double.Parse(ours.Value, CultureInfo.InvariantCulture)), $"{board[i]}\n{simulated[i]}");
        }
    }

    private static string Sketch(string name)
    {
        string path = Path.Combine(Environment.GetEnvironmentVariable("UBOARDSIM_THREAD_RADIO_SKETCHES") ?? "", $"{name}.ino.merged.bin");
        Assert.SkipUnless(File.Exists(path), $"UBOARDSIM_THREAD_RADIO_SKETCHES has no {name}.");
        return path;
    }

    /// <summary>Two XIAO ESP32C6 in a design, and what each prints.</summary>
    private sealed class Pair
    {
        private readonly Dictionary<string, StringBuilder> printed = [];

        public CircuitSimulation Simulation { get; }

        public string First => printed["first"].ToString();

        public string Second => printed["second"].ToString();

        public Pair(string first, string second)
        {
            string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32C6_ROM_ELF");
            Assert.SkipUnless(File.Exists(romPath), "UBOARDSIM_ESP32C6_ROM_ELF does not name a file.");
            byte[] rom = File.ReadAllBytes(romPath!);
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "first", Type = EspParts.XiaoEsp32C6, X = 0, Y = 0, Program = Sketch(first) });
            project.Parts.Add(new PartInstance { Id = "second", Type = EspParts.XiaoEsp32C6, X = 0, Y = 60, Program = Sketch(second) });
            Simulation = new CircuitSimulation(project, PartLibrary.Builtin(), espFirmware: _ => rom);
            Assert.Empty(Simulation.Warnings);
            foreach (string id in new[] { "first", "second" })
            {
                var text = printed[id] = new StringBuilder();
                Simulation.C6Boards[id].Chip.UsbConsoleWritten += data => text.Append(Encoding.ASCII.GetString(data).Replace("\r", ""));
            }
            Simulation.PowerOn();
        }

        public void Forget()
        {
            foreach (var text in printed.Values) text.Clear();
        }

        /// <summary>Types a command to a board and runs the design.</summary>
        public void Do(string board, string command, double milliseconds = 60)
        {
            Forget();
            Simulation.C6Boards[board].SendUsbSerial(Encoding.ASCII.GetBytes(command + "\n"));
            Simulation.RunMilliseconds(milliseconds);
        }

        /// <summary>Runs until a board has printed some text, at most so long.</summary>
        public void Await(Func<string> board, string text, double seconds)
        {
            for (double left = seconds; 0 < left && !board().Contains(text); left -= 0.1) Simulation.RunMilliseconds(100);
            TestContext.Current.TestOutputHelper?.WriteLine($"{Simulation.Time:F1} s\nfirst: {First}\nsecond: {Second}");
            Assert.Contains(text, board());
        }

        public void PressButton(string board)
        {
            Simulation.C6Boards[board].SetBootButton(true);
            Simulation.RunMilliseconds(200);
            Simulation.C6Boards[board].SetBootButton(false);
        }
    }

    [Fact(DisplayName = "Two XIAO ESP32C6 through Espressif's 802.15.4 driver: acknowledged, broadcast, encrypted, and timed frames, a board that sleeps, and another channel")]
    public void Driver()
    {
        var pair = new Pair("ThreadRadioBoards", "ThreadRadioBoards");
        pair.Await(() => pair.Second, "ready", 2);
        pair.Do("first", "address 1");
        pair.Do("second", "address 2");
        pair.Do("first", "send 2 hello");
        Assert.Contains("received \"hello\" from 0001 at -50 dBm", pair.Second);
        Assert.Contains("acknowledged at -50 dBm", pair.First);
        pair.Do("first", "send ffff everyone");
        Assert.Contains("received \"everyone\"", pair.Second);
        Assert.Contains("sent", pair.First);
        pair.Do("second", "secure 1 a secret");
        Assert.Contains("decrypted \"a secret\", which was sent as", pair.First);
        Assert.DoesNotContain("sent as 61 20 73", pair.First);
        pair.Do("first", "at 2 on time");
        Assert.Matches(@"left 1[12]\d us after the time asked", pair.First);
        Assert.Contains("received \"on time\"", pair.Second);
        pair.Do("second", "sleep");
        pair.Do("first", "send 2 wake");
        Assert.Contains("failed: no acknowledgment", pair.First);
        pair.Do("second", "listen");
        pair.Do("first", "channel 20");
        pair.Do("first", "send 2 gone");
        Assert.Contains("failed: no acknowledgment", pair.First);
        Assert.DoesNotContain("received", pair.Second);
        pair.Do("first", "energy");
        Assert.Contains("energy -102 dBm", pair.First);
    }

    [Fact(DisplayName = "Zigbee: the light of Arduino's examples joins the switch's network, the switch reads its model, and its button toggles the light")]
    public void Zigbee()
    {
        var pair = new Pair("Zigbee_On_Off_Switch", "Zigbee_On_Off_Light");
        pair.Await(() => pair.First, "Light model: ZBLightBulb", 20);
        pair.Forget();
        pair.PressButton("first");
        pair.Await(() => pair.First, "Light state changed to 1", 3);
    }

    [Fact(DisplayName = "Thread: the leader of Arduino's examples makes a network, and the other node joins it by frames the radio encrypts")]
    public void Thread()
    {
        var pair = new Pair("LeaderNode", "RouterNode");
        pair.Await(() => pair.First, "Role: Leader", 20);
        // It joins as a child, and can be a router already when it first prints its role.
        pair.Await(() => pair.Second.Replace("Role: Router", "Role: Child"), "Role: Child", 20);
    }
}
