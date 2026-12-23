// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Core.Peripherals;

/// <summary>What a register that does not store all of its bits has: the bits an instruction can write (the others ignore the
/// write), its value after a reset where no peripheral gives it one, and, in a reserved register that stores nothing, the bits
/// that always read 1.</summary>
public readonly record struct AvrRegisterBits(byte Writable, byte AtReset = 0, byte FixedOnes = 0);

/// <summary>The registers of each part that lack bits, by data address. A register that is not in a part's table has all
/// eight, or its peripheral decides.</summary>
public static class AvrRegisterBitsConfigs
{
    /// <summary>The ATmega328P's, as one measured (tools/measurements/m328_audit). Its reserved addresses store nothing, but for
    /// bit 0 of 0x5B; PRR stores its reserved bit 4 (so it is not here).</summary>
    public static readonly IReadOnlyDictionary<int, AvrRegisterBits> Atmega328P = Table(
        reserved:
        [
            (0x20, 0x22), (0x2C, 0x34), (0x38, 0x3A), (0x49, 0x49), (0x4F, 0x4F), (0x52, 0x52), (0x56, 0x56), (0x58, 0x5A),
            (0x5C, 0x5C), (0x62, 0x63), (0x65, 0x65), (0x67, 0x67), (0x6A, 0x6A), (0x71, 0x77), (0x7D, 0x7D), (0x83, 0x83),
            (0x8C, 0xAF), (0xB5, 0xB5), (0xB7, 0xB7), (0xBE, 0xBF), (0xC3, 0xC3), (0xC7, 0xFF),
        ],
        new()
        {
            [0x3D] = new(0x03), // EIMSK
            [0x42] = new(0x03), // EEARH
            [0x44] = new(0xF3), // TCCR0A
            [0x45] = new(0xCF), // TCCR0B
            [0x53] = new(0x0F), // SMCR
            [0x5B] = new(0x01), // reserved
            [0x68] = new(0x07), // PCICR
            [0x69] = new(0x0F), // EICRA
            [0x6C] = new(0x7F), // PCMSK1
            [0x6E] = new(0x07), // TIMSK0
            [0x6F] = new(0x27), // TIMSK1
            [0x70] = new(0x07), // TIMSK2
            [0x7B] = new(0x47), // ADCSRB
            [0x7C] = new(0xEF), // ADMUX
            [0x7E] = new(0x3F), // DIDR0
            [0x7F] = new(0x03), // DIDR1
            [0x80] = new(0xF3), // TCCR1A
            [0x81] = new(0xDF), // TCCR1B
            [0xB0] = new(0xF3), // TCCR2A
            [0xB1] = new(0xCF), // TCCR2B
            [0xBC] = new(0xFD), // TWCR
            [0xBD] = new(0xFE), // TWAMR
            [0xC5] = new(0x0F), // UBRR0H
        });

    /// <summary>The ATtiny2313A and 4313's, as an ATtiny2313A measured (tools/measurements/t2313_audit). I/O 0x1F, which the
    /// datasheet reserves, reads 1 from a reset until the first write, of any value.</summary>
    public static readonly IReadOnlyDictionary<int, AvrRegisterBits> AttinyX313 = Table(
        reserved: [],
        new()
        {
            [0x21] = new(0x03), // DIDR
            [0x22] = new(0x0F), // UBRRH
            [0x24] = new(0x07), // PCMSK1
            [0x25] = new(0x7F), // PCMSK2
            [0x26] = new(0x0F), // PRR
            [0x3F] = new(0x00, AtReset: 0x01), // I/O 0x1F
            [0x4E] = new(0xDF), // TCCR1B
            [0x4F] = new(0xF3), // TCCR1A
            [0x50] = new(0xF3), // TCCR0A
            [0x53] = new(0xCF), // TCCR0B
            [0x59] = new(0xEF), // TIMSK
            [0x5B] = new(0xF8), // GIMSK
        });

    /// <summary>The ATtiny25/45/85's, as an ATtiny85 measured (tools/measurements/t85_audit).</summary>
    public static readonly IReadOnlyDictionary<int, AvrRegisterBits> AttinyX5 = Table(
        reserved: [(0x20, 0x22), (0x29, 0x2C), (0x39, 0x3B), (0x56, 0x56), (0x5C, 0x5C)],
        new()
        {
            [0x34] = new(0x3F), // DIDR0
            [0x35] = new(0x3F), // PCMSK
            [0x3F] = new(0x01), // EEARH
            [0x40] = new(0x0F), // PRR
            [0x43] = new(0x03), // DTPS1
            [0x47] = new(0x87), // PLLCSR
            [0x4A] = new(0xF3), // TCCR0A
            [0x53] = new(0xCF), // TCCR0B
            [0x59] = new(0x7E), // TIMSK
            [0x5B] = new(0x60), // GIMSK
            [0x5E] = new(0x03), // SPH
        });

