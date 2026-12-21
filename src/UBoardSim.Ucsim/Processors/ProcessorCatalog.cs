// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The processors uCSim lists, in the selector's order: the 68HC11, which runs, then the processors of uBoardSim's
/// boards that are to follow on the same cores (GAPS.md, U1), listed but not yet available: the ATmega328P next, then
/// the ESP32-C3's RISC-V core and the RP2040's Cortex-M0+.
/// </summary>
public static class ProcessorCatalog
{
    /// <summary>The processor uCSim starts with.</summary>
    public const string DefaultId = "hc11";

    public static IReadOnlyList<ProcessorInfo> All { get; } =
    [
        Hc11Processor.Description,
        new("avr", "ATmega328P (AVR)", "AVR CPU", "The 8-bit AVR core of the ATmega328P (Arduino Uno and Nano).", Available: false),
        new("rv32imc", "ESP32-C3 (RISC-V)", "RV32IMC CPU", "The 32-bit RISC-V core (RV32IMC) of the ESP32-C3.", Available: false),
        new("cortex-m0plus", "RP2040 (Cortex-M0+)", "Cortex-M0+ CPU", "The 32-bit Arm Cortex-M0+ core of the RP2040 (Raspberry Pi Pico).", Available: false),
    ];

    /// <summary>The processors that can be chosen now.</summary>
    public static IEnumerable<ProcessorInfo> Available => All.Where(p => p.Available);

    /// <summary>The processor with this id (case ignored), or null.</summary>
    public static ProcessorInfo? Find(string id) => All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A new processor of an available kind; null for an id that is not available.</summary>
    public static IProcessor? Create(string id) => Find(id) switch
    {
        { Id: Hc11Processor.Id } => new Hc11Processor(),
        _ => null,
    };
}
