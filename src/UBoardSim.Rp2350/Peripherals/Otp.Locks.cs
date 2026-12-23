// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 13.1 (OTP address map), 13.3 (OTP hardware architecture), and 13.5 (Page locks), and
// errata RP2350-E28; pico-sdk src/rp2350/hardware_regs (otp.h, otp_data.h).

using UBoardSim.Arm;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The OTP's page locks. Each of the 64 pages of 64 rows has a lock level for the Secure state and one for the Non-secure
/// state: read and write (0), read only (1), or inaccessible (2 or 3). They come at reset from the page's lock word in pages
/// 62 and 63 (two rows, each a byte in three copies), and SW_LOCK raises them until the next reset. A page may also name keys
/// (page 61) that open it while one stands in CRT_KEY. A read that the locks refuse returns all ones, or faults through the
/// guarded windows; programming that they refuse leaves the row alone. Each sets its bit of INTR.
/// </summary>
public sealed partial class Otp : ISecurityLevelDevice
{
    const int PageRows = 64, Pages = Rows / PageRows, KeyPage = 61, LockPage = 62, LockWords = LockPage * PageRows;
    const int Keys = 6, KeyRows = 8, FirstKeyRow = 0xF48, FirstKeyValidRow = 0xF79;
    const uint ReadOnly = 1, Inaccessible = 2, LevelMask = 3;
    const int NonSecureShift = 2;

    const uint SoftwareLockEnd = 4 * Pages, SbpiInstruction = 0x100, SbpiReadData = 0x114, SbpiStatus = 0x124, UserInterface = 0x128, Debug = 0x12C,
        EnteredKey = 0x138, EnteredKeyEnd = 0x148, CriticalFlags = 0x148, KeyValid = 0x14C, DebugEnable = 0x150, DebugEnableLock = 0x154,
        ArchitectureStatus = 0x15C, BootDisable = 0x160, RawInterrupts = 0x164, InterruptEnable = 0x168, InterruptForce = 0x16C, InterruptStatus = 0x170;
    const uint DataInterface = 1;                          // USR.DCTRL
    const uint NonSecureReadFailed = 0x10, SecureReadFailed = 8, DataInterfaceFailed = 4, WriteFailed = 2;
    const uint BootDisableNow = 1, BootDisableNext = 2;
    const uint RmaFlag = 0x80, RmaModeFlag = 1u << 12;

    /// <summary>The lock words of a chip from the factory (datasheet section 13.5.5; not measured): page 0 is read only, pages 1, 2,
    /// 62, and 63 are read only for the Non-secure state, and pages 0 and 63 for the bootloader too.</summary>
    static readonly (int Page, byte Locks)[] factoryLocks = [(0, 0x15), (1, 0x04), (2, 0x04), (62, 0x04), (63, 0x14)];

    // The lock words' two bytes and the keys as the hardware read them at reset, and SW_LOCK (Secure bits 1:0, Non-secure 3:2).
    readonly byte[] keyConfiguration = new byte[Pages], softwareLock = new byte[Pages];
    readonly uint[][] keys = new uint[Keys][];
    readonly uint[] enteredKey = new uint[4];
    uint validKeys;

    static uint Tripled(byte value) => (uint)value * 0x01_0101u;

    /// <summary>The majority of a row's three copies of a byte.</summary>
    byte Majority(int row)
    {
        uint a = rows[row] & 0xFF, b = rows[row] >> 8 & 0xFF, c = rows[row] >> 16;
        return (byte)((a & b) | (a & c) | (b & c));
    }

    void LoadLocks()
    {
        for (int page = 0; Pages > page; ++page)
        {
            keyConfiguration[page] = Majority(LockWords + 2 * page);
            softwareLock[page] = (byte)(Majority(LockWords + 2 * page + 1) & 0xF);
        }
        validKeys = 0;
        for (int key = 0; Keys > key; ++key)
        {
            if (0 != (Majority(FirstKeyValidRow + key) & 1)) validKeys |= 1u << key;
            keys[key] = new uint[4];
            for (int word = 0; 4 > word; ++word)
            {
                int row = FirstKeyRow + KeyRows * key + 2 * word;
                keys[key][word] = Corrected(row) | (uint)Corrected(row + 1) << 16;
            }
        }
        Array.Clear(enteredKey);
    }

    bool InRmaMode => 0 != (keyConfiguration[Pages - 1] & RmaFlag);

    /// <summary>Whether CRT_KEY holds a key, by its number from 1. Number 7 names no key.</summary>
    bool Entered(int number) => Keys >= number && keys[number - 1].AsSpan().SequenceEqual(enteredKey);

