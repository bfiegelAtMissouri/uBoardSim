// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Ucsim.Processors;

/// <summary>
/// The processors uCSim lists, in the selector's order: the 68HC11, the ATmega328P, and the ESP32-C3's RISC-V
/// core, then the one that is to follow (GAPS.md, U1), listed but not yet available: the RP2040's Cortex-M0+.
/// </summary>
public static class ProcessorCatalog
{
    /// <summary>The processor uCSim starts with.</summary>
    public const string DefaultId = "hc11";

    public static IReadOnlyList<ProcessorInfo> All { get; } =
    [
        Hc11Processor.Description,
        AvrProcessor.Description,
        RiscVProcessor.Description,
        ArmProcessor.Description,
    ];

    /// <summary>The processors that can be chosen now.</summary>
    public static IEnumerable<ProcessorInfo> Available => All.Where(p => p.Available);

    /// <summary>The processor with this id (case ignored), or null.</summary>
    public static ProcessorInfo? Find(string id) => All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>A new processor of an available kind; null for an id that is not available.</summary>
    public static IProcessor? Create(string id) => Find(id) switch
    {
        { Id: Hc11Processor.Id } => new Hc11Processor(),
        { Id: AvrProcessor.Id } => new AvrProcessor(),
        { Id: RiscVProcessor.Id } => new RiscVProcessor(),
        { Id: ArmProcessor.Id } => new ArmProcessor(),
        _ => null,
    };
}
