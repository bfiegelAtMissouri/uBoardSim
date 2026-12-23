// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), "Reset and Interrupt Handling".

using System.Numerics;

namespace UBoardSim.Avr;

/// <summary>An interrupt source: its vector, and the enable and flag bits that decide whether it waits to be taken.</summary>
public sealed record AvrInterruptConfig
{
    /// <summary>The vector's program-memory word address (for the ATmega328P, twice the vector number).</summary>
    public required byte Address { get; init; }

    public required ushort EnableRegister { get; init; }

    public required byte EnableMask { get; init; }

    public required ushort FlagRegister { get; init; }

    public required byte FlagMask { get; init; }

    /// <summary>Taking the interrupt leaves its flag, which the peripheral or the program clears (RXC until the byte is
    /// read, TWINT until the program writes 1).</summary>
    public bool KeepsFlag { get; init; }

    /// <summary>What else the chip does as the interrupt is taken, or null.</summary>
    public Action? OnTaken { get; init; }

    /// <summary>The flag bit is active when clear instead of when set.</summary>
    public bool InverseFlag { get; init; }
}

/// <summary>
/// A chip's interrupt sources. An interrupt waits while its enable bit and its flag are both active in their registers, or
/// while a low level asks for it (<see cref="SetLevel"/>); there is no other record of it. The lowest vector comes first.
/// </summary>
public sealed class AvrInterrupts(IAvrBus bus) : IAvrInterruptUnit
{
    /// <summary>Enough vectors for the ATmega2560.</summary>
    private const int MostVectors = 128;

    private readonly AvrInterruptConfig?[] sources = new AvrInterruptConfig?[MostVectors];

    /// <summary>One bit for each vector address whose interrupt waits: the first 64 addresses, and the next 64.</summary>
    private ulong waitingLow, waitingHigh;

    /// <summary>The vector addresses whose low level asks for the interrupt.</summary>
    private readonly bool[] levels = new bool[MostVectors];

    /// <summary>The vector address of the interrupt to take first, or -1 when none waits.</summary>
    public int Next => 0 != waitingLow ? BitOperations.TrailingZeroCount(waitingLow)
        : 0 != waitingHigh ? 64 + BitOperations.TrailingZeroCount(waitingHigh) : -1;

    /// <summary>Raised when <see cref="Raise"/> sets a flag that was clear: a positive edge of the flag, which is what starts
    /// an auto-triggered ADC conversion.</summary>
    public event Action<AvrInterruptConfig>? Raised;

    /// <summary>Adds a source, and returns it. A vector has one, which the ports whose pins share it (the ATmega2560's PE0
    /// and port J) both get.</summary>
    public AvrInterruptConfig Add(AvrInterruptConfig source)
    {
        if (sources[source.Address] is { } present)
        {
            if (present == source)
            {
                return present;
            }
            throw new InvalidOperationException($"The vector at 0x{source.Address:X} already has an interrupt.");
        }
        sources[source.Address] = source;
        void Changed() => Update(source);
        bus.Watch(source.FlagRegister, Changed);
        if (source.EnableRegister != source.FlagRegister)
        {
            bus.Watch(source.EnableRegister, Changed);
        }
        Changed();
        return source;
    }

    /// <summary>Sets a source's flag, as its event does.</summary>
    public void Raise(AvrInterruptConfig source)
    {
        bool wasActive = FlagActive(source);
        StoreFlag(source, true);
        if (!wasActive)
        {
            Raised?.Invoke(source);
        }
    }

    /// <summary>Clears a source's flag.</summary>
    public void Clear(AvrInterruptConfig source) => StoreFlag(source, false);

    /// <summary>Clears a source's flag if <paramref name="written"/>, which an instruction wrote to its register, has a 1
    /// there.</summary>
    public void ClearWritten(AvrInterruptConfig source, byte written)
    {
        if (0 != (written & source.FlagMask))
        {
            Clear(source);
        }
    }

    /// <summary>Says whether a low level asks for the interrupt, which has no flag then.</summary>
    public void SetLevel(AvrInterruptConfig source, bool active)
    {
        if (levels[source.Address] != active)
        {
            levels[source.Address] = active;
            Update(source);
        }
    }

    int IAvrInterruptUnit.Waiting(bool enabled) => enabled ? Next : -1;

    /// <summary>The CPU takes the interrupt at a vector address: its flag clears, unless it keeps it.</summary>
    void IAvrInterruptUnit.Enter(AvrCpu cpu, int address)
    {
        AvrInterrupt.Raise(cpu, address);
        var source = sources[address]!;
        if (!source.KeepsFlag)
        {
            Clear(source);
        }
        source.OnTaken?.Invoke();
    }

    /// <summary>RETI sets I.</summary>
    void IAvrInterruptUnit.Leave(AvrCpu cpu) => cpu.SREG |= 0x80;

    private bool FlagActive(AvrInterruptConfig source) => source.InverseFlag == (0 == (bus.Peek(source.FlagRegister) & source.FlagMask));

    private void StoreFlag(AvrInterruptConfig source, bool active)
    {
        byte value = bus.Peek(source.FlagRegister);
        bus.Poke(source.FlagRegister, (byte)(active != source.InverseFlag ? value | source.FlagMask : value & ~source.FlagMask));
    }

    private void Update(AvrInterruptConfig source)
    {
        bool waits = 0 != (bus.Peek(source.EnableRegister) & source.EnableMask) && (levels[source.Address] || FlagActive(source));
        ref ulong waiting = ref 64 > source.Address ? ref waitingLow : ref waitingHigh;
        ulong bit = 1UL << (source.Address & 63);
        waiting = waits ? waiting | bit : waiting & ~bit;
    }
}
