// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

using UBoardSim.Xtensa;

namespace UBoardSim.Esp32.Network;

/// <summary>What <see cref="WifiBridge"/> and <see cref="Bluetooth.BluetoothBridge"/> need of a chip: its cores, its memory a byte at a time, its time, its
/// resets, and where its internal RAM's code is (where a bridge looks for a function to return through).</summary>
public sealed class RadioChip
{
    public required IReadOnlyList<XtensaCpu> Cores { get; init; }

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

    public static RadioChip Of(Classic.Esp32 chip) => new()
    {
        Cores = chip.Cores,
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
        Cores = chip.Cores,
        Read8 = chip.Bus.Read8,
        Write8 = chip.Bus.Write8,
        Mac = () => chip.Bus.Mac,
        Seconds = () => (double)chip.Cycles / Esp32S3Peripherals.CpuHz,
        OnReboot = action => chip.Rebooted += action,
        InstructionRamLow = 0x4037_8000,
        InstructionRamHigh = 0x403E_0000,
    };
}
