// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;
using UBoardSim.Esp32.Peripherals;

namespace UBoardSim.Tests;

/// <summary>
/// The ESP32s' CAN controllers (TWAI) on their lines, bit by bit. The expected waveforms, times, and registers of the scripted tests
/// are what a XIAO ESP32C3 and an ESP32-C6 gave (tools/measurements/can_lines).
/// </summary>
public class CanTests
{
    const uint Mode = 0, Command = 0x04, Status = 0x08, Interrupt = 0x0C, InterruptEnable = 0x10, Timing0 = 0x18, Timing1 = 0x1C,
        LostAt = 0x2C, ErrorCode = 0x30, RxErrors = 0x38, TxErrors = 0x3C, Buffer = 0x40, Messages = 0x74;

    // A bit is 10 quanta of 32 ticks, sampled after the 8th.
    const ulong BitTicks = 320, Step = 16;

    static readonly byte[] Data = [0xAB, 0xCD, 0x00, 0xFF, 0x55, 0x12, 0x34, 0x56];

    static void Configure(Twai twai, uint mode, uint txErrors = 0, uint rxErrors = 0)
    {
        twai.Write(Mode, 1);
        twai.Write(Timing0, 15);
        twai.Write(Timing1, 6 | 1u << 4);
        for (uint i = 0; 4 > i; ++i) twai.Write(Buffer + 0x10 + 4 * i, 0xFF);
        twai.Write(TxErrors, txErrors);
        twai.Write(RxErrors, rxErrors);
        // All but bit 4, which halves the classic ESP32's bit rate.
        twai.Write(InterruptEnable, 0xEF);
        twai.Read(Interrupt);
        twai.Write(Mode, mode);
    }

    static void Load(Twai twai, TwaiFrame frame)
    {
        uint at = Buffer;
        void Put(uint value)
        {
            twai.Write(at, value & 0xFF);
            at += 4;
        }
        Put((frame.Extended ? 0x80u : 0) | (frame.Remote ? 0x40u : 0) | (uint)frame.LengthCode);
        uint id = frame.Extended ? frame.Id << 3 : frame.Id << 21;
        for (int i = 0; (frame.Extended ? 4 : 2) > i; ++i) Put(id >> (24 - 8 * i));
        foreach (byte value in frame.Data) Put(value);
    }

    static TwaiFrame Frame(uint id, int length, bool extended = false, bool remote = false) => new(id, extended, remote, remote ? [] : Data[..length], length);

    /// <summary>A controller whose bus is a script: from its start of frame on, a character for each bit, '0' dominant, '1'
    /// recessive, and '.' whatever the controller drives, as after the script's end.</summary>
    sealed class Bench
    {
        public readonly Twai Twai;
        readonly StringBuilder wave = new();
        bool line = true;

        public Bench(TwaiLayout layout, uint mode = 0, uint txErrors = 0, uint rxErrors = 0)
        {
            Twai = new Twai(layout);
            Twai.RxLine = () => line;
            Configure(Twai, mode, txErrors, rxErrors);
            Pass(20, "", false);
        }

        /// <summary>TX's level in the middle of each bit, without the recessive bits at the end.</summary>
        public string Wave => wave.ToString().TrimEnd('1');

        /// <summary>What changed, with its time: the status, REC, TEC, the message count, and the interrupts with their captures.
        /// </summary>
        public readonly List<string> Events = [];

        public void Pass(int bits, string script, bool fromStart)
        {
            wave.Clear();
            Events.Clear();
            string last = State();
            bool started = !fromStart;
            for (ulong time = 0; (ulong)bits * BitTicks > time;)
            {
                if (!started && !Twai.TxLevel) started = true;
                int bit = (int)(time / BitTicks);
                char level = started && script.Length > bit ? script[bit] : '.';
                line = '.' == level ? Twai.TxLevel : '1' == level;
                Twai.FollowLine(0);
                ((EspDevice)Twai).Tick(Step);
                if (!started)
                {
                    last = State();
                    continue;
                }
                time += Step;
                if (BitTicks / 2 == time % BitTicks) wave.Append(Twai.TxLevel ? '1' : '0');
                string state = State();
                uint interrupts = Twai.Read(Interrupt);
                if (state == last && 0 == (interrupts & ~1u)) continue;
                last = state;
                if (0 != (interrupts & 0x40)) state += $" lost {Twai.Read(LostAt)}";
                if (0 != (interrupts & 0x80)) state += $" error {Twai.Read(ErrorCode):x2}";
                Events.Add($"{bit}: {state}" + (0 == interrupts ? "" : $" interrupts {interrupts:x2}"));
            }
        }

