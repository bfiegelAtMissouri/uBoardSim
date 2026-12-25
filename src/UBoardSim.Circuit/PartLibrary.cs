// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;

namespace UBoardSim.Circuit;

/// <summary>The kinds of parts a project can use, by type name.</summary>
public sealed class PartLibrary
{
    private readonly Dictionary<string, PartDefinition> definitions = [];

    public IEnumerable<PartDefinition> Definitions => definitions.Values;

    /// <summary>The parts list's groups of microcontrollers: on a board, and as a chip for the breadboard.</summary>
    public const string MicrocontrollerBoards = "Microcontroller boards", MicrocontrollerChips = "Microcontroller chips";

    public void Add(PartDefinition definition) => definitions[definition.Type] = definition;

    public PartDefinition Definition(string type) => definitions.TryGetValue(type, out var definition)
        ? definition
        : throw new FormatException($"There is no part type \"{type}\" in the library.");

    /// <summary>The parts of the Tic-Tac-Toe build and the breadboards.</summary>
    public static PartLibrary Builtin()
    {
        var library = new PartLibrary();
        library.Add(Breadboard("breadboard-830", "830-point breadboard", 63, 50, 2));
        library.Add(Breadboard("breadboard-400", "400-point breadboard", 30, 25, 0));
        library.Add(Categorized(TwoLeads("resistor", "Resistor", "1", "2", 4), "Basic parts"));
        library.Add(Categorized(TwoLeads("capacitor", "Ceramic capacitor", "1", "2", 1), "Basic parts"));
        library.Add(Categorized(TwoLeads("capacitor-electrolytic", "Electrolytic capacitor", "+", "-", 2), "Basic parts"));
        library.Add(Categorized(TwoLeads(Simulation.CircuitSimulation.Inductor, "Inductor", "1", "2", 2), "Basic parts"));
        // A bench supply's two binding posts, 0.4 in apart; wires start and end at them.
        library.Add(new PartDefinition
        {
            Type = "dc-supply", Title = "DC power supply", Category = "Power",
            Pins = [new PinDefinition("+", 0, 0, PinContact.Hole), new PinDefinition("-", 4, 0, PinContact.Hole)],
        });
        library.Add(Categorized(TwoLeads("led", "LED", "A", "K", 1), "Basic parts"));
        // A small brushed DC motor (the RF-300FA "solar motor") on two flying leads, red + and black −.
        library.Add(Categorized(TwoLeads("dc-motor", "DC motor, RF-300FA, 1.5 to 6 V", "+", "-", 3), "Basic parts"));
        // A trimmer potentiometer's three legs in a row, 0.1 in apart: the ends 1 and 3 and the wiper W between.
        library.Add(new PartDefinition
        {
            Type = "potentiometer", Title = "Potentiometer", Category = "Basic parts",
            Pins = [new PinDefinition("1", 0, 0, PinContact.Leg), new PinDefinition("W", 1, 0, PinContact.Leg),
                new PinDefinition("3", 2, 0, PinContact.Leg)],
        });
        // A 6 mm tactile pushbutton that straddles the breadboard's center gap: legs 1 and 2 are joined inside, as
        // are 3 and 4, across the gap; pressing it joins the two pairs.
        library.Add(new PartDefinition
        {
            Type = "pushbutton", Title = "Pushbutton", Category = "Displays and input",
            Pins = [new PinDefinition("1", 0, 0, PinContact.Leg), new PinDefinition("2", 0, 3, PinContact.Leg),
                new PinDefinition("3", 2, 0, PinContact.Leg), new PinDefinition("4", 2, 3, PinContact.Leg)],
            InternalConnections = [["1", "2"], ["3", "4"]],
        });
        library.Add(Categorized(ArduinoUno(), MicrocontrollerBoards));
        library.Add(Categorized(ArduinoMega2560(), MicrocontrollerBoards));
        library.Add(Categorized(ArduinoNano("arduino-nano", "Arduino Nano (ATmega328P)"), MicrocontrollerBoards));
        library.Add(Categorized(ArduinoNano(Boards.XtParts.NanoEvery, $"{ArduinoNanoEvery.BoardName} (ATmega4809)"), MicrocontrollerBoards));
        library.Add(Categorized(RaspberryPiPico(Boards.PicoParts.Pico, "Raspberry Pi Pico (RP2040)"), MicrocontrollerBoards));
        library.Add(Categorized(RaspberryPiPico(Boards.PicoParts.Pico2, "Raspberry Pi Pico 2 (RP2350)"), MicrocontrollerBoards));
        library.Add(Categorized(ArduinoNanoEsp32(), MicrocontrollerBoards));
        library.Add(Categorized(Xiao(Boards.EspParts.XiaoEsp32C3, "Seeed XIAO ESP32C3 (ESP32-C3)"), MicrocontrollerBoards));
        library.Add(Categorized(Xiao(Boards.EspParts.XiaoEsp32C6, "Seeed XIAO ESP32C6 (ESP32-C6)"), MicrocontrollerBoards));
        library.Add(Feather(Boards.EspParts.FeatherS3Tft, "Adafruit Feather ESP32-S3 TFT"));
        library.Add(Feather(Boards.EspParts.FeatherS3ReverseTft, "Adafruit Feather ESP32-S3 Reverse TFT"));
        // The ATmega328P in its 28-pin DIP, pin 1 first (datasheet "Pin Configurations"). Its two GND pins (8 and 22)
        // are joined inside.
        // The ATmega168PA, ATmega88PA, ATmega48PA, and the original ATmega48 have the same pins.
        foreach (var (type, name, marking) in new[] { ("atmega328p", "ATmega328P", "ATMEGA328P-PU"),
                     ("atmega168", "ATmega168PA", "ATMEGA168PA"), ("atmega88", "ATmega88PA", "ATMEGA88PA"),
                     ("atmega48", "ATmega48PA", "ATMEGA48PA"), ("atmega48-original", "ATmega48", "ATMEGA48-20PU") })
        {
            var atmega = Dip(type, $"{name} microcontroller", 3,
                ["RESET", "PD0", "PD1", "PD2", "PD3", "PD4", "VCC", "GND", "XTAL1", "XTAL2", "PD5", "PD6", "PD7", "PB0",
                    "PB1", "PB2", "PB3", "PB4", "PB5", "AVCC", "AREF", "GND2", "PC0", "PC1", "PC2", "PC3", "PC4", "PC5"],
                MicrocontrollerChips, marking);
            library.Add(new PartDefinition
            {
                Type = atmega.Type, Title = atmega.Title, Pins = atmega.Pins, Category = atmega.Category,
                Marking = atmega.Marking, InternalConnections = [["GND", "GND2"]],
            });
        }
        // The ATmega4809 in its 40-pin DIP, 0.6 in wide. Its two VDD pins are joined inside, and its three GND pins.
        var atmega4809 = Dip(Boards.XtParts.Atmega4809, "ATmega4809 microcontroller", 6, [.. Boards.XtParts.Atmega4809Pins], MicrocontrollerChips, "ATMEGA4809-PF");
        library.Add(new PartDefinition
        {
            Type = atmega4809.Type, Title = atmega4809.Title, Pins = atmega4809.Pins, Category = atmega4809.Category,
            Marking = atmega4809.Marking, InternalConnections = [["GND", "GND2", "GND3"], ["VDD", "VDD2"]],
        });
        library.Add(Rp2040());
        library.Add(Rp2350());
        foreach (var chip in Boards.BareEspChip.All) library.Add(BareEsp(chip));
        // The ATtiny25, ATtiny45, and ATtiny85 in their 8-pin DIP, pin 1 first (datasheet "Pin Configurations"): pin 1
        // is RESET (PB5, ADC0).
        foreach (var (type, name) in new[] { ("attiny85", "ATtiny85"), ("attiny45", "ATtiny45"), ("attiny25", "ATtiny25") })
        {
            library.Add(Dip(type, $"{name} microcontroller", 3,
                ["RESET", "PB3", "PB4", "GND", "PB0", "PB1", "PB2", "VCC"], MicrocontrollerChips,
                name.ToUpperInvariant()));
        }
        // The ATtiny24, ATtiny44, and ATtiny84 in their 14-pin DIP, pin 1 first (datasheet "Pin Configurations"): pin 4
        // is RESET (PB3).
        foreach (var (type, name) in new[] { ("attiny84", "ATtiny84"), ("attiny44", "ATtiny44"), ("attiny24", "ATtiny24") })
        {
            library.Add(Dip(type, $"{name} microcontroller", 3,
                ["VCC", "PB0", "PB1", "RESET", "PB2", "PA7", "PA6", "PA5", "PA4", "PA3", "PA2", "PA1", "PA0", "GND"],
                MicrocontrollerChips, name.ToUpperInvariant()));
        }
        // The ATtiny4313 and ATtiny2313A in their 20-pin DIP, pin 1 first (datasheet "Pin Configurations"): pin 1 is
        // RESET (PA2).
        foreach (var (type, name, marking) in new[] { ("attiny4313", "ATtiny4313", "ATTINY4313"),
                     ("attiny2313", "ATtiny2313A", "ATTINY2313A") })
        {
            library.Add(Dip(type, $"{name} microcontroller", 3,
                ["RESET", "PD0", "PD1", "PA1", "PA0", "PD2", "PD3", "PD4", "PD5", "GND", "PD6", "PB0", "PB1", "PB2",
                    "PB3", "PB4", "PB5", "PB6", "PB7", "VCC"],
                MicrocontrollerChips, marking));
        }
        library.Add(Categorized(Header("keypad-4x4", "4x4 keypad", ["R1", "R2", "R3", "R4", "C1", "C2", "C3", "C4"]),
            "Displays and input"));
        // The screen's header in the order it sits along the breadboard, as the schematic lists it top to bottom
        // (pin 8 first); the sketch turns the image to suit.
        library.Add(Categorized(Header("st7789-240x320", "2.0 in ST7789V screen, 240x320",
            ["BL", "CS", "DC", "RST", "SDA", "SCL", "VCC", "GND"]), "Displays and input"));
        // The KYX-3102AS's pins as measured on the stocked part: positions 3, 5, 10, and 11 have no pin. Its two
        // rows straddle the breadboard's center gap, as a DIP chip's do.
        library.Add(Dip("kyx-3102as", "KYX-3102AS common-cathode 7-segment digit", 3,
            ["f", "g", null, "COM", null, "e", "d", "c", "DP", null, null, "NC", "b", "a"]));
        // The KYX-3101B (Jameco Value Pro, 0.3 in digit) as the lab's top view gives its pins: positions
        // 4, 5, and 12 have no pin; the common anode is brought out on pins 3 and 14, joined inside; LDP (pin 6) and
        // RDP (pin 9) are the left and right decimal points. It sits across the center gap as the KYX-3102AS does.
        var commonAnode = Dip("kyx-3101b", "KYX-3101B common-anode 7-segment digit", 3,
            ["a", "f", "COM", null, null, "LDP", "e", "d", "RDP", "c", "g", null, "b", "COM2"]);
        library.Add(new PartDefinition
        {
            Type = commonAnode.Type, Title = commonAnode.Title, Pins = commonAnode.Pins, Category = commonAnode.Category,
            InternalConnections = [["COM", "COM2"]],
        });
        foreach (var analog in Analog.AnalogCatalog.All)
        {
            string category = analog.Kind switch
            {
                Analog.AnalogKind.Regulator or Analog.AnalogKind.AdjustableRegulator => "Power",
                Analog.AnalogKind.Reference => "Diodes",
                Analog.AnalogKind.PhaseLockedLoop => "CD4000 CMOS",
                Analog.AnalogKind.Monostable => analog.Type.StartsWith("74ls", StringComparison.Ordinal) ? "74LS TTL" : "CD4000 CMOS",
                _ => "Linear ICs",
            };
            var definition = analog.InLine
                ? Header(analog.Type, analog.Title, analog.Pins)
                : Dip(analog.Type, analog.Title, 3, analog.Pins, category, analog.Marking);
            library.Add(analog.InLine
                ? new PartDefinition
                {
                    Type = definition.Type, Title = definition.Title, Pins = definition.Pins, Category = category,
                    Marking = analog.Marking,
                }
                : definition);
        }
        foreach (var discrete in Analog.DiscreteCatalog.All)
        {
            if (discrete.IsTransistor)
            {
                var header = Header(discrete.Type, discrete.Title, discrete.Pins);
                library.Add(new PartDefinition
                {
                    Type = header.Type, Title = header.Title, Pins = header.Pins,
                    Category = discrete.Kind is Analog.DiscreteKind.Bridge or Analog.DiscreteKind.Scr ? "Diodes" : "Transistors",
                    Marking = discrete.Marking,
                });
            }
            else
            {
                var leads = TwoLeads(discrete.Type, discrete.Title, "A", "K", 4);
                library.Add(new PartDefinition
                {
                    Type = leads.Type, Title = leads.Title, Pins = leads.Pins, FlexibleLeads = true, Category = "Diodes",
                    Marking = discrete.Marking,
                });
            }
        }
        foreach (var module in Modules.ModuleCatalog.All)
        {
            library.Add(module.Definition);
        }
        foreach (var chip in Chips.ChipCatalog.All)
        {
            library.Add(Dip(chip.Type, chip.Title, 3, chip.Pins, chip.Family switch
            {
                Chips.ChipFamily.Ttl => "74LS TTL",
                Chips.ChipFamily.Hc => "74HC CMOS",
                _ => "CD4000 CMOS",
            }, chip.Marking));
        }
        return library;
    }