    /// <summary>The ATtiny24/44/84's, as an ATtiny84A measured (tools/measurements/t84_audit).</summary>
    public static readonly IReadOnlyDictionary<int, AvrRegisterBits> AttinyX4 = Table(
        reserved: [(0x22, 0x22), (0x29, 0x2A), (0x31, 0x31)],
        new()
        {
            [0x20] = new(0x0F), // PRR
            [0x2C] = new(0x27), // TIMSK1
            [0x3F] = new(0x01), // EEARH
            [0x40] = new(0x0F), // PCMSK1
            [0x4E] = new(0xDF), // TCCR1B
            [0x4F] = new(0xF3), // TCCR1A
            [0x50] = new(0xF3), // TCCR0A
            [0x53] = new(0xCF), // TCCR0B
            [0x59] = new(0x07), // TIMSK0
            [0x5B] = new(0x70), // GIMSK
            [0x5E] = new(0x03), // SPH
        });

    /// <summary>The ATmega2560's, as one measured (tools/measurements/m2560_audit). Its reserved addresses store nothing.</summary>
    public static readonly IReadOnlyDictionary<int, AvrRegisterBits> Atmega2560 = Table(
        reserved:
        [
            (0x49, 0x49), (0x4E, 0x4F), (0x56, 0x56), (0x58, 0x5A), (0x62, 0x63), (0x67, 0x67), (0x76, 0x77),
            (0x83, 0x83), (0x8E, 0x8F), (0x93, 0x93), (0x9E, 0x9F), (0xA3, 0xA3), (0xAE, 0xAF), (0xB5, 0xB5),
            (0xB7, 0xB7), (0xBE, 0xBF), (0xC3, 0xC3), (0xC7, 0xC7), (0xCB, 0xCB), (0xCF, 0xCF), (0xD3, 0xD3),
            (0xD7, 0xFF), (0x10C, 0x11F), (0x123, 0x123), (0x12E, 0x12F), (0x133, 0x133), (0x137, 0x1FF),
        ],
        new()
        {
            [0x42] = new(0x0F), // EEARH
            [0x44] = new(0xF3), // TCCR0A
            [0x45] = new(0xCF), // TCCR0B
            [0x52] = new(0x00, FixedOnes: 0x80), // reserved
            [0x53] = new(0x0F), // SMCR
            [0x64] = new(0xEF), // PRR0
            [0x65] = new(0x3F), // PRR1
            [0x68] = new(0x07), // PCICR
            [0x6E] = new(0x07), // TIMSK0
            [0x6F] = new(0x2F), // TIMSK1
            [0x70] = new(0x07), // TIMSK2
            [0x71] = new(0x2F), // TIMSK3
            [0x72] = new(0x2F), // TIMSK4
            [0x73] = new(0x2F), // TIMSK5
            [0x75] = new(0x87), // XMCRB
            [0x7B] = new(0x4F), // ADCSRB
            [0x7F] = new(0x03), // DIDR1
            [0x81] = new(0xDF), // TCCR1B
            [0x91] = new(0xDF), // TCCR3B
            [0xA1] = new(0xDF), // TCCR4B
            [0xB0] = new(0xF3), // TCCR2A
            [0xB1] = new(0xCF), // TCCR2B
            [0xBC] = new(0xFD), // TWCR
            [0xBD] = new(0xFE), // TWAMR
            [0xC5] = new(0x0F), // UBRR0H
            [0xCD] = new(0x0F), // UBRR1H
            [0xD5] = new(0x0F), // UBRR2H
            [0x121] = new(0xDF), // TCCR5B
            [0x135] = new(0x0F), // UBRR3H
        });

    /// <summary>Adds the ranges of <paramref name="reserved"/> addresses, first to last, which store nothing.</summary>
    private static Dictionary<int, AvrRegisterBits> Table((int First, int Last)[] reserved, Dictionary<int, AvrRegisterBits> registers)
    {
        foreach (var (first, last) in reserved)
        {
            for (int address = first; last >= address; ++address)
            {
                registers.Add(address, new(0));
            }
        }
        return registers;
    }
}
