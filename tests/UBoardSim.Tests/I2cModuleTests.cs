// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Text;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;
using UBoardSim.Components;
using UBoardSim.Core.Boards;

namespace UBoardSim.Tests;

/// <summary>
/// The I2C modules on a circuit's wires, each driven by an Uno's TWI as the controller through A4 (SDA) and A5 (SCL),
/// with the module's own pull-ups; and the parallel LCD.
/// </summary>
public class I2cModuleTests
{
    private static readonly PartLibrary Library = PartLibrary.Builtin();

    /// <summary>
    /// The steps of an Uno's TWI transfers, as assembly: START, a byte sent (an address with its R/W bit, or data), a
    /// byte read (answered ACK or NOT ACK), and STOP. Each status (TWSR &amp; 0xF8) is logged from 0x0100 and each byte
    /// read from 0x0200; the program then loops.
    /// </summary>
    private sealed class Script
    {
        private readonly StringBuilder steps = new();
        private int waits;

        public Script Start()
        {
            steps.AppendLine("ldi r16, 0xA4").AppendLine("rcall go");
            return this;
        }

        public Script Send(params int[] values)
        {
            foreach (int value in values)
            {
                steps.AppendLine($"ldi r16, {value & 0xFF}").AppendLine("sts 0xBB, r16")
                    .AppendLine("ldi r16, 0x84").AppendLine("rcall go");
            }
            return this;
        }

        public Script Read(bool ack)
        {
            steps.AppendLine(ack ? "ldi r16, 0xC4" : "ldi r16, 0x84").AppendLine("rcall go")
                .AppendLine("lds r17, 0xBB").AppendLine("st Y+, r17");
            return this;
        }

        public Script Stop()
        {
            steps.AppendLine("rcall stop");
            return this;
        }

        /// <summary>Waits 2 ms (8000 turns of 4 cycles at 16 MHz), longer than any of the LCD's instructions.</summary>
        public Script Wait()
        {
            string label = $"wait{++waits}";
            steps.AppendLine($"ldi r24, {8000 & 0xFF}").AppendLine($"ldi r25, {8000 >> 8}")
                .AppendLine($"{label}: sbiw r24, 1").AppendLine($"brne {label}");
            return this;
        }

        /// <summary>A whole write: START, the address for writing, the bytes, STOP.</summary>
        public Script Write(int address, params int[] values) => Start().Send(address << 1).Send(values).Stop();

        /// <summary>A register read: START, the address for writing, the register, a repeated START, the address for
        /// reading, <paramref name="count"/> bytes (the last answered NOT ACK), STOP.</summary>
        public Script ReadRegisters(int address, int register, int count)
        {
            Start().Send(address << 1, register).Start().Send(address << 1 | 1);
            for (int i = 1; count >= i; ++i)
            {
                Read(count > i);
            }
            return Stop();
        }

        public override string ToString() => $"""
                  ldi r26, 0x00
                  ldi r27, 0x01
                  ldi r28, 0x00
                  ldi r29, 0x02
                  ldi r16, 72
                  sts 0xB8, r16       ; TWBR: 100 kHz at 16 MHz
            {steps}
            done: rjmp done
            go:   sts 0xBC, r16
            wait: lds r16, 0xBC
                  sbrs r16, 7
                  rjmp wait
                  lds r17, 0xB9
                  andi r17, 0xF8
                  st X+, r17
                  ret
            stop: ldi r16, 0x94
                  sts 0xBC, r16
            held: lds r16, 0xBC
                  sbrc r16, 4
                  rjmp held
                  ret
            """;
    }

