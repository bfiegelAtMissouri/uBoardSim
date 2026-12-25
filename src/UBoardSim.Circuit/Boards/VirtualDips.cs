// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Boards;

/// <summary>The bare chips that are made in no DIP, on breakouts for the breadboard: a QFN's pins in two rows, with a leg for the ground pad under
/// the chip at the end of each.</summary>
public static class VirtualDips
{
    /// <summary>Whether <paramref name="type"/> is a virtual DIP of a microcontroller.</summary>
    public static bool Is(string type) => PicoParts.IsBareChip(type) || null != BareEspChip.Of(type);

    /// <summary>The number of pins of the chip's package, a QFN, without the ground pad.</summary>
    public static int PackagePins(string type) => type switch
    {
        PicoParts.Rp2040 => 56,
        PicoParts.Rp2350 => 60,
        _ => BareEspChip.Of(type)?.Pins.Count ?? throw new ArgumentException($"{type} is not a virtual DIP.", nameof(type)),
    };

    /// <summary>The number on the package of the pin at <paramref name="index"/> among the definition's: the ground pad's follows the last
    /// pin's.</summary>
    public static int PackagePinNumber(string type, int index)
    {
        int pins = PackagePins(type), side = pins / 2;
        return side > index ? index + 1 : side + 2 <= index ? index - 1 : pins + 1;
    }
}