        string State() => $"{Twai.Read(Status):x2} {Twai.Read(RxErrors)} {Twai.Read(TxErrors)} {Twai.Read(Messages)}";
    }

    // Frame 0x123 with the byte 0xAB, from its start of frame to its CRC; bit 44 is its ACK slot.
    const string Sent = "0001001000110000010110101011110011001101";

    static string At(params (int Bit, char Level)[] bits)
    {
        var script = new string('.', 1 + bits.Max(bit => bit.Bit)).ToCharArray();
        foreach (var (bit, level) in bits) script[bit] = level;
        return new string(script);
    }

    static Bench Sends(string script, int bits, uint command = 1, uint mode = 0, uint txErrors = 0)
    {
        var bench = new Bench(TwaiLayout.Esp32C3, mode, txErrors);
        Load(bench.Twai, Frame(0x123, 1));
        bench.Twai.Write(Command, command);
        bench.Pass(bits, script, true);
        return bench;
    }

    [Fact(DisplayName = "CAN: a frame goes out with its stuff bits and CRC, ends with its acknowledgment, and is received by the sender on request")]
    public void SendsFrame()
    {
        var bench = Sends(At((44, '0')), 60, command: 0x10);
        Assert.Equal(Sent[..^1], bench.Wave);
        Assert.Equal(["52: 2d 0 0 1 interrupts 03", "55: 0d 0 0 1 interrupts 01"], bench.Events);
        // In self-test mode no other node is needed.
        Assert.Equal("52: 2c 0 0 0 interrupts 02", Sends("", 60, mode: 4).Events[^2]);
    }

    [Fact(DisplayName = "CAN: without an acknowledgment the frame is sent again every 62 bits, TEC counting 8 each time, and every 70 bits once the controller is error passive")]
    public void NoAcknowledgment()
    {
        var bench = Sends("", 130);
        string again = Sent + "1111" + "1" + "000000" + "11111111111";
        Assert.StartsWith(again + again, bench.Wave);
        Assert.Equal(["44: 20 0 8 0 error d9 interrupts 80", "106: 20 0 16 0 error d9 interrupts 80"], bench.Events);
        bench = Sends("", 200, txErrors: 127);
        Assert.Equal(["44: 60 0 134 0 error d9 interrupts 80", "58: 60 0 134 0 interrupts 20", "61: 40 0 134 0", "69: 60 0 134 0",
            "114: 60 0 134 0 error d9 interrupts 80", "131: 40 0 134 0", "139: 60 0 134 0", "184: 60 0 134 0 error d9 interrupts 80"], bench.Events);
    }

    [Fact(DisplayName = "CAN: a sender finds its bit errors where they are, and an abort leaves the frame one more attempt")]
    public void BitErrors()
    {
        Assert.Equal("20: 20 0 8 0 error 0a interrupts 80", Sends(At((20, '0')), 40).Events[0]);
        Assert.Equal("0: 20 0 8 0 error 03 interrupts 80", Sends("1", 40).Events[0]);
        Assert.Equal("43: 20 0 8 0 error 58 interrupts 80", Sends(At((43, '0')), 50).Events[0]);
        Assert.Equal("45: 20 0 8 0 error 5b interrupts 80", Sends(At((44, '0'), (45, '0')), 50).Events[0]);
        Assert.Equal("52: 20 0 8 0 error 5a interrupts 80", Sends(At((44, '0'), (52, '0')), 60).Events[0]);
        // Dominant where arbitration has a recessive stuff bit: an error that TEC does not count.
        var bench = new Bench(TwaiLayout.Esp32C3);
        Load(bench.Twai, Frame(0x00F, 1));
        bench.Twai.Write(Command, 3);
        bench.Pass(40, At((5, '0')), true);
        Assert.Equal(["5: 24 0 0 0 error 82 interrupts 82", "22: 04 0 0 0"], bench.Events);

        bench = Sends("", 10);
        bench.Twai.Write(Command, 2);
        bench.Pass(150, "", false);
        Assert.Equal(["34: 28 0 8 0 error d9 interrupts 80", "51: 2c 0 8 0 interrupts 02", "96: 2c 0 16 0 error d9 interrupts 80", "113: 0c 0 16 0"],
            bench.Events.Where(line => !line.StartsWith("0:")).ToArray());
    }

