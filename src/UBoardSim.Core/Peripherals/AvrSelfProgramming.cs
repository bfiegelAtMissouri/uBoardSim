// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: ATmega48A/PA/88A/PA/168A/PA/328/P datasheet (Microchip document DS40002061A), section "BTLDR - Boot Loader
// Support - Read-While-Write Self-Programming", and for the ATmega48PA, "Self-Programming the Flash, ATmega48A/48PA";
// ATtiny25/45/85 datasheet (Atmel document 2586Q), ATtiny24A/44A/84A (8183F), and ATtiny2313A/4313 (8246B), section
// "Self-Programming the Flash" (SPMCSR's RSIG, CTPB, RFLB, PGWRT, PGERS, and SPMEN, and the 4.5 ms maximum of a flash
// write).

using UBoardSim.Core.Cpu;

namespace UBoardSim.Core.Peripherals;

/// <summary>The SPM control register, the SPM ready interrupt, and the flash page and section sizes.</summary>
public sealed record AvrSelfProgrammingConfig
{
    public required int SPMCSR { get; init; }

    /// <summary>The SPM ready interrupt vector (word address); null for a part without it (the ATtiny chips), whose
    /// SPMCSR bit 7 is reserved.</summary>
    public required byte? SpmReadyInterrupt { get; init; }

    /// <summary>True for a part with a boot loader section, where only code in it may run SPM and the read-while-write
    /// section reads during programming; false for a part without one (the ATmega48PA and the ATtiny chips), where SPM
    /// runs from anywhere and every page erase or write halts the CPU.</summary>
    public bool HasBootSection { get; init; } = true;

    /// <summary>True when SPMCSR bit 4 with SPMEN erases the page buffer: RWWSRE on the parts with a boot loader
    /// section, CTPB on the ATtiny chips; false where the bit has no function (the ATmega48PA).</summary>
    public bool ClearsBuffer { get; init; } = true;

    /// <summary>True when BLBSET with SPM writes the lock bits (the boot lock bits), and on the ATtiny85, as measured
    /// (tools/measurements/g11_lockbits), RFLB with SPM: the CPU runs on and SPMEN stays set until the write ends. False
    /// where bit 3 only reads the fuses and lock bits with LPM (the ATmega48PA and the other ATtiny chips, not
    /// measured).</summary>
    public bool LockBitsWritable { get; init; } = true;

    /// <summary>True where LPM with RFLB reads LB2 as programmed while LB1 is: an ATtiny85 with lock 0xFE, as a
    /// programmer read it, read 0xFC this way (tools/measurements/g11_lockbits). Only that one value was measured.</summary>
    public bool LpmReadsLb2WithLb1 { get; init; }

    /// <summary>True when the signature row's byte 3 is a second calibration byte (the ATtiny25/45/85's for the
    /// oscillator at 6.4 MHz, the ATtiny2313A/4313's at 4 MHz), read as <see cref="AvrFuses.SecondCalibration"/>;
    /// otherwise it is reserved and reads 0xFF.</summary>
    public bool SecondCalibrationByte { get; init; }

    /// <summary>True on the parts without a boot loader section, whose extended fuse bit 0 is SELFPRGEN: while it is
    /// unprogrammed, SPM loads no buffer word and erases and writes no page, and the CPU runs on, as an ATtiny2313A
    /// measured (tools/measurements/t2313_audit); RFLB still writes the lock bits where
    /// <see cref="LockBitsWritable"/>, as the ATtiny85 and the ATtiny2313A measured.</summary>
    public bool RequiresSelfprgen { get; init; }

    /// <summary>The words in a flash page: 64 on the ATmega328P, 128 on the ATmega2560.</summary>
    public required int PageWords { get; init; }

    /// <summary>The first word of the no-read-while-write section.</summary>
    public required int NrwwStartWord { get; init; }

    /// <summary>The page erase, page write, and lock bit write time in seconds (the datasheet maximum).</summary>
    public required double ProgrammingSeconds { get; init; }

