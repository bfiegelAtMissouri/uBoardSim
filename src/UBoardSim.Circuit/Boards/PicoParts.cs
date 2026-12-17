// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Boards;

/// <summary>The part types of the Raspberry Pi boards a design can hold, and the board each one is.</summary>
public static class PicoParts
{
    /// <summary>The Raspberry Pi Pico (RP2040).</summary>
    public const string Pico = "raspberry-pi-pico";

    /// <summary>The Raspberry Pi Pico 2 (RP2350A).</summary>
    public const string Pico2 = "raspberry-pi-pico-2";

    /// <summary>Whether <paramref name="type"/> is a Raspberry Pi board.</summary>
    public static bool IsPico(string type) => Pico == type || Pico2 == type;

    /// <summary>The board a part type is.</summary>
    public static PicoModel Model(string type) => type switch
    {
        Pico => PicoModel.Pico,
        Pico2 => PicoModel.Pico2,
        _ => throw new ArgumentException($"{type} is not a Raspberry Pi board.", nameof(type)),
    };

    /// <summary>The chip on a board, as messages name it.</summary>
    public static string ChipName(PicoModel model) => PicoModel.Pico == model ? "RP2040" : "RP2350";

    /// <summary>The GPIOs on the board's header: GP0 to GP22 and GP26 to GP28. GP23 to GP25 and GP29 are used on the
    /// board (the regulator's mode, VBUS sense, the LED, and VSYS / 3).</summary>
    public static readonly IReadOnlyList<int> HeaderGpios = [.. Enumerable.Range(0, 23), 26, 27, 28];
}
