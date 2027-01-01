// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using UBoardSim.Core.Boards;
using UBoardSim.Core.Peripherals;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The microcontrollers a design can hold: the Arduino boards, which supply 5 V and 3.3 V from their pins, and the
/// bare chips (the ATmega328P, 168PA, 88PA, and 48PA, the ATtiny25, ATtiny45, and ATtiny85, the ATtiny24, ATtiny44, and ATtiny84, and the
/// ATtiny2313A and ATtiny4313), which run from the supply wired to their VCC.
/// For each: the simulated board for a part, the part's pin for each of the board's pins (a chip's pins have the
/// datasheet's names, PD0 for the Arduino core's D0), its SPI pins, and for a chip the clocks it offers.
/// </summary>
public static class BoardKinds
{
    private sealed record Kind(Func<PartInstance, AvrBoard> Create, string Mosi, string Miso, string Sck, bool Supplies)
    {
        /// <summary>A chip's clocks, the first the default; empty for a board, whose clock is fixed.</summary>
        public IReadOnlyList<long> Clocks { get; init; } = [];

        /// <summary>The part's pin for a pin of the simulator's board.</summary>
        public Func<string, string> PartPin { get; init; } = pin => pin;

        /// <summary>The microcontroller: the ATmega328P unless another is named.</summary>
        public AvrChipConfig Chip { get; init; } = AvrChipConfigs.Atmega328P;
    }

    /// <summary>The part type of the bare ATmega328P.</summary>
    public const string Atmega328p = "atmega328p";

    /// <summary>The part types of the bare ATmega168PA, ATmega88PA, and ATmega48PA, the ATmega328P with less memory.</summary>
    public const string Atmega168 = "atmega168", Atmega88 = "atmega88", Atmega48 = "atmega48",
        Atmega48Original = "atmega48-original";

    /// <summary>The part types of the bare ATtiny85, ATtiny45, and ATtiny25.</summary>
    public const string Attiny85 = "attiny85", Attiny45 = "attiny45", Attiny25 = "attiny25";

    /// <summary>The part types of the bare ATtiny84, ATtiny44, and ATtiny24.</summary>
    public const string Attiny84 = "attiny84", Attiny44 = "attiny44", Attiny24 = "attiny24";

    /// <summary>The part types of the bare ATtiny4313 and ATtiny2313A.</summary>
    public const string Attiny4313 = "attiny4313", Attiny2313 = "attiny2313";

    /// <summary>The bare chip's clock-frequency setting, in hertz: for the ATmega328P family, the frequency of its crystal
    /// or external clock.</summary>
    public const string ClockParam = "clock";

    /// <summary>The fuse bytes and the lock bits of a bare chip (numbers 0 to 255).</summary>
    public const string LowFuseParam = "lowFuse", HighFuseParam = "highFuse", ExtendedFuseParam = "extendedFuse",
        LockBitsParam = "lockBits";

    /// <summary>A bare chip's Serial Monitor pins (part pin names, such as "PB3") and baud rate: the chip's TX pin,
    /// which the Serial Monitor reads, and its RX pin, which the Serial Monitor drives. No TX pin, no Serial
    /// Monitor.</summary>
    public const string SerialTxParam = "serialTx", SerialRxParam = "serialRx", SerialBaudParam = "serialBaud";

    /// <summary>A text parameter of a part, or null.</summary>
    public static string? TextParam(PartInstance part, string name) =>
        null != part.Params && part.Params.TryGetValue(name, out var value)
            && System.Text.Json.JsonValueKind.String == value.ValueKind && 0 < value.GetString()!.Length
            ? value.GetString()
            : null;

    /// <summary>The bare chip's Serial Monitor baud rate: its setting, or 9600.</summary>
    public static int SerialBaud(PartInstance part) =>
        null != part.Params && part.Params.TryGetValue(SerialBaudParam, out var value)
            && System.Text.Json.JsonValueKind.Number == value.ValueKind && 0 < value.GetDouble()
            ? (int)value.GetDouble()
            : 9600;