    [Fact(DisplayName = "CAN: bus-off at TEC 256 gives the error interrupt alone, sets TEC to 128, and ends after 128 times 11 recessive bits")]
    public void BusOff()
    {
        var bench = Sends("1", 30, txErrors: 250);
        Assert.Equal(["0: d4 0 128 0 interrupts 04"], bench.Events);
        Assert.Equal(1u, bench.Twai.Read(Mode));
        bench.Twai.Write(Mode, 0);
        bench.Pass(1450, "", false);
        Assert.Equal(128 + 1, bench.Events.Count);
        Assert.Equal(["10: f4 0 127 0", "21: f4 0 126 0"], bench.Events[..2]);
        Assert.Equal(["1407: 34 0 0 0 interrupts 04", "1418: 04 0 0 0"], bench.Events[^2..]);
    }

    /// <summary>The bits that a controller puts on the bus for a frame.</summary>
    static string Bits(TwaiFrame frame)
    {
        var bench = new Bench(TwaiLayout.Esp32C3, 4);
        Load(bench.Twai, frame);
        bench.Twai.Write(Command, 1);
        bench.Pass(150, "", true);
        string end = bench.Events.First(line => line.EndsWith("interrupts 02"));
        // From the CRC delimiter to the end of frame come 10 bits.
        return bench.Wave.PadRight(int.Parse(end[..end.IndexOf(':')]) - 9, '1');
    }

    [Fact(DisplayName = "CAN: a frame with a lower identifier wins arbitration; the loser receives it, notes the bit, and sends its own afterwards")]
    public void LosesArbitration()
    {
        string winner = Bits(Frame(0x120, 2));
        var bench = Sends(winner + "10" + "11111111" + "111", 100);
        Assert.Equal(Sent[..10] + "1", bench.Wave[..11]);
        Assert.Equal(["10: 10 0 0 0 lost 9 interrupts 40", $"{winner.Length}: 20 0 0 0", $"{winner.Length + 9}: 21 0 0 1 interrupts 01"], bench.Events[..3]);
        // A single shot is over.
        Assert.Equal("10: 14 0 0 0 lost 9 interrupts 42", Sends(winner, 60, command: 3).Events[0]);
        foreach (var (won, lost, bit) in new[]
        {
            (Frame(0x048D1234, 1, true), Frame(0x048F1234, 1, true), 13),
            (Frame(0x048D1234, 1, true), Frame(0x048D1235, 1, true), 30),
            (Frame(0x048D1234, 1, true), Frame(0x048D1234, 0, true, true), 31),
            (Frame(0x123, 1), Frame(0x123 << 18, 1, true), 11),
        })
        {
            bench = new Bench(TwaiLayout.Esp32C3);
            Load(bench.Twai, lost);
            bench.Twai.Write(Command, 3);
            bench.Pass(60, Bits(won), true);
            Assert.Contains($"lost {bit} ", bench.Events[0]);
        }
    }

    [Fact(DisplayName = "CAN: a receiver acknowledges a frame in its ACK slot, counts its errors, and flags them")]
    public void Receives()
    {
        string frame = Bits(Frame(0x321, 2)), tail = "1.1111111111";
        int slot = frame.Length + 1;
        var bench = new Bench(TwaiLayout.Esp32C3, rxErrors: 130);
        bench.Pass(80, frame + tail, false);
        Assert.Equal(new string('1', slot) + "0", bench.Wave);
        Assert.Equal(["0: 5c 130 0 0", $"{slot - 1}: 6c 130 0 0", $"{slot}: 6c 127 0 0 interrupts 20", $"{slot + 8}: 6d 127 0 1 interrupts 01", $"{slot + 11}: 4d 127 0 1 interrupts 01"],
            bench.Events);
        Assert.Equal([2, 0x321 >> 3, (0x321 & 7) << 5, 0xAB, 0xCD], Enumerable.Range(0, 5).Select(i => bench.Twai.Read(Buffer + 4 * (uint)i)));

        // Its CRC's last bits changed.
        bench = new Bench(TwaiLayout.Esp32C3);
        bench.Pass(90, frame[..^1] + ('0' == frame[^1] ? '1' : '0') + "1.1", false);
        Assert.Equal([$"{slot - 2}: 1c 0 0 0 error f8 interrupts 80", $"{slot + 1}: 2c 1 0 0"], bench.Events[1..3]);
        Assert.Equal(new string('1', slot + 2) + "000000", bench.Wave);

        // An error in the bus's silence: seven dominant bits.
        bench = new Bench(TwaiLayout.Esp32C3);
        bench.Pass(40, "000000", false);
        Assert.Equal(["0: 1c 0 0 0", "5: 2c 1 0 0 error a2 interrupts 80", "22: 0c 1 0 0"], bench.Events);
    }