    /// <summary>
    /// A breadboard with <paramref name="columns"/> columns: rows a to e and f to j on either side of the center
    /// gap, each column's five holes connected; and two power rails along each long side (tp and tn above, bp and bn
    /// below), each <paramref name="railHoles"/> holes in groups of five with a hole's gap between groups, starting
    /// at column <paramref name="railStart"/> + 1, connected along its length.
    /// </summary>
    private static PartDefinition Breadboard(string type, string title, int columns, int railHoles, int railStart)
    {
        var pins = new List<PinDefinition>();
        var groups = new List<IReadOnlyList<string>>();
        for (int column = 1; columns >= column; ++column)
        {
            var upper = new List<string>();
            var lower = new List<string>();
            for (int row = 0; 5 > row; ++row)
            {
                string top = $"{(char)('a' + row)}{column}", bottom = $"{(char)('f' + row)}{column}";
                pins.Add(new PinDefinition(top, column - 1, row, PinContact.Hole));
                pins.Add(new PinDefinition(bottom, column - 1, 7 + row, PinContact.Hole));
                upper.Add(top);
                lower.Add(bottom);
            }
            groups.Add(upper);
            groups.Add(lower);
        }
        foreach (var (rail, y) in new[] { ("tp", -3), ("tn", -2), ("bp", 13), ("bn", 14) })
        {
            var names = new List<string>();
            for (int i = 0; railHoles > i; ++i)
            {
                string name = $"{rail}{i + 1}";
                pins.Add(new PinDefinition(name, railStart + i / 5 * 6 + i % 5, y, PinContact.Hole));
                names.Add(name);
            }
            groups.Add(names);
        }
        return new PartDefinition
        {
            Type = type, Title = title, Pins = pins, InternalConnections = groups, Category = "Breadboards",
        };
    }

