// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.
// Reference: RP2350 Datasheet, section 10.9 (glitch detector).

using UBoardSim.Rp2040.Peripherals;

namespace UBoardSim.Rp2350.Peripherals;

/// <summary>
/// The glitch detector's registers. The simulated supply has no glitches, so only TRIG_FORCE fires a detector: it sets the
/// detector's TRIG_STATUS bit and, while the block is armed, resets the chip. ARM arms it with any value but 0x5BAD; the OTP's
/// GLITCH_DETECTOR_ENABLE flag arms it unless DISARM holds 0xDCAF. A nonzero LOCK keeps ARM, DISARM, SENSITIVITY, and LOCK
/// as they are. SENSITIVITY has nothing to act on.
/// </summary>
public sealed class GlitchDetector : IRpDevice
{
    const uint Arm = 0x00, Disarm = 0x04, Lock = 0x0C, TriggerStatus = 0x10, TriggerForce = 0x14;
    const uint NotArmed = 0x5BAD, Disarmed = 0xDCAF, Detectors = 0xF;

    readonly RegisterBlock registers = new(RegisterTables.GlitchDetector);

    /// <summary>Whether the OTP's flag arms the detectors.</summary>
    public Func<bool>? EnabledByOtp { get; set; }

    /// <summary>Called when a detector fires while the block is armed.</summary>
    public Action? ResetRequested { get; set; }

    bool Armed => NotArmed != registers[Arm] || (Disarmed != registers[Disarm] && (EnabledByOtp?.Invoke() ?? false));

    /// <summary>Restores the registers. TRIG_STATUS outlives the detector's own reset, so that software can read which detector
    /// fired.</summary>
    public void ChipReset(bool keepStatus)
    {
        uint status = registers[TriggerStatus];
        registers.Reset();
        if (keepStatus) registers[TriggerStatus] = status;
    }

    public uint Read(uint offset) => registers.Read(offset);

    public void Write(uint offset, uint value)
    {
        if (TriggerForce == offset)
        {
            uint fired = value & Detectors;
            registers[TriggerStatus] |= fired;
            if (0 != fired && Armed) ResetRequested?.Invoke();
            return;
        }
        if (Lock >= offset && 0 != registers[Lock]) return;
        registers.Write(offset, value);
    }
}
