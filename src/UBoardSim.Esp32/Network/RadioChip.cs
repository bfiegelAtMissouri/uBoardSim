// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Esp32.C3;
using UBoardSim.Esp32.C6;
using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Network;

/// <summary>What <see cref="WifiBridge"/> and <see cref="Bluetooth.BluetoothBridge"/> need of a chip: its cores, its memory a byte at a time, its time, its
/// resets, and where its internal RAM's code is (where a bridge looks for a function to return through).</summary>
public sealed class RadioChip
{
    public required IReadOnlyList<HookedCore> Cores { get; init; }

    public required Func<uint, byte> Read8 { get; init; }

    public required Action<uint, byte> Write8 { get; init; }

    /// <summary>The MAC address in the chip's eFuse, its station's; its access point's is the next one.</summary>
    public required Func<byte[]> Mac { get; init; }

    /// <summary>Emulated seconds since the chip started.</summary>
    public required Func<double> Seconds { get; init; }

    /// <summary>Registers an action for each reset.</summary>
    public required Action<Action> OnReboot { get; init; }

    /// <summary>The instruction RAM's addresses, [low, high).</summary>
    public required uint InstructionRamLow { get; init; }

    public required uint InstructionRamHigh { get; init; }

    /// <summary>Where flash is mapped for a program's read-only data.</summary>
    public uint FlashData { get; init; } = 0x3C00_0000;

    /// <summary>Whether the driver describes received frames as Wi-Fi 6 chips' does.</summary>
    public bool HasWifi6 { get; init; }

    public uint Read32(uint address) =>
        (uint)(Read8(address) | Read8(address + 1) << 8 | Read8(address + 2) << 16 | Read8(address + 3) << 24);

    public void Write(uint address, ReadOnlySpan<byte> bytes)
    {
        for (int i = 0; bytes.Length > i; ++i) Write8(address + (uint)i, bytes[i]);
    }

    public byte[] Read(uint address, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; length > i; ++i) bytes[i] = Read8(address + (uint)i);
        return bytes;
    }

    private static HookedCore[] Xtensa(IEnumerable<XtensaCpu> cores, Func<uint, byte> read, Action<uint, byte> write) =>
        [.. cores.Select(core => new XtensaHookedCore(core, read, write))];

    public static RadioChip Of(Classic.Esp32 chip) => new()
    {
        Cores = Xtensa(chip.Cores, chip.Bus.Read8, chip.Bus.Write8),
        Read8 = chip.Bus.Read8,
        Write8 = chip.Bus.Write8,
        Mac = () => chip.Bus.Mac,
        Seconds = () => (double)chip.Cycles / Classic.Esp32Peripherals.ReferenceHz,
        OnReboot = action => chip.Rebooted += action,
        InstructionRamLow = 0x4008_0000,
        InstructionRamHigh = 0x400A_0000,
    };

    public static RadioChip Of(Esp32S3 chip) => new()
    {
        Cores = Xtensa(chip.Cores, chip.Bus.HostRead8, chip.Bus.HostWrite8),
        Read8 = chip.Bus.HostRead8,
        Write8 = chip.Bus.HostWrite8,
        Mac = () => chip.Bus.Mac,
        Seconds = () => (double)chip.Cycles / Esp32S3Peripherals.CpuHz,
        OnReboot = action => chip.Rebooted += action,
        InstructionRamLow = 0x4037_8000,
        InstructionRamHigh = 0x403E_0000,
    };

    public static RadioChip Of(Esp32C3 chip) => new()
    {
        Cores = [new RiscVHookedCore(chip.Core)],
        Read8 = chip.Bus.Read8,
        Write8 = chip.Bus.Write8,
        Mac = () => chip.Bus.Mac,
        Seconds = () => (double)chip.Cycles / Esp32C3Peripherals.ReferenceHz,
        OnReboot = action => chip.Rebooted += action,
        InstructionRamLow = 0x4037_C000,
        InstructionRamHigh = 0x403E_0000,
    };

    public static RadioChip Of(Esp32C6 chip) => new()
    {
        Cores = [new RiscVHookedCore(chip.Core)],
        Read8 = chip.Bus.Read8,
        Write8 = chip.Bus.Write8,
        Mac = () => chip.Bus.Mac,
        Seconds = () => (double)chip.Cycles / Esp32C6Peripherals.ReferenceHz,
        OnReboot = action => chip.Rebooted += action,
        InstructionRamLow = Esp32C6Bus.SramLow,
        InstructionRamHigh = Esp32C6Bus.SramHigh,
        FlashData = Esp32C6Bus.CacheLow,
        HasWifi6 = true,
    };
}