    /// <summary>A part with two flexible leads, <paramref name="span"/> holes apart by default.</summary>
    private static PartDefinition Categorized(PartDefinition definition, string category) => new()
    {
        Type = definition.Type, Title = definition.Title, Pins = definition.Pins,
        InternalConnections = definition.InternalConnections, FlexibleLeads = definition.FlexibleLeads,
        Marking = definition.Marking, Category = category,
    };

    private static PartDefinition TwoLeads(string type, string title, string first, string second, int span) => new()
    {
        Type = type,
        Title = title,
        FlexibleLeads = true,
        Pins = [new PinDefinition(first, 0, 0, PinContact.Leg), new PinDefinition(second, span, 0, PinContact.Leg)],
    };

    /// <summary>A module with a row of header pins, left to right.</summary>
    internal static PartDefinition Header(string type, string title, IReadOnlyList<string> names) => new()
    {
        Type = type,
        Title = title,
        Pins = names.Select((name, i) => new PinDefinition(name, i, 0, PinContact.Leg)).ToList(),
    };

    /// <summary>
    /// A DIP package: pin 1 at the origin's row <paramref name="width"/> down, pins counted counterclockwise seen
    /// from above (1 to n/2 left to right along the lower row, the rest right to left along the upper row). A null
    /// name is a position with no pin.
    /// </summary>
    internal static PartDefinition Dip(string type, string title, int width, IReadOnlyList<string?> names,
        string category = "Displays and input", string? marking = null)
    {
        int half = names.Count / 2;
        var pins = new List<PinDefinition>();
        for (int i = 0; names.Count > i; ++i)
        {
            if (names[i] is { } name)
            {
                pins.Add(half > i
                    ? new PinDefinition(name, i, width, PinContact.Leg)
                    : new PinDefinition(name, names.Count - 1 - i, 0, PinContact.Leg));
            }
        }
        return new PartDefinition { Type = type, Title = title, Pins = pins, Category = category, Marking = marking };
    }

