// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "BTLDR - Boot Loader
// Support - Read-While-Write Self-Programming".

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>
/// Self-programming of the flash with SPM, from the boot loader section. SPMCSR selects the operation, and SPM must
/// follow within 4 cycles: SPMEN alone loads R1:R0 into the temporary page buffer at the word Z6:Z1 (a word loads once
/// until the buffer is erased); PGERS erases and PGWRT writes the page Z14:Z7 (64 words), taking 3.4 ms; RWWSRE
/// re-enables the read-while-write section and erases the buffer; BLBSET programs the boot lock bits from R0. After
/// BLBSET or SIGRD, an LPM within 3 cycles reads the fuse and lock bytes or the signature row. Erasing or writing a page
/// of the read-while-write section (0x0000 to 0x37FF) sets RWWSB until RWWSRE clears it, and the CPU runs on; a page of
/// the no-read-while-write section halts the CPU until the operation ends. SPM in the application section does
/// nothing, and so does SPM while an EEPROM write is in progress. BLB02:01 and BLB12:11 modes 2 and 3 forbid SPM writes
/// to the application and boot loader sections. With SPMIE set, the SPM ready interrupt is requested while SPMEN is
/// clear. Not modeled: the LPM read restrictions of the lock modes, the interrupt restrictions of lock modes 3 and 4,
/// and reading the read-while-write section while RWWSB is set (it reads the flash as it is).
/// </summary>
public sealed class AvrSelfProgramming
{
    public const int SPMCSR = 0x57;

    /// <summary>The SPM ready interrupt vector (word address).</summary>
    public const byte SpmReadyInterrupt = 0x32;

    public const int PageWords = 64;

    /// <summary>The first word of the no-read-while-write section: the upper 2048 words.</summary>
    public const int NrwwStartWord = 0x3800;

    /// <summary>The page erase, page write, and lock bit write time (datasheet: 3.2 to 3.4 ms).</summary>
    public const double ProgrammingSeconds = 3.4e-3;

    private const byte SPMIE = 0x80, RWWSB = 0x40, SIGRD = 0x20, RWWSRE = 0x10, BLBSET = 0x08, PGWRT = 0x04,
        PGERS = 0x02, SPMEN = 0x01;
    private const byte OPERATION_MASK = SIGRD | RWWSRE | BLBSET | PGWRT | PGERS | SPMEN;

    /// <summary>The cycles after writing SPMCSR in which SPM, or LPM for BLBSET and SIGRD, must execute.</summary>
    private const int SpmWindowCycles = 4, LpmWindowCycles = 3;

    private const int EECR = 0x3F;
    private const byte EEPE = 0x02;

    private readonly AvrCpu cpu;
    private readonly AvrFuses fuses;
    private readonly long freqHz;
    private readonly AvrInterruptConfig spmReadyInterrupt;
    private readonly ushort[] pageBuffer = new ushort[PageWords];
    private readonly bool[] bufferLoaded = new bool[PageWords];

    /// <summary>The operation that SPMCSR selected, and the cycle until which SPM can start it.</summary>
    private byte armedOperation;
    private long armedUntil = long.MinValue;

    private bool busy;

    /// <summary>The lock byte, which BLBSET can program.</summary>
    public byte LockBits { get; private set; }

    public AvrSelfProgramming(AvrCpu cpu, AvrFuses fuses, long freqHz)
    {
        this.cpu = cpu;
        this.fuses = fuses;
        this.freqHz = freqHz;
        LockBits = fuses.Lock;
        spmReadyInterrupt = new AvrInterruptConfig
        {
            Address = SpmReadyInterrupt, FlagRegister = SPMCSR, FlagMask = SPMEN, InverseFlag = true,
            EnableRegister = SPMCSR, EnableMask = SPMIE, Constant = true,
        };
        EraseBuffer();

        cpu.WriteHooks[SPMCSR] = (value, oldValue, _, _) =>
        {
            byte stored = (byte)((oldValue & (RWWSB | (busy ? OPERATION_MASK : 0))) | (value & SPMIE));
            byte operation = (byte)(value & OPERATION_MASK);
            bool valid = SPMEN == operation || (PGERS | SPMEN) == operation || (PGWRT | SPMEN) == operation
                || (BLBSET | SPMEN) == operation || (RWWSRE | SPMEN) == operation || (SIGRD | SPMEN) == operation;
            if (!busy && valid)
            {
                armedOperation = operation;
                armedUntil = cpu.Cycles + (0 != (operation & (BLBSET | SIGRD)) ? LpmWindowCycles : SpmWindowCycles);
                stored |= operation;
                long until = armedUntil;
                cpu.AddClockEvent(() =>
                {
                    if (until == armedUntil && !busy)
                    {
                        Disarm(); // no SPM (or LPM) in time
                    }
                }, until - cpu.Cycles);
            }
            cpu.Data[SPMCSR] = stored;
            UpdateInterrupt();
            return true;
        };
        cpu.SpmHook = Spm;
        cpu.LpmHook = Lpm;
    }

