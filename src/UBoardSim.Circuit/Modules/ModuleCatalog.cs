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

    /// <summary>An Adafruit I2C breakout with its header and a STEMMA QT socket at each side, so that boards chain.</summary>
    private static PartDefinition StemmaRow(string type, string title, string category, params string[] pins) =>
        StemmaRow(type, title, category, (-1, pins.Length, -3), pins);

    private static PartDefinition StemmaRow(string type, string title, string category, (int Left, int Right, int Row) sockets, string[] pins)
    {
        string[] conductors = ["GND", "VIN", "SDA", "SCL"];
        return new PartDefinition
        {
            Type = type, Title = title, Pins = PartLibrary.Header(type, title, pins).Pins, Category = category,
            Sockets = [new CableSocket(CableSocket.Stemma, sockets.Left, sockets.Row, conductors),
                new CableSocket(CableSocket.SecondStemma, sockets.Right, sockets.Row, conductors)],
        };
    }

    /// <summary>A part with + and - on a header, and a JST socket (or a battery's plug) joined to them.</summary>
    private static PartDefinition WithBatterySocket(string type, string title, int x, int y) => new()
    {
        Type = type, Title = title, Category = "Power", Pins = PartLibrary.Header(type, title, ["+", "-"]).Pins,
        Sockets = [new CableSocket(CableSocket.Battery, x, y, ["+", "-"])],
    };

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
    private const string Timing = "Timing and memory";
    private const string Motors = "Motors";
    private const string Communication = "Communication";

    /// <summary>The infrared remote's buttons and the NEC command each sends (address 0x00).</summary>
    public static readonly IReadOnlyList<(string Label, byte Command)> RemoteButtons =
    [
        ("POWER", 162), ("MENU", 226), ("TEST", 34), ("+", 2), ("BACK", 194), ("PREV", 224), ("PLAY", 168),
        ("NEXT", 144), ("0", 104), ("-", 152), ("C", 176), ("1", 48), ("2", 24), ("3", 122), ("4", 16), ("5", 56),
        ("6", 90), ("7", 66), ("8", 74), ("9", 82),
    ];

    /// <summary>The pull-ups an I2C module has on its SDA and SCL lines, to its supply.</summary>
    public const double I2cPullUpOhms = 10_000;

    private const string I2cNote = " It has 10 kΩ pull-ups from SDA and SCL to its supply, as most such modules do.";

    private static ControlSpec Axis(string param, string label, double defaultValue, double range, string unit,
        int decimals) => new(param, label, ControlKind.Slider, defaultValue)
        {
            Minimum = -range, Maximum = range, Unit = unit, Decimals = decimals,
        };

    /// <summary>A microphone's controls.</summary>
    private static ControlSpec[] Hearing =>
    [
        new(Simulation.Microphone.LoudnessParam, "Loudness of the source's loudest sound", ControlKind.Slider, 94) { Minimum = 40, Maximum = 120, Unit = "dB" },
        new(Simulation.Microphone.ToneParam, "Tone's frequency", ControlKind.Slider, 440) { Minimum = 50, Maximum = 10_000, Logarithmic = true, Unit = "Hz" },
    ];

    /// <summary>A new microphone hears what the computer's hears, once the user allows it.</summary>
    private static Dictionary<string, object> HearsComputer => new() { [Simulation.Microphone.SourceParam] = "computer" };

    /// <summary>The checkbox of a part that makes sound.</summary>
    private static ControlSpec Audible => new(Simulation.ISoundingPart.AudibleParam, "Play through this computer's speakers", ControlKind.Toggle, 1);

    /// <summary>The checkbox of a part with switches.</summary>
    private static ControlSpec Bounce => new(Simulation.SwitchContact.BounceParam, BounceLabel, ControlKind.Toggle, 0);

    /// <summary>What the checkbox says, on every part with switches.</summary>
    public const string BounceLabel = "Contacts bounce";

    /// <summary>The note on parts made only for surface mounting.</summary>
    private const string VirtualDipNote = "A virtual DIP: the real part is made only for surface mounting and does not fit a breadboard.";

    /// <summary>What an accelerometer and gyroscope of the LSM6DS family feels.</summary>
    private static ControlSpec[] MotionControls =>
    [
        Axis("ax", "Acceleration X", 0, 157, "m/s²", 2),
        Axis("ay", "Acceleration Y", 0, 157, "m/s²", 2),
        Axis("az", "Acceleration Z", 9.81, 157, "m/s²", 2),
        Axis("gx", "Rotation X", 0, 2000, "°/s", 0),
        Axis("gy", "Rotation Y", 0, 2000, "°/s", 0),
        Axis("gz", "Rotation Z", 0, 2000, "°/s", 0),
        Temperature(25),
        new ControlSpec("steps", "Steps", ControlKind.Slider, 0) { Minimum = 0, Maximum = 200, Unit = "/min", Decimals = 0 },
        new ControlSpec("", "Tap the board", ControlKind.Momentary, 0),
    ];

    private static ControlSpec Temperature(double defaultValue = 22) => new("temperature", "Temperature",
        ControlKind.Slider, defaultValue) { Minimum = -40, Maximum = 85, Unit = "°C", Decimals = 1 };

    private static ControlSpec Concentration(string param, string label, double defaultValue) =>
        new(param, label, ControlKind.Slider, defaultValue) { Minimum = 0, Maximum = 1000, Unit = "µg/m³", Decimals = 0 };

    private static ControlSpec Count(string param, string label, double defaultValue) =>
        new(param, label, ControlKind.Slider, defaultValue) { Minimum = 0, Maximum = 65_535, Unit = "per 0.1 L", Decimals = 0 };

    private static List<ModuleSpec> Build()
    {
        var specs = new List<ModuleSpec>
        {
            new(Row("slide-switch", "Slide switch (SPDT)", Inputs, "1", "2", "3"),
                [new ControlSpec("position", "Lever on the 3 side", ControlKind.Toggle, 0), Bounce],
                "Pin 2 is the common: the lever joins it to pin 1, or to pin 3. While running, click it to move the lever."),
            new(DipPart("dip-switch-8", "DIP switch, 8 positions", Inputs, 3,
                    ["1a", "2a", "3a", "4a", "5a", "6a", "7a", "8a", "8b", "7b", "6b", "5b", "4b", "3b", "2b", "1b"]),
                Enumerable.Range(1, 8).Select(i => new ControlSpec($"s{i}", $"Switch {i} on", ControlKind.Toggle, 0)).Append(Bounce).ToList(),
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
                    new ControlSpec("", "Press the stick (SEL)", ControlKind.Momentary, 0), Bounce,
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
                    new ControlSpec("", "Press the knob (SW)", ControlKind.Momentary, 0), Bounce,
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
                [Audible],
                "Pin 2 is +. It sounds at the frequency of the square wave across it (tone()); the canvas shows the " +
                "frequency while it sounds. It draws about 0.5 mA at 5 V (10 kΩ)."),
            new(Row("speaker", "Speaker, 8 Ω, 1 W", Outputs, "+", "-"),
                [Audible],
                "A small speaker. Drive it through an amplifier: 8 Ω is far too much of a load for a microcontroller's pin. This computer's " +
                "speakers play the voltage across it."),
            new(Row("pam8302", "Audio amplifier, analog input (PAM8302)", Outputs, "GND", "VIN", "SD", "A-", "A+", "SPK+", "SPK-"),
                [new ControlSpec("volume", "Volume trimmer", ControlKind.Slider, 0.5) { Decimals = 2 }],
                "Adafruit's PAM8302 amplifier. Give VIN 3.3 V or 5 V, wire the sound (a DAC, a PWM, or an audio output pin) to A+ and its ground " +
                "to A-, and the speaker to SPK+ and SPK-, neither of which may touch GND. With the trimmer full up it amplifies 16 times, so a " +
                "3.3 V signal needs it near the bottom. SD low turns the amplifier off; open, it is on."),
            new(Row("max98357", "Audio amplifier, I2S input (MAX98357A)", Outputs, "LRC", "BCLK", "DIN", "GAIN", "SD", "GND", "VIN", "SPK+", "SPK-"),
                [],
                "Adafruit's MAX98357A amplifier plays digital sound from a microcontroller's I2S pins: BCLK is the bit clock, LRC the word " +
                "select, and DIN the data. Give VIN 3.3 V or 5 V, and wire the speaker to SPK+ and SPK-, neither of which may touch GND. With " +
                "GAIN and SD open the gain is 9 dB and the left and right channels are mixed. GAIN to GND is louder (12 dB), to VIN softer (6 dB). SD " +
                "to GND turns it off."),
            new(Row("max4466", "Microphone, analog, gain by trimmer (MAX4466)", Sensors, "OUT", "GND", "VCC"),
                [.. Hearing, new ControlSpec("gain", "Gain trimmer (23 to 123 times)", ControlKind.Slider, 0.5) { Decimals = 2 }],
                "Adafruit's electret microphone with a MAX4466 amplifier. Give VCC 3.3 V, the quietest supply a board has, and wire OUT to an " +
                "analog input: it rests at half of VCC and moves up and down with the sound.") { Settings = HearsComputer },
            new(Row("max9814", "Microphone, analog, automatic gain (MAX9814)", Sensors, "GND", "VDD", "GAIN", "OUT", "AR"),
                Hearing,
                "Adafruit's electret microphone with a MAX9814 amplifier, which turns its gain down when it is loud. Give VDD 3.3 V and wire OUT " +
                "to an analog input: it rests at 1.23 V and swings 1.6 V at most. The gain is 60 dB with GAIN open, 50 dB with GAIN at GND, " +
                "and 40 dB with GAIN at VDD.") { Settings = HearsComputer },
            new(Row("sph0645", "Microphone, I2S output (SPH0645LM4H)", Sensors, "3V", "GND", "BCLK", "DOUT", "LRCL", "SEL"),
                Hearing,
                "Adafruit's I2S microphone. The microcontroller gives the clocks, BCLK (64 for each sample) and LRCL, and reads 18-bit samples from " +
                "DOUT. It is the left channel with SEL open or low and the right one with SEL high, so two can share the wires. With BCLK under " +
                "900 kHz (a sample rate under 14 kHz) it sleeps.") { Settings = HearsComputer },
            new(Row("mp34dt01", "Microphone, PDM output (MP34DT01-M)", Sensors, "3V", "GND", "SEL", "CLK", "DAT"),
                Hearing,
                "Adafruit's PDM microphone, for CircuitPython's audiobusio.PDMIn. The microcontroller gives CLK, 1 to 3.25 MHz, and reads a bit " +
                "from DAT for each clock: the share of ones is the sound pressure. SEL open or low is the left channel, high the right one.")
                { Settings = HearsComputer },
            new(DipPart("ov5640", "Camera, 5 megapixels (OV5640)", Sensors, 3,
                    ["3V", "SCL", "VS", "PC", "D9", "D7", "D5", "D3", "RT", "PD", "D2", "D4", "D6", "D8", "XC", "HS", "SDA", "GND"]),
                [],
                "Adafruit's OV5640 camera breakout, for an ESP32-S3's camera controller: CircuitPython's espcamera, and Arduino's esp_camera. " +
                "It needs 3.3 V, SCL and SDA, VS (VSYNC), HS (HREF), PC (PCLK), D2 to D9 (the driver's D0 to D7), and a clock of about 20 MHz " +
                "on XC, unless its jumper selects its own 24 MHz oscillator. RT low resets it, PD high turns it off. It straddles the center gap.")
            {
                Settings = new Dictionary<string, object> { [Simulation.CameraModule.SourceParam] = "computer", [Simulation.CameraModule.ClockParam] = "ext" },
            },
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
            new(new PartDefinition
                {
                    Type = Simulation.CircuitSimulation.Crystal, Title = "Quartz crystal (HC-49)", Category = Timing,
                    Pins = [new PinDefinition("1", 0, 0, PinContact.Leg), new PinDefinition("2", 2, 0, PinContact.Leg)],
                },
                [],
                "Between a bare RP2040's or RP2350's XIN and XOUT, with a capacitor of about 15 to 33 pF from each lead to GND and, on Raspberry Pi's " +
                "own designs, 1 kΩ in series at XOUT. Their USB and most of their programs need 12 MHz. The capacitors are not " +
                "simulated: without them a real crystal starts badly or runs off its frequency. A bare ESP32-S3, C3, or C6 needs 40 MHz between XTAL_N and XTAL_P. An ATmega's or ATtiny's crystal is a " +
                "setting of the chip; this part does nothing there.")
            {
                Settings = new Dictionary<string, object> { [Simulation.CircuitSimulation.CrystalHertzParam] = 12e6 },
            },
            new(DipPart(Simulation.CircuitSimulation.QspiFlashChip, "W25Q SPI flash memory", Timing, 3,
                    ["/CS", "DO", "/WP", "GND", "DI", "CLK", "/HOLD", "VCC"], "W25Q"),
                [],
                "Winbond's serial flash, on any microcontroller's SPI pins: /CS to a digital pin, CLK to SCK, DI to MOSI, DO to MISO. A bare " +
                "RP2040 or RP2350 keeps its program in one: wire /CS to QSPI_SS, CLK to QSPI_SCLK, DI to QSPI_SD0, DO to " +
                "QSPI_SD1, /WP to QSPI_SD2, and /HOLD to QSPI_SD3, VCC to 3.3 V, and GND to GND. The program you load for the microcontroller " +
                "goes into this chip then. On a bare ESP32-S3, C3, or C6: /CS to SPICS0, CLK to SPICLK, DI to SPID, DO to SPIQ, /WP to SPIWP, /HOLD to SPIHD, and VCC to VDD_SPI. More than 4.6 V on VCC damages a real one, and so do 5 V signals: an Uno needs a level shifter.")
            {
                Settings = new Dictionary<string, object> { [Simulation.CircuitSimulation.FlashMegabytesParam] = 4.0 },
            },
            new(Row(Simulation.CircuitSimulation.UsbConnector, "USB connector breakout, to this computer", "Power", "VBUS", "D-", "D+", "GND"),
                [new ControlSpec(Simulation.CircuitSimulation.PluggedInParam, "Cable plugged in", ControlKind.Toggle, 1)],
                "A USB cable from the computer: 5 V on VBUS, and the data lines for a bare chip. On an RP2040 or RP2350, wire D+ to USB_DP and D- to USB_DM, each " +
                "through a 27 Ω resistor; on an ESP32, to its two USB GPIOs, which its properties name. Those chips need 3.3 V, so put a regulator (an LD1117V33) after VBUS. The Serial Monitor is then the " +
                "chip's USB serial port. With the cable out, VBUS is 0 V. CC1 and CC2 are the two 5.1 kΩ resistors to ground that a USB-C socket needs, on the breakout already. A circuit " +
                "board with a bare USB-C socket needs its own: without them a USB-C to USB-C cable gives it no power."),
            new(WithBatterySocket(Simulation.CircuitSimulation.LithiumBattery, "Lithium polymer battery, 3.7 V", 4, -3),
                [
                    new ControlSpec(Simulation.CircuitSimulation.BatteryChargeParam, "Charge", ControlKind.Slider, 60) { Minimum = 0, Maximum = 100, Unit = "%" },
                ],
                "One cell: 4.2 V full, about 3.7 V for most of its charge, and 3.3 V empty, behind 0.15 Ω. The charge stays where you set it: a run is " +
                "too short to change it. A real one must never be shorted, and needs a charger made for one lithium cell, such as the MCP73831."),
            new(WithBatterySocket(Simulation.CircuitSimulation.JstConnector, "JST PH battery connector", 0, -2),
                [],
                "The two-pin connector that most boards with a battery have. Drag from a battery's JST plug to it; + and - are then on its pins. " +
                "On a board of your own, put it on the front panel, and the board has the connector. A real one can be wired the other way " +
                "around: check + and - before you plug a battery in."),
            new(DipPart(Simulation.CircuitSimulation.Ap2112, "AP2112K-3.3 3.3 V low-dropout regulator (SOT-25, virtual DIP)", "Power", 3,
                    ["VIN", "GND", "EN", "NC", null, "VOUT"], "AP2112K"),
                [],
                "3.3 V from 3.55 V to 6 V, up to 600 mA. EN above 1.5 V turns it on, and below 0.4 V off; open, it is off. " + VirtualDipNote),
            new(DipPart(Simulation.CircuitSimulation.Mcp73831, "MCP73831 lithium battery charger (SOT-23-5, virtual DIP)", "Power", 3,
                    ["STAT", "VSS", "VBAT", "VDD", null, "PROG"], "MCP73831"),
                [],
                "Charges one lithium cell on VBAT to 4.2 V from 5 V on VDD. A resistor from PROG to GND sets the current, 1000 V over its " +
                "resistance: 2 kΩ gives 500 mA. STAT is low while it charges, high when it is done, and open with no battery or no supply. " + VirtualDipNote),
            new(Row("can-pal", "CAN bus transceiver (CAN Pal, TJA1051T/3)", Communication, "VCC", "GND", "RX", "TX", "SLNT", "CANH", "CANL"),
                [new ControlSpec("termination", "120 Ω termination between CANH and CANL", ControlKind.Toggle, 1)],
                "Adafruit's CAN Pal puts a microcontroller's CAN controller, such as an ESP32's, on a CAN bus. Give VCC the microcontroller's " +
                "3.3 V or 5 V, wire its CAN transmit pin to TX and its receive pin to RX, and join the CANH, the CANL, and the GND pins of all " +
                "the bus's boards. Turn the termination on at the bus's two ends and off between them. SLNT high makes the board listen " +
                "without sending; open, it is low."),
            // Adafruit's board file: 17.78 mm by 12.7 mm, with one socket.
            new(new PartDefinition
                {
                    Type = Simulation.StemmaBreakout.Type, Title = "STEMMA QT / Qwiic breakout (I2C cable to breadboard)", Category = Communication,
                    Pins = PartLibrary.Header(Simulation.StemmaBreakout.Type, "", ["VIN", "GND", "SCL", "SDA"]).Pins,
                    Sockets = [new CableSocket(CableSocket.Stemma, 1, -3, ["GND", "VIN", "SDA", "SCL"])],
                },
                [],
                "Adafruit's breakout brings a STEMMA QT cable to the breadboard: push its pins in, and drag a cable from its socket to another board's. " +
                "Power goes either way: from the cable to VIN, or from VIN to the boards on the cable. Its light shows that there is power. " +
                "It has a 10 kΩ pull-up to VIN on SDA and on SCL."),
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
            new(Row("lcd1602", "LCD 16x2 (HD44780)", Inputs, LcdPins), [], LcdNote),
            new(Row("lcd2004", "LCD 20x4 (HD44780)", Inputs, LcdPins), [], LcdNote),
            new(Row("lcd1602-i2c", "LCD 16x2 with I2C backpack", Inputs, "GND", "VCC", "SDA", "SCL"), [],
                LcdI2cNote)
            {
                Settings = new Dictionary<string, object> { ["address"] = 0x27 * 1.0 },
            },
            new(Row("lcd2004-i2c", "LCD 20x4 with I2C backpack", Inputs, "GND", "VCC", "SDA", "SCL"), [],
                LcdI2cNote)
            {
                Settings = new Dictionary<string, object> { ["address"] = 0x27 * 1.0 },
            },
            new(Row("ssd1306", "OLED 128x64, I2C (SSD1306)", Inputs, "GND", "VCC", "SCL", "SDA"), [],
                "A monochrome OLED at address 0x3C (or as set), for Adafruit_SSD1306 or U8g2. Display data and the " +
                "addressing modes are modeled, and so are scrolling and display offset." + I2cNote)
            {
                Settings = new Dictionary<string, object> { ["address"] = 0x3C * 1.0 },
            },
            new(Row("sh1107", "OLED 128x128, I2C (SH1107)", Inputs, "GND", "VCC", "SDA", "SCL"), [],
                "A monochrome OLED at address 0x3C (or as set), as the Grove 1.12 in OLED. It shows upright without " +
                "segment remap or COM reversal." + I2cNote)
            {
                Settings = new Dictionary<string, object> { ["address"] = 0x3C * 1.0 },
            },
            new(Row("mpu6050", "MPU-6050 accelerometer and gyroscope (GY-521)", Sensors,
                    "VCC", "GND", "SCL", "SDA", "XDA", "XCL", "AD0", "INT"),
                [
                    Axis("ax", "Acceleration X", 0, 16, "g", 2),
                    Axis("ay", "Acceleration Y", 0, 16, "g", 2),
                    Axis("az", "Acceleration Z", 1, 16, "g", 2),
                    Axis("gx", "Rotation X", 0, 2000, "°/s", 0),
                    Axis("gy", "Rotation Y", 0, 2000, "°/s", 0),
                    Axis("gz", "Rotation Z", 0, 2000, "°/s", 0),
                    Temperature(25),
                ],
                "I2C address 0x68, or 0x69 with AD0 high (the module pulls AD0 low). It sleeps after power-up until " +
                "PWR_MGMT_1 wakes it. INT signals new samples, motion, free fall, and a full FIFO as INT_PIN_CFG and INT_ENABLE " +
                "set it. XDA and XCL are not modeled." + I2cNote),
            new(Row("bmp180", "BMP180 pressure sensor (GY-68)", Sensors, "VIN", "GND", "SCL", "SDA"),
                [
                    Temperature(),
                    new ControlSpec("pressure", "Pressure", ControlKind.Slider, 1013.25)
                        { Minimum = 300, Maximum = 1100, Unit = "hPa", Decimals = 1 },
                ],
                "I2C address 0x77. It reads the temperature to 0.1 °C and the pressure to 1 Pa, with the datasheet's " +
                "example calibration." + I2cNote),
            new(StemmaRow("bme280", "BME280 temperature, humidity, and pressure sensor", Sensors, "VIN", "GND", "SCL", "SDA"),
                [
                    Temperature(),
                    new ControlSpec("pressure", "Pressure", ControlKind.Slider, 1013.25)
                        { Minimum = 300, Maximum = 1100, Unit = "hPa", Decimals = 1 },
                    new ControlSpec("humidity", "Relative humidity", ControlKind.Slider, 45)
                        { Minimum = 0, Maximum = 100, Unit = "%", Decimals = 0 },
                ],
                "I2C address 0x77 (as Adafruit's breakout), the sensor of the Feather projects." + I2cNote),
            new(StemmaRow("lsm6dsox", "LSM6DSOX accelerometer and gyroscope", Sensors, "VIN", "GND", "SCL", "SDA", "DO", "INT1",
                    "INT2"),
                MotionControls,
                "I2C address 0x6A (as Adafruit's breakout), or 0x6B with DO connected to 3.3 V. INT1 and INT2 show what a program " +
                "routes to them. The step counter counts the steps set here: they do not show in the acceleration." + I2cNote),
            new(DipPart(Simulation.CircuitSimulation.Lsm6dsr, "LSM6DSR accelerometer and gyroscope (LGA-14, virtual DIP)", Sensors, 3,
                    ["SA0", "SDX", "SCX", "INT1", "VDDIO", "GND", "GND2", "VDD", "INT2", "OCS_AUX", "SDO_AUX", "CS", "SCL", "SDA"], "LSM6DSR"),
                MotionControls,
                "The LSM6DSOX's relative without its machine learning core. Give VDD and VDDIO 3.3 V, and SDA and SCL pull-ups to it. Wire CS to " +
                "3.3 V for I2C, and SA0 to GND for address 0x6A or to 3.3 V for 0x6B. SPI and the auxiliary pins do nothing here. " + VirtualDipNote),
            new(StemmaRow("vl53l1x", "VL53L1X time-of-flight distance sensor", Sensors, "VIN", "GND", "SCL", "SDA"),
                [new ControlSpec("distance", "Distance to the target", ControlKind.Slider, 500)
                    { Minimum = 0, Maximum = 5000, Unit = "mm", Decimals = 0 }],
                "I2C address 0x29. Past 1300 mm in short distance mode, or 4000 mm in long, it reports no target." +
                I2cNote),
            new(StemmaRow("pmsa003i", "PMSA003I air quality (particulate matter) sensor", Sensors, "VIN", "GND", "SCL", "SDA"),
                [
                    Concentration("pm1", "PM1.0", 5),
                    Concentration("pm25", "PM2.5", 8),
                    Concentration("pm10", "PM10", 10),
                    Count("n03", "Particles over 0.3 µm", 900),
                    Count("n05", "Particles over 0.5 µm", 270),
                    Count("n10", "Particles over 1.0 µm", 50),
                    Count("n25", "Particles over 2.5 µm", 6),
                    Count("n50", "Particles over 5.0 µm", 2),
                    Count("n100", "Particles over 10 µm", 0),
                    new ControlSpec("failures", "Simulate failed messages", ControlKind.Toggle, 0),
                ],
                "Adafruit's PMSA003I breakout (STEMMA QT). I2C address 0x12. A read returns the sensor's 32-byte frame " +
                "with the concentrations (the standard-particle and environment values are both those set) and the " +
                "particle counts per 0.1 L. With \"Simulate failed messages\" checked, about 1 read in 28 fails, as " +
                "measured on a real sensor: the message is cut short, so its checksum is wrong, or is not answered." + I2cNote),
            new(StemmaRow("ltr390", "LTR-390UV ultraviolet and ambient light sensor", Sensors, "VIN", "GND", "SCL", "SDA", "INT"),
                [
                    new ControlSpec("lux", "Illuminance", ControlKind.Slider, 300)
                        { Minimum = 0, Maximum = 100_000, Unit = "lx", Decimals = 0 },
                    new ControlSpec("uvi", "UV index", ControlKind.Slider, 1)
                        { Minimum = 0, Maximum = 15, Unit = "", Decimals = 1 },
                ],
                "Adafruit's LTR390 breakout (STEMMA QT). I2C address 0x53. It measures light or ultraviolet, as its " +
                "mode selects, at its gain and resolution; the counts are those Adafruit's drivers convert back to the " +
                "values set. INT goes low when the program enables the interrupt and a result is outside its thresholds, until it " +
                "reads the status; the breakout pulls it up to 3.3 V." + I2cNote),
            new(Row("ds1307", "DS1307 real-time clock", Timing, "GND", "5V", "SDA", "SCL", "SQW"), [],
                "I2C address 0x68. The clock starts at the computer's time when the design runs, and keeps the time " +
                "that a program sets. SQW is an open-drain output, so it needs a pull-up resistor." + I2cNote),
            new(Row("max7219-matrix", "LED matrix 8x8 with MAX7219", Inputs, "VCC", "GND", "DIN", "CS", "CLK"), [],
                "One or more 8x8 red LED matrices, each with a MAX7219, chained (as set). Words of 16 bits shift in at " +
                "DIN on CLK's rising edge and latch when CS rises; matrix 0 is the one at DIN, at the left. Digit " +
                "register n lights row n - 1, bit 7 at the left (LedControl's setRow). " + SpiNote)
            {
                Settings = new Dictionary<string, object> { ["chain"] = 1.0 },
            },
            new(Row("nokia5110", "Nokia 5110 LCD 84x48 (PCD8544)", Inputs,
                    "RST", "CE", "DC", "DIN", "CLK", "VCC", "BL", "GND"), [],
                "A monochrome LCD for Adafruit_PCD8544 or U8g2: commands and display data by DC, with CE low. The " +
                "backlight lights with BL at 2 V or more. " + SpiNote),
            new(Row("ili9341", "TFT 2.8 in 240x320 (ILI9341)", Inputs,
                    "VCC", "GND", "CS", "RST", "DC", "MOSI", "SCK", "LED", "MISO"), [],
                "A color TFT for Adafruit_ILI9341: the ST7789 model's commands (CASET, PASET, RAMWR, MADCTL, COLMOD), " +
                "upright at rotation 0. It answers reads of its pixels, its ID, and its settings. " + SpiNote),
            new(Row("ili9341-cap-touch", "TFT 2.8 in 240x320 with capacitive touch (ILI9341, FT6206)", Inputs,
                    "VCC", "GND", "CS", "RST", "DC", "MOSI", "SCK", "LED", "MISO", "SCL", "SDA"), [],
                "The ILI9341 TFT with an FT6206 touch controller on I2C (address 0x38) for Adafruit_FT6206. While " +
                "running, hold the mouse button on the screen to touch it. " + SpiNote + I2cNote),
            new(Row("epaper-29", "E-paper display 2.9 in 296x128 (Waveshare V2, SSD1680)", Inputs,
                    "VCC", "GND", "DIN", "CLK", "CS", "DC", "RST", "BUSY"), [],
                "Waveshare's 2.9inch e-Paper Module, black and white, for its e-Paper library (epd2in9_V2 or V3), GxEPD2, or " +
                "Adafruit_EPD: DIN is MOSI and CLK is SCK. A full update takes about 2.2 s and flickers, a partial one 0.64 s, and BUSY " +
                "is high meanwhile: wait for it to go low, since what is sent before is lost. The picture stays without power, and " +
                "from one run to the next. RST must be driven high; low for a few milliseconds it resets the display, and for longer it " +
                "takes its power and its memory. " + SpiNote),
            new(Row("microsd", "microSD card module", Timing, "CD", "DO", "GND", "SCK", "VCC", "DI", "CS"), [],
                "A 16 MB card, blank and formatted FAT16 at each run, for the SD library in SPI mode: DI is MOSI and DO " +
                "MISO. CD (card detect) is joined to GND, as with a card in the socket. " + SpiNote),
            new(Row("rfid-rc522", "RFID reader (MFRC522)", Inputs,
                    "SDA", "SCK", "MOSI", "MISO", "IRQ", "GND", "RST", "3.3V"),
                [new ControlSpec("card", "Card held at the reader", ControlKind.Toggle, 0)],
                "An MFRC522 for the MFRC522 library: SDA is its SPI chip select (NSS). A card (MIFARE Classic 1K, UID " +
                "as set) gives the library its UID and, with the key FF FF FF FF FF FF it is delivered with, its 1 KB of memory " +
                "to read and write, blank at each start. While running, click the reader to hold the " +
                "card at it or take it away. IRQ signals what a program enables, such as a card's answer. " + SpiNote)
            {
                Settings = new Dictionary<string, object> { ["uid"] = "DE AD BE EF" },
            },
            new(Row("hc-sr04", "Ultrasonic distance sensor (HC-SR04)", Sensors, "VCC", "TRIG", "ECHO", "GND"),
                [new ControlSpec("distance", "Distance to the target", ControlKind.Slider, 100)
                    { Minimum = 2, Maximum = 450, Unit = "cm", Decimals = 0 }],
                "With 4.5 V or more on VCC, a pulse of 10 µs or more on TRIG starts a measurement: about 0.5 ms after " +
                "it ends, ECHO goes high for 58.3 µs a centimeter of distance (sound at 343 m/s there and back), or " +
                "for 38 ms past 400 cm (no echo), as pulseIn measures."),
            new(Row("dht22", "Temperature and humidity sensor (DHT22)", Sensors, "VCC", "SDA", "NC", "GND"),
                [
                    new ControlSpec("temperature", "Temperature", ControlKind.Slider, 22)
                        { Minimum = -40, Maximum = 80, Unit = "°C", Decimals = 1 },
                    new ControlSpec("humidity", "Relative humidity", ControlKind.Slider, 45)
                        { Minimum = 0, Maximum = 100, Unit = "%", Decimals = 1 },
                ],
                "The DHT library's one-wire protocol on SDA, which the module pulls up to VCC through 10 kΩ: after the " +
                "host's start signal (low for 0.8 ms or more), the sensor sends 40 bits of humidity and temperature, " +
                "in tenths, and a checksum."),
            new(Row("ds18b20", "Temperature sensor, 1-Wire (DS18B20)", Sensors, "GND", "DQ", "VDD"),
                [new ControlSpec("temperature", "Temperature", ControlKind.Slider, 22)
                    { Minimum = -55, Maximum = 125, Unit = "°C", Decimals = 2 }],
                "A 1-Wire sensor for the OneWire and DallasTemperature libraries, powered from VDD; DQ needs a 4.7 kΩ " +
                "pull-up to VDD. It answers reset, Read ROM, Match ROM, Skip ROM, and Search ROM, so several share " +
                "a line. A conversion takes 750 ms at 12 bits, and the temperature reads 85 °C until the first one ends. Its serial number comes from its name in the design."),
            new(Row("neopixel", "RGB LED, addressable (WS2812)", Outputs, "VDD", "DOUT", "VSS", "DIN"), [],
                NeoPixelNote),
            new(Row("led-ring", "RGB LED ring, addressable (WS2812)", Outputs, "GND", "VCC", "DIN", "DOUT"), [],
                "Addressable LEDs in a ring, LED 0 at the top and the rest clockwise. " + NeoPixelNote)
            {
                Settings = new Dictionary<string, object> { ["pixels"] = 16.0 },
            },
            new(Row("neopixel-matrix", "RGB LED matrix, addressable (WS2812)", Outputs, "GND", "VCC", "DIN", "DOUT"), [],
                "Addressable LEDs in rows, LED 0 at the top left and each row left to right. " + NeoPixelNote)
            {
                Settings = new Dictionary<string, object> { ["rows"] = 8.0, ["columns"] = 8.0 },
            },
            new(Row("tm1637-7segment", "4-digit 7-segment display (TM1637)", Inputs, "CLK", "DIO", "VCC", "GND"), [],
                "A display for the TM1637Display library, on CLK and DIO (pulled up to VCC through 10 kΩ on the " +
                "module). Bits 0 to 6 of a digit's byte light segments A to G; bit 7 of the second digit lights the " +
                "colon. It needs 2.5 V or more on VCC."),
            new(Row("hx711", "Load cell amplifier with load cell (HX711)", Sensors, "VCC", "DT", "SCK", "GND"),
                [new ControlSpec("load", "Load", ControlKind.Slider, 0)
                    { Minimum = 0, Maximum = 50, Unit = "kg", Decimals = 3 }],
                "For the HX711 library: a reading is the load at 100 counts a gram (gain 128; gain 64 halves it), " +
                "with no offset, so a program's calibration factor of 100 reads grams. It gives 10 readings a second, the first 0.4 s after power-up."),
            new(Row("ir-receiver", "Infrared receiver (38 kHz)", Inputs, "GND", "VCC", "DAT"), [],
                "DAT is high at rest and low during a burst; the infrared remote's buttons send NEC frames (address " +
                "0x00) to every receiver in the design, as IRremote decodes them."),
            new(new PartDefinition { Type = "ir-remote", Title = "Infrared remote", Category = Inputs, Pins = [] },
                RemoteButtons.Select(button => new ControlSpec("", button.Label, ControlKind.Momentary, 0)).ToList(),
                "Each button sends its command (NEC, address 0x00) to the design's infrared receivers once per press; " +
                "holding it sends no repeat codes. While running, click a button."),
            new(Row("servo", "Servo motor (SG90)", Motors, "GND", "V+", "PWM"), [],
                "The width of each pulse on PWM sets the horn: 544 µs for 0° to 2400 µs for 180°, as the Servo " +
                "library writes. It turns 60° in 0.1 s and needs 4 V or more on V+."),
            new(DipPart("a4988", "Stepper motor driver (A4988)", Motors, 5,
                    ["EN", "MS1", "MS2", "MS3", "RST", "SLP", "STEP", "DIR", "GND", "VDD", "1B", "1A", "2A", "2B",
                        "GND2", "VMOT"]),
                [],
                "On while EN is low and RST and SLP are high, with 3 V or more on VDD and 8 V or more on VMOT (from " +
                "GND). Each rising edge of STEP moves a microstep (MS1 to MS3: full, 1/2, 1/4, 1/8, 1/16), forward " +
                "with DIR high. Connect 1A, 1B, 2A, 2B to the stepper motor's A+, A-, B+, B-. GND and GND2 are " +
                "joined."),
            new(StemmaRow("drv2605l", "Haptic motor driver with vibration motor (DRV2605L)", Motors, (0, 6, -6),
                    ["VIN", "GND", "SCL", "SDA", "IN", "OUT-", "OUT+"]),
                [],
                "Adafruit's DRV2605L breakout (STEMMA QT) with an ERM coin vibration motor on OUT+ and OUT-. I2C " +
                "address 0x5A. It starts in standby; the Adafruit_DRV2605 library takes it out, selects a ROM " +
                "library, loads the waveform sequencer, and sets GO, or plays RTP_INPUT in real-time playback mode. " +
                "IN (IN/TRIG) triggers the sequence in the external trigger modes. OUT+ carries the drive level " +
                "times VIN, so a meter or the logic analyzer shows it, and the motor shakes while driven." + I2cNote),
            new(Row("stepper-motor", "Stepper motor, bipolar (200 steps)", Motors, "A-", "A+", "B+", "B-"), [],
                "Two 20 Ω coils; the shaft follows their field, 1.8° a full step. With an A4988, it turns one way " +
                "with DIR high and the other with DIR low."),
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

    private static readonly string[] LcdPins =
        ["VSS", "VDD", "V0", "RS", "RW", "E", "D0", "D1", "D2", "D3", "D4", "D5", "D6", "D7", "A", "K"];

    private const string LcdNote = "An HD44780 character LCD, for the LiquidCrystal library, on an 8-bit or 4-bit bus " +
        "(D4 to D7): it takes RS and the data lines on E's falling edge. It needs 2.7 V or more from VSS to VDD. " +
        "With RW high it answers with its busy flag and address or its data, and RW left open is high, so wire RW to " +
        "GND for programs that only write. An instruction takes 37 µs (clear and home 1.52 ms), and what is sent " +
        "meanwhile is lost. V0 (contrast) must be wired, as on a real LCD, but its voltage does not change the picture. The backlight lights with A at least " +
        "2.5 V above K.";

    private const string LcdI2cNote = "An HD44780 character LCD behind a PCF8574 I2C backpack (address 0x27, or as " +
        "set) for the LiquidCrystal_I2C library: P0 RS, P1 RW, P2 E, P3 the backlight, P4 to P7 D4 to D7." + I2cNote;

    private const string SpiNote = "Wired to a microcontroller's SPI pins (MOSI, SCK, and MISO), it takes each byte " +
        "the SPI sends; on other pins, it takes the bits a program clocks out itself (SPI mode 0).";

    private const string NeoPixelNote = "WS2812 LEDs for Adafruit_NeoPixel or FastLED: each takes 24 bits (green, " +
        "red, blue) from DIN at 800 kHz (a high pulse over 0.6 µs is a 1) and passes the rest to DOUT, so parts " +
        "chain; a low of 50 µs shows the colors. It needs 3.5 V or more.";

    private const string LogicNote = "An ideal logic part with no supply pins: an input reads low at 1.5 V or less and " +
        "high at 3.5 V or more (an open input reads low), and an output is 0 V or 5 V.";
}