    private static readonly Dictionary<string, Kind> Kinds = new()
    {
        ["arduino-uno-r3"] = new(_ => new ArduinoUno(), "D11", "D12", "D13", true),
        ["arduino-mega-2560"] = new(_ => new ArduinoMega2560(), "D51", "D50", "D52", true)
        {
            Chip = AvrChipConfigs.Atmega2560,
        },
        ["arduino-nano"] = new(_ => new ArduinoNano(), "D11", "D12", "D13", true),
        [Atmega328p] = Mega(AvrChipConfigs.Atmega328P),
        [Atmega168] = Mega(AvrChipConfigs.Atmega168),
        [Atmega88] = Mega(AvrChipConfigs.Atmega88),
        [Atmega48] = Mega(AvrChipConfigs.Atmega48),
        [Atmega48Original] = Mega(AvrChipConfigs.Atmega48Original),
        // The USI's three-wire pins: DO (PB1), DI (PB0), and USCK (PB2).
        [Attiny85] = Tiny(AvrChipConfigs.Attiny85),
        [Attiny45] = Tiny(AvrChipConfigs.Attiny45),
        [Attiny25] = Tiny(AvrChipConfigs.Attiny25),
        // The USI's three-wire pins: DO (PA5), DI (PA6), and USCK (PA4).
        [Attiny84] = TinyX4(AvrChipConfigs.Attiny84),
        [Attiny44] = TinyX4(AvrChipConfigs.Attiny44),
        [Attiny24] = TinyX4(AvrChipConfigs.Attiny24),
        // The USI's three-wire pins: DI (PB5), DO (PB6), and USCK (PB7).
        [Attiny4313] = TinyX313(AvrChipConfigs.Attiny4313),
        [Attiny2313] = TinyX313(AvrChipConfigs.Attiny2313),
    };

    private static Kind TinyX313(AvrChipConfig chip) =>
        new(part => new AttinyX313Chip(chip, ClockHz(part), Fuses(part, chip)), "D14", "D15", "D16", false)
        {
            Clocks = AttinyX313Chip.Clocks, PartPin = AttinyX313Chip.PortPinName, Chip = chip,
        };

    private static Kind TinyX4(AvrChipConfig chip) =>
        new(part => new AttinyX4Chip(chip, ClockHz(part), Fuses(part, chip)), "D5", "D6", "D4", false)
        {
            Clocks = AttinyX4Chip.Clocks, PartPin = AttinyX4Chip.PortPinName, Chip = chip,
        };

    private static Kind Mega(AvrChipConfig chip) =>
        new(part => new Atmega328pChip(ClockHz(part), chip, Fuses(part, chip)), "D11", "D12", "D13", false)
        {
            Clocks = Atmega328pChip.Clocks, PartPin = Atmega328pChip.PortPinName, Chip = chip,
        };

    /// <summary>Whether <paramref name="type"/> is the ATtiny85, ATtiny45, or ATtiny25.</summary>
    public static bool IsAttinyX5(string type) => type is Attiny85 or Attiny45 or Attiny25;

    /// <summary>Whether <paramref name="type"/> is the ATtiny84, ATtiny44, or ATtiny24.</summary>
    public static bool IsAttinyX4(string type) => type is Attiny84 or Attiny44 or Attiny24;

    /// <summary>Whether <paramref name="type"/> is the ATtiny4313 or ATtiny2313A.</summary>
    public static bool IsAttinyX313(string type) => type is Attiny4313 or Attiny2313;

    /// <summary>Whether the fuses of <paramref name="type"/> choose its clock, so the properties list shows them.</summary>
    public static bool HasClockFuses(string type) =>
        IsAtmegaX8(type) || IsAttinyX5(type) || IsAttinyX4(type) || IsAttinyX313(type);

    /// <summary>Whether <paramref name="type"/> is the ATmega328P or one of its smaller versions.</summary>
    public static bool IsAtmegaX8(string type) =>
        type is Atmega328p or Atmega168 or Atmega88 or Atmega48 or Atmega48Original;

    private static Kind Tiny(AvrChipConfig chip) =>
        new(part => new AttinyX5Chip(chip, ClockHz(part), Fuses(part, chip)), "D1", "D0", "D2", false)
        {
            Clocks = AttinyX5Chip.Clocks, PartPin = AttinyX5Chip.PortPinName, Chip = chip,
        };

    public static IEnumerable<string> Types => Kinds.Keys;

    /// <summary>Whether <paramref name="type"/> is a microcontroller: a board or a bare chip.</summary>
    public static bool IsBoard(string type) => Kinds.ContainsKey(type);

    /// <summary>Whether <paramref name="type"/> runs an Intel HEX program: one of these, an Arduino Nano Every, or an ATmega4809.</summary>
    public static bool RunsHex(string type) => IsBoard(type) || Boards.XtParts.IsXt(type);

    /// <summary>Whether the part supplies power from its pins (a board) rather than taking it (a chip).</summary>
    public static bool SuppliesPower(string type) => Kinds[type].Supplies;