    [Fact(DisplayName = "CAN: in listen-only mode nothing is acknowledged, but an ESP32-C3 still flags errors, which an ESP32-C6 does not")]
    public void ListensOnly()
    {
        string frame = Bits(Frame(0x321, 2));
        foreach (var layout in new[] { TwaiLayout.Esp32C3, TwaiLayout.Esp32C6 })
        {
            var bench = new Bench(layout, 2);
            bench.Pass(80, frame + "10111111111", false);
            Assert.Equal("", bench.Wave);
            Assert.Equal(1u, bench.Twai.Read(Messages));
            bench = new Bench(layout, 2);
            bench.Pass(60, "000000", false);
            Assert.Equal(TwaiLayout.Esp32C3 == layout ? "111111000000" : "", bench.Wave);
            Assert.Equal(0u, bench.Twai.Read(RxErrors));
        }
    }

    [Fact(DisplayName = "CAN: the 64-byte receive buffer keeps the first bytes of a frame that does not fit, counts it, and marks it missed")]
    public void ReceiveBuffer()
    {
        var bench = new Bench(TwaiLayout.Esp32C3, 4);
        var twai = bench.Twai;
        for (uint n = 0; 8 > n; ++n)
        {
            Load(twai, Frame(0x100 + n, 8));
            twai.Write(Command, 0x10);
            bench.Pass(150, "", false);
            Assert.Equal(n + 1, twai.Read(Messages));
            Assert.Equal(5 > n ? 0x0Du : 0x0F, twai.Read(Status));
        }
        for (uint n = 0; 8 > n; ++n)
        {
            Assert.Equal(5 > n ? 0x0Fu : 0x10F, twai.Read(Status));
            var bytes = Enumerable.Range(0, 11).Select(i => (byte)twai.Read(Buffer + 4 * (uint)i)).ToArray();
            byte[] first = [8, 0x20, 0, .. Data], own = [8, 0x20, (byte)(n << 5), .. Data];
            Assert.Equal(5 > n ? own : 5 == n ? [.. own[..9], .. first[..2]] : first, bytes);
            twai.Write(Command, 4);
        }
        Assert.Equal(0x0Eu, twai.Read(Status));
        twai.Write(Command, 8);
        Assert.Equal(0x0Cu, twai.Read(Status));
    }

    [Fact(DisplayName = "CAN: three controllers with clocks up to 0.8 % apart share a bus: every frame reaches the others whole, the lowest identifier first")]
    public void SharedBus()
    {
        var nodes = new[] { TwaiLayout.Esp32, TwaiLayout.Esp32S3, TwaiLayout.Esp32C6 }.Select(layout => new Twai(layout)).ToArray();
        foreach (var node in nodes) node.RxLine = () => nodes.All(other => other.TxLevel);
        TwaiFrame[] frames = [Frame(0x155, 8), Frame(0x0AAAAAAA, 8, extended: true), Frame(0x2F, 0, remote: true)];
        foreach (var node in nodes) Configure(node, 0);
        // Each node counts its own ticks: 1000, 1004, and 996 in the same time.
        var clocks = new double[3];
        double[] rates = [1, 1.004, 0.996];
        void Pass(int bits)
        {
            for (int n = 0; bits * 40 > n; ++n)
                for (int i = 0; 3 > i; ++i)
                {
                    clocks[i] += 8 * rates[i];
                    foreach (var node in nodes) node.FollowLine(0);
                    ((EspDevice)nodes[i]).Tick((ulong)clocks[i]);
                    clocks[i] -= (ulong)clocks[i];
                }
        }
        // SJW 2 quanta.
        foreach (var node in nodes)
        {
            node.Write(Mode, 1);
            node.Write(Timing0, 15 | 1u << (nodes[0] == node ? 6 : 14));
            node.Write(Mode, 0);
        }
        Pass(20);
        for (int i = 0; 3 > i; ++i) Load(nodes[i], frames[i]);
        foreach (var node in nodes) node.Write(Command, 1);
        Pass(400);
        // The extended frame's first 11 bits are 0x2AA.
        var heard = nodes.Select(node =>
        {
            var identifiers = new List<uint>();
            for (; 0 < node.Read(Messages); node.Write(Command, 4)) identifiers.Add(node.Read(Buffer + 4) << 3 | node.Read(Buffer + 8) >> 5);
            return identifiers.ToArray();
        }).ToArray();
        Assert.Equal([0x2F, 0x2AA], heard[0]);
        Assert.Equal([0x2F, 0x155], heard[1]);
        Assert.Equal([0x155, 0x2AA], heard[2]);
        Assert.All(nodes, node => Assert.Equal((0u, 0u), (node.Read(TxErrors), node.Read(RxErrors))));
    }

