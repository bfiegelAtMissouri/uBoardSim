// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, chapter 13 (OTP); pico-sdk src/rp2350/hardware_regs (otp.h, otp_data.h).

using System.Numerics;
using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The one-time-programmable memory: 4096 rows of 24 bits, blank (zero) but for the factory information rows (see
/// <see cref="FactoryRows"/>) unless a test or the board programs them with <see cref="Program"/>. Such a chip has no
/// secure boot, no debug restrictions, and the boot ROM's defaults.
/// Software reads a row's 16 data bits through OTP_DATA (two rows a word) or all 24 bits through OTP_DATA_RAW (one row a word),
/// and through their guarded windows, as far as the pages' locks let it. The control
/// registers report the critical flags from rows CRIT0 and CRIT1 (each bit set if set in at least three of the eight
/// copies). Rows with error correction hold 16 data bits, 6 bits of a Hamming code that corrects one wrong bit and
/// detects two, and 2 bit-repair bits (BRP) that, both set, mean the rest of the row is stored inverted; a read
/// through OTP_DATA corrects one wrong bit, and a row with two wrong bits reads its stored data bits uncorrected
/// through OTP_DATA and faults through OTP_DATA_GUARDED. Programming goes through the SBPI bridge as the boot ROM
/// drives it: register writes and reads to the data access port (DAP) and the programming controller (PMC), and the
/// PMC's START, which ORs DR0, DR1, and ECC into the row CQ0 and CQ1 address, if its page's lock permits, at once (the status never reads busy).
/// The programming voltages and timings written to the DAP and PMC registers are kept but have no effect.
/// </summary>
public sealed partial class Otp : IRpDevice
{
    public const int Rows = 4096;
    const int Crit0Row = 0x38, Crit1Row = 0x40;
    readonly uint[] rows = new uint[Rows];
    readonly RegisterBlock registers = new(RegisterTables.Otp);
    readonly byte[] dapRegisters = new byte[64], pmcRegisters = new byte[64];
    uint archselStatus, sbpiStatus, sbpiReadData;
    const int TargetDap = 0x02, TargetPmc = 0x3A;
    static readonly uint[] EccParity =
    [
        0b0000001010110101011011, 0b0000000011011001101101, 0b0000001100011110001110, 0b0000000000011111110000,
        0b0000001111100000000000, 0b0111111111111111111111,
    ];

    /// <summary>The factory information rows as a Pico 2 W read them through OTP_DATA_RAW
    /// (tools/measurements/rp2350_audit3): CHIPID0 to CHIPID3 (rows 0x000 to 0x003, the unique board ID
    /// 452ED68DA86C4FB4), RANDID0 to RANDID7, ROSC_CALIB (0x010, 11364), LPOSC_CALIB (0x011, 30781 Hz), NUM_GPIOS
    /// (0x018, 30), and INFO_CRC0 and INFO_CRC1 (0x036 and 0x037), each with its error correction bits.</summary>
    public static readonly (int Row, uint Raw)[] FactoryRows =
    [
        (0x000, 0x204FB4), (0x001, 0x37A86C), (0x002, 0x1CD68D), (0x003, 0x38452E),
        (0x004, 0x32E2BC), (0x005, 0x3AB40C), (0x006, 0x0DEDEC), (0x007, 0x274B60),
        (0x008, 0x33E00B), (0x009, 0x37450C), (0x00A, 0x29DD10), (0x00B, 0x2D8C04),
        (0x010, 0x0A2C64), (0x011, 0x25783D), (0x018, 0x2D001E), (0x036, 0x13D35C), (0x037, 0x390F3F),
    ];

    public Otp()
    {
        foreach (var (row, raw) in FactoryRows) rows[row] = raw;
        foreach (var (page, locks) in factoryLocks) rows[LockWords + 2 * page + 1] = Tripled(locks);
        LoadLocks();
    }

    /// <summary>Sets a row's 24 bits, whatever its lock (as the factory or a programmer would). The hardware reads lock words and keys
    /// at a reset.</summary>
    public void Program(int row, uint value) => rows[row] = value & 0xFF_FFFF;

    public uint Row(int row) => rows[row];

    const uint ArchitectureSelect = 0x158, BothCores = 3;

    /// <summary>
    /// Restores the control registers. ARCHSEL is reset only with the whole switched core power domain
    /// (<paramref name="keepArchitecture"/> false): the watchdog's and SYSRESETREQ's resets of the power-on state machine
    /// leave it as software wrote it, and the cores sample it as they start again (datasheet section 3.9).
    /// </summary>
    public void ChipReset(bool keepArchitecture = false)
    {
        uint selected = registers[ArchitectureSelect], bootDisable = registers[BootDisable];
        registers.Reset();
        // BOOTDIS.NEXT becomes NOW, for the boot ROM of the start that follows.
        registers[BootDisable] = 0 == bootDisable ? 0 : BootDisableNow;
        LoadLocks();
        registers[ArchitectureSelect] = AllowedArchitecture(keepArchitecture ? selected : 0 != (Critical(Crit1Row) & BootArchitecture) ? BothCores : 0);
        archselStatus = registers[ArchitectureSelect];
        ArmsGlitchDetector = 0 != (Critical(Crit1Row) & GlitchDetectorEnable);
    }

    /// <summary>CRIT1's GLITCH_DETECTOR_ENABLE as the last reset loaded it.</summary>
    public bool ArmsGlitchDetector { get; private set; }

    /// <summary>Core <paramref name="core"/>'s warm reset ends: the core takes the architecture ARCHSEL selects now.</summary>
    public void SampleArchitecture(int core)
    {
        uint bit = 1u << core;
        archselStatus = (archselStatus & ~bit) | (registers[ArchitectureSelect] & bit);
    }

    // CRIT0's and CRIT1's flags (datasheet section 13.10, rows 0x038 and 0x040).
    const uint ArmDisable = 1u << 0, RiscVDisable = 1u << 1, SecureBootEnable = 1u << 0, BootArchitecture = 1u << 3, GlitchDetectorEnable = 1u << 4;

    /// <summary>What ARCHSEL holds when <paramref name="selected"/> is written or loaded, given the critical flags. ARM_DISABLE
    /// has no effect from the A3 stepping on (section 3.9), which the simulated A4 is.</summary>
    uint AllowedArchitecture(uint selected) =>
        0 != (Critical(Crit0Row) & RiscVDisable) || 0 != (Critical(Crit1Row) & SecureBootEnable) ? 0 : selected & BothCores;

    /// <summary>Whether core <paramref name="core"/> is a Hazard3 (ARCHSEL_STATUS) rather than a Cortex-M33.</summary>
    public bool IsRiscV(int core) => 0 != (archselStatus & (1u << core));

    /// <summary>An 8-copy critical flag row: each bit set if set in at least 3 copies.</summary>
    uint Critical(int row)
    {
        uint result = 0;
        for (int bit = 0; 24 > bit; ++bit)
        {
            int count = 0;
            for (int copy = 0; 8 > copy; ++copy)
                if (0 != (rows[row + copy] & (1u << bit))) ++count;
            if (3 <= count) result |= 1u << bit;
        }
        return result;
    }

    public uint Read(uint offset) => offset switch
    {
        < SoftwareLockEnd => 0 == (offset & 3) ? softwareLock[offset / 4] : 0u,
        SbpiReadData => sbpiReadData,
        SbpiStatus => sbpiStatus,
        Debug => registers.Read(offset) | (InRmaMode ? RmaModeFlag : 0),
        CriticalFlags => (Critical(Crit0Row) & 3) << 16 | (Critical(Crit1Row) & 0x7F),
        KeyValid => validKeys,
        ArchitectureStatus => archselStatus,
        InterruptStatus => Interrupts,
        _ => registers.Read(offset),
    };

    public void Write(uint offset, uint value)
    {
        switch (offset)
        {
            case < SoftwareLockEnd: softwareLock[offset / 4] |= (byte)(value & 0xF); break;
            case SbpiInstruction:
                if (0 != (value & (1u << 30))) ExecuteSbpi(value);
                break;
            case SbpiStatus: sbpiStatus &= ~value; break;
            case >= EnteredKey and < EnteredKeyEnd: enteredKey[(offset - EnteredKey) / 4] = value; break;
            case DebugEnable:
            {
                uint locked = registers[DebugEnableLock];
                registers.Write(offset, (value & ~locked) | (registers[DebugEnable] & locked));
                break;
            }
            case DebugEnableLock: registers.Write(offset, value | registers[offset]); break;
            case BootDisable: registers.Write(offset, value | (registers[offset] & BootDisableNext)); break;
            case ArchitectureSelect: registers.Write(offset, AllowedArchitecture(value)); break;
            default: registers.Write(offset, value); break;
        }
    }

    /// <summary>One SBPI instruction: a register write (command 11nnnnnn) or read (10nnnnnn) of the DAP or PMC, or
    /// the PMC's START (1) and STOP (2).</summary>
    void ExecuteSbpi(uint instruction)
    {
        int target = (int)((instruction >> 16) & 0xFF), command = (int)((instruction >> 8) & 0xFF);
        byte data = (byte)instruction;
        byte[]? file = TargetDap == target ? dapRegisters : TargetPmc == target ? pmcRegisters : null;
        if (null == file)
        {
            sbpiStatus |= 0x100;
            return;
        }
        if (0xC0 == (command & 0xC0)) file[command & 0x3F] = data;
        else if (0x80 == (command & 0xC0))
        {
            // The PMC's CTRL_STATUS reads its status: never busy.
            sbpiReadData = TargetPmc == target && 0x3F == (command & 0x3F) ? 0u : file[command & 0x3F];
            sbpiStatus |= 1;
        }
        else if (TargetPmc == target && 1 == command)
        {
            int row = (dapRegisters[0x3C] | dapRegisters[0x3D] << 8) & (Rows - 1);
            ProgramLocked(row, (uint)(dapRegisters[0x00] | dapRegisters[0x01] << 8 | dapRegisters[0x20] << 16));
        }
        sbpiStatus |= 0x10;
    }

    /// <summary>The 22-bit code (16 data bits and 6 parity bits) the boot ROM writes for <paramref name="data"/>.
    /// </summary>
    public static uint EccEncode(ushort data)
    {
        uint code = data;
        for (int i = 0; EccParity.Length > i; ++i) code |= (uint)(BitOperations.PopCount(code & EccParity[i]) & 1) << (16 + i);
        return code;
    }

    /// <summary>A row's 16 data bits after error correction, or null when two bits are wrong.</summary>
    static ushort? EccDecode(uint raw)
    {
        uint code = raw & 0x3F_FFFF;
        if (0xC0_0000 == (raw & 0xC0_0000)) code = ~code & 0x3F_FFFF;
        uint syndrome = 0;
        for (int i = 0; 5 > i; ++i)
            syndrome |= (uint)((BitOperations.PopCount(code & EccParity[i]) & 1) ^ ((code >> (16 + i)) & 1)) << i;
        bool overall = 0 != (BitOperations.PopCount(code) & 1);
        if (0 == syndrome && !overall) return (ushort)code;
        if (!overall) return null;
        // One wrong bit: a data bit whose parity membership matches the syndrome, else a parity bit.
        for (int bit = 0; 16 > bit; ++bit)
        {
            uint column = 0;
            for (int i = 0; 5 > i; ++i) column |= ((EccParity[i] >> bit) & 1) << i;
            if (column == syndrome) return (ushort)(code ^ (1u << bit));
        }
        return (ushort)code;
    }

    /// <summary>A row's 16 data bits, corrected where one bit is wrong, and as stored where two are.</summary>
    ushort Corrected(int row) => EccDecode(rows[row]) ?? (ushort)rows[row];

    uint Data(int row, bool guarded)
    {
        if (EccDecode(rows[row]) is ushort corrected) return corrected;
        if (guarded) throw new UBoardSim.Arm.ArmBusException(0x4013_8000 + (uint)row * 2);
        return rows[row] & 0xFFFF;
    }
}