    /// <summary>EECR's data address: SPM does nothing while its EEPE bit shows an EEPROM write in progress.</summary>
    public int EECR { get; init; } = 0x3F;

    /// <summary>RAMPZ holds the flash address bits above Z15, on parts with more than 64 KB of flash.</summary>
    public bool UsesRampz { get; init; }
}

/// <summary>The ATmega328P's self-programming.</summary>
public static class AvrSelfProgrammingConfigs
{
    /// <summary>64-word pages; the no-read-while-write section is the upper 2048 words, 0x3800 to 0x3FFF; a page erase
    /// or write takes 3.2 to 3.4 ms.</summary>
    public static readonly AvrSelfProgrammingConfig SelfProgramming = new()
    {
        SPMCSR = 0x57,
        SpmReadyInterrupt = 0x32,
        PageWords = 64,
        NrwwStartWord = 0x3800,
        ProgrammingSeconds = 3.4e-3,
    };

    /// <summary>
    /// An ATtiny's self-programming: SPMCSR at 0x57 with RSIG, CTPB, RFLB, PGWRT, PGERS, and SPMEN; pages of
    /// <paramref name="pageWords"/> words; no boot loader section and no SPM ready interrupt; EECR at 0x3C; a page erase
    /// or write takes 3.7 to 4.5 ms and halts the CPU. <paramref name="secondCalibration"/>: the signature row's byte 3
    /// is a second calibration byte (the ATtiny25/45/85 and the ATtiny2313A/4313).
    /// </summary>
    public static AvrSelfProgrammingConfig Attiny(int pageWords, bool secondCalibration = false) => new()
    {
        SPMCSR = 0x57,
        SpmReadyInterrupt = null,
        PageWords = pageWords,
        NrwwStartWord = 0,
        ProgrammingSeconds = 4.5e-3,
        HasBootSection = false,
        RequiresSelfprgen = true,
        LockBitsWritable = false,
        SecondCalibrationByte = secondCalibration,
        EECR = 0x3C,
    };
}

/// <summary>
/// Self-programming of the flash with SPM, from the boot loader section. SPMCSR selects the operation, and SPM must
/// follow within 4 cycles: SPMEN alone loads R1:R0 into the temporary page buffer at the word that Z selects within
/// the page (a word loads once until the buffer is erased); PGERS erases and PGWRT writes the page that the upper Z
/// bits select (with RAMPZ above Z15 on parts that have it); RWWSRE re-enables the read-while-write section and erases
/// the buffer; BLBSET programs the boot lock bits from R0. After BLBSET or SIGRD, an LPM within 3 cycles reads the fuse
/// and lock bytes or the signature row. Erasing or writing a page of the read-while-write section sets RWWSB until
/// RWWSRE clears it, and the CPU runs on; a page of the no-read-while-write section halts the CPU until the operation
/// ends. SPM in the application section does
/// nothing, and so does SPM while an EEPROM write is in progress. BLB02:01 and BLB12:11 modes 2 and 3 forbid SPM writes
/// to the application and boot loader sections. With SPMIE set, the SPM ready interrupt is requested while SPMEN is
/// clear. Lock modes 3 and 4 disable interrupts while the CPU executes from one section with the vectors in the other.
/// Lock modes 3 and 4 also forbid LPM and ELPM executing in the application section to read the boot loader section
/// (BLB12:11), or executing in the boot loader section to read the application section (BLB02:01); the datasheet does
/// not say what a forbidden read returns, and the simulator returns <see cref="ForbiddenReadValue"/>, measured on an
/// ATmega2560. While RWWSB is set, LPM and ELPM read the read-while-write section as <see cref="RwwBusyReadValue"/>.
/// Not modeled: instruction fetches and interrupt vectors in the read-while-write section while RWWSB is set (they
/// read the flash as it is).
/// A part without a boot loader section (the ATmega48PA and the ATtiny chips) runs SPM from anywhere, and every page
/// erase or write halts the CPU; its bit 3 (BLBSET, or RFLB on the ATtiny chips) only reads the fuses and lock bits
/// with LPM, and the ATtiny chips have no SPM ready interrupt.
/// </summary>
public sealed class AvrSelfProgramming
{
    private const byte SPMIE = 0x80, RWWSB = 0x40, SIGRD = 0x20, RWWSRE = 0x10, BLBSET = 0x08, PGWRT = 0x04,
        PGERS = 0x02, SPMEN = 0x01;
    private const byte OPERATION_MASK = SIGRD | RWWSRE | BLBSET | PGWRT | PGERS | SPMEN;

