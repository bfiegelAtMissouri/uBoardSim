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

    /// <summary>A bare RP2040 on a breakout for the breadboard, its 56 pins in two rows (a virtual DIP: no such package is made).
    /// </summary>
    public const string Rp2040 = "rp2040-virtual-dip";

    /// <summary>A bare RP2350A on a breakout for the breadboard, its 60 pins in two rows (a virtual DIP).</summary>
    public const string Rp2350 = "rp2350-virtual-dip";

    /// <summary>The number on the package of the pin at <paramref name="index"/> among a bare chip's virtual DIP's: the ground pad under the
    /// chip, whose number follows the last pin's, has a leg at the end of each side.</summary>
    public static int PackagePinNumber(string type, int index)
    {
        int pins = PackagePins(type), side = pins / 2;
        return side > index ? index + 1 : side + 2 <= index ? index - 1 : pins + 1;
    }

    /// <summary>The number of pins of a bare chip's package, a QFN, without the ground pad.</summary>
    public static int PackagePins(string type) => Rp2040 == type ? 56 : 60;

    /// <summary>Whether <paramref name="type"/> is a bare chip.</summary>
    public static bool IsBareChip(string type) => Rp2040 == type || Rp2350 == type;

    /// <summary>Whether <paramref name="type"/> is a Raspberry Pi board or a bare chip, which runs a UF2 file.</summary>
    public static bool IsPico(string type) => IsBoard(type) || IsBareChip(type);

    /// <summary>Whether <paramref name="type"/> is a Raspberry Pi board.</summary>
    public static bool IsBoard(string type) => Pico == type || Pico2 == type;

    /// <summary>The board a part type is.</summary>
    public static PicoModel Model(string type) => type switch
    {
        Pico or Rp2040 => PicoModel.Pico,
        Pico2 or Rp2350 => PicoModel.Pico2,
        _ => throw new ArgumentException($"{type} is not a Raspberry Pi board.", nameof(type)),
    };

    /// <summary>The chip on a board, as messages name it.</summary>
    public static string ChipName(PicoModel model) => PicoModel.Pico == model ? "RP2040" : "RP2350";

    /// <summary>The GPIOs on the board's header: GP0 to GP22 and GP26 to GP28. GP23 to GP25 and GP29 are used on the
    /// board (the regulator's mode, VBUS sense, the LED, and VSYS / 3).</summary>
    public static readonly IReadOnlyList<int> HeaderGpios = [.. Enumerable.Range(0, 23), 26, 27, 28];
}
