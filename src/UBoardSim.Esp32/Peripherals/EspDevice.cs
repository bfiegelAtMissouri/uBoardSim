// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Ported from esp32sim (esp-periph/src/device.rs, regram.rs), Copyright (c) 2026 Joakim Eriksson, Alice, and
// Mattia Fiumara, MIT License.

namespace UBoardSim.Esp32.Peripherals;

/// <summary>The clocks that peripherals count. The chip divides its CPU clock to make them.</summary>
public enum ClockDomain
{
    Cpu,
    Apb,
    Systimer,
    RtcSlow,
}

/// <summary>What a register write changed beyond the device's own state, for the chip to act on.</summary>
[Flags]
public enum WriteEffect
{
    None = 0,
    /// <summary>A SPI flash command is pending: the chip runs it against the flash array now.</summary>
    SpiExecute = 1,
    /// <summary>The interrupt source to CPU interrupt mapping changed.</summary>
    InterruptMap = 2,
}

/// <summary>
/// A peripheral: a 4 KB register block (or part of one), optionally clocked, optionally an interrupt source. The chip's
/// table says where it sits and how its sources are numbered.
/// </summary>
public interface IEspDevice
{
    uint Read(uint offset);
    WriteEffect Write(uint offset, uint value);

    /// <summary>Bit i set: the device's i-th interrupt source (in the order the chip's table lists them) is asserted.
    /// </summary>
    ulong InterruptSources => 0;

    /// <summary>The clock whose ticks <see cref="Tick"/> receives, or null if the device keeps no time.</summary>
    ClockDomain? Clock => null;

    void Tick(ulong ticks) { }

    /// <summary>Ticks of the device's clock until it could next raise an interrupt, or null if it cannot say.</summary>
    ulong? NextDeadline => null;
}

/// <summary>A 4 KB register block backed by memory: the model of a block the chip only needs to accept, and the
/// store behind the offsets a modeled device does not handle.</summary>
public sealed class RegRam : IEspDevice
{
    readonly uint[] registers = new uint[1024];

    public uint Read(uint offset) => registers[(offset & 0xFFF) >> 2];

    public void Set(uint offset, uint value) => registers[(offset & 0xFFF) >> 2] = value;

    public WriteEffect Write(uint offset, uint value)
    {
        Set(offset, value);
        return WriteEffect.None;
    }
}