    /// <summary>The cycles after writing SPMCSR in which SPM, or LPM for BLBSET and SIGRD, must execute.</summary>
    private const int SpmWindowCycles = 4, LpmWindowCycles = 3;

    private const byte EEPE = 0x02;

    private readonly AvrCpu cpu;
    private readonly AvrSelfProgrammingConfig config;
    private AvrFuses fuses;

    /// <summary>The CPU clock frequency now, in hertz: the frequency given to the constructor unless the board sets it
    /// to follow CLKPR.</summary>
    public Func<double> ClockHz { get; init; }

    private readonly AvrInterruptConfig? spmReadyInterrupt;
    private readonly ushort[] pageBuffer;
    private readonly bool[] bufferLoaded;
    private readonly int spmcsr;
    private readonly int pageWords;

    /// <summary>The operation that SPMCSR selected, and the cycle until which SPM can start it.</summary>
    private byte armedOperation;
    private long armedUntil = long.MinValue;

    private bool busy;

    /// <summary>The lock byte, which BLBSET can program.</summary>
    public byte LockBits { get; private set; }

    /// <summary>Sets the lock bits from outside the program: serial programming's chip erase or lock bit write.</summary>
    public void SetLockBits(byte lockBits) => LockBits = lockBits;

    /// <param name="config">The SPM register and flash layout; null for the ATmega328P's.</param>
    /// <summary>Takes new fuses (the boot loader section's size); the lock bits stay as they are.</summary>
    public void SetFuses(AvrFuses newFuses) => fuses = newFuses;

    public AvrSelfProgramming(AvrCpu cpu, AvrFuses fuses, long freqHz, AvrSelfProgrammingConfig? config = null)
    {
        this.cpu = cpu;
        this.config = config ??= AvrSelfProgrammingConfigs.SelfProgramming;
        this.fuses = fuses;
        ClockHz = () => freqHz;
        spmcsr = config.SPMCSR;
        pageWords = config.PageWords;
        pageBuffer = new ushort[pageWords];
        bufferLoaded = new bool[pageWords];
        LockBits = fuses.Lock;
        spmReadyInterrupt = null == config.SpmReadyInterrupt
            ? null
            : new AvrInterruptConfig
            {
                Address = config.SpmReadyInterrupt.Value, FlagRegister = (ushort)spmcsr, FlagMask = SPMEN,
                InverseFlag = true, EnableRegister = (ushort)spmcsr, EnableMask = SPMIE, Constant = true,
            };
        byte interruptEnable = null == spmReadyInterrupt ? (byte)0 : SPMIE;
        EraseBuffer();

        cpu.WriteHooks[spmcsr] = (value, oldValue, _, _) =>
        {
            byte stored = (byte)((oldValue & (RWWSB | (busy ? OPERATION_MASK : 0))) | (value & interruptEnable));
            byte operation = (byte)(value & OPERATION_MASK);
            bool valid = SPMEN == operation || (PGERS | SPMEN) == operation || (PGWRT | SPMEN) == operation
                || (BLBSET | SPMEN) == operation || (config.ClearsBuffer && (RWWSRE | SPMEN) == operation)
                || (SIGRD | SPMEN) == operation;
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
            cpu.Data[spmcsr] = stored;
            UpdateInterrupt();
            return true;
        };
        cpu.SpmHook = Spm;
        cpu.LpmHook = Lpm;
        cpu.InterruptGate = InterruptsAllowedByLocks;
    }

