// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Circuit;
using UBoardSim.Circuit.Modules;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.Tests;

/// <summary>
/// The parts with timed protocols, on a bench supply with no microcontroller: slide switches make the host's pulses,
/// and the design's time advances only as the test runs it, so a pulse is as long as the test makes it.
/// </summary>
public class TimedPartTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    private sealed class Bench
    {
        private readonly Project project = new();
        private readonly HashSet<string> openDrain = [];
        private CircuitSimulation? simulation;

        public Bench(double volts = 5)
        {
            Part("vcc", "dc-supply", ("volts", volts));
        }

        public Bench Part(string id, string type, params (string Name, double Value)[] settings)
        {
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = type, X = 100 * project.Parts.Count, Y = 0,
                Params = 0 == settings.Length ? null : settings.ToDictionary(s => s.Name, s => Project.Value(s.Value)),
            });
            return this;
        }

        public Bench Wire(string from, params string[] to)
        {
            foreach (string end in to)
            {
                project.Wires.Add(new Wire { From = from, To = end });
            }
            return this;
        }

        /// <summary>A host output: a slide switch from + (position 0) to − (position 1), common to
        /// <paramref name="pin"/>; it starts low.</summary>
        public Bench Output(string id, string pin) =>
            Part(id, "slide-switch", ("position", 1)).Wire($"{id}.1", "vcc.+").Wire($"{id}.3", "vcc.-")
                .Wire($"{id}.2", pin);

        /// <summary>An open-drain host output: a slide switch from − (position 0) to nothing (position 1), so the
        /// line's pull-up makes it high; it starts released.</summary>
        public Bench OpenDrain(string id, string pin)
        {
            openDrain.Add(id);
            return Part(id, "slide-switch", ("position", 1)).Wire($"{id}.1", "vcc.-").Wire($"{id}.2", pin);
        }

        public Bench PullUp(string id, string pin, double ohms = 4700)
        {
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = "resistor", X = 100 * project.Parts.Count, Y = 0,
                Legs = new Dictionary<string, GridPoint>
                {
                    ["1"] = new(100 * project.Parts.Count, 0), ["2"] = new(100 * project.Parts.Count + 4, 0),
                },
                Params = new() { ["ohms"] = Project.Value(ohms) },
            });
            return Wire($"{id}.1", "vcc.+").Wire($"{id}.2", pin);
        }

        public CircuitSimulation Sim
        {
            get
            {
                if (null == simulation)
                {
                    simulation = new CircuitSimulation(project, Library);
                    Assert.Empty(simulation.Warnings);
                }
                return simulation;
            }
        }

        /// <summary>Drives a host output high or low; an open-drain one releases the line for high.</summary>
        public void Set(string id, bool high) =>
            Sim.Part<IPartControls>(id).Set(0, high == openDrain.Contains(id) ? 1 : 0);

        /// <summary>Runs <paramref name="microseconds"/>.</summary>
        public void Run(double microseconds) => Sim.RunMilliseconds(microseconds / 1000);

        public bool High(string pin) => 2.5 < Sim.Volts(PinRef.Parse(pin));

        /// <summary>The times (µs from now) at which <paramref name="pin"/> changes, sampled every
        /// <paramref name="step"/> µs for <paramref name="microseconds"/>.</summary>
        public List<(double At, bool High)> Watch(string pin, double microseconds, double step = 1)
        {
            var changes = new List<(double, bool)>();
            bool last = High(pin);
            for (double at = 0; microseconds > at; at += step)
            {
                Run(step);
                bool now = High(pin);
                if (now != last)
                {
                    changes.Add((at + step, now));
                    last = now;
                }
            }
            return changes;
        }
    }

    [Fact(DisplayName = "Timed parts: the HC-SR04 answers a 10 µs trigger with an echo 58.3 µs a centimeter long")]
    public void UltrasonicEcho()
    {
        var bench = new Bench().Part("us", "hc-sr04", ("distance", 100)).Wire("us.VCC", "vcc.+").Wire("us.GND", "vcc.-")
            .Output("trig", "us.TRIG");
        bench.Set("trig", true);
        bench.Run(5);
        bench.Set("trig", false); // too short: ignored
        Assert.Empty(bench.Watch("us.ECHO", 1000, 10));
        bench.Set("trig", true);
        bench.Run(12);
        bench.Set("trig", false);
        var changes = bench.Watch("us.ECHO", 8000, 10);
        Assert.Equal(2, changes.Count);
        Assert.InRange(changes[0].At, 490, 520);
        Assert.InRange(changes[1].At - changes[0].At, 5820, 5850); // 100 cm: 5831 µs
    }

    [Fact(DisplayName = "Timed parts: the DHT22 answers the host's start signal with 40 bits of humidity, temperature, and checksum")]
    public void Dht22Answers()
    {
        var bench = new Bench().Part("dht", "dht22", ("temperature", -10.1), ("humidity", 65.2))
            .Wire("dht.VCC", "vcc.+").Wire("dht.GND", "vcc.-").OpenDrain("host", "dht.SDA");
        bench.Set("host", false);
        bench.Run(1100);
        bench.Set("host", true);
        var changes = bench.Watch("dht.SDA", 5000);
        // Low (response), high, then 40 bits of low and high, then the last low and release.
        Assert.Equal(2 + 80 + 2, changes.Count);
        Assert.False(changes[0].High);
        Assert.InRange(changes[0].At, 29, 32);
        var bits = new List<int>();
        for (int i = 0; 40 > i; ++i)
        {
            // Bit i: low from change 2 + 2i, high from change 3 + 2i to change 4 + 2i.
            double high = changes[4 + 2 * i].At - changes[3 + 2 * i].At;
            bits.Add(50 < high ? 1 : 0);
        }
        byte[] bytes = Enumerable.Range(0, 5).Select(b => (byte)bits.Skip(8 * b).Take(8).Aggregate(0, (v, bit) => v << 1 | bit)).ToArray();
        Assert.Equal(652, bytes[0] << 8 | bytes[1]);
        Assert.Equal(0x8000 | 101, bytes[2] << 8 | bytes[3]);
        Assert.Equal((byte)(bytes[0] + bytes[1] + bytes[2] + bytes[3]), bytes[4]);
    }

    /// <summary>A 1-Wire host on switches: resets, writes and reads bits with the OneWire library's timing.</summary>
    private sealed class OneWireHost(Bench bench, string line)
    {
        public bool Reset()
        {
            bench.Set("host", false);
            bench.Run(500);
            bench.Set("host", true);
            bench.Run(70);
            bool presence = !bench.High(line);
            bench.Run(410);
            return presence;
        }

        public void WriteBit(bool bit)
        {
            bench.Set("host", false);
            bench.Run(bit ? 10 : 65);
            bench.Set("host", true);
            bench.Run(bit ? 55 : 5);
        }

        public bool ReadBit()
        {
            bench.Set("host", false);
            bench.Run(3);
            bench.Set("host", true);
            bench.Run(10);
            bool bit = bench.High(line);
            bench.Run(53);
            return bit;
        }

        public void Write(params byte[] values)
        {
            foreach (byte value in values)
            {
                for (int bit = 0; 8 > bit; ++bit)
                {
                    WriteBit(0 != (value >> bit & 1));
                }
            }
        }

        public byte[] Read(int count) => Enumerable.Range(0, count).Select(_ =>
        {
            int value = 0;
            for (int bit = 0; 8 > bit; ++bit)
            {
                value |= (ReadBit() ? 1 : 0) << bit;
            }
            return (byte)value;
        }).ToArray();
    }

    [Fact(DisplayName = "Timed parts: the DS18B20 answers reset, Read ROM, Search ROM, and Convert T and Read Scratchpad, with valid CRCs")]
    public void Ds18b20()
    {
        var bench = new Bench().Part("t", "ds18b20", ("temperature", 22.5)).Wire("t.VDD", "vcc.+").Wire("t.GND", "vcc.-")
            .PullUp("r", "t.DQ").OpenDrain("host", "t.DQ");
        var host = new OneWireHost(bench, "t.DQ");
        Assert.True(host.Reset());
        host.Write(0x33);
        byte[] rom = host.Read(8);
        Assert.Equal(0x28, rom[0]);
        Assert.Equal(OneWireThermometer.Crc8(rom.AsSpan(0, 7)), rom[7]);

        // Search ROM: each bit and its complement, then the host's choice.
        Assert.True(host.Reset());
        host.Write(0xF0);
        var found = new byte[8];
        for (int i = 0; 64 > i; ++i)
        {
            bool bit = host.ReadBit(), complement = host.ReadBit();
            Assert.NotEqual(bit, complement);
            found[i / 8] |= (byte)((bit ? 1 : 0) << (i % 8));
            host.WriteBit(bit);
        }
        Assert.Equal(rom, found);

        Assert.True(host.Reset());
        host.Write(0xCC, 0xBE);
        Assert.Equal([0x50, 0x05], host.Read(2)); // 85 °C from power-on
        Assert.True(host.Reset());
        host.Write(0xCC, 0x44);
        Assert.False(host.ReadBit());
        bench.Run(749_000);
        Assert.False(host.ReadBit());
        bench.Run(1000);
        Assert.True(host.ReadBit()); // the conversion is done
        Assert.True(host.Reset());
        host.Write(0x55);
        host.Write(rom);
        host.Write(0xBE);
        byte[] scratchpad = host.Read(9);
        Assert.Equal(360, scratchpad[0] | scratchpad[1] << 8); // 22.5 °C in sixteenths
        Assert.Equal(OneWireThermometer.Crc8(scratchpad.AsSpan(0, 8)), scratchpad[8]);
        Assert.Equal(0x7F, scratchpad[4]);

        // A wrong ROM in Match ROM: the sensor keeps quiet, and the line reads 1s.
        Assert.True(host.Reset());
        host.Write(0x55);
        host.Write([0x28, 1, 2, 3, 4, 5, 6, 7]);
        host.Write(0xBE);
        Assert.All(host.Read(2), value => Assert.Equal(0xFF, value));
    }

    [Theory(DisplayName = "Timed parts: a DS18B20's conversion takes 93.75 ms to 750 ms by its resolution, and gives that many bits")]
    [InlineData(0x1F, 93.75, 0x168)]
    [InlineData(0x3F, 187.5, 0x16C)]
    [InlineData(0x5F, 375, 0x16E)]
    [InlineData(0x7F, 750, 0x16F)]
    public void Ds18b20Resolution(byte configuration, double milliseconds, int reading)
    {
        var bench = new Bench().Part("t", "ds18b20", ("temperature", 22.94)).Wire("t.VDD", "vcc.+").Wire("t.GND", "vcc.-")
            .PullUp("r", "t.DQ").OpenDrain("host", "t.DQ");
        var host = new OneWireHost(bench, "t.DQ");
        Assert.True(host.Reset());
        host.Write(0xCC, 0x4E, 0x4B, 0x46, configuration);
        Assert.True(host.Reset());
        host.Write(0xCC, 0x44);
        bench.Run(1000 * milliseconds - 1000);
        Assert.False(host.ReadBit());
        bench.Run(1000);
        Assert.True(host.ReadBit());
        Assert.True(host.Reset());
        host.Write(0xCC, 0xBE);
        byte[] scratchpad = host.Read(9);
        Assert.Equal(reading, scratchpad[0] | scratchpad[1] << 8);
        Assert.Equal(configuration, scratchpad[4]);
        Assert.Equal(OneWireThermometer.Crc8(scratchpad.AsSpan(0, 8)), scratchpad[8]);
    }

    [Theory(DisplayName = "Timed parts: a DS18B20 answers Alarm Search after a conversion at or beyond TH or TL, in whole degrees")]
    [InlineData(30.0, 30, 10, true)]
    [InlineData(29.9, 30, 10, false)]
    [InlineData(10.9, 30, 10, true)]
    [InlineData(11.0, 30, 10, false)]
    [InlineData(-5.5, 30, -6, true)]    // -5.5 °C is -6 in the register's upper bits
    [InlineData(-5.0, 30, -6, false)]
    public void Ds18b20Alarm(double temperature, int high, int low, bool alarm)
    {
        var bench = new Bench().Part("t", "ds18b20", ("temperature", temperature)).Wire("t.VDD", "vcc.+").Wire("t.GND", "vcc.-")
            .PullUp("r", "t.DQ").OpenDrain("host", "t.DQ");
        var host = new OneWireHost(bench, "t.DQ");
        // Without an alarm no sensor answers: a bit and its complement both read 1.
        (bool, bool) FirstBit()
        {
            Assert.True(host.Reset());
            host.Write(0xEC);
            return (host.ReadBit(), host.ReadBit());
        }
        Assert.True(host.Reset());
        host.Write(0xCC, 0x4E, (byte)high, (byte)low, 0x7F);
        Assert.Equal((true, true), FirstBit()); // no conversion yet
        Assert.True(host.Reset());
        host.Write(0xCC, 0x44);
        bench.Run(751_000);
        Assert.Equal(alarm ? (false, true) : (true, true), FirstBit()); // the family code's first bit is 0
    }

    [Theory(DisplayName = "Timed parts: a DS18B20 powered from DQ converts and saves with a strong pull-up, and starts again without one")]
    [InlineData(true)]
    [InlineData(false)]
    public void Ds18b20ParasitePower(bool strongPullUp)
    {
        var bench = new Bench().Part("t", "ds18b20", ("temperature", 22.5)).Wire("t.VDD", "vcc.-").Wire("t.GND", "vcc.-")
            .PullUp("r", "t.DQ").OpenDrain("host", "t.DQ")
            .Part("strong", "slide-switch", ("position", 1)).Wire("strong.1", "vcc.+").Wire("strong.2", "t.DQ");
        var host = new OneWireHost(bench, "t.DQ");
        void Work(byte command, double microseconds)
        {
            Assert.True(host.Reset());
            host.Write(0xCC, command);
            bench.Sim.Part<IPartControls>("strong").Set(0, strongPullUp ? 0 : 1);
            bench.Run(microseconds);
            bench.Sim.Part<IPartControls>("strong").Set(0, 1);
        }
        byte[] Scratchpad()
        {
            Assert.True(host.Reset());
            host.Write(0xCC, 0xBE);
            return host.Read(9);
        }
        Assert.True(host.Reset());
        host.Write(0xCC, 0xB4);
        Assert.False(host.ReadBit()); // no VDD
        Assert.True(host.Reset());
        host.Write(0xCC, 0x4E, 0x20, 0x10, 0x7F);
        Work(0x48, 10_000);
        Work(0x44, 750_000);
        byte[] scratchpad = Scratchpad();
        Assert.Equal(strongPullUp ? 360 : 85 * 16, scratchpad[0] | scratchpad[1] << 8);
        Assert.Equal(OneWireThermometer.Crc8(scratchpad.AsSpan(0, 8)), scratchpad[8]);

        // A low of over 960 us takes its power: 85 °C again, and TH and TL from the EEPROM.
        bench.Set("host", false);
        bench.Run(1100);
        bench.Set("host", true);
        bench.Run(480);
        scratchpad = Scratchpad();
        Assert.Equal(85 * 16, scratchpad[0] | scratchpad[1] << 8);
        Assert.Equal(strongPullUp ? [0x20, 0x10] : [0x4B, 0x46], scratchpad[2..4]);
    }

    /// <summary>WS2812 bits: a 0.4 µs or 0.8 µs high pulse in a 1.25 µs period.</summary>
    private static void SendPixels(Bench bench, params int[] grb)
    {
        foreach (int value in grb)
        {
            for (int bit = 23; 0 <= bit; --bit)
            {
                bool one = 0 != (value >> bit & 1);
                bench.Set("din", true);
                bench.Run(one ? 0.8 : 0.4);
                bench.Set("din", false);
                bench.Run(one ? 0.45 : 0.85);
            }
        }
        bench.Run(60);
    }

    [Fact(DisplayName = "Timed parts: WS2812 LEDs take 24 bits each (green, red, blue) and pass the rest to DOUT for the next part")]
    public void NeoPixels()
    {
        var bench = new Bench().Part("p1", "neopixel").Part("ring", "led-ring", ("pixels", 2))
            .Wire("p1.VDD", "vcc.+").Wire("p1.VSS", "vcc.-").Wire("ring.VCC", "vcc.+").Wire("ring.GND", "vcc.-")
            .Wire("p1.DOUT", "ring.DIN").Output("din", "p1.DIN");
        SendPixels(bench, 0x00FF00, 0x0000FF, 0x804020);
        Assert.Equal(0xFF0000, bench.Sim.Part<NeoPixelChain>("p1").Color(0)); // green 00, red FF, blue 00
        var ring = bench.Sim.Part<NeoPixelChain>("ring");
        Assert.Equal(0x0000FF, ring.Color(0));
        Assert.Equal(0x408020, ring.Color(1));
        // A new frame starts over at the first LED.
        SendPixels(bench, 0x000001);
        Assert.Equal(0x000001, bench.Sim.Part<NeoPixelChain>("p1").Color(0));
        Assert.Equal(0x0000FF, ring.Color(0));
    }

    [Fact(DisplayName = "Timed parts: the TM1637 takes the data, address, and display commands, least significant bit first, and acknowledges each byte")]
    public void Tm1637()
    {
        var bench = new Bench().Part("d", "tm1637-7segment").Wire("d.VCC", "vcc.+").Wire("d.GND", "vcc.-")
            .OpenDrain("clk", "d.CLK").OpenDrain("dio", "d.DIO");
        var acks = new List<bool>();
        void Start()
        {
            bench.Set("dio", false);
            bench.Run(5);
            bench.Set("clk", false);
            bench.Run(5);
        }
        void Stop()
        {
            bench.Set("dio", false);
            bench.Run(5);
            bench.Set("clk", true);
            bench.Run(5);
            bench.Set("dio", true);
            bench.Run(5);
        }
        void Byte(int value)
        {
            for (int bit = 0; 8 > bit; ++bit)
            {
                bench.Set("dio", 0 != (value >> bit & 1));
                bench.Run(5);
                bench.Set("clk", true);
                bench.Run(5);
                bench.Set("clk", false);
                bench.Run(2);
            }
            bench.Set("dio", true);
            bench.Run(3);
            acks.Add(!bench.High("d.DIO"));
            bench.Set("clk", true);
            bench.Run(5);
            bench.Set("clk", false);
            bench.Run(5);
        }
        Start();
        Byte(0x40);
        Stop();
        Start();
        Byte(0xC0);
        foreach (int digit in new[] { 0x06, 0x5B | 0x80, 0x4F, 0x66 })
        {
            Byte(digit);
        }
        Stop();
        Start();
        Byte(0x8F);
        Stop();
        Assert.All(acks, Assert.True);
        var display = bench.Sim.Part<Tm1637Display>("d");
        Assert.True(display.On);
        Assert.Equal(7, display.Brightness);
        Assert.Equal(0x06, display.Digit(0));
        Assert.Equal(0xDB, display.Digit(1));
        Assert.Equal(0x66, display.Digit(3));

        // The command that reads the keys: acknowledged, then DIO left high, as no key is there.
        Start();
        Byte(0x42);
        Assert.True(acks[^1]);
        Byte(0xFF);
        Assert.False(acks[^1]);
        Stop();
        Assert.Equal(0x06, display.Digit(0));
    }

    [Theory(DisplayName = "Logic chips: a 74LS90 cleared at 7 by a gate counts 0 to 6 whichever chip comes first in the file, since each output takes its delay")]
    [InlineData(true)]
    [InlineData(false)]
    public void CounterClearedByGate(bool counterFirst)
    {
        var bench = new Bench();
        foreach (string id in counterFirst ? new[] { "n", "g" } : ["g", "n"])
        {
            bench.Part(id, "n" == id ? "74ls90" : "74ls08").Wire($"{id}.VCC", "vcc.+").Wire($"{id}.GND", "vcc.-");
        }
        bench.Wire("n.QA", "n.CKB", "g.1A").Wire("n.QB", "g.1B").Wire("g.1Y", "n.R0(1)").Wire("n.QC", "n.R0(2)")
            .Wire("n.R9(1)", "vcc.-").Wire("n.R9(2)", "vcc.-").Output("clk", "n.CKA").Output("clear", "g.2A");
        var counts = new List<int>();
        for (int i = 0; 16 > i; ++i)
        {
            bench.Set("clk", true);
            bench.Set("clk", false);
            counts.Add((bench.High("n.QA") ? 1 : 0) + (bench.High("n.QB") ? 2 : 0) + (bench.High("n.QC") ? 4 : 0));
        }
        int start = counts[0];
        Assert.Equal(Enumerable.Range(start, 16).Select(count => count % 7), counts);
    }

    [Fact(DisplayName = "Logic chips: an input ANDed with itself through three inverters gives a pulse at each rising edge; a NAND latch released from both sides settles")]
    public void DelaysMakePulses()
    {
        var bench = new Bench();
        foreach (var (id, type) in new[] { ("not", "74ls04"), ("and", "74ls08"), ("ff", "74ls74"), ("nand", "74ls00") })
        {
            bench.Part(id, type).Wire($"{id}.VCC", "vcc.+").Wire($"{id}.GND", "vcc.-");
        }
        bench.Output("in", "not.1A").Wire("not.1A", "and.1A").Wire("not.1Y", "not.2A").Wire("not.2Y", "not.3A")
            .Wire("not.3Y", "and.1B").Wire("and.1Y", "ff.1CLK").Wire("ff.~1Q", "ff.1D").Wire("ff.~1PRE", "vcc.+")
            .Wire("ff.~1CLR", "vcc.+").Output("both", "nand.1A").Wire("nand.1A", "nand.2B").Wire("nand.1Y", "nand.2A")
            .Wire("nand.2Y", "nand.1B");
        bool q = bench.High("ff.1Q");
        for (int i = 0; 4 > i; ++i)
        {
            bench.Set("in", true);
            Assert.Equal(q = !q, bench.High("ff.1Q"));
            Assert.False(bench.High("and.1Y"));
            bench.Set("in", false);
            Assert.Equal(q, bench.High("ff.1Q"));
        }
        for (int i = 0; 3 > i; ++i)
        {
            bench.Set("both", false);
            Assert.True(bench.High("nand.1Y") && bench.High("nand.2Y"));
            bench.Set("both", true);
            Assert.NotEqual(bench.High("nand.1Y"), bench.High("nand.2Y"));
        }
    }

    /// <summary>Clocks a reading out of an HX711, with <paramref name="pulses"/> SCK pulses.</summary>
    private static int ReadLoad(Bench bench, int pulses)
    {
        int value = 0;
        for (int pulse = 0; pulses > pulse; ++pulse)
        {
            bench.Set("sck", true);
            bench.Run(1);
            if (24 > pulse)
            {
                value = value << 1 | (bench.High("hx.DT") ? 1 : 0);
            }
            bench.Set("sck", false);
            bench.Run(1);
        }
        return value;
    }

    /// <summary>Runs until the HX711 has a reading ready; returns the milliseconds taken.</summary>
    private static double UntilReady(Bench bench)
    {
        int steps = 0;
        for (; 1000 > steps && bench.High("hx.DT"); ++steps)
        {
            bench.Run(1000);
        }
        return steps;
    }

    [Fact(DisplayName = "Timed parts: the HX711 reads 100 counts a gram 10 times a second, 400 ms after power-up or a change of gain, and powers down with SCK high")]
    public void Hx711()
    {
        var bench = new Bench().Part("hx", "hx711", ("load", 1.5)).Wire("hx.VCC", "vcc.+").Wire("hx.GND", "vcc.-")
            .Output("sck", "hx.SCK");
        Assert.InRange(UntilReady(bench), 399, 401);
        Assert.Equal(150_000, ReadLoad(bench, 25));
        Assert.True(bench.High("hx.DT"));
        Assert.InRange(UntilReady(bench), 99, 101);
        // A reading not taken gives way to the next.
        bench.Sim.Part<LoadCellAmplifier>("hx").Set(0, 2);
        bench.Run(101_000);
        Assert.False(bench.High("hx.DT"));
        Assert.Equal(200_000, ReadLoad(bench, 27));     // gain 64 from here
        Assert.InRange(UntilReady(bench), 399, 401);
        Assert.Equal(100_000, ReadLoad(bench, 26));     // channel B, with nothing on it
        Assert.InRange(UntilReady(bench), 399, 401);
        Assert.Equal(0, ReadLoad(bench, 26));
        Assert.InRange(UntilReady(bench), 98, 101);
        // Powered down it has no readings; it starts again at gain 128.
        bench.Set("sck", true);
        bench.Run(1_000_000);
        Assert.True(bench.High("hx.DT"));
        bench.Set("sck", false);
        Assert.InRange(UntilReady(bench), 399, 401);
        Assert.Equal(200_000, ReadLoad(bench, 25));
    }

    [Fact(DisplayName = "Timed parts: an infrared remote's button sends an NEC frame to the receiver: 9 ms, 4.5 ms, and 32 bits")]
    public void InfraredRemote()
    {
        var bench = new Bench().Part("ir", "ir-receiver").Wire("ir.VCC", "vcc.+").Wire("ir.GND", "vcc.-")
            .Part("remote", "ir-remote");
        Assert.True(bench.High("ir.DAT"));
        var remote = bench.Sim.Part<IPartControls>("remote");
        int play = ModuleCatalog.RemoteButtons.ToList().FindIndex(button => "PLAY" == button.Label);
        remote.Set(play, 1);
        remote.Set(play, 0);
        var changes = bench.Watch("ir.DAT", 80_000, 10);
        Assert.False(changes[0].High);
        Assert.InRange(changes[1].At - changes[0].At, 8990, 9010);
        Assert.InRange(changes[2].At - changes[1].At, 4490, 4510);
        uint frame = 0;
        for (int bit = 0; 32 > bit; ++bit)
        {
            double space = changes[4 + 2 * bit].At - changes[3 + 2 * bit].At;
            frame |= (1000 < space ? 1u : 0u) << bit;
        }
        Assert.Equal(0x00u, frame & 0xFF);
        Assert.Equal(0xFFu, frame >> 8 & 0xFF);
        Assert.Equal(168u, frame >> 16 & 0xFF);
        Assert.Equal(0xFFu - 168, frame >> 24);
    }

    [Fact(DisplayName = "Timed parts: a servo's horn follows the pulse width, 544 µs for 0° to 2400 µs for 180°, and turns 60° in 0.1 s")]
    public void Servo()
    {
        var bench = new Bench().Part("s", "servo").Wire("s.V+", "vcc.+").Wire("s.GND", "vcc.-").Output("pwm", "s.PWM");
        var servo = bench.Sim.Part<ServoMotor>("s");
        Assert.Equal(90, servo.Angle);
        double before = 90;
        foreach (var (width, angle) in new[] { (544.0, 0.0), (2400.0, 180.0), (1472.0, 90.0), (3000.0, 90.0) })
        {
            bench.Set("pwm", true);
            bench.Run(width);
            bench.Set("pwm", false);
            bench.Run(50_000);
            Assert.Equal(before + Math.Clamp(angle - before, -30, 30), servo.Angle, 0.2);
            bench.Run(300_000);
            Assert.Equal(angle, servo.Angle, 1);
            before = angle;
        }
    }

    [Fact(DisplayName = "Timed parts: an A4988 steps a stepper motor 1.8° a full step, by halves with MS1 high, and back with DIR low")]
    public void Stepper()
    {
        var bench = new Bench(12).Part("v5", "dc-supply", ("volts", 5)).Wire("v5.-", "vcc.-")
            .Part("drv", "a4988").Part("motor", "stepper-motor")
            .Wire("drv.VMOT", "vcc.+").Wire("drv.GND", "vcc.-").Wire("drv.VDD", "v5.+")
            .Wire("drv.RST", "v5.+").Wire("drv.SLP", "v5.+").Wire("drv.EN", "vcc.-")
            .Wire("drv.1A", "motor.A+").Wire("drv.1B", "motor.A-").Wire("drv.2A", "motor.B+").Wire("drv.2B", "motor.B-");
        bench.Part("step", "slide-switch", ("position", 1)).Wire("step.1", "v5.+").Wire("step.3", "vcc.-")
            .Wire("step.2", "drv.STEP");
        bench.Part("dir", "slide-switch", ("position", 0)).Wire("dir.1", "v5.+").Wire("dir.3", "vcc.-")
            .Wire("dir.2", "drv.DIR");
        bench.Part("ms1", "slide-switch", ("position", 1)).Wire("ms1.1", "v5.+").Wire("ms1.3", "vcc.-")
            .Wire("ms1.2", "drv.MS1");
        var motor = bench.Sim.Part<StepperMotor>("motor");
        Assert.True(bench.Sim.Part<StepperDriver>("drv").On);
        bench.Run(2); // the rotor takes up the coils' field
        void Step(int count)
        {
            for (int i = 0; count > i; ++i)
            {
                bench.Set("step", true);
                bench.Run(2);
                bench.Set("step", false);
                bench.Run(2);
            }
        }
        Step(4);
        Assert.Equal(7.2, motor.Angle, 3);
        bench.Set("ms1", true);
        Step(2);
        Assert.Equal(9.0, motor.Angle, 3);
        bench.Set("dir", false);
        Step(1);
        Assert.Equal(8.1, motor.Angle, 3);
    }

    /// <summary>An Uno running <paramref name="source"/> with the given part, its wires to the Uno as given; with
    /// <paramref name="secondUno"/>, a second Uno runs its own loop in the design, so the microcontrollers take
    /// turns.</summary>
    private static CircuitSimulation UnoWith(string source, bool secondUno, string type,
        params (string PartPin, string UnoPin)[] wires)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        if (secondUno)
        {
            project.Parts.Add(new PartInstance { Id = "uno2", Type = "arduino-uno-r3", X = 0, Y = 200 });
        }
        project.Parts.Add(new PartInstance { Id = "m", Type = type, X = 100, Y = 0 });
        project.Wires.AddRange(wires.Select(wire => new Wire { From = $"m.{wire.PartPin}", To = $"uno.{wire.UnoPin}" }));
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        var assembled = TestAssembler.Assemble(source);
        Assert.Empty(assembled.Errors);
        simulation.Board!.LoadProgram(assembled.Bytes);
        if (secondUno)
        {
            // Toggles D13 every 3 cycles: a microcontroller busy for the whole run.
            var other = TestAssembler.Assemble("sbi 0x04, 5\nloop: sbi 0x03, 5\nrjmp loop\n");
            Assert.Empty(other.Errors);
            simulation.Boards["uno2"].LoadProgram(other.Bytes);
        }
        simulation.PowerOn();
        return simulation;
    }

    [Theory(DisplayName = "Timed parts: an Uno times the HC-SR04's echo in one long run, as the part's timers stop the microcontroller when due, alone or with a second Uno in the design")]
    [InlineData(false)]
    [InlineData(true)]
    public void UltrasonicWithUno(bool secondUno)
    {
        // A 10 µs trigger on D2, then 5-cycle loops counted while ECHO (D3) is high: 100 cm is 5831 µs, 18660 loops.
        var simulation = UnoWith("""
                  sbi 0x0A, 2
                  sbi 0x0B, 2
                  ldi r16, 53
            d:    dec r16
                  brne d
                  cbi 0x0B, 2
            w:    sbis 0x09, 3
                  rjmp w
                  ldi r24, 0
                  ldi r25, 0
            h:    adiw r24, 1
                  sbic 0x09, 3
                  rjmp h
                  sts 0x200, r24
                  sts 0x201, r25
            done: rjmp done
            """, secondUno, "hc-sr04", ("VCC", "5V"), ("GND", "GND1"), ("TRIG", "D2"), ("ECHO", "D3"));
        simulation.RunMilliseconds(100);
        var data = simulation.Board!.Cpu.Data;
        Assert.InRange(data[0x200] | data[0x201] << 8, 18_550, 18_750);
    }

    [Theory(DisplayName = "Timed parts: an Uno's WS2812 bits, 5 and 13 cycles high at 16 MHz, set a NeoPixel's color, alone or with a second Uno in the design")]
    [InlineData(false)]
    [InlineData(true)]
    public void NeoPixelWithUno(bool secondUno)
    {
        // Green 0x10, red 0x80, blue 0x01, most significant bit first: a 1 stays high 13 cycles (0.8 µs), a 0 five.
        var simulation = UnoWith("""
                  sbi 0x0A, 2
                  ldi r20, 0x10
                  ldi r21, 0x80
                  ldi r22, 0x01
                  ldi r18, 24
            bit:  sbi 0x0B, 2
                  sbrs r20, 7
                  rjmp zero
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
                  nop
            zero: cbi 0x0B, 2
                  lsl r22
                  rol r21
                  rol r20
                  dec r18
                  brne bit
            done: rjmp done
            """, secondUno, "neopixel", ("VDD", "5V"), ("VSS", "GND1"), ("DIN", "D2"));
        simulation.RunMilliseconds(70);
        Assert.Equal(0x801001, simulation.Part<NeoPixelChain>("m").Color(0));
    }
}
