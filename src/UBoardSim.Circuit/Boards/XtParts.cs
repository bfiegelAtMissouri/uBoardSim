// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Core.Peripherals.Xt;

namespace UBoardSim.Circuit.Boards;

/// <summary>The part types a design can hold whose chip has the AVRxt core (megaAVR 0-series): a board, and the bare chip.</summary>
public static class XtParts
{
    /// <summary>The Arduino Nano Every (ATmega4809).</summary>
    public const string NanoEvery = "arduino-nano-every";

    /// <summary>The bare ATmega4809 in its 40-pin DIP.</summary>
    public const string Atmega4809 = "atmega4809";

    /// <summary>Its fuses, as a part's parameters.</summary>
    public const string OscillatorFuseParam = "osccfg", BrownOutFuseParam = "bodcfg", WatchdogFuseParam = "wdtcfg", SystemFuse0Param = "syscfg0",
        SystemFuse1Param = "syscfg1";

    /// <summary>The pins of the DIP, pin 1 first (data sheet, section 3.3). PB0 to PB5, PC6, and PC7 of the 48-pin chip have none.</summary>
    public static readonly IReadOnlyList<string> Atmega4809Pins =
    [
        "PC0", "PC1", "PC2", "PC3", "VDD", "GND", "PC4", "PC5", "PD0", "PD1", "PD2", "PD3", "PD4", "PD5", "PD6", "PD7", "AVDD", "GND2", "PE0", "PE1",
        "PE2", "PE3", "PF0", "PF1", "PF2", "PF3", "PF4", "PF5", "PF6", "UPDI", "VDD2", "GND3", "PA0", "PA1", "PA2", "PA3", "PA4", "PA5", "PA6", "PA7",
    ];

    /// <summary>Whether <paramref name="type"/> is one of these.</summary>
    public static bool IsXt(string type) => type is NanoEvery or Atmega4809;

    /// <summary>The fuses of a bare chip in a design: the factory's where the part has none.</summary>
    public static XtFuses Fuses(PartInstance part)
    {
        var factory = new XtFuses();
        byte Fuse(string name, byte value) => (byte)Math.Clamp(Simulation.CircuitSimulation.Param(part, name, value), 0, 255);
        return factory with
        {
            Osccfg = Fuse(OscillatorFuseParam, factory.Osccfg), Bodcfg = Fuse(BrownOutFuseParam, factory.Bodcfg), Wdtcfg = Fuse(WatchdogFuseParam, factory.Wdtcfg),
            Syscfg0 = Fuse(SystemFuse0Param, factory.Syscfg0), Syscfg1 = Fuse(SystemFuse1Param, factory.Syscfg1),
        };
    }
}
