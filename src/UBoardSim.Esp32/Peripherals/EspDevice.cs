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

    /// <summary>A fixed 80 MHz clock (the ESP32-C6's PLL_F80M), for the models written for the ESP32-S3's 80 MHz APB
    /// clock on a chip whose APB domain counts another clock (see <see cref="ReclockedDevice"/>).</summary>
    Pll80,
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
public abstract class EspDevice
{
    public abstract uint Read(uint offset);
    public abstract WriteEffect Write(uint offset, uint value);

    /// <summary>Bit i set: the device's i-th interrupt source (in the order the chip's table lists them) is asserted.
    /// </summary>
    public virtual ulong InterruptSources => 0;

    /// <summary>The clock whose ticks <see cref="Tick"/> receives, or null if the device keeps no time.</summary>
    public virtual ClockDomain? Clock => null;

    public virtual void Tick(ulong ticks) { }

    /// <summary>Ticks of the device's clock until it could next raise an interrupt, or null if it cannot say.</summary>
    public virtual ulong? NextDeadline => null;

    /// <summary>Whether nothing the device does by itself before <see cref="NextDeadline"/> raises an interrupt or brings a deadline
    /// nearer. False for one whose deadline is only how often it wants to be looked at.</summary>
    public virtual bool KeepsDeadline => false;

    /// <summary>Whether an access to the register at <paramref name="offset"/> leaves the device's interrupts and its next deadline as
    /// they are, so that the chip need not look at them again.</summary>
    public virtual bool IsQuiet(uint offset, bool write) => false;

    /// <summary>The registers that are not 0 after a reset, as offsets and values.</summary>
    public IReadOnlyList<(uint Offset, uint Value)> ResetValues { get; set; } = [];

    /// <summary>The device's bit in the chip's peripheral reset registers was set: it stops what it does, and its registers
    /// return to their reset values. What is outside the device stays connected.</summary>
    public void ModuleReset()
    {
        Clear();
        foreach (var (offset, value) in ResetValues) Write(offset, value);
    }

    /// <summary>Makes every register 0 and ends what the device does. A device without this keeps its state through a reset.
    /// </summary>
    protected virtual void Clear() { }
}

/// <summary>A device counted on another clock than its own <see cref="EspDevice.Clock"/>; everything else passes
/// through.</summary>
public sealed class ReclockedDevice(EspDevice device, ClockDomain clock) : EspDevice
{
    /// <summary>The device.</summary>
    public EspDevice Device => device;

    /// <summary>Whether the clock is off, so that the device's time stands.</summary>
    public bool Stopped { get; set; }

    public override uint Read(uint offset) => device.Read(offset);

    public override WriteEffect Write(uint offset, uint value) => device.Write(offset, value);

    public override ulong InterruptSources => device.InterruptSources;

    public override ClockDomain? Clock => clock;

    public override void Tick(ulong ticks)
    {
        if (!Stopped) device.Tick(ticks);
    }

    public override ulong? NextDeadline => Stopped ? null : device.NextDeadline;
}

/// <summary>A 4 KB register block backed by memory: the model of a block the chip only needs to accept, and the
/// store behind the offsets a modeled device does not handle.</summary>
public sealed class RegRam : EspDevice
{
    readonly uint[] registers = new uint[1024];

    public override uint Read(uint offset) => registers[(offset & 0xFFF) >> 2];

    public void Set(uint offset, uint value) => registers[(offset & 0xFFF) >> 2] = value;

    protected override void Clear() => Array.Clear(registers);

    public override WriteEffect Write(uint offset, uint value)
    {
        Set(offset, value);
        return WriteEffect.None;
    }
}