    /// <summary>Whether the part is an Arduino board whose 5V, 3V3, and GND pins supply the design: one of these, or an Arduino Nano
    /// Every.</summary>
    public static bool PowersDesign(string type) => IsBoard(type) && SuppliesPower(type) || Boards.XtParts.NanoEvery == type;

    /// <summary>The clocks a bare chip offers, the first its default; empty for a board.</summary>
    public static IReadOnlyList<long> Clocks(string type) => Kinds[type].Clocks;

    /// <summary>The microcontroller of a board or bare chip, for assembling its programs.</summary>
    public static AvrChipConfig Chip(string type) => Kinds[type].Chip;

    /// <summary>Assembles a program for the microcontroller of a board or bare chip, an ATmega4809's too.</summary>
    public static UBoardSim.Avr.AssemblyResult Assemble(string type, string source, Func<string, byte[]?>? readFile = null) =>
        Boards.XtParts.IsXt(type) ? Atmega4809.Assemble(source, readFile) : Chip(type).Assemble(source, readFile);

    public static AvrBoard Create(string type) => Kinds[type].Create(new PartInstance { Id = "", Type = type });

    public static AvrBoard Create(PartInstance part) => Kinds[part.Type].Create(part);

    /// <summary>The board pins of the SPI's MOSI and SCK lines.</summary>
    public static (string Mosi, string Sck) SpiPins(string type) => (Kinds[type].Mosi, Kinds[type].Sck);

    /// <summary>The board pin of the SPI's MISO line.</summary>
    public static string MisoPin(string type) => Kinds[type].Miso;

    /// <summary>The part's pin for the board's pin <paramref name="boardPin"/> (an Arduino pin name).</summary>
    public static string PartPin(string type, string boardPin) =>
        Kinds.TryGetValue(type, out var kind) ? kind.PartPin(boardPin) : boardPin;

    /// <summary>The bare chip's clock frequency: its setting, or the chip's default (16 MHz for the ATmega328P, 8 MHz
    /// for an ATtiny).</summary>
    public static long ClockHz(PartInstance part) =>
        null != part.Params && part.Params.TryGetValue(ClockParam, out var value) &&
        System.Text.Json.JsonValueKind.Number == value.ValueKind && 0 < value.GetDouble()
            ? (long)value.GetDouble()
            : Kinds.TryGetValue(part.Type, out var kind) && 0 < kind.Clocks.Count ? kind.Clocks[0] : 16_000_000;

    /// <summary>
    /// A bare chip's fuses: its fuse settings, each defaulting to the chip's. A design without a low fuse setting takes
    /// it from its clock setting, as before the fuses chose the clock (<see cref="DefaultLowFuse"/>).
    /// </summary>
    public static AvrFuses Fuses(PartInstance part, AvrChipConfig chip)
    {
        var defaults = chip.DefaultFuses;
        byte? Byte(string name) =>
            null != part.Params && part.Params.TryGetValue(name, out var value)
                && System.Text.Json.JsonValueKind.Number == value.ValueKind && value.GetDouble() is >= 0 and <= 255
                ? (byte)value.GetDouble()
                : null;
        return defaults with
        {
            Low = Byte(LowFuseParam) ?? DefaultLowFuse(part),
            High = Byte(HighFuseParam) ?? defaults.High,
            Extended = Byte(ExtendedFuseParam) ?? defaults.Extended,
            Lock = Byte(LockBitsParam) ?? defaults.Lock,
        };
    }

    /// <summary>The low fuse of a design without a low fuse setting, from its clock setting: on the ATmega328P family,
    /// 8 MHz is the internal oscillator (0xE2), 1 MHz the same divided by 8 (0x62), and any other frequency a crystal
    /// (0xFF); on the ATtiny chips, <see cref="AttinyX5Chip.LowFuse"/>, <see cref="AttinyX4Chip.LowFuse"/>, and
    /// <see cref="AttinyX313Chip.LowFuse"/>.</summary>
    public static byte DefaultLowFuse(PartInstance part) =>
        IsAttinyX5(part.Type) ? AttinyX5Chip.LowFuse(ClockHz(part))
        : IsAttinyX4(part.Type) ? AttinyX4Chip.LowFuse(ClockHz(part))
        : IsAttinyX313(part.Type) ? AttinyX313Chip.LowFuse(ClockHz(part))
        : ClockHz(part) switch
        {
            8_000_000 => (byte)0xE2,
            1_000_000 => (byte)0x62,
            _ => (byte)0xFF,
        };

    /// <summary>A frequency as the properties list shows it: "16 MHz".</summary>
    public static string ClockText(long hertz) =>
        (hertz / 1e6).ToString("0.###", CultureInfo.InvariantCulture) + " MHz";
}
