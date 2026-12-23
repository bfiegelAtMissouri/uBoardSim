// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, sections 10.7 (DMA security) and 12.6.6 (DMA security); pico-sdk
// src/rp2350/hardware_regs (dma.h).

using System.Numerics;

namespace UBoardSim.Rp2040.Peripherals;

/// <summary>
/// The security of the RP2350's DMA. Accesses, channels, interrupt lines, pacing timers, the sniffer, and the MPU's regions
/// have one of four levels, compared as numbers: Secure and privileged (3), Secure and unprivileged (2), Non-secure and
/// privileged (1), and Non-secure and unprivileged (0). A channel's level (SECCFG_CH) is the least that reaches its
/// registers and that of its own bus accesses. It decides which interrupt lines and MPU regions the channel reaches, which
/// timers' and peripherals' requests it sees, whether the sniffer sees it, and which channels it can start. A write to a channel's registers locks its
/// SECCFG until the block is reset.
/// </summary>
public sealed partial class Dma : ISecurityLevelDevice
{
    const int HighestLevel = 3, MpuRegions = 8;
    const uint PrivilegedBit = 1, SecureBit = 2, LevelBits = SecureBit | PrivilegedBit, LockBit = 4;
    const uint RegionEnable = 1, RegionPrivileged = 2, RegionSecure = 4, RegionAddress = ~0x1Fu, HideAddresses = 8;

    const uint InterruptBase = 0x400, InterruptEnd = 0x440, TimerBase = 0x440, TimerEnd = 0x450, SniffControlOffset = 0x454,
        SniffDataOffset = 0x458, ChannelSecurity = 0x480, InterruptSecurity = 0x4C0, MiscellaneousSecurity = 0x4D0, MpuControl = 0x500,
        MpuBase = 0x504, MpuEnd = 0x544, DebugBase = 0x800;
    const uint ChannelSize = 0x40;

    // SECCFG_CH, SECCFG_IRQ, and SECCFG_MISC (the sniffer's level, then each timer's): everything starts Secure and privileged.
    readonly uint[] channelSecurity, interruptSecurity;
    uint miscellaneousSecurity = 0x3FF;
    uint mpuControl;
    readonly uint[] mpuBase = new uint[MpuRegions], mpuLimit = new uint[MpuRegions];

    /// <summary>The channels at or below each level.</summary>
    readonly uint[] channelsUpTo = new uint[HighestLevel + 1];

    /// <summary>The level the bus takes the DMA's accesses to have now.</summary>
    int busLevel = HighestLevel;

    int LevelOf(int channel) => (int)(channelSecurity[channel] & LevelBits);

    int SnifferLevel => (int)(miscellaneousSecurity & LevelBits);

    int TimerLevel(int timer) => (int)(miscellaneousSecurity >> (2 + 2 * timer) & LevelBits);

    int InterruptLevel(int line) => (int)(interruptSecurity[line] & LevelBits);

    void ChannelLevelsChanged()
    {
        Array.Clear(channelsUpTo);
        for (int channel = 0; Channels > channel; ++channel)
            for (int level = LevelOf(channel); HighestLevel >= level; ++level) channelsUpTo[level] |= 1u << channel;
        connectionsKnown = false;
    }

    // ------------------------------------------------------------------------------------------------ Requests

    /// <summary>The least level of a channel that sees a peripheral's DREQ; without it, any channel sees all of them.</summary>
    public Func<int, int>? DreqLevelNeeded { get; set; }

    bool connectionsKnown;

    /// <summary>The channels that see the DREQ they select.</summary>
    uint connectedChannels;

    /// <summary>Takes a change of the peripherals' permissions, which <see cref="DreqLevelNeeded"/> follows.</summary>
    public void PermissionsChanged() => connectionsKnown = false;

