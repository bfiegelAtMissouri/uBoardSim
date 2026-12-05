// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using System.Globalization;
using UBoardSim.Core.Boards;

namespace UBoardSim.Circuit.Simulation;

/// <summary>
/// The microcontrollers a design can hold: the Arduino boards, which supply 5 V and 3.3 V from their pins, and the
/// bare ATmega328P chip, which runs from the supply wired to its VCC. For each: the simulated board for a part, the
/// part's pin for each of the board's pins (the chip's pins have the datasheet's names, PD0 for the Arduino core's
/// D0), and its SPI pins.
/// </summary>
public static class BoardKinds
{
    private sealed record Kind(Func<PartInstance, AvrBoard> Create, string Mosi, string Miso, string Sck, bool Supplies);

    /// <summary>The part type of the bare ATmega328P.</summary>
    public const string Atmega328p = "atmega328p";

    /// <summary>The bare chip's clock-frequency setting, in hertz.</summary>
    public const string ClockParam = "clock";

    private static readonly Dictionary<string, Kind> Kinds = new()
    {
        ["arduino-uno-r3"] = new(_ => new ArduinoUno(), "D11", "D12", "D13", true),
        ["arduino-mega-2560"] = new(_ => new ArduinoMega2560(), "D51", "D50", "D52", true),
        ["arduino-nano"] = new(_ => new ArduinoNano(), "D11", "D12", "D13", true),
        [Atmega328p] = new(part => new Atmega328pChip(ClockHz(part)), "D11", "D12", "D13", false),
    };

    public static IEnumerable<string> Types => Kinds.Keys;

    /// <summary>Whether <paramref name="type"/> is a microcontroller: a board or a bare chip.</summary>
    public static bool IsBoard(string type) => Kinds.ContainsKey(type);

    /// <summary>Whether the part supplies power from its pins (a board) rather than taking it (a chip).</summary>
    public static bool SuppliesPower(string type) => Kinds[type].Supplies;

    public static AvrBoard Create(string type) => Kinds[type].Create(new PartInstance { Id = "", Type = type });

    public static AvrBoard Create(PartInstance part) => Kinds[part.Type].Create(part);

    /// <summary>The board pins of the SPI's MOSI and SCK lines.</summary>
    public static (string Mosi, string Sck) SpiPins(string type) => (Kinds[type].Mosi, Kinds[type].Sck);

    /// <summary>The board pin of the SPI's MISO line.</summary>
    public static string MisoPin(string type) => Kinds[type].Miso;

    /// <summary>The part's pin for the board's pin <paramref name="boardPin"/> (an Arduino pin name).</summary>
    public static string PartPin(string type, string boardPin) =>
        Atmega328p == type ? Atmega328pChip.PortPinName(boardPin) : boardPin;

    /// <summary>The bare chip's clock frequency: its setting, or 16 MHz.</summary>
    public static long ClockHz(PartInstance part) =>
        null != part.Params && part.Params.TryGetValue(ClockParam, out var value) &&
        System.Text.Json.JsonValueKind.Number == value.ValueKind && 0 < value.GetDouble()
            ? (long)value.GetDouble()
            : 16_000_000;

    /// <summary>A frequency as the properties list shows it: "16 MHz".</summary>
    public static string ClockText(long hertz) =>
        (hertz / 1e6).ToString("0.###", CultureInfo.InvariantCulture) + " MHz";
}