    /// <summary>The lock level that a page's keys leave (datasheet section 13.5.2).</summary>
    uint KeyLevel(int page)
    {
        const uint inaccessibleWithoutKey = 0x40;
        int writeKey = keyConfiguration[page] & 7, readKey = keyConfiguration[page] >> 3 & 7;
        if (0 == writeKey && 0 == readKey) return 0;
        if (0 != writeKey && Entered(writeKey)) return 0;
        if (0 != readKey && Entered(readKey)) return ReadOnly;
        return 0 != (keyConfiguration[page] & inaccessibleWithoutKey) ? Inaccessible : ReadOnly;
    }

    /// <summary>The lock level of a row for a state.</summary>
    uint LockLevel(int row, bool nonSecure)
    {
        int page = row / PageRows;
        // The keys of pages 62 and 63 protect the lock words, all of them (RP2350-E28).
        uint keyLevel = KeyLevel(page);
        if (LockPage <= page)
        {
            // A lock word is covered by its own page's levels, and always readable as far as they go.
            uint level = softwareLock[(row - LockWords) / 2] & LevelMask;
            return Math.Max(Math.Min(level, ReadOnly), keyLevel);
        }
        if (KeyPage == page && FirstKeyRow <= row && FirstKeyRow + Keys * KeyRows > row && 0 != (validKeys & 1u << (row - FirstKeyRow) / KeyRows))
            return Inaccessible;
        const int firstUserPage = 3;
        if (InRmaMode && firstUserPage <= page) return Inaccessible;
        return Math.Max((uint)softwareLock[page] >> (nonSecure ? NonSecureShift : 0) & LevelMask, keyLevel);
    }

    /// <summary>Whether the locks let a state read a row; a refusal is recorded in INTR.</summary>
    bool MayRead(int row, bool nonSecure)
    {
        if (Inaccessible > LockLevel(row, nonSecure)) return true;
        registers[RawInterrupts] |= nonSecure ? NonSecureReadFailed : SecureReadFailed;
        return false;
    }

    /// <summary>Programs a row's bits, if the locks let the Secure state write it.</summary>
    void ProgramLocked(int row, uint bits)
    {
        if (0 == LockLevel(row, false)) rows[row] |= bits & 0xFF_FFFF;
        else registers[RawInterrupts] |= WriteFailed;
    }

    /// <summary>Whether OTP_IRQ is asserted.</summary>
    public bool Interrupt => 0 != Interrupts;

    uint Interrupts => (registers[RawInterrupts] | registers[InterruptForce]) & registers[InterruptEnable];

    // ------------------------------------------------------------------------------------------------ The data windows

    /// <summary>A read of the data windows (offset 0x10000 of the block): two rows' 16 corrected data bits a word at 0x0000, or one
    /// row's 24 bits at 0x4000, and at 0x8000 and 0xC000 the same, guarded: refused reads and rows with two wrong bits fault
    /// there. All fault while USR.DCTRL gives the array to the SBPI bridge.</summary>
    public uint ReadWindow(uint address, bool nonSecure)
    {
        if (0 == (registers[UserInterface] & DataInterface))
        {
            registers[RawInterrupts] |= DataInterfaceFailed;
            throw new ArmBusException(address);
        }
        bool guarded = 0 != (address & 0x8000), raw = 0 != (address & 0x4000);
        int row = (int)((address & 0x3FFF) / (raw ? 4 : 2)) & (Rows - 1);
        if (raw && MayRead(row, nonSecure)) return rows[row];
        if (!raw && MayRead(row, nonSecure) && MayRead(row + 1, nonSecure)) return Data(row, guarded) | Data(row + 1, guarded) << 16;
        return guarded ? throw new ArmBusException(address) : uint.MaxValue;
    }

    // ------------------------------------------------------------------------------------------------ The registers' security

    /// <summary>The Non-secure state reaches SW_LOCK only. The data sheet says so of the SBPI bridge and the interrupt status; the other
    /// control registers are taken to be the Secure state's too.</summary>
    public bool Refuses(uint offset, int level, bool write) => NonSecureLevel(level) && SoftwareLockEnd <= offset;

    static bool NonSecureLevel(int level) => 2 > level;

    public uint Read(uint offset, int level) => Read(offset);

    public void WriteAtomic(uint offset, uint value, int alias, int level)
    {
        uint current = Read(offset);
        value = alias switch { 0 => value, 1 => current ^ value, 2 => current | value, _ => current & ~value };
        Write(offset, NonSecureLevel(level) ? value & LevelMask << NonSecureShift : value);
    }
}