    /// <summary>Whether the DREQ that a channel selects reaches it.</summary>
    bool Connected(int channel)
    {
        if (!rp2350) return true;
        if (!connectionsKnown)
        {
            connectionsKnown = true;
            connectedChannels = 0;
            for (int i = 0; Channels > i; ++i)
            {
                int dreq = DreqOf(i);
                int needed = DreqPermanent == dreq ? 0 : DreqTimer0 <= dreq ? TimerLevel(dreq - DreqTimer0) : DreqLevelNeeded?.Invoke(dreq) ?? 0;
                if (needed <= LevelOf(i)) connectedChannels |= 1u << i;
            }
        }
        return 0 != (connectedChannels & (1u << channel));
    }

    // ------------------------------------------------------------------------------------------------ Bus accesses

    /// <summary>Gives the bus the level of the accesses of <paramref name="channel"/>.</summary>
    void PresentLevel(int channel)
    {
        int level = LevelOf(channel);
        if (busLevel == level) return;
        busLevel = level;
        bus.SetSecurity(0 == (level & SecureBit), 0 != (level & PrivilegedBit));
    }

    bool mpuInUse;

    /// <summary>Whether the MPU lets a channel reach an address: its level is at least that of the lowest-numbered enabled
    /// region with the address, or of MPU_CTRL outside the regions.</summary>
    bool MpuAllows(int channel, uint address)
    {
        if (!mpuInUse) return true;
        uint attributes = mpuControl;
        for (int region = 0; MpuRegions > region; ++region)
        {
            if (0 == (mpuLimit[region] & RegionEnable) || (address & RegionAddress) < mpuBase[region]
                || (address & RegionAddress) > (mpuLimit[region] & RegionAddress)) continue;
            attributes = mpuLimit[region];
            break;
        }
        // The P and S bits of MPU_CTRL and the LAR registers are bits 1 and 2.
        return LevelOf(channel) >= (int)(attributes >> 1 & LevelBits);
    }

    // ------------------------------------------------------------------------------------------------ Registers

    /// <summary>The least level that reaches a register at all.</summary>
    int LevelNeeded(uint offset)
    {
        if (Channels * ChannelSize > offset) return LevelOf((int)(offset / ChannelSize));
        if (DebugBase <= offset && DebugBase + Channels * ChannelSize > offset) return LevelOf((int)((offset - DebugBase) / ChannelSize));
        return offset switch
        {
            // INTR follows the level of each access instead of a line's.
            >= InterruptBase and < InterruptEnd => 0 == (offset & 0xF) ? 0 : InterruptLevel((int)((offset - InterruptBase) >> 4)),
            >= TimerBase and < TimerEnd => TimerLevel((int)((offset - TimerBase) / 4)),
            SniffControlOffset or SniffDataOffset => SnifferLevel,
            _ => 0,
        };
    }

    static bool InSecuritySettings(uint offset) => offset is >= ChannelSecurity and <= MiscellaneousSecurity;

    static bool InMpu(uint offset) => offset is >= MpuControl and < MpuEnd;

    public bool Refuses(uint offset, int level, bool write)
    {
        bool privileged = 0 != (level & (int)PrivilegedBit);
        return level < LevelNeeded(offset) || (!privileged && (InMpu(offset) || (write && InSecuritySettings(offset))));
    }

    /// <summary>The bits of a register of one bit for each channel that an access or an interrupt line reaches.</summary>
    uint VisibleChannels(uint offset, int level)
    {
        if (offset is >= InterruptBase and < InterruptEnd)
            return (offset & 0xF) switch { 0x0 => channelsUpTo[level], 0xC => channelsUpTo[InterruptLevel((int)((offset - InterruptBase) >> 4))], _ => uint.MaxValue };
        const uint multipleTrigger = 0x450, abort = 0x464;
        return offset is multipleTrigger or abort ? channelsUpTo[level] : uint.MaxValue;
    }

