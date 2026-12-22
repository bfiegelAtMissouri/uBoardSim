// SPDX-License-Identifier: MIT
// Ported from avr8js, src/peripherals/eeprom.ts (https://github.com/wokwi/avr8js).
// Copyright (c) 2019-2025 Uri Shaked. C# port Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "EEPROM Data
// Memory" and the EECR register description.

using UBoardSim.Avr;

namespace UBoardSim.Core.Peripherals;

/// <summary>Storage for the EEPROM contents, so a host can keep them between runs.</summary>
public interface IEepromBackend
{
    byte ReadMemory(int address);

    /// <summary>Programs a byte. Programming can only clear bits; erasing sets them.</summary>
    void WriteMemory(int address, byte value);

    /// <summary>Erases a byte to 0xFF.</summary>
    void EraseMemory(int address);
}

/// <summary>EEPROM contents held in memory, erased (0xFF) at the start.</summary>
public sealed class EepromMemoryBackend : IEepromBackend
{
    public byte[] Memory { get; }

    public EepromMemoryBackend(int size)
    {
        Memory = new byte[size];
        Array.Fill(Memory, (byte)0xFF);
    }

    public byte ReadMemory(int address) => Memory[address];

    public void WriteMemory(int address, byte value) => Memory[address] &= value;

    public void EraseMemory(int address) => Memory[address] = 0xFF;
}

/// <summary>An EEPROM's interrupt vector, register addresses, size, and programming times.</summary>
public sealed record AvrEepromConfig
{
    /// <summary>The EEPROM ready interrupt vector (word address).</summary>
    public required byte EepromReadyInterrupt { get; init; }

    public required int EECR { get; init; }
    public required int EEDR { get; init; }
    public required int EEARL { get; init; }
    /// <summary>EEARH, or 0 for a part whose EEPROM addresses fit in EEARL (the ATtiny2313A/4313).</summary>
    public required int EEARH { get; init; }

    /// <summary>The EEPROM size in bytes; EEAR is masked to it.</summary>
    public required int Size { get; init; }

    /// <summary>
    /// Programming times in seconds, by EEPM1:0: erase and write (atomic), erase only, and write only (datasheet table
    /// "EEPROM Mode Bits"). The EEPROM is timed by the internal RC oscillator, so these do not depend on the CPU clock.
    /// </summary>
    public required double AtomicSeconds { get; init; }
    public required double EraseOnlySeconds { get; init; }
    public required double WriteOnlySeconds { get; init; }
}

/// <summary>The ATmega328P's EEPROM.</summary>
public static class AvrEepromConfigs
{
    public static readonly AvrEepromConfig Eeprom = new()
    {
        EepromReadyInterrupt = 0x2C,
        EECR = 0x3F,
        EEDR = 0x40,
        EEARL = 0x41,
        EEARH = 0x42,
        Size = 1024,
        AtomicSeconds = 3.4e-3,
        EraseOnlySeconds = 1.8e-3,
        WriteOnlySeconds = 1.8e-3,
    };
}

/// <summary>
/// The EEPROM: reading with EERE, and programming with the EEMPE then EEPE sequence in the three EEPM modes, with
/// the EEPROM ready interrupt.
/// </summary>
public sealed class AvrEeprom
{
    // EECR bits
    private const byte EERE = 1 << 0; // EEPROM Read Enable
    private const byte EEPE = 1 << 1; // EEPROM Write Enable
    private const byte EEMPE = 1 << 2; // EEPROM Master Write Enable
    private const byte EERIE = 1 << 3; // EEPROM Ready Interrupt Enable
    private const byte EEPM0 = 1 << 4; // EEPROM Programming Mode
    private const byte EEPM1 = 1 << 5;
    private const byte EEPM_MASK = EEPM0 | EEPM1;
    private const byte EECR_WRITE_MASK = EEPE | EEMPE | EERIE | EEPM0 | EEPM1;

    /// <summary>EEMPE clears itself this many cycles after it is written; EEPE must be written within them.</summary>
    private const int MasterWriteEnableCycles = 4;

    /// <summary>The CPU halts this many cycles after an EEPROM read, and after EEPE starts a write.</summary>
    private const int ReadHaltCycles = 4, WriteHaltCycles = 2;

    private readonly AvrCpu cpu;
    private readonly AvrRegister EECR;
    private readonly AvrRegister? EEARH;
    private readonly AvrRegister EEARL;
    private readonly AvrRegister EEDR;
    private readonly IEepromBackend backend;
    private readonly AvrEepromConfig config;

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly AvrInterruptConfig readyInterrupt;

