// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Circuit.Boards;

/// <summary>The part types of the boards a design can hold whose chip has the AVRxt core (megaAVR 0-series).</summary>
public static class XtParts
{
    /// <summary>The Arduino Nano Every (ATmega4809).</summary>
    public const string NanoEvery = "arduino-nano-every";

    /// <summary>Whether <paramref name="type"/> is one of these boards.</summary>
    public static bool IsXt(string type) => NanoEvery == type;
}