    /// <summary>True while a page erase, page write, or lock bit write is in progress.</summary>
    public bool Busy => busy;

    private bool Armed(byte operation) => operation == armedOperation && cpu.Cycles <= armedUntil;

    private void Disarm()
    {
        armedOperation = 0;
        armedUntil = long.MinValue;
        cpu.Data[SPMCSR] &= unchecked((byte)~OPERATION_MASK);
        UpdateInterrupt();
    }

    private void UpdateInterrupt() => cpu.UpdateInterruptEnable(spmReadyInterrupt, cpu.Data[SPMCSR]);

    private void EraseBuffer()
    {
        Array.Fill(pageBuffer, (ushort)0xFFFF);
        Array.Clear(bufferLoaded);
    }

    private int Z => cpu.Data[30] | (cpu.Data[31] << 8);

    /// <summary>True when the lock bits let SPM change the page that starts at <paramref name="pageWord"/>.</summary>
    private bool WriteAllowed(int pageWord)
    {
        int mode = pageWord < fuses.BootStartWord ? (LockBits >> 2) & 0x03 : (LockBits >> 4) & 0x03;
        return 0b11 == mode || 0b01 == mode;
    }

    private void Spm(int wordAddress)
    {
        byte operation = armedOperation;
        if (wordAddress < fuses.BootStartWord || 0 == operation || cpu.Cycles > armedUntil
            || 0 != (cpu.Data[EECR] & EEPE) || 0 != (operation & SIGRD))
        {
            return;
        }
        int z = Z;
        switch (operation)
        {
            case SPMEN:
            {
                int word = (z >> 1) & (PageWords - 1);
                if (!bufferLoaded[word])
                {
                    pageBuffer[word] = (ushort)(cpu.Data[0] | (cpu.Data[1] << 8));
                    bufferLoaded[word] = true;
                }
                Disarm();
                break;
            }
            case RWWSRE | SPMEN:
                cpu.Data[SPMCSR] &= unchecked((byte)~RWWSB);
                EraseBuffer();
                Disarm();
                break;
            case BLBSET | SPMEN:
                LockBits &= (byte)(cpu.Data[0] | 0xC0);
                Program(null, () => { });
                break;
            case PGERS | SPMEN:
            case PGWRT | SPMEN:
            {
                int pageWord = ((z >> 7) * PageWords) % cpu.ProgramMemory.Length;
                if (!WriteAllowed(pageWord))
                {
                    Disarm();
                    break;
                }
                bool erase = (PGERS | SPMEN) == operation;
                var words = (ushort[])pageBuffer.Clone();
                if (!erase)
                {
                    EraseBuffer();
                }
                Program(pageWord, () =>
                {
                    for (int index = 0; PageWords > index; ++index)
                    {
                        // Erasing sets every bit; writing can only clear bits.
                        cpu.ProgramMemory[pageWord + index] = erase
                            ? (ushort)0xFFFF
                            : (ushort)(cpu.ProgramMemory[pageWord + index] & words[index]);
                    }
                });
                break;
            }
        }
    }

    /// <summary>
    /// Runs a flash operation for <see cref="ProgrammingSeconds"/>: SPMEN stays set until it ends. A page of the
    /// read-while-write section sets RWWSB; a page of the no-read-while-write section halts the CPU.
    /// </summary>
    private void Program(int? pageWord, Action complete)
    {
        busy = true;
        armedUntil = long.MinValue;
        long cycles = (long)Math.Round(ProgrammingSeconds * freqHz);
        if (null != pageWord && NrwwStartWord > pageWord)
        {
            cpu.Data[SPMCSR] |= RWWSB;
        }
        else if (null != pageWord)
        {
            cpu.StalledUntil = cpu.Cycles + cycles;
        }
        cpu.AddClockEvent(() =>
        {
            complete();
            busy = false;
            Disarm();
        }, cycles);
    }

    /// <summary>LPM after BLBSET or SIGRD: the fuse and lock bytes, or the signature row.</summary>
    private byte? Lpm(int byteAddress)
    {
        byte? value = null;
        if (Armed(BLBSET | SPMEN))
        {
            value = (byteAddress & 0x03) switch
            {
                0 => fuses.Low,
                1 => LockBits,
                2 => fuses.Extended,
                _ => fuses.High,
            };
        }
        else if (Armed(SIGRD | SPMEN))
        {
            value = byteAddress switch
            {
                0 => fuses.Signature[0],
                1 => fuses.Calibration,
                2 => fuses.Signature[1],
                4 => fuses.Signature[2],
                _ => 0xFF,
            };
        }
        if (null != value)
        {
            Disarm();
        }
        return value;
    }

    /// <summary>Clears SPMCSR and the page buffer after a reset; a flash operation in progress is abandoned.</summary>
    public void Reset()
    {
        busy = false;
        armedOperation = 0;
        armedUntil = long.MinValue;
        EraseBuffer();
        cpu.Data[SPMCSR] = 0;
        cpu.SpmHook = Spm;
        cpu.LpmHook = Lpm;
    }
}