    /// <summary>
    /// The Arduino Mega 2560 R3's header sockets: the Uno's headers in the same places, the communication header
    /// (D14 to D21) and A8 to A15 beside them, and the double header (5 V, D22 to D53, GND) at the far end, even pins
    /// in the inner row. SDA and SCL are D20 and D21.
    /// </summary>
    private static PartDefinition ArduinoMega2560()
    {
        var pins = new List<PinDefinition>();
        string[] upperLeft = ["SCL", "SDA", "AREF", "GND3", "D13", "D12", "D11", "D10", "D9", "D8"];
        for (int i = 0; upperLeft.Length > i; ++i)
        {
            pins.Add(new PinDefinition(upperLeft[i], 8 + i, 1, PinContact.Hole));
        }
        for (int i = 0; 8 > i; ++i)
        {
            pins.Add(new PinDefinition($"D{7 - i}", 19 + i, 1, PinContact.Hole));
            pins.Add(new PinDefinition($"D{14 + i}", 28 + i, 1, PinContact.Hole));
        }
        string[] power = ["IOREF", "RESET", "3V3", "5V", "GND1", "GND2", "VIN"];
        for (int i = 0; power.Length > i; ++i)
        {
            pins.Add(new PinDefinition(power[i], 10 + i, 20, PinContact.Hole));
        }
        for (int i = 0; 8 > i; ++i)
        {
            pins.Add(new PinDefinition($"A{i}", 19 + i, 20, PinContact.Hole));
            pins.Add(new PinDefinition($"A{8 + i}", 28 + i, 20, PinContact.Hole));
        }
        pins.Add(new PinDefinition("5V2", 37, 2, PinContact.Hole));
        pins.Add(new PinDefinition("5V3", 38, 2, PinContact.Hole));
        for (int row = 0; 16 > row; ++row)
        {
            pins.Add(new PinDefinition($"D{22 + 2 * row}", 37, 3 + row, PinContact.Hole));
            pins.Add(new PinDefinition($"D{23 + 2 * row}", 38, 3 + row, PinContact.Hole));
        }
        pins.Add(new PinDefinition("GND4", 37, 19, PinContact.Hole));
        pins.Add(new PinDefinition("GND5", 38, 19, PinContact.Hole));
        return new PartDefinition
        {
            Type = "arduino-mega-2560",
            Title = "Arduino Mega 2560 R3 (ATmega2560)",
            Pins = pins,
            InternalConnections =
                [["GND1", "GND2", "GND3", "GND4", "GND5"], ["5V", "5V2", "5V3"], ["SDA", "D20"], ["SCL", "D21"]],
        };
    }