    public uint Read(uint offset, int level)
    {
        uint value = Read(offset);
        if (HighestLevel == level) return value;
        if (offset is not (>= MpuBase and < MpuEnd)) return value & VisibleChannels(offset, level);
        int region = (int)((offset - MpuBase) / 8);
        bool hidden = 0 != (mpuLimit[region] & RegionSecure) || 0 != (mpuControl & HideAddresses);
        return hidden ? value & ~RegionAddress : value;
    }

    public void WriteAtomic(uint offset, uint value, int alias, int level)
    {
        if (0 != alias)
        {
            uint current = Read(offset, level);
            value = 1 == alias ? current ^ value : 2 == alias ? current | value : current & ~value;
        }
        if (InSecuritySettings(offset)) WriteSecuritySettings(offset, value, level);
        else if (InMpu(offset)) WriteMpu(offset, value, level);
        else Write(offset, value & VisibleChannels(offset, level));
    }

    uint ReadSecurity(uint offset) => offset switch
    {
        < InterruptSecurity => channelSecurity[(offset - ChannelSecurity) / 4],
        < MiscellaneousSecurity => interruptSecurity[(offset - InterruptSecurity) / 4],
        MiscellaneousSecurity => miscellaneousSecurity,
        MpuControl => mpuControl,
        >= MpuBase and < MpuEnd => 0 == ((offset - MpuBase) & 4) ? mpuBase[(offset - MpuBase) / 8] : mpuLimit[(offset - MpuBase) / 8],
        _ => 0,
    };

    /// <summary>A pair of S and P bits after a write: the Non-secure state changes only P, and only while S is clear.</summary>
    static uint WrittenLevel(uint current, uint value, int level) => HighestLevel == level ? value & LevelBits
        : 0 != (current & SecureBit) ? current & LevelBits : (current & SecureBit) | (value & PrivilegedBit);

    /// <summary>SECCFG_CH, SECCFG_IRQ, and SECCFG_MISC. The data sheet gives the rules of writes for the channels' registers; the
    /// other two are taken to follow them.</summary>
    void WriteSecuritySettings(uint offset, uint value, int level)
    {
        if (InterruptSecurity > offset)
        {
            ref uint setting = ref channelSecurity[(offset - ChannelSecurity) / 4];
            if (0 != (setting & LockBit)) return;
            setting = WrittenLevel(setting, value, level) | (HighestLevel == level ? value & LockBit : 0);
            ChannelLevelsChanged();
        }
        else if (MiscellaneousSecurity > offset)
        {
            ref uint setting = ref interruptSecurity[(offset - InterruptSecurity) / 4];
            setting = WrittenLevel(setting, value, level);
        }
        else
        {
            uint result = 0;
            for (int shift = 0; 10 > shift; shift += 2)
                result |= WrittenLevel(miscellaneousSecurity >> shift, value >> shift, level) << shift;
            miscellaneousSecurity = result;
            connectionsKnown = false;
        }
    }

    void WriteMpu(uint offset, uint value, int level)
    {
        int region = (int)((offset - MpuBase) / 8);
        if (HighestLevel > level)
        {
            // The privileged Non-secure state decides which of its regions unprivileged channels reach.
            if (MpuControl == offset || 0 == ((offset - MpuBase) & 4) || 0 != (mpuLimit[region] & RegionSecure)) return;
            mpuLimit[region] = (mpuLimit[region] & ~RegionPrivileged) | (value & RegionPrivileged);
        }
        else if (MpuControl == offset) mpuControl = value & (HideAddresses | RegionSecure | RegionPrivileged);
        else if (0 == ((offset - MpuBase) & 4)) mpuBase[region] = value & RegionAddress;
        else mpuLimit[region] = value & (RegionAddress | RegionSecure | RegionPrivileged | RegionEnable);
        uint enabled = 0;
        foreach (uint limit in mpuLimit) enabled |= limit & RegionEnable;
        mpuInUse = 0 != enabled || 0 != (mpuControl & (RegionSecure | RegionPrivileged));
    }
}
