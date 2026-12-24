// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: AVR Instruction Set Manual (Microchip document DS40002198B), "Instruction Set Summary" and the cycles of each
// instruction on AVRe, AVRe+, and AVRxt.

namespace UBoardSim.Avr;

/// <summary>
/// What differs between the AVR cores: where the I/O registers are in the data space, and the cycles of the instructions
/// that move data to memory or change the program flow. Every other instruction takes the same cycles on each. A cycle count
/// is for a program counter of 16 bits; one of 22 bits adds a cycle to the instructions that push or pop it.
/// </summary>
public sealed record AvrCore
{
    /// <summary>The core of the chips to the ATmega328P's and ATmega2560's time (avr-gcc's avr25, avr4, avr5, and avr6).
    /// </summary>
    public static readonly AvrCore Classic = new()
    {
        IoBase = 0x20,
        LoadDirectCycles = 2, StoreCycles = 2, PushCycles = 2, SetBitCycles = 2,
        CallCycles = 4, RelativeCallCycles = 3, ExtendedCallCycles = 4,
        InterruptEntryCycles = 4, WakeUpCycles = 4, InterruptClearsEnable = true,
    };

    /// <summary>The core of the megaAVR 0-series, the tinyAVR 0-, 1-, and 2-series, and the AVR Dx families (avr-gcc's
    /// avrxmega3, avrxmega2, and avrxmega4). R0 to R31 are not in its data space, whose address 0 is I/O address 0.</summary>
    public static readonly AvrCore Xt = new()
    {
        IoBase = 0,
        LoadDirectCycles = 3, StoreCycles = 1, PushCycles = 1, SetBitCycles = 1,
        CallCycles = 3, RelativeCallCycles = 2, ExtendedCallCycles = 3,
        InterruptEntryCycles = 2, WakeUpCycles = 5, InterruptEnableWait = true,
    };

    /// <summary>The data address of I/O address 0: 0x20 where R0 to R31 come first in the data space, otherwise 0.</summary>
    public required int IoBase { get; init; }

    /// <summary>LDS's cycles.</summary>
    public required int LoadDirectCycles { get; init; }

    /// <summary>ST's and STD's cycles, in all their forms.</summary>
    public required int StoreCycles { get; init; }

    public required int PushCycles { get; init; }

    /// <summary>SBI's and CBI's cycles.</summary>
    public required int SetBitCycles { get; init; }

    public required int CallCycles { get; init; }

    /// <summary>RCALL's and ICALL's cycles.</summary>
    public required int RelativeCallCycles { get; init; }

    /// <summary>EICALL's cycles, which only a core with a 22-bit program counter has.</summary>
    public required int ExtendedCallCycles { get; init; }

    /// <summary>The cycles from the end of an instruction to the first one at the interrupt's vector.</summary>
    public required int InterruptEntryCycles { get; init; }

    /// <summary>The cycles that an interrupt which wakes the CPU takes longer.</summary>
    public required int WakeUpCycles { get; init; }

    /// <summary>Whether taking an interrupt clears SREG's I bit.</summary>
    public bool InterruptClearsEnable { get; init; }

    /// <summary>Whether changing SREG's I bit by an I/O write takes a cycle more.</summary>
    public bool InterruptEnableWait { get; init; }

    /// <summary>What to add to an I/O register's data address to get its address on the classic core.</summary>
    internal int AddressOffset => Classic.IoBase - IoBase;
}
