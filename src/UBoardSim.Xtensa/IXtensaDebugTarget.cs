// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Debug;

namespace UBoardSim.Xtensa;

/// <summary>
/// What a debugger sees of a chip with Xtensa cores: the cores, the memory map without the side effects of a core's
/// access (except at peripheral registers, which a debugger reads as a core would), and the chip's reset.
/// </summary>
public interface IXtensaDebugTarget
{
    /// <summary>The chip's breakpoints, watchpoints, steps, and halts.</summary>
    CoreExecutionControl Execution { get; }

    /// <summary>The cores, core 0 first.</summary>
    IReadOnlyList<XtensaCpu> DebugCores { get; }

    /// <summary>The byte at <paramref name="address"/>, or null if nothing answers there.</summary>
    byte? DebugRead(uint address);

    /// <summary>Writes the byte at <paramref name="address"/>; false if nothing takes it.</summary>
    bool DebugWrite(uint address, byte value);

    /// <summary>Resets the chip as its reset pin does.</summary>
    void DebugReset();

    /// <summary>
    /// Disables the timer groups' and the RTC's watchdogs, as Espressif's OpenOCD does each time the cores halt (and
    /// does not undo), so a halt that outlasts a watchdog's timeout does not reset the chip.
    /// </summary>
    void DisableWatchdogs();
}

/// <summary>
/// The bus a core uses while a debugger watches addresses: it reports the core's data accesses to the debugger's
/// watchpoints and passes every access on to the chip's bus. Instruction fetches are not reported.
/// </summary>
public sealed class XtensaWatchingBus(IXtensaBus inner, int core, CoreExecutionControl watcher) : IXtensaBus
{
    /// <summary>The chip's bus.</summary>
    public IXtensaBus Inner => inner;

    public byte Read8(uint address)
    {
        watcher.Accessed(core, address, 1, false);
        return inner.Read8(address);
    }

    public ushort Read16(uint address)
    {
        watcher.Accessed(core, address, 2, false);
        return inner.Read16(address);
    }

    public uint Read32(uint address)
    {
        watcher.Accessed(core, address, 4, false);
        return inner.Read32(address);
    }

    public void Write8(uint address, byte value)
    {
        watcher.Accessed(core, address, 1, true);
        inner.Write8(address, value);
    }

    public void Write16(uint address, ushort value)
    {
        watcher.Accessed(core, address, 2, true);
        inner.Write16(address, value);
    }

    public void Write32(uint address, uint value)
    {
        watcher.Accessed(core, address, 4, true);
        inner.Write32(address, value);
    }

    public uint Fetch(uint address) => inner.Fetch(address);

    public bool TryMapCode(uint address, out byte[] memory, out int offset, out uint start, out uint end) =>
        inner.TryMapCode(address, out memory, out offset, out start, out end);
}

/// <summary>The debugger's support every Xtensa chip shares: break instructions, the watching bus, and the
/// watchdogs.</summary>
public static class XtensaDebugSupport
{
    /// <summary>The key a watchdog's write-protect register takes to unlock its configuration.</summary>
    public const uint WatchdogKey = 0x50D8_3AA1;

    /// <summary>Unlocks each watchdog (its write-protect register, then its first configuration register, which holds
    /// the enable bit) and clears its configuration, as Espressif's OpenOCD does at a halt.</summary>
    public static void DisableWatchdogs(IXtensaBus bus, params (uint Protect, uint Config)[] watchdogs)
    {
        foreach (var (protect, config) in watchdogs)
        {
            bus.Write32(protect, WatchdogKey);
            bus.Write32(config, 0);
        }
    }

    /// <summary>
    /// True when the instruction at <paramref name="address"/> is BREAK (0000 0000 0100 ssss tttt 0000) or BREAK.N
    /// (1111 ssss 0010 1101), read through <paramref name="read8"/> (null where nothing is there).
    /// </summary>
    public static bool IsBreakInstruction(uint address, Func<uint, byte?> read8)
    {
        if (read8(address) is not { } first || read8(address + 1) is not { } second)
        {
            return false;
        }
        int halfword = first | (second << 8);
        if (0xD == (first & 0xF))
        {
            return 0xF02D == (halfword & 0xF0FF);
        }
        if (0 != (first & 0xF) || read8(address + 2) is not { } third)
        {
            return false;
        }
        int word = halfword | (third << 16);
        return 0x004000 == (word & 0xFFF00F);
    }

    /// <summary>Puts the watching bus in front of each core while <paramref name="execution"/> has watchpoints, and
    /// takes it away when it has none.</summary>
    public static void UpdateWatching(IReadOnlyList<XtensaCpu> cores, CoreExecutionControl execution)
    {
        for (int core = 0; cores.Count > core; ++core)
        {
            var cpu = cores[core];
            bool watching = cpu.Bus is XtensaWatchingBus;
            if (execution.HasWatches && !watching)
            {
                cpu.Bus = new XtensaWatchingBus(cpu.Bus, core, execution);
            }
            else if (!execution.HasWatches && cpu.Bus is XtensaWatchingBus watchingBus)
            {
                cpu.Bus = watchingBus.Inner;
            }
        }
    }
}