    /// <summary>
    /// The interrupt restriction of boot lock modes 3 and 4 (BLBx2 programmed): with BLB02:01 in mode 3 or 4 and the
    /// vectors in the boot loader section (IVSEL), interrupts are disabled while the CPU executes from the application
    /// section; with BLB12:11 in mode 3 or 4 and the vectors in the application section, while it executes from the
    /// boot loader section.
    /// </summary>
    private bool InterruptsAllowedByLocks()
    {
        if (!config.HasBootSection)
        {
            return true;
        }
        bool vectorsInBoot = 0 != cpu.InterruptVectorBase;
        bool inBoot = fuses.BootStartWord <= cpu.PC;
        bool applicationRestricted = 0 == (LockBits & 0x08); // BLB02 programmed: mode 3 or 4
        bool bootRestricted = 0 == (LockBits & 0x20); // BLB12 programmed: mode 3 or 4
        return !(vectorsInBoot && !inBoot && applicationRestricted) && !(!vectorsInBoot && inBoot && bootRestricted);
    }

    /// <summary>True while a page erase, page write, or lock bit write is in progress.</summary>
    public bool Busy => busy;

    private bool Armed(byte operation) => operation == armedOperation && cpu.Cycles <= armedUntil;

    private void Disarm()
    {
        armedOperation = 0;
        armedUntil = long.MinValue;
        cpu.Data[spmcsr] &= unchecked((byte)~OPERATION_MASK);
        UpdateInterrupt();
    }

    private void UpdateInterrupt()
    {
        if (null != spmReadyInterrupt)
        {
            cpu.UpdateInterruptEnable(spmReadyInterrupt, cpu.Data[spmcsr]);
        }
    }

    private void EraseBuffer()
    {
        Array.Fill(pageBuffer, (ushort)0xFFFF);
        Array.Clear(bufferLoaded);
    }

    /// <summary>The flash byte address in Z, with RAMPZ above it on parts that use it.</summary>
    private int Z => cpu.Data[AvrCpu.ZAddress] | (cpu.Data[AvrCpu.ZAddress + 1] << 8)
        | (config.UsesRampz ? cpu.Data[AvrCpu.RampzAddress] << 16 : 0);

    /// <summary>True when the lock bits let SPM change the page that starts at <paramref name="pageWord"/>.</summary>
    private bool WriteAllowed(int pageWord)
    {
        if (!config.HasBootSection)
        {
            return true; // without boot lock bits, the lock bits do not limit SPM
        }
        int mode = pageWord < fuses.BootStartWord ? (LockBits >> 2) & 0x03 : (LockBits >> 4) & 0x03;
        return 0b11 == mode || 0b01 == mode;
    }

