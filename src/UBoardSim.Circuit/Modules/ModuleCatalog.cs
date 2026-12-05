// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Modules;

/// <summary>How a part's setting is changed: a switch that stays, a button held down, or a value on a scale.</summary>
public enum ControlKind { Toggle, Momentary, Slider }

/// <summary>
/// A setting of a part that the user changes, stored in the part's parameters under <see cref="Param"/> (except a
/// momentary button's, which is never stored): a switch's position (0 or 1), a sensor's reading, a joystick's axis.
/// A slider runs from <see cref="Minimum"/> to <see cref="Maximum"/>, evenly or, with <see cref="Logarithmic"/>, by
/// ratio.
/// </summary>
public sealed record ControlSpec(string Param, string Label, ControlKind Kind, double Default)
{
    public double Minimum { get; init; }

    public double Maximum { get; init; } = 1;

    public bool Logarithmic { get; init; }

    /// <summary>The unit shown after the value ("lux", "°C"); empty for none.</summary>
    public string Unit { get; init; } = "";

    /// <summary>How many digits after the point the value shows.</summary>
    public int Decimals { get; init; }
}

/// <summary>A module part: its definition (pins), its default settings, its controls, and a note on its use.</summary>
public sealed record ModuleSpec(PartDefinition Definition, IReadOnlyList<ControlSpec> Controls, string Note)
{
    /// <summary>Settings that are not controls (a resistance, a color, a delay), with their defaults.</summary>
    public IReadOnlyDictionary<string, object> Settings { get; init; } = new Dictionary<string, object>();
}

/// <summary>
/// The modules and simple parts after Wokwi's parts list: switches, sensors with an analog or switched output,
/// LEDs, a buzzer, relays, a clock generator, a text label, and logic parts that need no supply pins. Each sits on
/// the breadboard by a row of header pins (0.1 in apart) or as a DIP. Their behavior is in
/// <c>CircuitSimulation.Modules.cs</c>.
/// </summary>
public static class ModuleCatalog
{
    private static List<ModuleSpec>? all;

    public static IReadOnlyList<ModuleSpec> All => all ??= Build();

    public static ModuleSpec? Find(string type) => All.FirstOrDefault(spec => spec.Definition.Type == type);

    public static bool IsModule(string type) => null != Find(type);

    private static PartDefinition Row(string type, string title, string category, params string[] pins)
    {
        var header = PartLibrary.Header(type, title, pins);
        return new PartDefinition { Type = type, Title = title, Pins = header.Pins, Category = category };
    }

    private static PartDefinition DipPart(string type, string title, string category, int width, string?[] pins,
        string? marking = null)
    {
        var dip = PartLibrary.Dip(type, title, width, pins, category, marking);
        return new PartDefinition { Type = type, Title = title, Pins = dip.Pins, Category = category, Marking = marking };
    }

    private const string Inputs = "Displays and input";
    private const string Sensors = "Sensors";
    private const string Outputs = "LEDs and sound";
    private const string Switching = "Relays";
    private const string Logic = "Logic";