    /// <summary>The cycle until which writing EEPE starts a write (EEMPE is set).</summary>
    private long writeEnabledCycles;

    /// <summary>The cycle on which the write in progress ends.</summary>
    private long writeCompleteCycles;

    public AvrEeprom(AvrCpu cpu, IEepromBackend backend, AvrEepromConfig? config = null, long freqHz = 16_000_000)
    {
        this.cpu = cpu;
        this.backend = backend;
        this.config = config ??= AvrEepromConfigs.Eeprom;
        var io = cpu.Io;
        EECR = io[config.EECR];
        EEARH = io.Find(config.EEARH);
        EEARL = io[config.EEARL];
        EEDR = io[config.EEDR];
        ClockHz = () => freqHz;
        readyInterrupt = new AvrInterruptConfig
        {
            Address = config.EepromReadyInterrupt, FlagRegister = (ushort)config.EECR, FlagMask = EEPE,
            EnableRegister = (ushort)config.EECR, EnableMask = EERIE, Constant = true, InverseFlag = true,
        };

        EECR.OnWrite(eecr =>
        {
            byte oldValue = EECR.Value;
            int high = EEARH?.Value ?? 0;
            int address = ((high << 8) | EEARL.Value) & (config.Size - 1);
            bool writing = WriteInProgress;

            // While a write is in progress (EEPE set), writes to EEPM are ignored.
            byte writeMask = writing ? (byte)(EECR_WRITE_MASK & ~EEPM_MASK) : EECR_WRITE_MASK;
            EECR.Value = (byte)((oldValue & ~writeMask) | (eecr & writeMask));
            if (writing)
            {
                EECR.Set(EEPE);
            }
            cpu.UpdateInterruptEnable(readyInterrupt, eecr);

            if (0 != (eecr & EERE))
            {
                cpu.ClearInterrupt(readyInterrupt);
                if (writing)
                {
                    // While a write is in progress, the EEPROM cannot be read.
                    EECR.Set(EEPE);
                    return;
                }
            }

            if (0 != (eecr & EEMPE))
            {
                writeEnabledCycles = cpu.Cycles + MasterWriteEnableCycles;
                cpu.Events.Add(() => EECR.Clear(EEMPE), MasterWriteEnableCycles);
            }

            // Read
            if (0 != (eecr & EERE))
            {
                EEDR.Value = backend.ReadMemory(address);
                cpu.Cycles += ReadHaltCycles;
                return;
            }

            // Write
            if (0 != (eecr & EEPE))
            {
                // If EEMPE is zero, setting EEPE has no effect.
                if (cpu.Cycles >= writeEnabledCycles)
                {
                    if (!writing)
                    {
                        EECR.Clear(EEPE);
                    }
                    return;
                }
                if (writing)
                {
                    return;
                }

                byte eedr = EEDR.Value;
                byte mode = (byte)(EECR.Value & EEPM_MASK);
                double seconds;
                switch (mode)
                {
                    case 0:
                        backend.EraseMemory(address);
                        backend.WriteMemory(address, eedr);
                        seconds = config.AtomicSeconds;
                        break;
                    case EEPM0:
                        backend.EraseMemory(address);
                        seconds = config.EraseOnlySeconds;
                        break;
                    case EEPM1:
                        backend.WriteMemory(address, eedr);
                        seconds = config.WriteOnlySeconds;
                        break;
                    default:
                        // EEPM = 3 is reserved: no operation.
                        EECR.Clear(EEPE);
                        return;
                }
                long programCycles = (long)Math.Round(seconds * ClockHz());
                writeCompleteCycles = cpu.Cycles + programCycles;
                EECR.Set(EEPE);
                cpu.Events.Add(() => cpu.SetInterruptFlag(readyInterrupt), programCycles);
                cpu.Cycles += WriteHaltCycles;
            }
        });
    }

    /// <summary>Clears the write sequence state, as a reset does.</summary>
    public void Reset()
    {
        writeEnabledCycles = 0;
        writeCompleteCycles = 0;
    }

    /// <summary>True while a write or erase is in progress.</summary>
    public bool WriteInProgress => cpu.Cycles < writeCompleteCycles;

    /// <summary>The number of CPU cycles that programming in <paramref name="eepm"/> mode (0, 1, or 2) takes.</summary>
    public long ProgrammingCycles(int eepm) => (long)Math.Round(ClockHz() * eepm switch
    {
        0 => config.AtomicSeconds,
        1 => config.EraseOnlySeconds,
        _ => config.WriteOnlySeconds,
    });
}