    /// <summary>
    /// The Arduino Nano (classic) or Nano Every: 30 pins 0.6 in apart, as a DIP sits across the breadboard's center gap. Pin 1
    /// (D1, TX) is at the end away from the USB connector. The two GND pins and the two RESET pins are connected. On the classic
    /// Nano, A6 and A7 are analog inputs only.
    /// </summary>
    private static PartDefinition ArduinoNano(string type, string title)
    {
        var dip = Dip(type, title, 6,
        [
            "D1", "D0", "RESET", "GND1", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9", "D10", "D11", "D12",
            "D13", "3V3", "AREF", "A0", "A1", "A2", "A3", "A4", "A5", "A6", "A7", "5V", "RESET2", "GND2", "VIN",
        ]);
        return new PartDefinition
        {
            Type = dip.Type,
            Title = dip.Title,
            Pins = dip.Pins,
            InternalConnections = [["GND1", "GND2"], ["RESET", "RESET2"]],
        };
    }

    /// <summary>
    /// The Raspberry Pi Pico's or Pico 2's 40 legs, two rows 0.7 in apart that straddle the breadboard's center gap,
    /// pin 1 (GP0) first, as the Pico and Pico 2 datasheets' pinouts give them. The eight ground pins (AGND among them,
    /// which the board joins to its ground) are connected.
    /// </summary>
    private static PartDefinition RaspberryPiPico(string type, string title)
    {
        var dip = Dip(type, title, 7,
        [
            "GP0", "GP1", "GND", "GP2", "GP3", "GP4", "GP5", "GND2", "GP6", "GP7", "GP8", "GP9", "GND3", "GP10", "GP11",
            "GP12", "GP13", "GND4", "GP14", "GP15", "GP16", "GP17", "GND5", "GP18", "GP19", "GP20", "GP21", "GND6",
            "GP22", "RUN", "GP26", "GP27", "AGND", "GP28", "ADC_VREF", "3V3", "3V3_EN", "GND7", "VSYS", "VBUS",
        ]);
        return new PartDefinition
        {
            Type = dip.Type,
            Title = dip.Title,
            Pins = dip.Pins,
            InternalConnections = [["GND", "GND2", "GND3", "GND4", "GND5", "GND6", "GND7", "AGND"]],
        };
    }