    private void Spm(int wordAddress)
    {
        byte operation = armedOperation;
        if ((config.HasBootSection && wordAddress < fuses.BootStartWord) || 0 == operation || cpu.Cycles > armedUntil
            || 0 != (cpu.Data[config.EECR] & EEPE) || 0 != (operation & SIGRD))
        {
            return;
        }
        if (config.RequiresSelfprgen && 0 != (fuses.Extended & 0x01) && (BLBSET | SPMEN) != operation)
        {
            Disarm(); // SELFPRGEN unprogrammed
            return;
        }
        int z = Z;
        switch (operation)
        {
            case SPMEN:
            {
                int word = (z >> 1) & (pageWords - 1);
                if (!bufferLoaded[word])
                {
                    pageBuffer[word] = (ushort)(cpu.Data[0] | (cpu.Data[1] << 8));
                    bufferLoaded[word] = true;
                }
                Disarm();
                break;
            }
            case RWWSRE | SPMEN:
                cpu.Data[spmcsr] &= unchecked((byte)~RWWSB);
                EraseBuffer();
                Disarm();
                break;
            case BLBSET | SPMEN:
                if (!config.LockBitsWritable)
                {
                    Disarm(); // RFLB only reads the fuses and lock bits, with LPM
                    break;
                }
                LockBits &= (byte)(cpu.Data[0] | 0xC0);
                Program(null, () => { });
                break;
            case PGERS | SPMEN:
            case PGWRT | SPMEN:
            {
                int pageWord = ((z >> 1) & ~(pageWords - 1)) % cpu.ProgramMemory.Length;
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
                    for (int index = 0; pageWords > index; ++index)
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
    /// Runs a flash operation for <see cref="AvrSelfProgrammingConfig.ProgrammingSeconds"/>: SPMEN stays set until it ends. A page of the
    /// read-while-write section sets RWWSB; a page of the no-read-while-write section halts the CPU.
    /// </summary>
    private void Program(int? pageWord, Action complete)
    {
        busy = true;
        armedUntil = long.MinValue;
        long cycles = (long)Math.Round(config.ProgrammingSeconds * ClockHz());
        if (null != pageWord && config.NrwwStartWord > pageWord)
        {
            cpu.Data[spmcsr] |= RWWSB;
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

    /// <summary>
    /// What LPM and ELPM read where the lock bits forbid it: 0x01, every byte of a locked boot loader section read from
    /// the application section of an Arduino Mega 2560 (tests/Sketches/HardwareProbe). The ATmega328P was not measured.
    /// </summary>
    public const byte ForbiddenReadValue = 0x01;

    /// <summary>True when lock mode 3 or 4 forbids LPM at the current PC to read <paramref name="byteAddress"/>.</summary>
    private bool ReadForbidden(int byteAddress)
    {
        if (!config.HasBootSection)
        {
            return false;
        }
        bool fromBoot = fuses.BootStartWord <= cpu.PC;
        bool toBoot = fuses.BootStartWord <= byteAddress >> 1;
        bool bootProtected = 0 == (LockBits & 0x20); // BLB12 programmed: mode 3 or 4
        bool applicationProtected = 0 == (LockBits & 0x08); // BLB02 programmed: mode 3 or 4
        return (!fromBoot && toBoot && bootProtected) || (fromBoot && !toBoot && applicationProtected);
    }

    /// <summary>LPM after BLBSET or SIGRD: the fuse and lock bytes, or the signature row; a forbidden read; and a read
    /// of the read-while-write section while RWWSB is set.</summary>
    private byte? Lpm(int byteAddress)
    {
        byte? value = null;
        if (Armed(BLBSET | SPMEN))
        {
            value = (byteAddress & 0x03) switch
            {
                0 => fuses.Low,
                1 => (byte)((config.LpmReadsLb2WithLb1 && 0 == (LockBits & 0x01) ? LockBits & ~0x02 : LockBits)
                    | 0xC0), // bits 7:6 are unused and read 1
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
                3 when config.SecondCalibrationByte => fuses.SecondCalibration,
                4 => fuses.Signature[2],
                _ => 0xFF,
            };
        }
        if (null != value)
        {
            Disarm();
            return value;
        }
        if (ReadForbidden(byteAddress))
        {
            return ForbiddenReadValue;
        }
        return 0 != (cpu.Data[spmcsr] & RWWSB) && config.NrwwStartWord > byteAddress >> 1 ? RwwBusyReadValue : null;
    }

    /// <summary>What LPM and ELPM read from the read-while-write section while RWWSB is set, during a page erase or
    /// write there and after it until RWWSRE: 0xFF, from the page being erased and from another page, on an ATmega328P
    /// (tools/measurements/m2_rww).</summary>
    public const byte RwwBusyReadValue = 0xFF;

    /// <summary>Clears SPMCSR and the page buffer after a reset; a flash operation in progress is abandoned.</summary>
    public void Reset()
    {
        busy = false;
        armedOperation = 0;
        armedUntil = long.MinValue;
        EraseBuffer();
        cpu.Data[spmcsr] = 0;
        cpu.SpmHook = Spm;
        cpu.LpmHook = Lpm;
        cpu.InterruptGate = InterruptsAllowedByLocks;
    }
}
