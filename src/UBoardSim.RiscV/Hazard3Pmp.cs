// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 3.8.3 (memory protection), 3.8.6.2 (Xh3pmpm), and 3.8.8.1 (hardwired regions), and
// erratum RP2350-E6; Hazard3 release v1.0-rc1, hdl/hazard3_pmp.v (Apache 2.0).

namespace UBoardSim.RiscV;

/// <summary>
/// The physical memory protection of Hazard3 as the RP2350 configures it: 8 regions that software sets and 3 fixed ones
/// that give user mode the ROM, the peripherals, and SIO; naturally aligned power-of-two regions only, of at least 32
/// bytes; and PMPCFGM0, which applies a region to machine mode without locking it. The permission bits are R, W, and X
/// from bit 2 down, the reverse of the privileged specification's (erratum E6). The lowest numbered region that matches an
/// address decides; user mode may do nothing where none matches, and machine mode anything.
/// </summary>
public sealed class Hazard3Pmp
{
    public const int Pmpcfg0 = 0x3A0, Pmpcfg3 = 0x3A3, Pmpaddr0 = 0x3B0, Pmpaddr15 = 0x3BF, Pmpcfgm0 = 0xBD0;

    const int Regions = 11, FirstFixedRegion = 8;
    const byte Locked = 0x80, ModeMask = 0x18, NaturallyAligned = 0x18, Readable = 4, Writable = 2, Executable = 1,
        Implemented = Locked | ModeMask | Readable | Writable | Executable;

    /// <summary>The address bits a 32-byte granule fixes.</summary>
    const uint GranuleBits = 3, AddressBits = 0x3FFF_FFFF;

    readonly byte[] settings = new byte[Regions];
    readonly uint[] addresses = new uint[Regions], masks = new uint[Regions], bases = new uint[Regions];
    uint machineRegions;
    bool machineChecked;

    public Hazard3Pmp() => Reset();

    public void Reset()
    {
        for (int region = 0; FirstFixedRegion > region; ++region) (settings[region], addresses[region]) = (0, GranuleBits);
        const byte everything = NaturallyAligned | Readable | Writable | Executable;
        (settings[8], addresses[8]) = (everything, 0x01FF_FFFF);
        (settings[9], addresses[9]) = (everything, 0x13FF_FFFF);
        (settings[10], addresses[10]) = (everything, 0x35FF_FFFF);
        machineRegions = 0;
        for (int region = 0; Regions > region; ++region) Decode(region);
    }

    public static bool Implements(int number) => (Pmpcfg0 <= number && Pmpcfg3 >= number)
        || (Pmpaddr0 <= number && Pmpaddr15 >= number) || Pmpcfgm0 == number;

    public uint Read(int number)
    {
        if (Pmpcfgm0 == number) return machineRegions;
        if (Pmpaddr0 <= number)
        {
            int region = number - Pmpaddr0;
            if (Regions <= region) return 0;
            // The source clears the granule's bits in what an enabled region reads, where the datasheet has them read 1.
            return FirstFixedRegion > region && 0 != (settings[region] & ModeMask) ? addresses[region] & ~GranuleBits
                : addresses[region];
        }
        uint value = 0;
        for (int i = 0; 4 > i; ++i)
        {
            int region = 4 * (number - Pmpcfg0) + i;
            if (Regions > region) value |= (uint)settings[region] << (8 * i);
        }
        return value;
    }

    public void Write(int number, uint value)
    {
        if (Pmpcfgm0 == number) machineRegions = value & ((1u << FirstFixedRegion) - 1);
        else if (Pmpaddr0 <= number)
        {
            int region = number - Pmpaddr0;
            if (FirstFixedRegion <= region || 0 != (settings[region] & Locked)) return;
            addresses[region] = (value & AddressBits) | GranuleBits;
            Decode(region);
        }
        else
        {
            for (int i = 0; 4 > i; ++i)
            {
                int region = 4 * (number - Pmpcfg0) + i;
                if (FirstFixedRegion <= region || 0 != (settings[region] & Locked)) continue;
                byte setting = (byte)((value >> (8 * i)) & Implemented);
                if (NaturallyAligned != (setting & ModeMask)) setting &= unchecked((byte)~ModeMask);
                settings[region] = setting;
            }
        }
        machineChecked = 0 != machineRegions;
        foreach (byte setting in settings) machineChecked |= 0 != (setting & Locked);
    }

    void Decode(int region)
    {
        // The bits above the lowest 0 of the address register are compared, shifted left by two.
        uint address = addresses[region];
        uint varying = address ^ (address + 1);
        masks[region] = ~((varying << 2) | 3);
        bases[region] = (address << 2) & masks[region];
    }

    /// <summary>The region that decides for <paramref name="address"/>, or -1.</summary>
    int Match(uint address)
    {
        for (int region = 0; Regions > region; ++region)
            if (0 != (settings[region] & ModeMask) && bases[region] == (address & masks[region])) return region;
        return -1;
    }

    bool Allows(int region, byte permission, RiscVPrivilege privilege)
    {
        if (0 > region) return RiscVPrivilege.Machine == privilege;
        bool applies = RiscVPrivilege.Machine != privilege || 0 != (settings[region] & Locked)
            || 0 != (machineRegions & (1u << region));
        return !applies || 0 != (settings[region] & permission);
    }

    /// <summary>Whether a load or store at <paramref name="address"/> is allowed.</summary>
    public bool AllowsData(uint address, bool write, RiscVPrivilege privilege)
    {
        if (RiscVPrivilege.Machine == privilege && !machineChecked) return true;
        return Allows(Match(address), write ? Writable : Readable, privilege);
    }

    /// <summary>Whether the 16 bits of an instruction at <paramref name="address"/> may be executed.</summary>
    public bool AllowsFetch(uint address, RiscVPrivilege privilege)
    {
        if (RiscVPrivilege.Machine == privilege && !machineChecked) return true;
        return Allows(Match(address), Executable, privilege);
    }

    /// <summary>Whether a 32-bit instruction at <paramref name="address"/> crosses the edge of the region that decides for
    /// it, which is an error whatever its permissions, in machine mode too.</summary>
    public bool Straddles(uint address)
    {
        const uint granule = 32;
        return granule - 2 == (address & (granule - 1)) && Match(address) != Match(address + 2);
    }
}