    /// <summary>
    /// A bare RP2040 as a virtual DIP: the 56 pins of its QFN-56 package in order around the chip (RP2040 datasheet, section 1.4.1), 1 to
    /// 28 along one side and 29 to 56 along the other, 0.6 in apart, and the ground pad under the chip (pin 57) at the end of both sides.
    /// </summary>
    private static PartDefinition Rp2040()
    {
        var dip = Dip(Boards.PicoParts.Rp2040, "RP2040 microcontroller (QFN-56, virtual DIP)", 6,
        [
            "IOVDD", "GPIO0", "GPIO1", "GPIO2", "GPIO3", "GPIO4", "GPIO5", "GPIO6", "GPIO7", "IOVDD2", "GPIO8", "GPIO9", "GPIO10", "GPIO11",
            "GPIO12", "GPIO13", "GPIO14", "GPIO15", "TESTEN", "XIN", "XOUT", "IOVDD3", "DVDD", "SWCLK", "SWDIO", "RUN", "GPIO16", "GPIO17",
            "GND", "GND2",
            "GPIO18", "GPIO19", "GPIO20", "GPIO21", "IOVDD4", "GPIO22", "GPIO23", "GPIO24", "GPIO25", "GPIO26", "GPIO27", "GPIO28", "GPIO29",
            "IOVDD5", "ADC_AVDD", "VREG_VIN", "VREG_VOUT", "USB_DM", "USB_DP", "USB_VDD", "IOVDD6", "DVDD2", "QSPI_SD3", "QSPI_SCLK", "QSPI_SD0",
            "QSPI_SD2", "QSPI_SD1", "QSPI_SS",
        ], MicrocontrollerChips, "RP2040");
        return new PartDefinition
        {
            Type = dip.Type, Title = dip.Title, Pins = dip.Pins, Category = dip.Category, Marking = dip.Marking,
            InternalConnections = [["GND", "GND2"]],
        };
    }