    /// <summary>An Uno, and a module of <paramref name="type"/> as "m" with its supply, ground, SDA, and SCL wired to
    /// the Uno's 5V, GND, A4, and A5.</summary>
    private static Project Bench(string type, string supplyPin, Dictionary<string, double>? settings = null,
        params (string From, string To)[] extraWires)
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance
        {
            Id = "m", Type = type, X = 100, Y = 0,
            Params = settings?.ToDictionary(setting => setting.Key, setting => Project.Value(setting.Value)),
        });
        project.Wires.Add(new Wire { From = $"m.{supplyPin}", To = "uno.5V" });
        project.Wires.Add(new Wire { From = "m.GND", To = "uno.GND1" });
        project.Wires.Add(new Wire { From = "m.SDA", To = "uno.A4" });
        project.Wires.Add(new Wire { From = "m.SCL", To = "uno.A5" });
        project.Wires.AddRange(extraWires.Select(wire => new Wire { From = wire.From, To = wire.To }));
        return project;
    }

    /// <summary>Runs <paramref name="script"/> on the Uno past its start-up delay and the transfers; returns the
    /// statuses logged and the bytes read.</summary>
    private static (byte[] Statuses, byte[] Bytes) Run(CircuitSimulation simulation, Script script, double milliseconds = 30)
    {
        var assembled = TestAssembler.Assemble(script.ToString());
        Assert.Empty(assembled.Errors);
        var uno = simulation.Board!;
        uno.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.RunMilliseconds(65 + milliseconds);
        return (uno.Cpu.Data[0x100..0x140].ToArray(), uno.Cpu.Data[0x200..0x240].ToArray());
    }

    /// <summary>LiquidCrystal_I2C's bytes for one 4-bit half: the half on P4 to P7 with the backlight (P3) and RS
    /// (P0), first with E (P2) high, then low.</summary>
    private static int[] Half(int half, bool rs) =>
        [half << 4 | 0x08 | 0x04 | (rs ? 1 : 0), half << 4 | 0x08 | (rs ? 1 : 0)];

    private static int[] Byte(int value, bool rs) => [.. Half(value >> 4, rs), .. Half(value & 0x0F, rs)];

    [Fact(DisplayName = "I2C modules: the LCD's backpack takes LiquidCrystal_I2C's 4-bit initialization and shows text, with the backlight on")]
    public void LcdBackpack()
    {
        var simulation = new CircuitSimulation(Bench("lcd1602-i2c", "VCC"), Library);
        Assert.Empty(simulation.Warnings);
        int[] bytes =
        [
            .. Half(3, false), .. Half(3, false), .. Half(3, false), .. Half(2, false),
            .. Byte(0x28, false), .. Byte(0x0C, false), .. Byte(0x01, false),
        ];
        int[] text =
        [
            .. Byte(0x06, false), .. Byte(0xC0, false), // DDRAM 0x40: the second line
            .. Byte('H', true), .. Byte('i', true),
            0xFA, 0xFE, // R/W high, the data pins high, and E high: the busy flag and the address's upper half
        ];
        var (statuses, read) = Run(simulation, new Script().Write(0x27, bytes).Wait().Write(0x27, text)
            .Start().Send(0x27 << 1 | 1).Read(false).Stop()
            .Write(0x27, 0xFA, 0xFE).Start().Send(0x27 << 1 | 1).Read(false).Stop());
        Assert.Equal(0x08, statuses[0]); // START sent
        Assert.Equal(0x18, statuses[1]); // address acknowledged
        Assert.All(statuses[2..(2 + bytes.Length)], status => Assert.Equal(0x28, status)); // each byte acknowledged
        var lcd = simulation.Part<CharacterLcdState>("m");
        Assert.True(lcd.Backlight);
        Assert.True(lcd.Lcd.DisplayOn);
        Assert.True(lcd.Lcd.TwoLines);
        Assert.Equal((byte)'H', lcd.Lcd.CharacterAt(1, 0));
        Assert.Equal((byte)'i', lcd.Lcd.CharacterAt(1, 1));
        Assert.Equal((byte)' ', lcd.Lcd.CharacterAt(0, 0));
        Assert.Equal((1, 2), lcd.Lcd.CursorPlace);
        Assert.Equal(0x4E, read[0]); // not busy, address 0x42
        Assert.Equal(0x2E, read[1]);
    }

    [Fact(DisplayName = "I2C modules: the SSD1306 takes commands and display data in horizontal addressing; another address is not acknowledged")]
    public void Ssd1306Draws()
    {
        var simulation = new CircuitSimulation(Bench("ssd1306", "VCC"), Library);
        var script = new Script()
            .Write(0x3C, 0x00, 0xAE, 0x20, 0x00, 0x21, 0, 127, 0x22, 0, 7, 0xA1, 0xC8, 0xAF)
            .Write(0x3C, 0x40, 0xFF, 0x01)
            .Start().Send(0x3D << 1).Stop();
        var (statuses, _) = Run(simulation, script);
        Assert.Equal(0x20, FindLast(statuses)); // the second display's address, not acknowledged
        var oled = simulation.Part<Ssd1306>("m");
        Assert.True(oled.DisplayOn);
        for (int y = 0; 8 > y; ++y)
        {
            Assert.True(oled.Pixel(0, y));
        }
        Assert.False(oled.Pixel(0, 8));
        Assert.True(oled.Pixel(1, 0));
        Assert.False(oled.Pixel(1, 1));
        Assert.False(oled.Pixel(2, 0));
    }

    /// <summary>The last status logged (statuses are never 0).</summary>
    private static byte FindLast(byte[] statuses) => statuses.Last(status => 0 != status);

    [Fact(DisplayName = "I2C modules: the MPU-6050 wakes, names itself, and reports the acceleration set; AD0 high moves it to 0x69")]
    public void Mpu6050Reads()
    {
        var simulation = new CircuitSimulation(Bench("mpu6050", "VCC", new() { ["ax"] = 0.5, ["az"] = -1 }), Library);
        var script = new Script()
            .Write(0x68, 0x6B, 0x00)
            .ReadRegisters(0x68, 0x75, 1)
            .ReadRegisters(0x68, 0x3B, 6);
        var (_, bytes) = Run(simulation, script);
        Assert.Equal(0x68, bytes[0]);
        Assert.Equal([0x20, 0x00, 0x00, 0x00, 0xC0, 0x00], bytes[1..7]); // 8192, 0, -16384 at ±2 g
        var mpu = (Mpu6050)simulation.Part<SensorControls>("m").Sensor;
        Assert.False(mpu.Sleeping);

        var high = new CircuitSimulation(Bench("mpu6050", "VCC", null, ("m.AD0", "uno.5V")), Library);
        var (_, highBytes) = Run(high, new Script().ReadRegisters(0x69, 0x75, 1));
        Assert.Equal(0x68, highBytes[0]);
    }

    [Fact(DisplayName = "I2C modules: the BMP180 follows the datasheet's example calculation and measures the temperature set")]
    public void Bmp180Measures()
    {
        // Datasheet section 3.5: UT 27898 is 15.0 °C, and UP 23843 at oss 0 is 69964 Pa.
        Assert.Equal(150, Bmp180.TrueTemperature(27898));
        Assert.Equal(69964, Bmp180.TruePressure(23843, 0, Bmp180.B5(27898)));

        var simulation = new CircuitSimulation(Bench("bmp180", "VIN", new() { ["temperature"] = 31.4, ["pressure"] = 950 }),
            Library);
        var script = new Script()
            .ReadRegisters(0x77, 0xD0, 1)
            .Write(0x77, 0xF4, 0x2E)
            .ReadRegisters(0x77, 0xF6, 2)
            .Write(0x77, 0xF4, 0x34 | 3 << 6)
            .ReadRegisters(0x77, 0xF6, 3);
        var (_, bytes) = Run(simulation, script);
        Assert.Equal(0x55, bytes[0]);
        int ut = bytes[1] << 8 | bytes[2];
        Assert.Equal(314, Bmp180.TrueTemperature(ut));
        int up = (bytes[3] << 16 | bytes[4] << 8 | bytes[5]) >> (8 - 3);
        Assert.Equal(95000, Bmp180.TruePressure(up, 3, Bmp180.B5(ut)));
    }

    [Fact(DisplayName = "I2C modules: the DS1307 keeps the time a program sets, across a new year, and keeps its RAM")]
    public void Ds1307KeepsTime()
    {
        double seconds = 0;
        var clock = new Ds1307(() => seconds, new DateTime(2026, 1, 1));
        // Set 2026-12-31 23:59:50, a Thursday (day 5 of the week, counting Sunday as 1), 24-hour mode, then a RAM byte.
        Assert.True(clock.Connect(false));
        foreach (byte value in new byte[] { 0x00, 0x50, 0x59, 0x23, 0x05, 0x31, 0x12, 0x26 })
        {
            Assert.True(clock.Write(value));
        }
        clock.Stop();
        clock.Connect(false);
        clock.Write(0x08);
        clock.Write(0xA5);
        clock.Stop();
        seconds = 15;
        clock.Connect(false);
        clock.Write(0x00);
        clock.Stop();
        clock.Connect(true);
        byte[] read = Enumerable.Range(0, 9).Select(_ => clock.Read(true)).ToArray();
        Assert.Equal([0x05, 0x00, 0x00, 0x06, 0x01, 0x01, 0x27, 0x03, 0xA5], read);
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 5), clock.Now);

        // Over the wire, from the module: the seconds register reads, and the clock is running.
        var simulation = new CircuitSimulation(Bench("ds1307", "5V"), Library);
        var (statuses, bytes) = Run(simulation, new Script().ReadRegisters(0x68, 0x00, 3));
        Assert.Equal(0x40, statuses[4]); // the address for reading acknowledged
        Assert.Equal(0x50, statuses[5]); // a byte read, ACK returned
        Assert.Equal(0, bytes[0] & 0x80); // clock halt clear
        Assert.InRange(bytes[2] & 0x3F, 0x00, 0x23);
    }

    [Fact(DisplayName = "I2C modules: a DS1307's SQW is an open drain, a square wave of the frequency a program selects")]
    public void Ds1307Output()
    {
        var project = Bench("ds1307", "5V", null, ("m.SQW", "pull.1"), ("pull.2", "uno.3V3"));
        project.Parts.Add(new PartInstance
        {
            Id = "pull", Type = "resistor", X = 200, Y = 0, Legs = new() { ["1"] = new(200, 0), ["2"] = new(204, 0) },
            Params = new() { ["ohms"] = Project.Value(10_000) },
        });
        var simulation = new CircuitSimulation(project, Library);
        double Output() => simulation.Volts(new PinRef("m", "SQW"));
        Assert.InRange(Output(), 0, 0.1);
        Run(simulation, new Script().Write(0x68, 0x07, 0x80));
        Assert.InRange(Output(), 3.2, 3.4);
        Run(simulation, new Script().Write(0x68, 0x07, 0x11));
        int falls = 0;
        bool high = 1.5 < Output();
        for (int i = 0; 5000 > i; ++i)
        {
            simulation.RunMilliseconds(0.02);
            bool now = 1.5 < Output();
            falls += high && !now ? 1 : 0;
            high = now;
        }
        Assert.InRange(falls, 408, 411); // 4.096 kHz for 100 ms
    }

    [Fact(DisplayName = "I2C modules: the BME280 and VL53L1X name themselves; an unpowered module does not answer")]
    public void FeatherSensors()
    {
        var bme = new CircuitSimulation(Bench("bme280", "VIN"), Library);
        Assert.Equal(0x60, Run(bme, new Script().ReadRegisters(0x77, 0xD0, 1)).Bytes[0]);
        var tof = new CircuitSimulation(Bench("vl53l1x", "VIN"), Library);
        // The model ID register's address has 16 bits: 0x010F.
        Assert.Equal(0xEA, Run(tof, new Script().Start().Send(0x29 << 1, 0x01, 0x0F)
            .Start().Send(0x29 << 1 | 1).Read(false).Stop()).Bytes[0]);

        // Without its supply wire, the module stays silent: the address is not acknowledged (0x20). Its pull-ups go to
        // its unconnected supply pin, so 4.7 kΩ pull-ups to 5 V keep the bus working.
        var project = Bench("bme280", "VIN");
        project.Wires.RemoveAll(wire => "m.VIN" == wire.From);
        foreach (var (id, line) in new[] { ("r1", "SDA"), ("r2", "SCL") })
        {
            int x = "r1" == id ? 200 : 210;
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = "resistor", X = x, Y = 0,
                Legs = new Dictionary<string, GridPoint> { ["1"] = new(x, 0), ["2"] = new(x + 4, 0) },
                Params = new() { ["ohms"] = Project.Value(4700) },
            });
            project.Wires.Add(new Wire { From = $"{id}.1", To = "uno.5V" });
            project.Wires.Add(new Wire { From = $"{id}.2", To = $"m.{line}" });
        }
        var unpowered = new CircuitSimulation(project, Library);
        Assert.Equal(0x20, Run(unpowered, new Script().Start().Send(0x77 << 1).Stop()).Statuses[1]);
    }

    [Fact(DisplayName = "I2C modules: the DRV2605L haptic driver plays a strong click on its motor leads, and GO clears after it")]
    public void Drv2605HapticClick()
    {
        var simulation = new CircuitSimulation(Bench("drv2605l", "VIN"), Library);
        var motor = simulation.CreateVoltmeter(new PinRef("m", "OUT+"), new PinRef("m", "OUT-"));
        var driver = simulation.Part<HapticMotorDriver>("m");
        // As Adafruit_DRV2605: out of standby, library A, internal trigger, a strong click then the end, go(); then
        // STATUS and GO read back.
        var (statuses, bytes) = Run(simulation, new Script()
            .Write(0x5A, 0x01, 0x00).Write(0x5A, 0x03, 0x01).Write(0x5A, 0x04, 0x01, 0x00).Write(0x5A, 0x0C, 0x01)
            .ReadRegisters(0x5A, 0x00, 1).ReadRegisters(0x5A, 0x0C, 1), milliseconds: 5);
        Assert.Equal(0x18, statuses[1]);                   // the address acknowledged
        Assert.Equal(0xE0, bytes[0]);                      // STATUS: DEVICE_ID 7
        Assert.Equal(1, bytes[1]);                         // GO: playing
        Assert.Equal(1.0, driver.DriveLevel);
        Assert.Equal(5.0, motor.Instant, 0.1);             // the full supply across the motor
        simulation.RunMilliseconds(70);
        Assert.Equal(0, driver.Chip.Register(0x0C));       // GO cleared after the 68 ms click
        Assert.Equal(0, driver.DriveLevel);
        Assert.Equal(0, motor.Instant, 0.01);
        Assert.Equal(5.0, motor.Range.Maximum, 0.1);
    }

    private const string HapticHexVariable = "UBOARDSIM_HAPTIC_HEX";

    /// <summary>
    /// tests/Sketches/HapticCheck built for the Uno with the Adafruit_DRV2605 library (with
    /// tools/build_arduino_sketch.sh; the HEX contains the Arduino core's LGPL code, so it is not kept here), named by
    /// UBOARDSIM_HAPTIC_HEX; skipped without it.
    /// </summary>
    [Fact(DisplayName = "I2C modules: the HapticCheck sketch with Adafruit_DRV2605 reads STATUS, plays a click, RTP, and an edge-triggered buzz")]
    public void Drv2605AdafruitSketch()
    {
        string? hex = Environment.GetEnvironmentVariable(HapticHexVariable);
        Assert.SkipUnless(null != hex && File.Exists(hex), $"{HapticHexVariable} does not name a built HEX file.");
        var project = Bench("drv2605l", "VIN", null, ("m.IN", "uno.D2"));
        project.Part("uno").Program = hex;
        var simulation = new CircuitSimulation(project, Library, serialBaud: 115200);
        var motor = simulation.CreateVoltmeter(new PinRef("m", "OUT+"), new PinRef("m", "OUT-"));
        var lines = new List<string>();
        simulation.PowerOn();
        simulation.Terminal!.LineReceived += lines.Add;
        simulation.RunMilliseconds(400);
        Assert.Contains("STATUS 0xE0", lines);
        Assert.Contains("MODE 0x0", lines);
        int Milliseconds(string prefix) =>
            int.Parse(lines.First(line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..]);
        Assert.InRange(Milliseconds("click GO ms "), 48, 53);
        Assert.Equal(5.0, motor.Range.Maximum, 0.1);       // the click at full drive
        // Real-time playback at 0x40: 64/127 of the supply.
        Assert.Equal(5.0 * 64 / 127, motor.Instant, 0.05);
        simulation.RunMilliseconds(1200);
        Assert.Contains("RTP done", lines);
        Assert.InRange(Milliseconds("edge GO ms "), 398, 403);
        Assert.Contains("done", lines);
        Assert.Equal(0, motor.Instant, 0.01);
    }

    [Fact(DisplayName = "Parallel LCD: on a 4-bit bus from switches, E's falling edges take the initialization and the text")]
    public void ParallelLcd()
    {
        var project = new Project();
        void Add(string id, string type, int x, params (string Name, double Value)[] settings) =>
            project.Parts.Add(new PartInstance
            {
                Id = id, Type = type, X = x, Y = 0,
                Params = 0 == settings.Length ? null : settings.ToDictionary(s => s.Name, s => Project.Value(s.Value)),
            });
        void Wire(string from, string to) => project.Wires.Add(new Wire { From = from, To = to });
        Add("vcc", "dc-supply", 0, ("volts", 5));
        Add("lcd", "lcd2004", 100);
        Wire("lcd.VDD", "vcc.+");
        Wire("lcd.VSS", "vcc.-");
        Wire("lcd.RW", "vcc.-");
        Wire("lcd.A", "vcc.+");
        Wire("lcd.K", "vcc.-");
        string[] inputs = ["RS", "E", "D4", "D5", "D6", "D7"];
        for (int i = 0; inputs.Length > i; ++i)
        {
            // A slide switch at position 1 joins its common to pin 3, on GND: low.
            Add($"s{inputs[i]}", "slide-switch", 200 + 10 * i, ("position", 1));
            Wire($"s{inputs[i]}.1", "vcc.+");
            Wire($"s{inputs[i]}.3", "vcc.-");
            Wire($"s{inputs[i]}.2", $"lcd.{inputs[i]}");
        }
        Assert.Contains("V0", Assert.Single(new CircuitSimulation(project, Library).Warnings)); // no contrast voltage
        Wire("lcd.V0", "vcc.-");
        var simulation = new CircuitSimulation(project, Library);
        Assert.Empty(simulation.Warnings);
        void Set(string pin, bool high) => simulation.Part<IPartControls>($"s{pin}").Set(0, high ? 0 : 1);
        void Half(int half, bool rs)
        {
            Set("RS", rs);
            for (int bit = 0; 4 > bit; ++bit)
            {
                Set($"D{4 + bit}", 0 != (half >> bit & 1));
            }
            Set("E", true);
            Set("E", false);
        }
        void Send(int value, bool rs)
        {
            Half(value >> 4, rs);
            Half(value & 0x0F, rs);
            simulation.RunMilliseconds(2);
        }
        void Half3()
        {
            Half(3, false);
            simulation.RunMilliseconds(0.1);
        }
        simulation.PowerOn();
        simulation.RunMilliseconds(5);
        Half(2, false); // lost: the reset at power-on takes 10 ms
        simulation.RunMilliseconds(6);
        Half3();
        Half3();
        Half3();
        Half(2, false);
        simulation.RunMilliseconds(0.1);
        Send(0x28, false);
        Send(0x0C, false);
        Send(0x01, false);
        Send(0x80 | 0x14, false); // the third row starts at DDRAM 0x14
        Send('O', true);
        Send('K', true);
        var lcd = simulation.Part<CharacterLcdState>("lcd");
        Assert.True(lcd.Backlight);
        Assert.Equal((byte)'O', lcd.Lcd.CharacterAt(2, 0));
        Assert.Equal((byte)'K', lcd.Lcd.CharacterAt(2, 1));
        Assert.Equal((2, 2), lcd.Lcd.CursorPlace);
    }

    [Fact(DisplayName = "Parallel LCD: an Uno on a 4-bit bus polls the busy flag before each byte, and reads the text back")]
    public void ParallelLcdBusyFlag()
    {
        // RS on D8 (PB0), RW on D9 (PB1), E on D10 (PB2), D4 to D7 on D4 to D7 (PD4 to PD7).
        const string Program = """
                  ldi r16, 0x07
                  out 0x04, r16
                  ldi r28, 0x00
                  ldi r29, 0x02
                  ldi r17, 0x30
                  rcall first
                  rcall first
                  rcall first
                  ldi r17, 0x20
                  rcall first
                  ldi r18, 0x28
                  rcall command
                  ldi r18, 0x0C
                  rcall command
                  ldi r18, 0x01
                  rcall command
                  ldi r18, 0x06
                  rcall command
                  ldi r18, 0x4F
                  rcall text
                  ldi r18, 0x4B
                  rcall text
                  ldi r18, 0x80
                  rcall command
                  rcall ready
                  st Y+, r20          ; address 0
                  sbi 0x05, 0
                  rcall read
                  st Y+, r20
                  rcall ready
                  sbi 0x05, 0
                  rcall read
                  st Y+, r20
                  rcall ready
                  st Y+, r20          ; address 2
                  st Y+, r22          ; how many times the flag was busy
            done: rjmp done

            first: out 0x0A, r17      ; one write on the 8-bit bus, and 100 us
                  ldi r16, 0xF0
                  out 0x0A, r16
                  out 0x0B, r17
                  sbi 0x05, 2
                  nop
                  cbi 0x05, 2
                  ldi r24, 0x90
                  ldi r25, 0x01
            delay: sbiw r24, 1
                  brne delay
                  ret

            command: rcall ready
                  rjmp send
            text: rcall ready
                  sbi 0x05, 0
            send: cbi 0x05, 1
                  ldi r16, 0xF0
                  out 0x0A, r16
                  mov r19, r18
                  andi r19, 0xF0
                  out 0x0B, r19
                  sbi 0x05, 2
                  nop
                  cbi 0x05, 2
                  mov r19, r18
                  swap r19
                  andi r19, 0xF0
                  out 0x0B, r19
                  sbi 0x05, 2
                  nop
                  cbi 0x05, 2
                  ret

            ready: cbi 0x05, 0
                  rcall read
                  inc r22
                  sbrc r20, 7
                  rjmp ready
                  dec r22
                  ret

            read: ldi r16, 0          ; the data pins as inputs, RW high
                  out 0x0A, r16
                  out 0x0B, r16
                  sbi 0x05, 1
                  sbi 0x05, 2
                  nop
                  nop
                  in r20, 0x09
                  cbi 0x05, 2
                  andi r20, 0xF0
                  sbi 0x05, 2
                  nop
                  nop
                  in r21, 0x09
                  cbi 0x05, 2
                  swap r21
                  andi r21, 0x0F
                  or r20, r21
                  ret
            """;
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "uno", Type = "arduino-uno-r3", X = 0, Y = 20 });
        project.Parts.Add(new PartInstance { Id = "lcd", Type = "lcd1602", X = 100, Y = 0 });
        foreach (var (from, to) in new[]
        {
            ("lcd.VDD", "uno.5V"), ("lcd.VSS", "uno.GND1"), ("lcd.RS", "uno.D8"), ("lcd.RW", "uno.D9"), ("lcd.E", "uno.D10"),
            ("lcd.D4", "uno.D4"), ("lcd.D5", "uno.D5"), ("lcd.D6", "uno.D6"), ("lcd.D7", "uno.D7"),
        })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library);
        var assembled = TestAssembler.Assemble(Program);
        Assert.Empty(assembled.Errors);
        simulation.Board!.LoadProgram(assembled.Bytes);
        simulation.PowerOn();
        simulation.RunMilliseconds(80);
        var lcd = simulation.Part<CharacterLcdState>("lcd").Lcd;
        Assert.Equal((byte)'O', lcd.CharacterAt(0, 0));
        Assert.Equal((byte)'K', lcd.CharacterAt(0, 1));
        byte[] read = simulation.Board!.Cpu.Data[0x200..0x205].ToArray();
        Assert.Equal([0x00, (byte)'O', (byte)'K', 0x02], read[..4]);
        Assert.NotEqual(0, read[4]);
    }

    [Fact(DisplayName = "HD44780: instructions take their time, what is sent meanwhile is lost, and reads give the busy flag, the address, and the data")]
    public void Hd44780Times()
    {
        double time = 0;
        var lcd = new Hd44780(16, 2, () => time);
        void Command(int value) => lcd.Write(false, false, value);
        int Read(bool rs)
        {
            int value = lcd.Read(rs);
            lcd.Write(rs, true, 0);
            return value;
        }
        Command(0x0C); // lost: the reset at power-on
        Assert.False(lcd.DisplayOn);
        Assert.Equal(0x80, Read(false));
        time += 10.1e-3;
        Assert.Equal(0x00, Read(false));
        foreach (int command in new[] { 0x38, 0x0C, 0x06, 0x80 | 0x45 })
        {
            Command(command);
            time += 38e-6;
        }
        lcd.Write(true, false, 'A');
        lcd.Write(true, false, 'B'); // lost
        time += 36e-6;
        Assert.Equal(0x80 | 0x46, Read(false));
        time += 2e-6;
        Assert.Equal(0x46, Read(false));
        Assert.Equal('A', Read(true)); // the byte last written, as no address was set
        time += 38e-6;
        Command(0x80 | 0x45);
        time += 38e-6;
        Assert.Equal('A', Read(true));
        time += 38e-6;
        Assert.Equal(' ', Read(true));
        time += 38e-6;
        Command(0x01);
        time += 1.5e-3;
        Assert.True(lcd.Busy);
        time += 0.03e-3;
        Assert.False(lcd.Busy);
        // CGRAM reads back all eight bits, on a 4-bit bus in halves.
        Command(0x40);
        time += 38e-6;
        lcd.Write(true, false, 0xF5);
        time += 38e-6;
        Command(0x40);
        time += 38e-6;
        Command(0x20);
        time += 38e-6;
        Assert.Equal(0xF0, Read(true));
        Assert.Equal(0x50, Read(true));
        time += 38e-6;
        Assert.Equal(0x00, Read(false));
        Assert.Equal(0x10, Read(false));
    }

    [Fact(DisplayName = "MPU-6050: INT_STATUS and INT follow the sample rate, as pulses and latched, active high and low")]
    public void Mpu6050Interrupt()
    {
        double time = 0;
        var mpu = new Mpu6050(() => time);
        void Set(int register, int value)
        {
            mpu.Connect(false);
            mpu.Write((byte)register);
            mpu.Write((byte)value);
            mpu.Stop();
        }
        byte Get(int register)
        {
            mpu.Connect(false);
            mpu.Write((byte)register);
            mpu.Connect(true);
            return mpu.Read(false);
        }
        Set(0x1A, 0x03); // the low-pass filter on: 1 kHz
        Set(0x19, 0x09); // divided by 10
        Set(0x38, 0x01);
        Assert.True(double.IsPositiveInfinity(mpu.NextChange)); // asleep
        Set(0x6B, 0x00);
        Assert.Equal(0.010, mpu.NextChange, 1e-9);
        Assert.Equal(0, Get(0x3A));
        mpu.Acceleration = (0.5, 0, 1);
        time = 0.0099;
        Assert.Equal(0, Get(0x3B));
        time = mpu.NextChange;
        mpu.Update();
        Assert.True(mpu.InterruptPinHigh);
        Assert.Equal(0.01005, mpu.NextChange, 1e-9);
        time = mpu.NextChange;
        mpu.Update();
        Assert.False(mpu.InterruptPinHigh);
        Assert.Equal(0x20, Get(0x3B)); // 0.5 g at ±2 g
        Assert.Equal(1, Get(0x3A));
        Assert.Equal(0, Get(0x3A));

        Set(0x37, 0xA0); // latched, active low
        Assert.True(mpu.InterruptPinHigh);
        time = 0.0201;
        mpu.Update();
        Assert.False(mpu.InterruptPinHigh);
        time = 0.025;
        mpu.Update();
        Assert.False(mpu.InterruptPinHigh);
        Assert.Equal(1, Get(0x3A));
        Assert.True(mpu.InterruptPinHigh);
        Set(0x37, 0xB0); // any read clears it
        time = 0.0301;
        mpu.Update();
        Assert.False(mpu.InterruptPinHigh);
        Get(0x3B);
        Assert.True(mpu.InterruptPinHigh);
    }

    [Fact(DisplayName = "I2C modules: the MPU-6050's INT pulses at each sample, to its 3.3 V")]
    public void Mpu6050InterruptPin()
    {
        var project = new Project();
        project.Parts.Add(new PartInstance { Id = "supply", Type = "dc-supply", X = 0, Y = 0, Params = new() { ["volts"] = Project.Value(5.0) } });
        project.Parts.Add(new PartInstance { Id = "m", Type = "mpu6050", X = 20, Y = 0 });
        project.Parts.Add(new PartInstance
        {
            Id = "meter", Type = "resistor", X = 40, Y = 0,
            Legs = new() { ["1"] = new(40, 0), ["2"] = new(50, 0) }, Params = new() { ["ohms"] = Project.Value(1e6) },
        });
        foreach (var (from, to) in new[] { ("supply.+", "m.VCC"), ("supply.-", "m.GND"), ("m.INT", "meter.1"), ("meter.2", "m.GND") })
        {
            project.Wires.Add(new Wire { From = from, To = to });
        }
        var simulation = new CircuitSimulation(project, Library);
        simulation.PowerOn();
        simulation.RunMilliseconds(1);
        var pin = simulation.NodeOf(new PinRef("m", "INT"));
        var mpu = (Mpu6050)simulation.Part<SensorControls>("m").Sensor;
        int rises = 0;
        bool high = false;
        pin.Changed += node =>
        {
            bool now = 2 < node.Volts;
            if (now && !high)
            {
                Assert.Equal(3.3, node.Volts, 0.01);
                ++rises;
            }
            high = now;
        };
        foreach (var (register, value) in new[] { (0x1A, 0x03), (0x19, 0x09), (0x38, 0x01), (0x6B, 0x00) })
        {
            mpu.Connect(false);
            mpu.Write((byte)register);
            mpu.Write((byte)value);
        }
        simulation.RunMilliseconds(105);
        Assert.Equal(10, rises);
        Assert.False(high);
    }

    [Fact(DisplayName = "HD44780: user characters, the display shift, and the font")]
    public void Hd44780Details()
    {
        var lcd = new Hd44780(16, 2);
        void Command(int value) => lcd.Write(false, false, value);
        Command(0x38); // 8-bit, two lines
        Command(0x0F); // display, cursor, and blink on
        Command(0x40); // CGRAM 0
        foreach (int row in new[] { 0x10, 0x08, 0x04, 0x02, 0x01, 0, 0, 0 })
        {
            lcd.Write(true, false, row);
        }
        Command(0x80);
        lcd.Write(true, false, 0x00);
        lcd.Write(true, false, 'A');
        Span<byte> glyph = stackalloc byte[8];
        lcd.Glyph(lcd.CharacterAt(0, 0), glyph);
        Assert.Equal([0x01, 0x02, 0x04, 0x08, 0x10, 0, 0, 0], glyph.ToArray()); // bit 0 the leftmost dot
        lcd.Glyph((byte)'A', glyph);
        Assert.Equal([0x0E, 0x11, 0x11, 0x11, 0x1F, 0x11, 0x11, 0x00], glyph.ToArray());
        Command(0x18); // shift the display left
        Assert.Equal((byte)'A', lcd.CharacterAt(0, 0));
        Assert.True(lcd.BlinkOn);
        Command(0x01);
        Assert.Equal((byte)' ', lcd.CharacterAt(0, 0));
        Assert.Equal(0, lcd.Shift);
    }
}