    private static List<ModuleSpec> Build()
    {
        var specs = new List<ModuleSpec>
        {
            new(Row("slide-switch", "Slide switch (SPDT)", Inputs, "1", "2", "3"),
                [new ControlSpec("position", "Lever on the 3 side", ControlKind.Toggle, 0)],
                "Pin 2 is the common: the lever joins it to pin 1, or to pin 3. While running, click it to move the lever."),
            new(DipPart("dip-switch-8", "DIP switch, 8 positions", Inputs, 3,
                    ["1a", "2a", "3a", "4a", "5a", "6a", "7a", "8a", "8b", "7b", "6b", "5b", "4b", "3b", "2b", "1b"]),
                Enumerable.Range(1, 8).Select(i => new ControlSpec($"s{i}", $"Switch {i} on", ControlKind.Toggle, 0)).ToList(),
                "Switch n joins na and nb while on. It straddles the center gap. While running, click a switch to flip it."),
            new(Row("slide-potentiometer", "Slide potentiometer", Inputs, "VCC", "SIG", "GND"),
                [new ControlSpec("position", "Slider (from GND to VCC)", ControlKind.Slider, 0.5) { Decimals = 2 }],
                "A 10 kΩ track from VCC to GND; SIG is the slider.")
            {
                Settings = new Dictionary<string, object> { ["ohms"] = 10_000.0 },
            },
            new(Row("analog-joystick", "Analog joystick", Inputs, "VCC", "VERT", "HORZ", "SEL", "GND"),
                [
                    new ControlSpec("horz", "Horizontal (0 left, 1 right)", ControlKind.Slider, 0.5) { Decimals = 2 },
                    new ControlSpec("vert", "Vertical (0 down, 1 up)", ControlKind.Slider, 0.5) { Decimals = 2 },
                    new ControlSpec("", "Press the stick (SEL)", ControlKind.Momentary, 0),
                ],
                "Two 10 kΩ potentiometers from VCC to GND: HORZ and VERT read VCC/2 at rest. Pressing the stick joins SEL " +
                "to GND, so SEL needs a pull-up (INPUT_PULLUP)."),
            new(Row("photoresistor-sensor", "Photoresistor (LDR) sensor module", Sensors, "VCC", "GND", "DO", "AO"),
                [new ControlSpec("lux", "Illumination", ControlKind.Slider, 500)
                    { Minimum = 0.1, Maximum = 100_000, Logarithmic = true, Unit = "lux", Decimals = 1 }],
                "AO: a 10 kΩ resistor from VCC and the LDR to GND (50 kΩ at 10 lux, gamma 0.7), so AO falls as the " +
                "light rises. DO: the comparator's output, with a 10 kΩ pull-up, is low while AO is below the threshold " +
                "(brighter than it).")
            {
                Settings = new Dictionary<string, object> { ["threshold"] = 0.5 },
            },
            new(Row("ntc-temperature-sensor", "NTC temperature sensor module", Sensors, "GND", "VCC", "OUT"),
                [new ControlSpec("temperature", "Temperature", ControlKind.Slider, 24)
                    { Minimum = -40, Maximum = 125, Unit = "°C", Decimals = 1 }],
                "A 10 kΩ resistor from VCC to OUT and a 10 kΩ NTC thermistor (beta 3950) from OUT to GND: OUT falls as " +
                "the temperature rises."),
            new(Row("pir-motion-sensor", "PIR motion sensor (HC-SR501)", Sensors, "VCC", "OUT", "GND"),
                [new ControlSpec("", "Motion", ControlKind.Momentary, 0)],
                "Needs 4.5 to 20 V on VCC. OUT goes high (3.3 V) on motion and stays high until the delay has passed " +
                "since the last motion (retriggering). While running, click it, or hold Motion, to move in front of it.")
            {
                Settings = new Dictionary<string, object> { ["delay"] = 5.0 },
            },
            new(Row("gas-sensor", "Gas sensor module (MQ-2)", Sensors, "VCC", "GND", "AOUT", "DOUT"),
                [new ControlSpec("ppm", "Gas concentration (LPG)", ControlKind.Slider, 200)
                    { Minimum = 100, Maximum = 10_000, Logarithmic = true, Unit = "ppm" }],
                "AOUT: the sensor's resistance from VCC and a 10 kΩ load to GND, with the sensor at R0 = 10 kΩ and " +
                "Rs/R0 = 17.8 · ppm^−0.455 (a fit to the datasheet's LPG curve), so AOUT rises with the gas. DOUT, with " +
                "a 10 kΩ pull-up, is low while AOUT is above the threshold. The heater's warm-up is not simulated.")
            {
                Settings = new Dictionary<string, object> { ["threshold"] = 0.5 },
            },
            new(Row("rotary-encoder", "Rotary encoder module (KY-040)", Inputs, "CLK", "DT", "SW", "+", "GND"),
                [
                    new ControlSpec("", "Turn counterclockwise", ControlKind.Momentary, 0),
                    new ControlSpec("", "Turn clockwise", ControlKind.Momentary, 0),
                    new ControlSpec("", "Press the knob (SW)", ControlKind.Momentary, 0),
                ],
                "CLK and DT have 10 kΩ pull-ups to +, and each detent pulls them low and lets them go in turn, 2 ms " +
                "apart: clockwise, CLK falls first. SW joins GND while pressed and has no pull-up. While running, " +
                "click the left or right half of the knob to turn it one detent."),
            new(Row("rgb-led", "RGB LED", Outputs, "R", "COM", "G", "B"),
                [],
                "Three LEDs in one: red (2.0 V), green (3.2 V), and blue (3.2 V), each needing its own resistor. COM is " +
                "the common cathode, or with Common anode chosen, the common anode.")
            {
                Settings = new Dictionary<string, object> { ["common"] = "cathode" },
            },
            new(DipPart("led-bar-graph", "LED bar graph, 10 segments", Outputs, 3,
                    ["A1", "A2", "A3", "A4", "A5", "A6", "A7", "A8", "A9", "A10",
                        "C10", "C9", "C8", "C7", "C6", "C5", "C4", "C3", "C2", "C1"]),
                [],
                "Ten LEDs, An the anode and Cn the cathode of segment n, each needing its own resistor. It straddles " +
                "the center gap.")
            {
                Settings = new Dictionary<string, object> { ["color"] = "red" },
            },
            new(Row("buzzer", "Piezo buzzer", Outputs, "1", "2"),
                [],
                "Pin 2 is +. It sounds at the frequency of the square wave across it (tone()); the canvas shows the " +
                "frequency while it sounds. It draws about 0.5 mA at 5 V (10 kΩ)."),
            new(Row("relay-module", "Relay module, 5 V", Switching, "VCC", "GND", "IN", "NC", "COM", "NO"),
                [],
                "With VCC at 4 V or more, IN high (or low, with Active low chosen) energizes the relay: COM joins NO; " +
                "otherwise COM joins NC.")
            {
                Settings = new Dictionary<string, object> { ["trigger"] = "high" },
            },
            new(Row("relay-dpdt", "DPDT relay, 5 V coil (KS2E-M-DC5)", Switching,
                    "COIL1", "COIL2", "P1", "NC1", "NO1", "P2", "NC2", "NO2"),
                [],
                "The coil (178 Ω) pulls in at 3.75 V across it, either way round, and drops out below 0.5 V. Pulled in, " +
                "each pole Pn joins NOn; released, NCn. A microcontroller pin cannot drive the coil: use a transistor " +
                "and a flyback diode."),
            new(Row("clock-generator", "Clock generator", Inputs, "CLK", "GND"),
                [],
                "A square wave on CLK, 0 V to 5 V from GND, at the frequency set, starting high.")
            {
                Settings = new Dictionary<string, object> { ["frequency"] = 1.0 },
            },
            new(new PartDefinition { Type = "text", Title = "Text label", Category = "Basic parts", Pins = [] },
                [],
                "A note on the breadboard; it connects to nothing.")
            {
                Settings = new Dictionary<string, object> { ["text"] = "Text", ["size"] = 1.0 },
            },
            new(Row("gate-not", "NOT gate", Logic, "A", "OUT"), [], LogicNote),
            new(Row("gate-and", "AND gate", Logic, "A", "B", "OUT"), [], LogicNote),
            new(Row("gate-or", "OR gate", Logic, "A", "B", "OUT"), [], LogicNote),
            new(Row("gate-xor", "XOR gate", Logic, "A", "B", "OUT"), [], LogicNote),
            new(Row("gate-nand", "NAND gate", Logic, "A", "B", "OUT"), [], LogicNote),
            new(Row("mux-2", "2-to-1 multiplexer", Logic, "A", "B", "SEL", "OUT"), [],
                "OUT is A while SEL is low and B while it is high. " + LogicNote),
            new(Row("flip-flop-d", "D flip-flop", Logic, "D", "CLK", "Q", "NOTQ"), [],
                "Q takes D on CLK's rising edge; NOTQ is its complement. " + LogicNote),
            new(Row("flip-flop-dsr", "D flip-flop with set and reset", Logic, "D", "S", "R", "CLK", "Q", "NOTQ"), [],
                "Q takes D on CLK's rising edge; S high sets Q and R high resets it, at once (both high: Q and NOTQ " +
                "high). " + LogicNote),
        };
        return specs;
    }

    private const string LogicNote = "An ideal logic part with no supply pins: an input reads low at 1.5 V or less and " +
        "high at 3.5 V or more (an open input reads low), and an output is 0 V or 5 V.";
}