    /// <summary>
    /// A bare RP2350A as a virtual DIP: the 60 pins of its QFN-60 package in order around the chip (RP2350 datasheet, section 1.2.1.1), 1 to
    /// 30 along one side and 31 to 60 along the other, 0.6 in apart, and the ground pad under the chip (pin 61) at the end of both sides.
    /// </summary>
    private static PartDefinition Rp2350()
    {
        var dip = Dip(Boards.PicoParts.Rp2350, "RP2350A microcontroller (QFN-60, virtual DIP)", 6,
        [
            "IOVDD", "GPIO0", "GPIO1", "GPIO2", "GPIO3", "DVDD", "GPIO4", "GPIO5", "GPIO6", "GPIO7", "IOVDD2", "GPIO8", "GPIO9", "GPIO10", "GPIO11",
            "GPIO12", "GPIO13", "GPIO14", "GPIO15", "IOVDD3", "XIN", "XOUT", "DVDD2", "SWCLK", "SWDIO", "RUN", "GPIO16", "GPIO17", "GPIO18", "IOVDD4",
            "GND", "GND2",
            "GPIO19", "GPIO20", "GPIO21", "GPIO22", "GPIO23", "GPIO24", "GPIO25", "IOVDD5", "DVDD3", "GPIO26", "GPIO27", "GPIO28", "GPIO29",
            "ADC_AVDD", "IOVDD6", "VREG_AVDD", "VREG_PGND", "VREG_LX", "VREG_VIN", "VREG_FB", "USB_DM", "USB_DP", "USB_OTP_VDD", "QSPI_IOVDD",
            "QSPI_SD3", "QSPI_SCLK", "QSPI_SD0", "QSPI_SD2", "QSPI_SD1", "QSPI_SS",
        ], MicrocontrollerChips, "RP2350");
        return new PartDefinition
        {
            Type = dip.Type, Title = dip.Title, Pins = dip.Pins, Category = dip.Category, Marking = dip.Marking,
            InternalConnections = [["GND", "GND2"]],
        };
    }

    /// <summary>A bare ESP32 as a virtual DIP, as the RP2040 is: the first half of its QFN's pins along one side, the second along the other, and the
    /// ground pad under the chip at the end of both.</summary>
    private static PartDefinition BareEsp(Boards.BareEspChip chip)
    {
        int side = chip.Pins.Count / 2;
        var dip = Dip(chip.Type, $"{chip.Name} microcontroller (QFN-{chip.Pins.Count}, virtual DIP)", 6,
            [.. chip.Pins.Take(side), "GND", "GND2", .. chip.Pins.Skip(side)], MicrocontrollerChips, chip.Name);
        return new PartDefinition
        {
            Type = dip.Type, Title = dip.Title, Pins = dip.Pins, Category = dip.Category, Marking = dip.Marking,
            InternalConnections = [["GND", "GND2"]],
        };
    }

    /// <summary>
    /// The Arduino Nano ESP32: two rows of 15 pins 0.6 in apart (Arduino's pinout and board outline), D13 to VIN down
    /// one side from the USB connector's end and D12 to D1 down the other, by the names on the pinout. Its two GND pins
    /// are joined.
    /// </summary>
    private static PartDefinition ArduinoNanoEsp32()
    {
        var digital = Esp32.Boards.ArduinoNanoEsp32.DigitalHeader.Select(pin => "GND" == pin.Label ? "GND2" : pin.Label);
        var dip = Dip(Boards.EspParts.NanoEsp32, "Arduino Nano ESP32 (ESP32-S3)", 6,
            [.. Esp32.Boards.ArduinoNanoEsp32.AnalogHeader.Select(pin => pin.Label), .. digital.Reverse()]);
        return new PartDefinition
        {
            Type = dip.Type, Title = dip.Title, Pins = dip.Pins, InternalConnections = [["GND", "GND2"]],
        };
    }

    /// <summary>
    /// A Seeed Studio XIAO, with an ESP32-C3 or an ESP32-C6: two rows of seven pins 0.6 in apart, numbered around the board from D0 (the
    /// USB connector's end) as Seeed's pin map gives them.
    /// </summary>
    private static PartDefinition Xiao(string type, string title) => Dip(type, title, 6,
        ["D0", "D1", "D2", "D3", "D4", "D5", "D6", "D7", "D8", "D9", "D10", "3V3", "GND", "5V"]);