    [Fact(DisplayName = "CAN: an ESP32-C3's controller and both of an ESP32-C6's hear their own frame through a pad, at sources 25, 46, and 47")]
    public void OnPads()
    {
        var c3 = new Esp32C3Peripherals([0x60, 0x55, 0xF9, 0, 0, 1]);
        c3.Write32(0x600C_0058, 1 << 10); // the PLL, for an 80 MHz APB clock
        c3.Write32(0x600C_0010, 1 << 19); // the controller's clock on, its reset over
        c3.Write32(0x600C_0018, 0);
        HearsItself(c3.Write32, c3.Read32, c3.Tick, 0x6002_B000, 0x6000_4000, 74, 80);
        Assert.Equal(1u << 25, c3.SourceStatus()[0]);
        var c6 = new Esp32C6Peripherals([0x60, 0x55, 0xF9, 0, 0, 1]);
        for (uint n = 0; 2 > n; ++n)
        {
            // PCR_TWAIn_CONF and its function clock.
            c6.Write32(0x6009_605C + 8 * n, 1);
            c6.Write32(0x6009_6060 + 8 * n, 1u << 22);
            HearsItself(c6.Write32, c6.Read32, c6.Tick, 0x6000_B000 + 0x2000 * n, 0x6009_1000, 73 + 4 * n, 40);
            Assert.NotEqual(0u, c6.SourceStatus()[1] & 1u << (int)(46 + n - 32));
        }
    }

    static void HearsItself(Action<uint, uint> write, Func<uint, uint> read, Action<ulong> tick, uint twai, uint gpio, uint signal, uint clockMhz)
    {
        const int Pin = 3;
        write(gpio + 0x24, 1u << Pin);
        write(gpio + 0x554 + 4 * Pin, signal);
        write(gpio + 0x154 + 4 * signal, (0x6000_4000 == gpio ? 0x40u : 0x80) | Pin);
        write(twai + Mode, 1);
        // 500 kbit/s: 20 quanta.
        write(twai + Timing0, clockMhz / 20 - 1);
        write(twai + Timing1, 14 | 2u << 4);
        for (uint i = 0; 4 > i; ++i) write(twai + Buffer + 0x10 + 4 * i, 0xFF);
        write(twai + InterruptEnable, 1);
        write(twai + Mode, 4);
        uint[] frame = [1, 0x123 >> 3, (0x123 & 7) << 5, 0xAB];
        for (uint i = 0; 4 > i; ++i) write(twai + Buffer + 4 * i, frame[i]);
        write(twai + Command, 0x10);
        // 11 bits of silence and 53 of the frame take 128 us; the clock is 160 MHz.
        for (int n = 0; 130 * 160 / 40 > n; ++n)
        {
            Assert.Equal(0u, 120 * 160 / 40 > n ? read(twai + Messages) : 0);
            tick(40);
        }
        Assert.True(1 == read(twai + Messages), $"{read(twai + Status):x} {read(twai + TxErrors)} {read(twai + ErrorCode):x} {read(twai + Interrupt):x}");
        Assert.Equal(frame, Enumerable.Range(0, 4).Select(i => read(twai + Buffer + 4 * (uint)i)));
    }
}
