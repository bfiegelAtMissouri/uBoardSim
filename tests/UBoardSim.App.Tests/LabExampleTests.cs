// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using Avalonia.Controls;
using UBoardSim.App.Drawing;
using UBoardSim.Circuit;
using UBoardSim.Circuit.Simulation;

namespace UBoardSim.App.Tests;

/// <summary>
/// The digital electronics lab examples in File > Examples: each opens with every leg in a hole, runs without a warning, and
/// does what its lab expects.
/// </summary>
public class LabExampleTests
{
    /// <summary>Opens an example, checks its legs and Messages, and starts it.</summary>
    private static RunState OpenAndRun(MainWindow window, string name)
    {
        var view = window.View;
        view.OpenExample(name);
        Gui.Settle();
        Assert.Equal($"{name}.ubsim - uBoardSim", window.Title);
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        view.Run();
        Assert.NotNull(view.Runner);
        var messages = view.FindControl<ListBox>("MessageList")!;
        Assert.Empty(messages.Items.OfType<string>());
        return view.Board.Run!;
    }

    /// <summary>A screenshot at a size that shows the breadboard's holes, fitted to the design.</summary>
    private static void Screenshot(MainWindow window, string name)
    {
        window.Width = 2400;
        window.Height = 1500;
        Gui.Settle();
        window.View.Board.FitToView();
        Gui.Screenshot(window, name);
    }

    private static bool High(RunState run, string part, string pin) => 2.0 < run.Volts(new PinRef(part, pin));

    /// <summary>Runs the design in <paramref name="step"/> ms steps for <paramref name="milliseconds"/> and counts
    /// the rising edges of a pin.</summary>
    private static int RisingEdges(RunState run, string part, string pin, double milliseconds, double step)
    {
        int edges = 0;
        bool last = High(run, part, pin);
        for (double t = 0; milliseconds > t; t += step)
        {
            run.Simulation.RunMilliseconds(step);
            bool now = High(run, part, pin);
            if (now && !last)
            {
                ++edges;
            }
            last = now;
        }
        return edges;
    }

    /// <summary>Runs the design in 1 ms steps until a pin rises, for up to 2 s.</summary>
    private static void WaitForRisingEdge(RunState run, string part, string pin)
    {
        bool last = High(run, part, pin);
        for (int t = 0; 2000 > t; ++t)
        {
            run.Simulation.RunMilliseconds(1);
            bool now = High(run, part, pin);
            if (now && !last)
            {
                return;
            }
            last = now;
        }
        Assert.Fail($"{part}.{pin} did not rise in 2 s.");
    }

    /// <summary>The four LEDs read as a binary number, the first the most significant.</summary>
    private static int Value(RunState run, params string[] leds) =>
        leds.Aggregate(0, (value, led) => 2 * value + (run.Led(led)!.IsOn ? 1 : 0));