    /// <summary>
    /// A Feather ESP32-S3 board's legs, its headers 0.8 in apart across the breadboard's center gap, seen from above
    /// with the USB connector at the left (x = 0, the RST end): the long header's 16 pins (RST, 3V, 3V, GND, A0 to A5,
    /// SCK, MOSI, MISO, RX, TX, DB) and the short header's 12 (BAT, EN, USB, D13 to D5, SCL, SDA), which starts four
    /// places in from the USB end, as Adafruit's board files place them. Seen from the display's side, which faces up,
    /// the long header is at the top on both boards (the Reverse TFT's display is on the side away from its parts, and
    /// its board files mirror the TFT's). The 3V pins are joined.
    /// </summary>
    private static PartDefinition Feather(string type, string title)
    {
        string[] longHeader = ["RST", "3V", "3V_2", "GND", "A0", "A1", "A2", "A3", "A4", "A5", "SCK", "MOSI", "MISO", "RX",
            "TX", "DB"];
        string[] shortHeader = ["BAT", "EN", "USB", "D13", "D12", "D11", "D10", "D9", "D6", "D5", "SCL", "SDA"];
        const int longRow = 0, shortRow = 8;
        var pins = new List<PinDefinition>();
        for (int i = 0; longHeader.Length > i; ++i)
        {
            pins.Add(new PinDefinition(longHeader[i], i, longRow, PinContact.Leg));
        }
        for (int i = 0; shortHeader.Length > i; ++i)
        {
            pins.Add(new PinDefinition(shortHeader[i], 4 + i, shortRow, PinContact.Leg));
        }
        return new PartDefinition
        {
            Type = type, Title = title, Pins = pins, Category = MicrocontrollerBoards, InternalConnections = [["3V", "3V_2"]],
            // At the USB end. (The Reverse TFT's is farther in, behind the display.)
            Sockets = [new CableSocket(CableSocket.Stemma, Boards.EspParts.FeatherS3ReverseTft == type ? 3 : 2, 4, ["GND", CableSocket.SwitchedSupply, "SDA", "SCL"]),
                Boards.EspParts.FeatherS3ReverseTft == type ? new CableSocket(CableSocket.Battery, -1, 8, ["BAT", "GND"]) : new CableSocket(CableSocket.Battery, 2, 7, ["BAT", "GND"])],
        };
    }

    /// <summary>
    /// The Arduino Uno R3's header sockets, named as the board's pins. The positions are on the 0.1 in grid; the
    /// real board's 0.16 in offset between D7 and D8 is not modeled. The GND sockets are connected, and SDA and SCL
    /// are A4 and A5.
    /// </summary>
    private static PartDefinition ArduinoUno()
    {
        var pins = new List<PinDefinition>();
        string[] upperLeft = ["SCL", "SDA", "AREF", "GND3", "D13", "D12", "D11", "D10", "D9", "D8"];
        for (int i = 0; upperLeft.Length > i; ++i)
        {
            pins.Add(new PinDefinition(upperLeft[i], 8 + i, 1, PinContact.Hole));
        }
        for (int i = 0; 8 > i; ++i)
        {
            pins.Add(new PinDefinition($"D{7 - i}", 19 + i, 1, PinContact.Hole));
        }
        string[] power = ["IOREF", "RESET", "3V3", "5V", "GND1", "GND2", "VIN"];
        for (int i = 0; power.Length > i; ++i)
        {
            pins.Add(new PinDefinition(power[i], 10 + i, 20, PinContact.Hole));
        }
        for (int i = 0; 6 > i; ++i)
        {
            pins.Add(new PinDefinition($"A{i}", 19 + i, 20, PinContact.Hole));
        }
        return new PartDefinition
        {
            Type = "arduino-uno-r3",
            Title = "Arduino Uno R3 (ATmega328P)",
            Pins = pins,
            InternalConnections = [["GND1", "GND2", "GND3"], ["SDA", "A4"], ["SCL", "A5"]],
        };
    }
}
