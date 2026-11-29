// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Boards;

namespace UBoardSim.Circuit.Simulation;

/// <summary>The microcontroller boards a design can hold: the simulated board for each part type, and its SPI pins.</summary>
public static class BoardKinds
{
    private static readonly Dictionary<string, (Func<AvrBoard> Create, string Mosi, string Sck)> Kinds = new()
    {
        ["arduino-uno-r3"] = (() => new ArduinoUno(), "D11", "D13"),
        ["arduino-mega-2560"] = (() => new ArduinoMega2560(), "D51", "D52"),
        ["arduino-nano"] = (() => new ArduinoNano(), "D11", "D13"),
    };

    public static IEnumerable<string> Types => Kinds.Keys;

    public static bool IsBoard(string type) => Kinds.ContainsKey(type);

    public static AvrBoard Create(string type) => Kinds[type].Create();

    /// <summary>The board pins of the SPI's MOSI and SCK lines.</summary>
    public static (string Mosi, string Sck) SpiPins(string type) => (Kinds[type].Mosi, Kinds[type].Sck);
}