    [Fact(DisplayName = "Lab example: Lab 1's 555 clock runs near 583 Hz, too fast to see its LED blink")]
    public void Lab1Clock() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab1-555-clock");
        run.Simulation.RunMilliseconds(20);
        // 1.44 / ((4.7 kΩ + 2 x 10 kΩ) x 0.1 µF) = 583 Hz: about 117 rising edges in 200 ms.
        int edges = RisingEdges(run, "u1", "OUT", 200, 0.02);
        Assert.InRange(edges / 0.2, 540, 630);
        Screenshot(window, "lab1-555-clock");
    });

    [Fact(DisplayName = "Lab example: Lab 2's slow clock runs near 1.9 Hz")]
    public void Lab2SlowClock() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab2-binary-counter");
        int edges = RisingEdges(run, "u1", "OUT", 4000, 1);
        // 1.44 / ((10 kΩ + 2 x 33 kΩ) x 10 µF) = 1.89 Hz, after the first, longer charge from 0 V.
        Assert.InRange(edges, 6, 8);
        Screenshot(window, "lab2-binary-counter");
    });

    [Fact(DisplayName = "Lab example: Lab 2's CD4029 counts up in binary on four LEDs, one count per clock")]
    public void Lab2BinaryCounter() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab2-binary-counter");
        string[] bits = ["led_q4", "led_q3", "led_q2", "led_q1"];
        // One count per rising clock edge, 15 wrapping to 0.
        WaitForRisingEdge(run, "u1", "OUT");
        run.Simulation.RunMilliseconds(50);
        int count = Value(run, bits);
        for (int tick = 0; 17 > tick; ++tick)
        {
            WaitForRisingEdge(run, "u1", "OUT");
            run.Simulation.RunMilliseconds(50);
            int next = Value(run, bits);
            Assert.True((count + 1) % 16 == next, $"{count} then {next}");
            count = next;
        }
    });

    private static bool Lit(RunState run, string led) => run.Led(led)!.IsOn;

    private static void Run(RunState run, double milliseconds) => run.Simulation.RunMilliseconds(milliseconds);

    /// <summary>Runs the design in 1 ms steps until a pin falls, for up to 2 s.</summary>
    private static void WaitForFallingEdge(RunState run, string part, string pin)
    {
        bool last = High(run, part, pin);
        for (int t = 0; 2000 > t; ++t)
        {
            Run(run, 1);
            bool now = High(run, part, pin);
            if (!now && last)
            {
                return;
            }
            last = now;
        }
        Assert.Fail($"{part}.{pin} did not fall in 2 s.");
    }

    [Fact(DisplayName = "Lab example: Lab 3's priority encoder gives the truth table, and the NAND-only A0 agrees")]
    public void Lab3PriorityEncoder() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab3-priority-encoder");
        var switches = run.Controls("sw1")!;
        for (int code = 0; 16 > code; ++code)
        {
            // Switches 1 to 4 are D3 to D0.
            for (int bit = 0; 4 > bit; ++bit)
            {
                switches.Set(bit, 0 != (code & 8 >> bit) ? 1 : 0);
            }
            Run(run, 5);
            bool d3 = 0 != (code & 8), d2 = 0 != (code & 4), d1 = 0 != (code & 2);
            bool a1 = d3 || d2, a0 = d3 || !d2 && d1;
            Assert.Equal(0 != code, Lit(run, "led_v"));
            Assert.Equal(a1, Lit(run, "led_a1"));
            Assert.Equal(a0, Lit(run, "led_a0"));
            Assert.Equal(a0, Lit(run, "led_a0_nand"));
            if (6 == code)
            {
                Screenshot(window, "lab3-priority-encoder");
            }
        }
    });

    [Fact(DisplayName = "Lab example: Lab 4's gated D latch follows D only while enabled, and the JK flip-flop toggles, holds, presets, and clears")]
    public void Lab4LatchesAndFlipFlop() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab4-latches-and-flip-flop");
        var d = run.Controls("sw_d")!;
        // Transparent while the enable (the clock) is HIGH: D reaches Q at once.
        WaitForRisingEdge(run, "u1", "OUT");
        Run(run, 20);
        d.Set(0, 1);
        Run(run, 5);
        Assert.True(Lit(run, "led_q"));
        Assert.False(Lit(run, "led_qn"));
        d.Set(0, 0);
        Run(run, 5);
        Assert.False(Lit(run, "led_q"));
        Assert.True(Lit(run, "led_qn"));
        // Holding while the enable is LOW: a change of D waits for the next rising edge.
        WaitForFallingEdge(run, "u1", "OUT");
        Run(run, 20);
        d.Set(0, 1);
        Run(run, 50);
        Assert.False(Lit(run, "led_q"));
        WaitForRisingEdge(run, "u1", "OUT");
        Run(run, 5);
        Assert.True(Lit(run, "led_q"));

        // Toggle mode: Q changes at each falling clock edge only, so it runs at half the clock's frequency.
        for (int edge = 0; 4 > edge; ++edge)
        {
            WaitForFallingEdge(run, "u1", "OUT");
            Run(run, 5);
            bool q = Lit(run, "led_ff");
            WaitForRisingEdge(run, "u1", "OUT");
            Run(run, 5);
            Assert.Equal(q, Lit(run, "led_ff"));
            WaitForFallingEdge(run, "u1", "OUT");
            Run(run, 5);
            Assert.NotEqual(q, Lit(run, "led_ff"));
        }
        // J and K tapped LOW: hold.
        run.Pushbutton("sw_j")!.Press();
        run.Pushbutton("sw_k")!.Press();
        bool held = Lit(run, "led_ff");
        for (int edge = 0; 3 > edge; ++edge)
        {
            WaitForFallingEdge(run, "u1", "OUT");
            Run(run, 5);
            Assert.Equal(held, Lit(run, "led_ff"));
        }
        // PRE and CLR force Q at once, whatever the clock.
        run.Pushbutton("sw_pre")!.Press();
        Run(run, 2);
        Assert.True(Lit(run, "led_ff"));
        run.Pushbutton("sw_pre")!.Release();
        run.Pushbutton("sw_clr")!.Press();
        Run(run, 2);
        Assert.False(Lit(run, "led_ff"));
        Screenshot(window, "lab4-latches-and-flip-flop");
    });

    [Fact(DisplayName = "Lab example: Lab 5's 74LS90 counts 0 to 9 in BCD and the 74LS47 shows it on the common-anode digit")]
    public void Lab5DecadeCounterDisplay() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab5-decade-counter-display");
        string[] bits = ["led_qd", "led_qc", "led_qb", "led_qa"];
        var seen = new List<int>();
        for (int edge = 0; 12 > edge; ++edge)
        {
            WaitForFallingEdge(run, "u1", "OUT");
            Run(run, 20);
            int count = Value(run, bits);
            Assert.InRange(count, 0, 9);
            Assert.Equal((char)('0' + count), run.Digit("ds1")!.Digit);
            if (0 < seen.Count)
            {
                Assert.Equal((seen[^1] + 1) % 10, count);
            }
            seen.Add(count);
        }
        Assert.Equal(10, seen.Distinct().Count());
        // The decimal points are held off.
        Assert.Equal(0, run.Digit("ds1")!.LitSegments & 0x180);
        // The screenshot comes last: the window's runner may advance the design while it settles.
        Screenshot(window, "lab5-decade-counter-display");
    });

    [Fact(DisplayName = "Lab example: Lab 6's shift register opens and its clock runs near 1.9 Hz")]
    public void Lab6Opens() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab6-shift-register");
        Assert.InRange(RisingEdges(run, "u1", "OUT", 4000, 1), 6, 8);
        Screenshot(window, "lab6-shift-register");
    });

    [Fact(DisplayName = "Lab example: Lab 6's cascaded CD4015 walks one bit across eight LEDs, one stage per clock")]
    public void Lab6ShiftRegister() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab6-shift-register");
        string[] stages = ["led_q1a", "led_q2a", "led_q3a", "led_q4a", "led_q1b", "led_q2b", "led_q3b", "led_q4b"];
        // Shift zeros through, then hold DATA across one rising edge.
        for (int edge = 0; 9 > edge; ++edge)
        {
            WaitForRisingEdge(run, "u1", "OUT");
        }
        Run(run, 20);
        Assert.DoesNotContain(stages, stage => Lit(run, stage));
        run.Pushbutton("sw_data")!.Press();
        WaitForRisingEdge(run, "u1", "OUT");
        Run(run, 100);
        run.Pushbutton("sw_data")!.Release();
        for (int stage = 0; 8 > stage; ++stage)
        {
            if (0 < stage)
            {
                WaitForRisingEdge(run, "u1", "OUT");
                Run(run, 20);
            }
            Assert.Equal(stages.Select((name, k) => k == stage), stages.Select(name => Lit(run, name)));
        }
        WaitForRisingEdge(run, "u1", "OUT");
        Run(run, 20);
        Assert.DoesNotContain(stages, stage => Lit(run, stage));
    });

    [Fact(DisplayName = "Lab example: Lab 7's one-shot gives one count per press, bouncing or not, and the counter runs 0 to 6")]
    public void Lab7StepCounterMod7() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab7-step-counter-mod7");
        string[] bits = ["led_qd", "led_qc", "led_qb", "led_qa"];
        var reset = run.Pushbutton("sw_reset")!;
        var step = run.Pushbutton("sw_step")!;
        reset.Press();
        Run(run, 20);
        reset.Release();
        Run(run, 20);
        Assert.Equal(0, Value(run, bits));
        int expected = 0;
        for (int press = 0; 15 > press; ++press)
        {
            // A press that bounces: three closures a few milliseconds apart, all inside the one 0.33 s pulse.
            for (int bounce = 0; 3 > bounce; ++bounce)
            {
                step.Press();
                Run(run, 2);
                step.Release();
                Run(run, 2);
            }
            step.Press();
            Run(run, 100);
            step.Release();
            Run(run, 400);
            expected = (expected + 1) % 7;
            Assert.Equal(expected, Value(run, bits));
            if (4 == expected)
            {
                Screenshot(window, "lab7-step-counter-mod7");
            }
        }
    });

    [Fact(DisplayName = "Lab example: Lab 7's two cascaded 74LS90s count the 555 clock from 0 past 10 after RESET")]
    public void Lab7CounterTo99() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab7-counter-0-to-99");
        string[] tens = ["led_tens_qd", "led_tens_qc", "led_tens_qb", "led_tens_qa"];
        string[] ones = ["led_ones_qd", "led_ones_qc", "led_ones_qb", "led_ones_qa"];
        var reset = run.Pushbutton("sw_reset")!;
        reset.Press();
        Run(run, 50);
        Assert.Equal(0, 10 * Value(run, tens) + Value(run, ones));
        WaitForRisingEdge(run, "u1", "OUT");
        reset.Release();
        for (int count = 1; 13 >= count; ++count)
        {
            WaitForFallingEdge(run, "u1", "OUT");
            Run(run, 20);
            Assert.Equal(count, 10 * Value(run, tens) + Value(run, ones));
        }
        Screenshot(window, "lab7-counter-0-to-99");
    });

    [Fact(DisplayName = "Lab example: Lab 8's 3-state buffer takes and lets go of the bus, and the 74LS173 loads it only with LOAD held")]
    public void Lab8BusRegister() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab8-bus-register");
        string[] leds = ["led_4q", "led_3q", "led_2q", "led_1q"];
        int Bus() => (High(run, "u2", "4Y") ? 8 : 0) + (High(run, "u2", "3Y") ? 4 : 0) +
            (High(run, "u2", "2Y") ? 2 : 0) + (High(run, "u2", "1Y") ? 1 : 0);
        void Clock()
        {
            run.Pushbutton("sw_clk")!.Press();
            Run(run, 20);
            run.Pushbutton("sw_clk")!.Release();
            Run(run, 20);
        }
        // Jumpers across D1 and D0: the buffer's inputs are 0011. Undriven, the bus reads its resistors, 1100.
        run.Pushbutton("sw_d1")!.Press();
        run.Pushbutton("sw_d0")!.Press();
        Run(run, 20);
        Assert.Equal(0b1100, Bus());
        run.Pushbutton("sw_en")!.Press();
        Run(run, 20);
        Assert.Equal(0b0011, Bus());
        run.Pushbutton("sw_en")!.Release();
        Run(run, 20);
        Assert.Equal(0b1100, Bus());
        // Part B: the buffer drives the bus throughout; LOAD held loads at each CLK press.
        run.Pushbutton("sw_en")!.Press();
        run.Pushbutton("sw_load")!.Press();
        Clock();
        Assert.Equal(0b0011, Value(run, leds));
        run.Pushbutton("sw_d0")!.Release();
        Clock();
        Assert.Equal(0b0010, Value(run, leds));
        run.Pushbutton("sw_d2")!.Press();
        Clock();
        Assert.Equal(0b0110, Value(run, leds));
        Screenshot(window, "lab8-bus-register");
        // LOAD released: the register holds 0110 though the bus carries 0111.
        run.Pushbutton("sw_load")!.Release();
        run.Pushbutton("sw_d0")!.Press();
        Clock();
        Assert.Equal(0b0111, Bus());
        Assert.Equal(0b0110, Value(run, leds));
    });

    [Fact(DisplayName = "Lab example: Lab 8's H-bridge turns the motor one way with PB1, the other with PB2, and brakes it with neither or both")]
    public void Lab8HBridgeMotor() => Gui.Run(window =>
    {
        var run = OpenAndRun(window, "lab8-h-bridge");
        var motor = run.Part<MotorState>("m1")!;
        double Across() => run.Volts(new PinRef("m1", "-")) - run.Volts(new PinRef("m1", "+"));
        Run(run, 50);
        Assert.Equal(0, motor.Rpm);
        Assert.Equal(0, Across(), 0.01);
        // PB1: current from the right terminal to the left (− to +), through Q3 and Q2: the right terminal reads
        // positive, a few tenths of a volt short of 5 V, and the motor turns counterclockwise.
        run.Pushbutton("pb1")!.Press();
        double peak = 0;
        for (int i = 0; 30 > i; ++i)
        {
            Run(run, 0.1);
            peak = Math.Min(peak, motor.Milliamps);
        }
        Assert.InRange(peak, -650, -450); // starting: near the stall current, about 4.6 V over 7.7 Ω
        Run(run, 400);
        Assert.InRange(Across(), 4.2, 4.9);
        Assert.InRange(motor.Rpm, -6000, -4500);
        Assert.InRange(motor.Milliamps, -30, -15);
        Screenshot(window, "lab8-h-bridge");
        // Released, both terminals sit at +5 V through Q1 and Q3: the motor brakes, faster than it would coast.
        run.Pushbutton("pb1")!.Release();
        Run(run, 10);
        Assert.Equal(0, Across(), 0.2); // the braking current's drop in the transistors
        Run(run, 300);
        Assert.Equal(0, motor.Rpm);
        Assert.Equal(0, Across(), 0.01);
        // PB2: the other way, the same size.
        run.Pushbutton("pb2")!.Press();
        Run(run, 400);
        Assert.InRange(Across(), -4.9, -4.2);
        Assert.InRange(motor.Rpm, 4500, 6000);
        // Both: both terminals at 0 V through Q2 and Q4, and it brakes again.
        run.Pushbutton("pb1")!.Press();
        Run(run, 10);
        Assert.Equal(0, Across(), 0.2); // the braking current's drop in the transistors
        Run(run, 300);
        Assert.Equal(0, motor.Rpm);
        Assert.Equal(0, Across(), 0.01);
    });

    [Fact(DisplayName = "Feather example: its cables join all six boards, its program and libraries go to a folder of their own and are not overwritten, and a socket takes one cable, to a socket")]
    public void FeatherSensors() => Gui.Run(window =>
    {
        var view = window.View;
        view.OpenExample("feather-i2c-sensors");
        Gui.Settle();
        var nets = view.Board.Nets!;
        foreach (string board in new[] { "weather", "motion", "distance", "air", "light", "motor" })
        {
            foreach (var (own, feather) in new[] { ("GND", "GND"), ("VIN", CableSocket.SwitchedSupply), ("SDA", "SDA"), ("SCL", "SCL") })
            {
                Assert.True(nets.Connected(new PinRef(board, own), new PinRef("feather", feather)), $"{board}.{own}");
            }
        }
        string code = view.Board.Project.Parts.Single(part => "feather" == part.Id).Program!;
        Assert.StartsWith(MainView.ExamplesFolder.Replace('\\', '/'), code);
        Assert.Contains("adafruit_bme280", File.ReadAllText(code));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(code)!, "lib", "adafruit_lsm6ds", "lsm6dsox.py")));
        Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(code)!, "lib", "adafruit_bus_device", "i2c_device.py")));
        Screenshot(window, "example-feather-i2c-sensors");
        File.WriteAllText(code, "print('mine')");
        view.OpenExample("feather-i2c-sensors");
        Assert.Equal("print('mine')", File.ReadAllText(code));
        Directory.Delete(MainView.ExamplesFolder, true);
    });

    [Theory(DisplayName = "Feather's sound and camera examples: every leg is in a hole, and the program goes to a folder of its own, without libraries")]
    [InlineData("feather-sound", "audiobusio")]
    [InlineData("feather-camera", "espcamera")]
    public void FeatherMedia(string name, string module) => Gui.Run(window =>
    {
        var view = window.View;
        view.OpenExample(name);
        Gui.Settle();
        Assert.Empty(view.Board.Nets!.UnconnectedLegs);
        string code = view.Board.Project.Parts.Single(part => "feather" == part.Id).Program!;
        Assert.Contains(module, File.ReadAllText(code));
        Assert.DoesNotContain(view.FindControl<ListBox>("MessageList")!.Items.OfType<string>(), message => message.Contains("libraries"));
        Screenshot(window, "example-" + name);
        Directory.Delete(MainView.ExamplesFolder, true);
    });

    [Fact(DisplayName = "Feather example: it runs in the window, and the sensors' readings reach the Serial Monitor and the board's screen")]
    public void FeatherSensorsRun()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-example").FullName;
        try
        {
            var layout = UBoardSim.Circuit.Boards.EspParts.FeatherLayout(UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft)!;
            File.Copy(romPath!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
            File.Copy(imagePath!, Path.Combine(folder, CircuitSimulation.CircuitPythonFor(layout).Name));
            Gui.Run(window =>
            {
                var view = window.View;
                view.Firmware = new(folder);
                view.OpenExample("feather-i2c-sensors");
                view.Board.FitToView();
                Gui.Settle();
                view.Run();
                Assert.NotNull(view.Runner);
                for (int i = 0; 200 > i && 3 > view.SerialText.Split("hPa").Length; ++i)
                {
                    view.Runner!.Advance(100);
                    Gui.Settle();
                }
                Assert.Contains("hPa", view.SerialText);
                Gui.Screenshot(window, "feather-example-running");
                view.Stop();
                Directory.Delete(MainView.ExamplesFolder, true);
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Theory(DisplayName = "Feather's sound and camera examples: they run in the window, with a tone and the drawn scene in place of the computer's microphone and camera")]
    [InlineData("feather-sound", "mic", "tone", "Loudness: ")]
    [InlineData("feather-camera", "camera", "scene", "pictures a second")]
    public void FeatherMediaRun(string name, string id, string source, string says)
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-example").FullName;
        try
        {
            var layout = UBoardSim.Circuit.Boards.EspParts.FeatherLayout(UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft)!;
            File.Copy(romPath!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
            File.Copy(imagePath!, Path.Combine(folder, CircuitSimulation.CircuitPythonFor(layout).Name));
            Gui.Run(window =>
            {
                var view = window.View;
                view.Firmware = new(folder);
                view.OpenExample(name);
                var part = view.Board.Project.Parts.Single(one => id == one.Id);
                part.Params ??= [];
                part.Params["source"] = Project.Value(source);
                view.Board.FitToView();
                Gui.Settle();
                view.Run();
                Assert.NotNull(view.Runner);
                for (int i = 0; 200 > i && !view.SerialText.Contains(says); ++i)
                {
                    view.Runner!.Advance(100);
                    Gui.Settle();
                }
                Assert.Contains(says, view.SerialText);
                Screenshot(window, name + "-running");
                view.Stop();
                Directory.Delete(MainView.ExamplesFolder, true);
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "Feather: the files a CircuitPython program writes on its drive are in its folder once the design stops, and other files there stay as they are")]
    public void FilesBack()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        byte[] rom = File.ReadAllBytes(romPath!), image = File.ReadAllBytes(imagePath!);
        string folder = Directory.CreateTempSubdirectory("uboardsim-log").FullName, code = Path.Combine(folder, "code.py");
        try
        {
            File.WriteAllText(Path.Combine(folder, "boot.py"), "import storage\nstorage.remount('/', readonly=False)\n");
            File.WriteAllText(code, """
                import os, time
                with open("/log.csv", "a") as log:
                    log.write("21.5\n")
                os.mkdir("/runs")
                with open("/runs/" + "a.txt", "w") as run:
                    run.write("in a folder")
                with open("/" + "essay" + ".txt", "w") as essay:
                    essay.write("not this one")
                time.sleep(1.5)
                print("written")
                """);
            File.WriteAllText(Path.Combine(folder, "essay.txt"), "the student's own");
            var told = new List<string>();
            void Run()
            {
                var project = new Project();
                project.Parts.Add(new PartInstance { Id = "feather", Type = UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, X = 0, Y = 0, Program = code });
                var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                    espFirmware: file => UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom == file ? rom : image);
                var said = new System.Text.StringBuilder();
                simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
                var watch = new ProgramWatch(simulation, new Dictionary<string, string> { ["feather"] = code }, told.Add);
                simulation.PowerOn();
                for (int t = 0; 200 > t && !said.ToString().Contains("written") && !said.ToString().Contains("Error"); ++t) simulation.RunMilliseconds(50);
                Assert.True(said.ToString().Contains("written"), said.ToString());

                // The computer may not write to a drive that the program may.
                File.AppendAllText(code, "#\n");
                File.SetLastWriteTimeUtc(code, DateTime.UtcNow.AddSeconds(20 + told.Count));
                for (int t = 0; 100 > t && !told.Any(text => text.Contains("did not reach")); ++t)
                {
                    simulation.RunMilliseconds(50);
                    watch.Look();
                }
                Assert.Contains(told, text => text.Contains("the change to code.py did not reach the board"));
                told.Clear();
                watch.BringBack();
            }
            Run();
            Assert.Equal("21.5\n", File.ReadAllText(Path.Combine(folder, "log.csv")));
            Assert.Equal("in a folder", File.ReadAllText(Path.Combine(folder, "runs", "a.txt")));
            Assert.Equal("the student's own", File.ReadAllText(Path.Combine(folder, "essay.txt")));
            Assert.Equal(["boot.py", "code.py", "essay.txt", "log.csv"], Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Contains(told, text => text.Contains("log.csv") && text.Contains("now in"));
            Assert.Contains(told, text => text.Contains("essay.txt") && text.Contains("left as it is"));

            // The next run goes on with the log.
            Directory.Delete(Path.Combine(folder, "runs"), true);
            Run();
            Assert.Equal("21.5\n21.5\n", File.ReadAllText(Path.Combine(folder, "log.csv")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "microSD card: a file put on it reaches a Feather's CircuitPython program, whose own file stays on the card and can be copied to the computer")]
    public void CardOnFeather()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        string folder = Directory.CreateTempSubdirectory("uboardsim-card").FullName;
        try
        {
            var layout = UBoardSim.Circuit.Boards.EspParts.FeatherLayout(UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft)!;
            File.Copy(romPath!, Path.Combine(folder, UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom.Name));
            File.Copy(imagePath!, Path.Combine(folder, CircuitSimulation.CircuitPythonFor(layout).Name));
            string code = Path.Combine(folder, "code.py");
            File.WriteAllText(code, """
                import board, sdcardio, storage, time
                card = sdcardio.SDCard(board.SPI(), board.D10)
                storage.mount(storage.VfsFat(card), "/sd")
                with open("/sd/name.txt") as file:
                    name = file.read()
                with open("/sd/log.csv", "a") as log:
                    log.write(name + "\n")
                with open("/sd/log.csv") as log:
                    lines = len(log.readlines())
                storage.umount("/sd")
                while True:
                    print("logged", lines)
                    time.sleep(0.5)
                """);
            Gui.Run(window =>
            {
                var view = window.View;
                view.Firmware = new(folder);
                var project = new Project();
                project.Parts.Add(new PartInstance { Id = "feather", Type = UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, X = 0, Y = 0 });
                var card = new PartInstance { Id = "sd", Type = "microsd", X = 40, Y = 0 };
                project.Parts.Add(card);
                foreach (var (from, to) in new[] { ("3V", "VCC"), ("GND", "GND"), ("SCK", "SCK"), ("MOSI", "DI"), ("MISO", "DO"), ("D10", "CS") })
                    project.Wires.Add(new Wire { From = "feather." + from, To = "sd." + to });
                view.Show(project, "card.ubsim", null);
                Assert.True(view.SetEspProgram(project.Part("feather"), "code.py", code));
                view.AddToCard(card, "name.txt", "bench 4"u8.ToArray());
                for (int run = 1; 2 >= run; ++run)
                {
                    view.Run();
                    Assert.NotNull(view.Runner);
                    for (int i = 0; 100 > i && !view.SerialText.Contains($"logged {run}") && !view.SerialText.Contains("Error"); ++i)
                    {
                        view.Runner!.Advance(100);
                        Gui.Settle();
                    }
                    Assert.Contains($"logged {run}", view.SerialText);
                    view.Stop();
                }
                Assert.Equal(["name.txt", "log.csv"], view.CardFiles(card));
                string copy = view.CopyCard(card, folder);
                Assert.Equal("bench 4\nbench 4\n", File.ReadAllText(Path.Combine(copy, "log.csv")));
                Assert.NotEqual(copy, view.CopyCard(card, folder));
                view.EraseMemories();
                Assert.Empty(view.CardFiles(card));
            });
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact(DisplayName = "Feather: saving code.py while the design runs has CircuitPython start it anew, once for each change, as does saving a module it imports or one in lib, or deleting one")]
    public void ReloadOnSave()
    {
        string? romPath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_ROM_ELF"), imagePath = Environment.GetEnvironmentVariable("UBOARDSIM_ESP32S3_CIRCUITPYTHON");
        Assert.SkipUnless(File.Exists(romPath) && File.Exists(imagePath), "UBOARDSIM_ESP32S3_ROM_ELF and UBOARDSIM_ESP32S3_CIRCUITPYTHON do not name the mask ROM and CircuitPython.");
        byte[] rom = File.ReadAllBytes(romPath!), image = File.ReadAllBytes(imagePath!);
        string code = Path.Combine(Directory.CreateTempSubdirectory("uboardsim-save").FullName, "code.py");
        try
        {
            File.WriteAllText(code, "import time\nwhile True:\n    print('first')\n    time.sleep(0.2)\n");
            var project = new Project();
            project.Parts.Add(new PartInstance { Id = "feather", Type = UBoardSim.Circuit.Boards.EspParts.FeatherS3Tft, X = 0, Y = 0, Program = code });
            var simulation = new CircuitSimulation(project, PartLibrary.Builtin(),
                espFirmware: file => UBoardSim.Esp32.Firmware.FirmwareStore.Esp32S3Rom == file ? rom : image);
            var said = new System.Text.StringBuilder();
            simulation.Feathers["feather"].SerialReceived += text => said.Append(text);
            var told = new List<string>();
            var watch = new ProgramWatch(simulation, new Dictionary<string, string> { ["feather"] = code }, told.Add);
            void Until(string text)
            {
                for (int t = 0; 160 > t && !said.ToString().Contains(text); ++t)
                {
                    simulation.RunMilliseconds(50);
                    watch.Look();
                }
                Assert.True(said.ToString().Contains(text), $"no \"{text}\"; told: {string.Join(" | ", told)}; said: {said.ToString()[Math.Max(0, said.Length - 400)..]}");
            }
            simulation.PowerOn();
            Until("first");
            File.WriteAllText(code, "import time\nwhile True:\n    print('second')\n    time.sleep(0.2)\n");
            File.SetLastWriteTimeUtc(code, DateTime.UtcNow.AddSeconds(2)); // a later save, whatever the file system's resolution
            Until("second");
            Assert.Contains("code.py was saved, so CircuitPython runs", Assert.Single(told));

            // A module beside the program that it comes to import, one of lib, and an unrelated file.
            string folder = Path.GetDirectoryName(code)!, module = Path.Combine(folder, "helper.py"), library = Path.Combine(folder, "lib", "word.py");
            int saves = 2;
            void Save(string path, string text)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, text);
                File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2 * ++saves));
            }
            Save(library, "WORD = 'third'\n");
            Save(module, "import word\ndef say():\n    print(word.WORD)\n");
            Save(Path.Combine(folder, "unrelated.py"), "print('unrelated')\n");
            Save(code, "import time, helper\nwhile True:\n    helper.say()\n    time.sleep(0.2)\n");
            Until("third");
            Save(library, "WORD = 'fourth'\n");
            Until("fourth");
            Save(module, "def say():\n    print('fifth')\n");
            Until("fifth");
            Assert.Contains("helper.py was saved", told[^1]);
            File.Delete(module);
            Until("no module named 'helper'");
            Assert.Contains("helper.py was deleted", told[^1]);
            string? unrelated = "not asked";
            ((UBoardSim.Esp32.Boards.CircuitPythonFeather)simulation.Feathers["feather"]).ReadFile("unrelated.py", text => unrelated = text);
            for (int t = 0; 100 > t && "not asked" == unrelated; ++t) simulation.RunMilliseconds(20);
            Assert.Null(unrelated);

            // A data file that the program names.
            Save(Path.Combine(folder, "data", "note.txt"), "sixth");
            Save(code, "import time\nwhile True:\n    with open('/data/note.txt') as note: print(note.read())\n    time.sleep(0.2)\n");
            Until("sixth");
            Save(Path.Combine(folder, "data", "note.txt"), "seventh");
            Until("seventh");
            Assert.Contains("data/note.txt was saved", told[^1]);
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(code)!, true);
        }
    }
}
